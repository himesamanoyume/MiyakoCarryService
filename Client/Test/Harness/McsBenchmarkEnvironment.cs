#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.Jobs;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using MiyakoCarryService.Client.Events;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Misc;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Test.Config;
using MiyakoCarryService.Client.Test.Bots;
using MiyakoCarryService.Client.Test.Model;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试的"环境搭建"：纯客户端生成 1~4 名测试护航，以及一个静止的假老板。
    ///
    /// 这是对生产 `GameLoop.SpawnMcsBotPlayer()` 的**镜像**，区别只有三点：
    ///   ① 档案不找 Mcs 服务端要护航档案，改走 SPT 自己的 bot 生成（`BotCreatorClient.GenerateProfile`，
    ///     参考 SPT-PitFireTeam 的同款用法）—— **不能克隆真玩家档案**：玩家可能什么都没带，
    ///     克隆出来的 bot 四个武器槽全空，`WeaponManager.IsReady` 恒 false，永远卡在 PreActive 不动（实测踩过）；
    ///   ② 护航的老板是**假老板**（一个 AI 控制的 bot Player），而不是真玩家 —— 这样真玩家可以自由走动观察；
    ///   ③ 不做生产那套装备平衡限制。
    /// 其余（`BotCreationData` → `groupAction` → `McsMgr.AddMcsSquadMember` → `SetBotSettings` →
    /// `ActivateBotCallback` → `PatrollingData.SetMode(follower)` → `BossToFollow` → `InjectLayers` →
    /// `McsBotPlayerActivatedEvent`）与生产逐行对应，不要再自己发明流程。
    ///
    /// 档案生成后还必须做两件事，缺一不可：
    ///   · 武器预检 —— 档案里没有可持武器就当场失败，别把"站着不动"的单位放进度测试；
    ///   · `LoadBundlesAndCreatePools(profile.GetAllPrefabPaths(false))` —— 与生产 `GameLoop.cs:453` 同款，
    ///     武器/装备 prefab 不入池，就算档案里有枪也可能造不出来。
    /// 护航等级 → `ProfileInfo.GetExperience(profileLevel)` 设 Experience，
    /// `SetBotSettings` / `ApplyMcsBotFileSettings` 再按等级套用行为参数（见 `McsBenchmarkBotPlayerSpec`）。
    /// </summary>
    internal static class McsBenchmarkEnvironment
    {
        private static readonly List<MongoID> _spawnedBotPlayerIds = new();

        /// <summary>本局已生成的测试护航 ProfileId。</summary>
        public static IReadOnlyList<MongoID> SpawnedBotPlayerIds => _spawnedBotPlayerIds;

        /// <summary>该 ProfileId 是不是本局基准生成的测试护航（字幕归属判定用它）。</summary>
        public static bool IsSpawnedBotPlayer(MongoID profileId)
        {
            return _spawnedBotPlayerIds.Contains(profileId);
        }

        /// <summary>
        /// 本局已生成的"敌对靶子" ProfileId。战斗类测试**按需**生成（不是每局都刷），
        /// 用完由 <see cref="DespawnEnemies"/> 收掉 —— 否则它们会干扰后面的跟随 / 战利品等测试项。
        /// </summary>
        private static readonly List<MongoID> _spawnedEnemyIds = new();
        internal static bool LiveCombat => _liveCombat is { IsCancellationRequested: false };
        internal static bool LiveCombatExpired => _liveCombat?.IsCancellationRequested == true;
        private static CancellationTokenSource _liveCombat;

        internal static CancellationToken BeginLiveCombat()
        {
            if (_liveCombat != null) throw new InvalidOperationException("上一场正常伤害测试尚未收尾");
            _liveCombat = new CancellationTokenSource(TimeSpan.FromSeconds(95));
            return _liveCombat.Token;
        }

        internal static void EndLiveCombat(CancellationToken token = default)
        {
            var source = _liveCombat;
            if (source == null || token.CanBeCanceled && token != source.Token) return;
            _liveCombat = null;
            McsBenchmarkTestRegistry.ClearLiveSelection();
            try { source.Cancel(); }
            finally
            {
                source.Dispose();
                DespawnEnemies();
            }
        }

        /// <summary>本局已生成的敌对靶子 ProfileId。</summary>
        public static IReadOnlyList<MongoID> SpawnedEnemyIds => _spawnedEnemyIds;

        /// <summary>该 ProfileId 是不是本局基准生成的敌对靶子。</summary>
        public static bool IsSpawnedEnemy(MongoID profileId)
        {
            return _spawnedEnemyIds.Contains(profileId);
        }

        /// <summary>被我们改过字幕/沉默设置的老板配置，收尾时按备份还原。</summary>
        private static McsBotPlayerConfig _overriddenLeadConfig;
        private static bool _backupPhrasesSilent;
        private static bool _backupEnableSubtitles;

        /// <summary>
        /// 护航背包"够大"的门槛（最大单格面积，格）。低于它就换成模板表里最大的那个背包。
        /// 20 格 ≈ 5×4：足以装下最大的武器/护甲类战利品。
        /// </summary>
        public const int RequiredBotPlayerBackpackArea = 20;

        /// <summary>本局护航跟随的老板 ProfileId（假老板或真玩家）。</summary>
        public static string LeadPlayerId { get; private set; }

        /// <summary>
        /// 本局该生成几名护航：配置数量 − 被"转移死亡过滤"淘汰掉的数量（`McsBenchmarkRunState.FilteredBotPlayerCount`）。
        ///
        /// 为什么要减：产线的重生路径（`GameLoop.cs:571`）会按 `McsMgr.IsMcsBotPlayerDead` **跳过死亡者**，
        /// 而基准的重生是自建的（本类 `SpawnTestUnitsAsync`，每次都是全新档案 + `MongoID.Generate()`
        /// 的全新 ProfileId，复用不了产线那条"按保存的档案重生"的路）——
        /// 所以这里用**同一份死亡名单**决定少生成几名，让"死掉的那名不会再回来"这件事真的可观测。
        /// **至少留 1 名**：后面还有跟随 / 跨缺口 / 战利品等测试项要跑。
        /// </summary>
        public static int ExpectedBotPlayerCount
        {
            get
            {
                var configured = McsBenchmarkSession.LocalBotPlayerCount;
                var filtered = Math.Min(McsBenchmarkRunState.FilteredBotPlayerCount, Math.Max(0, configured - 1));
                return configured - filtered;
            }
        }

        /// <summary>本局老板的 ProfileId（MongoID 形式），战局收尾时用它把登记摘掉。</summary>
        private static MongoID _leadPlayerProfileId = default;

        /// <summary>本局老板的 Player（假老板或真玩家）；取不到返回 null。</summary>
        public static Player ResolveLeadPlayer()
        {
            if (string.IsNullOrEmpty(LeadPlayerId))
            {
                return null;
            }

            return Singleton<GameWorld>.Instance?.GetEverExistedPlayerByID(LeadPlayerId);
        }

        public static async Task<bool> SpawnTestUnitsAsync()
        {
            var gameWorld = Singleton<GameWorld>.Instance;
            var mainPlayer = gameWorld?.MainPlayer;
            if (mainPlayer == null)
            {
                McsBenchmarkLog.Error("找不到 MainPlayer，无法生成测试单位");
                return false;
            }

            var botGame = Singleton<IBotGame>.Instance;
            var botsController = botGame?.BotsController;
            var botSpawner = botsController?.BotSpawner;
            if (botGame == null || botsController == null || botSpawner == null || botSpawner._botCreator == null)
            {
                McsBenchmarkLog.Error("取不到 BotGame / BotSpawner / BotCreator，无法生成测试单位");
                return false;
            }

            var mcsMgr = MgrAccessor.Get<McsMgr>();

            // 与生产一致：先把老板的 McsBotPlayerConfig 备好，护航的 brain 层会读它
            await GameLoop.Instance.InitMcsLeadPlayerConfigs();

            // 与生产 `GameLoop.cs:559` 一致：把真玩家归进 Mcs 组。
            // 不做这一步，真玩家的 GroupId 还是原值、假老板/护航却是 "Mcs"，两边不同队
            // （HUD 与 ESP 会把老板显示成黄色），而 EFT 判定同队只看 `Profile.Info.GroupId`
            // （`Player.GroupId => Profile.Info.GroupId`，Player.cs:4842）。
            mainPlayer.Profile.Info.GroupId = mainPlayer.Profile.Info.GroupId == "Fika" ? "Fika" : "Mcs";

            var origin = mainPlayer.Position;
            var profileLevel = McsBenchmarkBotPlayerSpec.ToProfileLevel(McsBenchmarkConfig.BotPlayerLevel);

            EndLiveCombat();
            _spawnedBotPlayerIds.Clear();
            _spawnedEnemyIds.Clear();
            McsBenchmarkBotProbe.Reset();
            McsBenchmarkLeadLayer.ResetStatics();
            McsBenchmarkPassiveEnemyLayer.ResetStatics();
            McsBenchmarkEnemyHealthLock.Clear();

            // 兜底：万一上一局有哪次伤害施加漏了 `End()`（异常路径），豁免计数会一直挂着，
            // 表现为"护航免伤闸门被永久关掉"。每局开局强制归零。
            McsBenchmarkDamageGuardSuppression.Reset();

            // —— ① 假老板（可关；关掉时退回"真玩家当老板"） ——
            var leadPlayer = mainPlayer;
            if (McsBenchmarkConfig.SpawnFakeLeadPlayer)
            {
                var bossPlayer = await SpawnBotPlayerAsync(
                    botGame, botsController, botSpawner, mainPlayer,
                    origin, profileLevel, "McsBenchmarkLead", true, null, null);

                if (bossPlayer == null)
                {
                    McsBenchmarkLog.Error("假老板生成失败");
                    return false;
                }

                leadPlayer = bossPlayer;
                McsBenchmarkLeadLayer.CurrentLeadProfileId = bossPlayer.ProfileId.ToString();
                InjectBenchmarkLeadLayer(bossPlayer);
                McsBenchmarkLog.Info($"假老板已生成：{bossPlayer.ProfileId}（静止待命，护航将以它为老板）");
            }
            else
            {
                McsBenchmarkLog.Info("未生成假老板，护航将以真玩家为老板");
            }

            LeadPlayerId = leadPlayer.ProfileId.ToString();
            _leadPlayerProfileId = leadPlayer.ProfileId;

            var mcsAILeadPlayer = new McsAILeadPlayer(leadPlayer);
            EnsureLeadPlayerConfig(mcsMgr, leadPlayer);
            ApplySubtitleOverrides(mcsMgr, leadPlayer);

            // —— ② 护航 ——
            // 数量要减去"被转移死亡过滤淘汰掉的"（见 `ExpectedBotPlayerCount`）：
            // 产线靠死亡名单跳过多余的重生，基准的重生是自建的，用同一份名单少生成几名。
            var expectedCount = ExpectedBotPlayerCount;
            if (expectedCount <= 0)
            {
                McsBenchmarkLog.Info("本机护航数量为 0，只搭了老板");
                return true;
            }

            if (expectedCount != McsBenchmarkSession.LocalBotPlayerCount)
            {
                McsBenchmarkLog.Info($"本机配置 {McsBenchmarkSession.LocalBotPlayerCount} 名护航，"
                                   + $"其中 {McsBenchmarkSession.LocalBotPlayerCount - expectedCount} 名已被"
                                   + "「转移死亡过滤」淘汰（`McsMgr` 死亡名单）—— 本局只生成 "
                                   + $"{expectedCount} 名");
            }

            for (var index = 0; index < expectedCount; index++)
            {
                // 生成点必须与老板**同层**：原先只是沿 X 偏移 2/4m，储备站是多层结构，
                // 横移几米就可能落到上一层 / 下一层 —— 护航只能绕楼梯过来，跟随测试的
                // regroup / settled 会因此整整跑一趟楼梯而判红（实测踩过）。
                if (!McsBenchmarkPlacement.TryFindSameFloorSpawnPoint(leadPlayer.Position, index, out var spawnPosition))
                {
                    McsBenchmarkLog.Error($"第 {index + 1} 名护航找不到与老板同层的生成点，本局少生成一名");
                    continue;
                }
                var botPlayer = await SpawnBotPlayerAsync(
                    botGame, botsController, botSpawner, mainPlayer,
                    spawnPosition, profileLevel, "Mcs", false, leadPlayer, mcsAILeadPlayer);

                if (botPlayer == null)
                {
                    McsBenchmarkLog.Error($"第 {index + 1} 名护航生成失败");
                    continue;
                }

                _spawnedBotPlayerIds.Add(botPlayer.ProfileId);
            }

            McsBenchmarkLog.Info($"测试单位生成完成：老板={LeadPlayerId}，"
                              + $"护航 {_spawnedBotPlayerIds.Count}/{expectedCount} 名，"
                              + $"护航等级={McsBenchmarkConfig.BotPlayerLevel}（档案等级 {profileLevel}）");

            return true;
        }

        /// <summary>
        /// 生成一名 bot Player。老板与护航共用这一段，靠 <paramref name="isLeadPlayer"/> 分流。
        /// </summary>
        private static async Task<Player> SpawnBotPlayerAsync(
            IBotGame botGame, BotsController botsController, BotSpawner botSpawner,
            Player mainPlayer, Vector3 position, int profileLevel, string idSpawn, bool isLeadPlayer,
            Player leadPlayer, McsAILeadPlayer mcsAILeadPlayer)
        {
            var mcsMgr = MgrAccessor.Get<McsMgr>();
            var botCreator = botSpawner._botCreator;

            var wildSpawnType = mainPlayer.Side == EPlayerSide.Bear ? WildSpawnType.pmcBEAR : WildSpawnType.pmcUSEC;

            var botSpawnParams = new BotSpawnParams
            {
                ShallBeGroup = isLeadPlayer ? new ShallBeGroupParams(false, false, 1) : new ShallBeGroupParams(true, false, 5),
                Id_spawn = idSpawn,
            };

            var botProfileData = new GetProfileDataParams(
                mainPlayer.Side, wildSpawnType, BotDifficulty.normal, isLeadPlayer ? 1 : 2, botSpawnParams);

            var botCreationData = await BotCreationData.Create(botProfileData, botCreator, 0, botSpawner);
            if (botCreationData == null)
            {
                McsBenchmarkLog.Error($"BotCreationData.Create 返回 null（{idSpawn}）");
                return null;
            }

            // 档案走 SPT 的 bot 生成（全装备）。不要克隆真玩家档案：玩家可能什么都没带，
            // 克隆出的 bot 武器槽全空 → WeaponManager.IsReady 恒 false → 永远卡在 PreActive 不动。
            // 也不要走 botCreator.GenerateProfile(...)：BotProfileClient.CreateProfile 内部的
            // _simpleProfiles / ChooseProfile 链路匹配不到就返回 null，随后 profile.GetAllPrefabPaths
            // 直接 NullReferenceException（实测踩过）。这里与 SPT-PitFireTeam 同款，
            // 直接走 ClientBackendSession.LoadBots 向服务端要现成档案。
            var cancellationToken = new CancellationToken();

            var botCreatorClient = botCreator as BotCreatorClient;
            var botProfileClient = botCreatorClient?._creatorProfile as BotProfileClient;
            var backendSession = botProfileClient?._backEndSession as IClientSession;
            if (botProfileClient == null || backendSession == null)
            {
                McsBenchmarkLog.Error($"取不到 BotProfileClient / 后端会话，无法向服务端要 bot 档案（{idSpawn}）");
                return null;
            }

            var waves = botProfileData.PrepareToLoadBackend(isLeadPlayer ? 1 : 4)?.ToList() ?? new List<CountTypeBotWave>();
            if (waves.Count > 0)
            {
                waves = botProfileClient.OptimizeBotWaves(waves, out var delayedWaves);
            }

            Profile[] loadedProfiles;
            try
            {
                loadedProfiles = await backendSession.LoadBots(waves);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"LoadBots 失败（{idSpawn}）：{exception}");
                return null;
            }

            var botProfile = PickBestProfile(loadedProfiles, mainPlayer.Side, wildSpawnType);
            if (botProfile == null)
            {
                McsBenchmarkLog.Error($"LoadBots 没有返回任何可用档案（{idSpawn}，请求 {waves.Count} 波）");
                return null;
            }

            botProfile.Id = MongoID.Generate();

            // ⚠️ 阵营必须与请求一致。`PickBestProfile` 是"**打分**"：`Side` 不匹配只是扣分，
            // 若 `LoadBots` 没给 PMC 档案，它仍会把 scav（`Savage`）档案选出来。
            // 那会直接炸掉过境界面的左侧玩家列表：`ProfileDataContainerExtension.GetCorrectedNickname`
            // 对 `Side == Savage` 走 `Nickname.Transliterate()`，而 `McsMgr.AddMcsSquadMemberToTransit`
            // 恰好把那条的 `Nickname` 取成 `MainProfileNickname`（SPT 的 bot 档案常为 null）——
            // `Transliteration.CG_Transliterate.method_0` 里 `current.Replace(...)` 空引用，
            // 每条护航各抛一次 ⇒ **整个列表渲染不出来**（2026-10-07 实测）。
            if (botProfile.Info.Side != mainPlayer.Side)
            {
                McsBenchmarkLog.Warning($"档案（{idSpawn}）阵营是 {botProfile.Info.Side}，与请求的 {mainPlayer.Side} 不符"
                                      + " —— 已就地改正（不改的话过境界面的护航条目会渲染失败）");
                botProfile.Info.Side = mainPlayer.Side;
            }

            EnsureBotPlayerNicknames(botProfile, idSpawn);

            botProfile.Info.Experience = ProfileInfo.GetExperience(profileLevel);
            botProfile.Info.GroupId = mainPlayer.Profile.Info.GroupId;
            botProfile.Info.TeamId = mainPlayer.Profile.Info.TeamId;

            if (botProfile.Info.Settings != null)
            {
                botProfile.Info.Settings.BotDifficulty = BotDifficulty.normal;
            }

            AccessTools.Field(typeof(Profile), nameof(botProfile.AccountId))
                       .SetValue(botProfile, MyExtensions.RandomInclude(30560334, 33560336).ToString());

            // 技能快照（只读，**不写**）：已实测「力量 3 / 25 / 32 / 39 四档、MaxSpeed 恒 0.66」
            // ⇒ 技能不是速度瓶颈。不要再去改档案技能：既无效，又会把护航原有的等级压平、污染被测对象。
            LogMovementSkills(botProfile.Skills, idSpawn + " 档案侧");

            // 武器预检：档案里没有可持武器就当场失败，别把"站着不动"的单位放进测试
            var equipment = botProfile.Inventory?.Equipment;
            var hasHoldableWeapon = equipment != null
                && (equipment.GetSlot(EquipmentSlot.FirstPrimaryWeapon)?.ContainedItem != null
                    || equipment.GetSlot(EquipmentSlot.SecondPrimaryWeapon)?.ContainedItem != null
                    || equipment.GetSlot(EquipmentSlot.Holster)?.ContainedItem != null);

            if (!hasHoldableWeapon)
            {
                McsBenchmarkLog.Error($"生成的档案（{idSpawn}）没有任何可持武器，无法激活 bot —— 已放弃生成");
                return null;
            }

            // 武器/装备的 prefab 必须先入池（与生产 GameLoop.cs:453 同款），否则拿得到档案也造不出武器
            await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(
                ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local,
                botProfile.GetAllPrefabPaths(false).ToArray(), JobYieldPriority.Immediate,
                new Progress<InitLevelProgress>(), default);

            // 护航：把背包换成一个**够大的、游戏中合法存在的**背包（见方法上的说明）。
            // 必须在 `AddProfile` 之前改 —— bot 生成时用的就是这份档案。
            if (!isLeadPlayer)
            {
                EnsureBotPlayerLargeBackpack(botProfile);
            }

            botCreationData.AddProfile(botProfile);

            McsBenchmarkLog.Info($"档案就绪（{idSpawn}）：Id={botProfile.Id} 等级={botProfile.Info.Level}"
                               + $" Skills={(botProfile.Skills == null ? "<null>" : "ok")}"
                               + $" 力量={(botProfile.Skills?.Strength == null ? "<null>" : botProfile.Skills.Strength.Current.ToString("F0") + "/" + botProfile.Skills.Strength.SummaryLevel)}");

            var closestGroupPoint = botsController.CoversData.GetClosest(position);
            botCreationData.AddPosition(position, closestGroupPoint.CorePointInGame.Id);

            // GetClosestZone 遍历的是 _zonesPatrols，它为空就直接返回 null；
            // BotZone 一旦为 null，激活函数 method_10 读 BotsGroup.BotZone.Modifier 就会炸，
            // 于是 bot 永远停在 PreActive（站着不动、零位移、且因为原版吞了异常而毫无报错）。
            var closestZone = botSpawner.GetClosestZone(position, out _);
            if (closestZone == null)
            {
                closestZone = botSpawner.GetRandomBotZone(false);
                McsBenchmarkLog.Warning($"GetClosestZone 没找到 zone（位置 {McsBenchmarkLog.FormatVector(position)}），"
                                      + $"改用随机可用 BotZone：{(closestZone == null ? "<仍然没有>" : closestZone.name)}");
            }

            if (closestZone == null)
            {
                McsBenchmarkLog.Error($"地图上找不到任何可用 BotZone，无法生成 {idSpawn}");
                return null;
            }

            var groupAction = new Func<BotOwner, BotZone, BotsGroup>((botOwner, botZone) =>
            {
                // 与生产 `GameLoop.cs:598-599` 一致：队伍信息从最终老板（这里是真玩家）复制，保证同队
                botOwner.GetPlayer.Profile.Info.GroupId = mainPlayer.Profile.Info.GroupId;
                botOwner.GetPlayer.Profile.Info.TeamId = mainPlayer.Profile.Info.TeamId;

                var settingsLeadPlayer = leadPlayer ?? botOwner.GetPlayer;
                botOwner.Settings = GameLoop.Instance.SetBotSettings(BotDifficulty.normal, wildSpawnType, botOwner, settingsLeadPlayer);

                if (!isLeadPlayer)
                {
                    // 与生产一致：在这里把护航登记进 McsMgr（含 leadId / botId / AI 老板三处）
                    mcsMgr.AddMcsSquadMember(leadPlayer.ProfileId, botOwner.ProfileId, mcsAILeadPlayer);
                    MgrAccessor.Get<SubtitlesMgr>().CreateSubTitle(botOwner.Profile);

                    if (leadPlayer.BotsGroup != null)
                    {
                        botOwner.Boss.IamBoss = false;
                        leadPlayer.BotsGroup.AddMember(botOwner, false);
                        return leadPlayer.BotsGroup;
                    }
                }

                var enemies = botSpawner.GetBotEnemiesList(botOwner).ToList();
                var botsGroup = new BotsGroup(
                    closestZone, botGame, botOwner, enemies,
                    botSpawner._deadBodiesController, botSpawner._allPlayers, true);

                // 与生产对 lead 的处理一致：把真玩家与老板都显式加成友军
                botsGroup.RemoveEnemy(mainPlayer);
                botsGroup.AddAlly(mainPlayer);

                if (!isLeadPlayer && leadPlayer != null)
                {
                    botsGroup.RemoveEnemy(leadPlayer);
                    botsGroup.AddAlly(leadPlayer);
                }

                botsGroup.AddMember(botOwner, false);
                botSpawner.Groups.AddNoKey(botsGroup, botZone);
                return botsGroup;
            });

            Player spawnedPlayer = null;

            var onActivate = new Action<BotOwner>(botOwner =>
            {
                var stopWatch = new Stopwatch();
                stopWatch.Start();
                botSpawner.ActivateBotCallback(botOwner, botCreationData, null, botCreationData.SpawnParams.ShallBeGroup != null, stopWatch);

                // 交给 McsBenchmarkBotProbe 体检：它要是没能自己走到 Active（站着不动），
                // 探针会把卡在哪一步、以及原版被吞掉的那个异常一并打出来
                McsBenchmarkBotProbe.Track(botOwner);

                spawnedPlayer = botOwner.GetPlayer;

                McsBenchmarkLog.Info($"生成后核对（{idSpawn}）：玩家档案={(spawnedPlayer?.Profile == null ? "<null>" : spawnedPlayer.Profile.Id.ToString())}"
                                   + $" 与档案同一对象={ReferenceEquals(spawnedPlayer?.Profile, botProfile)}"
                                   + $" 玩家Skills={(spawnedPlayer?.Skills == null ? "<null>" : "ok")}"
                                   + $" 力量={(spawnedPlayer?.Skills?.Strength == null ? "<null>" : spawnedPlayer.Skills.Strength.Current.ToString("F0") + "/" + spawnedPlayer.Skills.Strength.SummaryLevel)}"
                                   + $" MaxSpeed={(spawnedPlayer?.MovementContext == null ? "<null>" : spawnedPlayer.MovementContext.MaxSpeed.ToString("F2"))}");

                spawnedPlayer.Physical.Stamina.ForceMode = true;
                spawnedPlayer.Physical.HandsStamina.ForceMode = true;

                // 玩家侧同样只读快照（见上：技能已排除，不再写）
                LogMovementSkills(spawnedPlayer.Skills, idSpawn + " 玩家侧");

                if (isLeadPlayer)
                {
                    // 老板不跟随任何人；它的静止由 McsBenchmarkLeadLayer 保证
                    return;
                }

                botOwner.Memory.DeleteInfoAboutEnemy(leadPlayer);

                spawnedPlayer.Profile.Info.GroupId = leadPlayer.Profile.Info.GroupId;
                spawnedPlayer.Profile.Info.TeamId = leadPlayer.Profile.Info.TeamId;

                botOwner.BotFollower.PatrolDataFollower.InitPlayer(leadPlayer);
                var pointChooser = PatrollingData.GetPointChooser(botOwner, PatrolMode.bossRoundProtectWithStay, botOwner.SpawnProfileData);
                botOwner.PatrollingData.SetMode(PatrolMode.follower, pointChooser);
                botOwner.BotFollower.BossToFollow = mcsAILeadPlayer;

                InjectMcsLayers(botOwner);

                EventMgr.Notify(new McsBotPlayerActivatedEvent
                {
                    McsBotPlayerId = botOwner.ProfileId
                });
            });

            botSpawner._inSpawnProcess += 1;

            await botCreator.ActivateBot(
                botCreationData.Profiles[0],
                new PositionNote(position, botCreationData.GetPosition().CorePointId, true),
                closestZone, true, groupAction, onActivate, cancellationToken);

            return spawnedPlayer;
        }

        /// <summary>
        /// 战斗测试的"敌对靶子"：在老板周围 <paramref name="minDistanceFromLead"/>~<paramref name="maxDistanceFromLead"/> 米处
        /// 生成 <paramref name="count"/> 名**敌对方 PMC**，并给它们挂上"完全不还击"的被动层。
        ///
        /// 为什么必须真的生成敌人：基准战局是 `EBotAmount.NoBots`（`McsBenchmarkRaidDriver.BuildBenchmarkRaidSettings`），
        /// 场上一个敌人都没有 —— "护航会不会主动交战"这条链根本无从观察。
        ///
        /// 与护航的生成（镜像产线 `SpawnMcsBotPlayer`）有四处**刻意**的差别：
        ///   · 不登记 `McsMgr`、不设 follower、不注入 Mcs 层 —— 它是敌人，不是护航；
        ///   · 阵营取**与真玩家相反**的一侧（PMC 对 PMC）—— 这样护航侧"对立阵营 = 永远敌人"的默认行为
        ///     （`ApplyMcsBotFileSettings` 的 `DEFAULT_BEAR/USEC_BEHAVIOUR = AlwaysEnemies`）才会命中；
        ///   · 不套 Mcs 的 `SetBotSettings`，让它用引擎默认的 bot 行为；
        ///   · 真玩家对它透明 —— `MainPlayerTransparentPatch` 已在 `BotsGroup.AddEnemy` 上拦了一刀，
        ///     这里在 `groupAction` 里再显式 `RemoveEnemy + AddNeutral` 一次（双保险）。
        ///
        /// 返回**实际成功**的数量（可能少于 <paramref name="count"/>）。
        /// </summary>
        public static async Task<int> SpawnEnemiesAsync(int count, float minDistanceFromLead, float maxDistanceFromLead, CancellationToken live = default)
        {
            var gameWorld = Singleton<GameWorld>.Instance;
            var mainPlayer = gameWorld?.MainPlayer;
            var leadPlayer = ResolveLeadPlayer() ?? mainPlayer;
            if (mainPlayer == null || leadPlayer == null || count <= 0)
            {
                McsBenchmarkLog.Error("敌人生成：取不到真玩家 / 老板，放弃");
                return 0;
            }

            var botGame = Singleton<IBotGame>.Instance;
            var botsController = botGame?.BotsController;
            var botSpawner = botsController?.BotSpawner;
            if (botGame == null || botsController == null || botSpawner == null || botSpawner._botCreator == null)
            {
                McsBenchmarkLog.Error("敌人生成：取不到 BotGame / BotSpawner / BotCreator，放弃");
                return 0;
            }

            // 靶子用 **scav**，不是"对面阵营的 PMC"。
            //
            // 为什么改（2026-10-07 实机）：
            //   · 向 `LoadBots` 要"对立阵营 PMC"（侧别取反 + `pmcBEAR/pmcUSEC`）时，返回的**全是 Savage 档案**，
            //     于是只能把 `Info.Side` 强行改成 Bear —— 但那只改了"表面阵营"，`Role` 仍是 scav 角色，
            //     而这个靶子在护航眼里算不算敌人，引擎读的正是 **`Profile.Info.Settings.Role`**
            //     （`BotsGroup.IsPlayerEnemy`，`BotsGroup.cs:659`）⇒ 结果完全不确定；
            //   · scav 是引擎里**本来就成立**的敌对阵营：护航侧 `ApplyMcsBotFileSettings` 已把
            //     `DEFAULT_SAVAGE_BEHAVIOUR` 设成 `AlwaysEnemies`（`GameLoop.cs:786`），
            //     `GetEnemyBotTypes()` 也收 scav 角色 ⇒ 不用伪造任何字段。
            const EPlayerSide enemySide = EPlayerSide.Savage;
            const WildSpawnType wildSpawnType = WildSpawnType.assault;

            var profileLevel = McsBenchmarkBotPlayerSpec.ToProfileLevel(McsBenchmarkConfig.BotPlayerLevel);

            var spawnedCount = 0;
            for (var index = 0; index < count; index++)
            {
                live.ThrowIfCancellationRequested();
                var enemyPlayer = await SpawnEnemyAsync(
                    botGame, botsController, botSpawner, mainPlayer, leadPlayer,
                    index, minDistanceFromLead, maxDistanceFromLead, enemySide, wildSpawnType, profileLevel, live);
                live.ThrowIfCancellationRequested();

                if (enemyPlayer == null)
                {
                    McsBenchmarkLog.Warning($"第 {index + 1} 名敌对靶子生成失败");
                    continue;
                }

                if (!live.CanBeCanceled) _spawnedEnemyIds.Add(enemyPlayer.ProfileId);
                spawnedCount++;
            }

            McsBenchmarkLog.Info($"敌对靶子生成完成：{spawnedCount}/{count} 名（阵营 {enemySide}，"
                               + $"围绕老板 {minDistanceFromLead:F0}~{maxDistanceFromLead:F0}m，正常交战={live.CanBeCanceled}）");

            return spawnedCount;
        }

        /// <summary>生成一名敌对靶子。与 <see cref="SpawnBotPlayerAsync"/> 同路数，去掉全部"护航"专属处理。</summary>
        private static async Task<Player> SpawnEnemyAsync(
            IBotGame botGame, BotsController botsController, BotSpawner botSpawner,
            Player mainPlayer, Player leadPlayer, int enemyIndex,
            float minDistance, float maxDistance, EPlayerSide enemySide, WildSpawnType wildSpawnType, int profileLevel, CancellationToken live)
        {
            if (!TryBuildEnemySpawnPosition(
                    leadPlayer.Position, enemyIndex, minDistance, maxDistance, out var spawnPosition, out var positionReason))
            {
                McsBenchmarkLog.Warning($"第 {enemyIndex + 1} 名敌对靶子找不到可用生成点：{positionReason}");
                return null;
            }

            var botCreator = botSpawner._botCreator;

            var botSpawnParams = new BotSpawnParams
            {
                ShallBeGroup = new ShallBeGroupParams(true, false, 5),
                Id_spawn = "McsBenchmarkEnemy",
            };

            var botProfileData = new GetProfileDataParams(enemySide, wildSpawnType, BotDifficulty.normal, 1, botSpawnParams);

            var botCreationData = await BotCreationData.Create(botProfileData, botCreator, 0, botSpawner);
            if (botCreationData == null)
            {
                McsBenchmarkLog.Error("敌人生成：BotCreationData.Create 返回 null");
                return null;
            }

            live.ThrowIfCancellationRequested();
            var botCreatorClient = botCreator as BotCreatorClient;
            var botProfileClient = botCreatorClient?._creatorProfile as BotProfileClient;
            var backendSession = botProfileClient?._backEndSession as IClientSession;
            if (botProfileClient == null || backendSession == null)
            {
                McsBenchmarkLog.Error("敌人生成：取不到 BotProfileClient / 后端会话");
                return null;
            }

            var waves = botProfileData.PrepareToLoadBackend(1)?.ToList() ?? new List<CountTypeBotWave>();
            if (waves.Count > 0)
            {
                waves = botProfileClient.OptimizeBotWaves(waves, out _);
            }

            Profile[] loadedProfiles;
            try
            {
                loadedProfiles = await backendSession.LoadBots(waves);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"敌人生成：LoadBots 失败：{exception}");
                return null;
            }

            live.ThrowIfCancellationRequested();
            var enemyProfile = PickBestProfile(loadedProfiles, enemySide, wildSpawnType);
            if (enemyProfile == null)
            {
                McsBenchmarkLog.Error("敌人生成：LoadBots 没有返回任何可用档案");
                return null;
            }

            enemyProfile.Id = MongoID.Generate();

            // 阵营与请求一致。靶子走 scav，正常情况下本来就一致；万一 `LoadBots` 给了别的阵营就改正，
            // 并把 **Role** 一并打出来 —— 引擎判"是不是敌人"看的是 `Role`（`BotsGroup.cs:659`），
            // 只看 `Side` 是看不出来的（上一版就是只改了 Side，结果靶子在护航眼里是不是敌人完全不确定）。
            if (enemyProfile.Info.Side != enemySide)
            {
                McsBenchmarkLog.Warning($"敌对靶子档案阵营是 {enemyProfile.Info.Side}，与请求的 {enemySide} 不符 —— 已就地改正");
                enemyProfile.Info.Side = enemySide;
            }

            EnsureBotPlayerNicknames(enemyProfile, "McsBenchmarkEnemy");
            enemyProfile.Info.Experience = ProfileInfo.GetExperience(profileLevel);

            // **不要**套成 Mcs 的队伍 —— 它必须站在对立面
            enemyProfile.Info.GroupId = string.Empty;
            enemyProfile.Info.TeamId = string.Empty;

            if (enemyProfile.Info.Settings != null)
            {
                enemyProfile.Info.Settings.BotDifficulty = BotDifficulty.normal;
            }

            // 武器预检：档案里没有可持武器就不会走到 Active（拿不到 Active 就完全测不出东西）
            var equipment = enemyProfile.Inventory?.Equipment;
            var hasHoldableWeapon = equipment != null
                && (equipment.GetSlot(EquipmentSlot.FirstPrimaryWeapon)?.ContainedItem != null
                    || equipment.GetSlot(EquipmentSlot.SecondPrimaryWeapon)?.ContainedItem != null
                    || equipment.GetSlot(EquipmentSlot.Holster)?.ContainedItem != null);

            if (!hasHoldableWeapon)
            {
                McsBenchmarkLog.Error("敌人生成：档案没有任何可持武器 —— 已放弃这一名");
                return null;
            }

            await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(
                ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local,
                enemyProfile.GetAllPrefabPaths(false).ToArray(), JobYieldPriority.Immediate,
                new Progress<InitLevelProgress>(), live);

            live.ThrowIfCancellationRequested();
            botCreationData.AddProfile(enemyProfile);

            var closestGroupPoint = botsController.CoversData.GetClosest(spawnPosition);
            botCreationData.AddPosition(spawnPosition, closestGroupPoint.CorePointInGame.Id);

            var closestZone = botSpawner.GetClosestZone(spawnPosition, out _);
            if (closestZone == null)
            {
                closestZone = botSpawner.GetRandomBotZone(false);
            }

            if (closestZone == null)
            {
                McsBenchmarkLog.Error("敌人生成：地图上找不到任何可用 BotZone");
                return null;
            }

            var groupAction = new Func<BotOwner, BotZone, BotsGroup>((botOwner, botZone) =>
            {
                var enemies = botSpawner.GetBotEnemiesList(botOwner).ToList();
                var botsGroup = new BotsGroup(
                    botZone, botGame, botOwner, enemies,
                    botSpawner._deadBodiesController, botSpawner._allPlayers, false);

                // 真玩家透明（双保险）：补丁拦不到的那条路径（构造器里直接 AddEnemy）在这里再摘一次
                botsGroup.RemoveEnemy(mainPlayer);
                botsGroup.AddNeutral(mainPlayer);

                botsGroup.AddMember(botOwner, false);
                botSpawner.Groups.AddNoKey(botsGroup, botZone);
                return botsGroup;
            });

            Player spawnedEnemy = null;

            var onActivate = new Action<BotOwner>(botOwner =>
            {
                var stopWatch = new Stopwatch();
                stopWatch.Start();
                // 采用原生 SpawnStopped 分支处理迟到的激活：配平生成计数并直接移出地图。
                if (live.IsCancellationRequested && !botCreationData.SpawnStopped) botCreationData.StopSpawn();
                if (live.CanBeCanceled && !botCreationData.SpawnStopped && botOwner?.GetPlayer != null)
                    _spawnedEnemyIds.Add(botOwner.GetPlayer.ProfileId);
                botSpawner.ActivateBotCallback(botOwner, botCreationData, null, botCreationData.SpawnParams.ShallBeGroup != null, stopWatch);
                if (botCreationData.SpawnStopped || botOwner == null) return;
                spawnedEnemy = botOwner.GetPlayer;
                if (live.CanBeCanceled) return;

                // 尽早挂上"完全不还击"的被动层；先登记再挂层（`IsActive()` 靠登记表判定）
                McsBenchmarkPassiveEnemyLayer.Track(botOwner);
                InjectPassiveEnemyLayer(botOwner);

                // 把它登记进"伤害钳制"：靶子被秒杀会让 `fightActive` 立刻塌掉，
                // 交战线（战斗）分支场景随后整个区块都进不去（见 `McsBenchmarkEnemyHealthLock`）。
                McsBenchmarkEnemyHealthLock.Lock(spawnedEnemy);

                McsBenchmarkLog.Info($"敌对靶子已生成（McsBenchmarkEnemy）：Id={spawnedEnemy?.Profile?.Id}"
                                   + $" 阵营={spawnedEnemy?.Profile?.Info?.Side}"
                                   + $" 角色={spawnedEnemy?.Profile?.Info?.Settings?.Role}"
                                   + $" GroupId='{spawnedEnemy?.Profile?.Info?.GroupId}'"
                                   + $" 位置={McsBenchmarkLog.FormatVector(spawnPosition)}"
                                   + $"（距老板 {Vector3.Distance(spawnPosition, leadPlayer.Position):F1}m）"
                                   + " —— 已挂「完全不还击」被动层");
            });

            live.ThrowIfCancellationRequested();
            botSpawner._inSpawnProcess += 1;

            // 激活一旦开始就让原生回调配平生成计数；取消后迟到的敌人在回调里立即收掉。
            await botCreator.ActivateBot(
                botCreationData.Profiles[0],
                new PositionNote(spawnPosition, botCreationData.GetPosition().CorePointId, true),
                closestZone, true, groupAction, onActivate, CancellationToken.None);

            return spawnedEnemy;
        }

        /// <summary>
        /// 围绕老板找一个可用的敌人生成点：按序号散开方向、距离在给定环带内取，
        /// 再过一遍"贴导航网格 + 从老板出发能算完整路径"的闸门（与放置原语同一套判据）。
        /// </summary>
        private static bool TryBuildEnemySpawnPosition(
            Vector3 leadPosition, int enemyIndex, float minDistance, float maxDistance,
            out Vector3 resolved, out string reason)
        {
            resolved = leadPosition;
            reason = null;

            const int attempts = 8;
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                // 按序号散开基础角度，再叠一点随机，避免几名敌人叠在同一方向
                var angleDegrees = enemyIndex * 90f + attempt * 37f + UnityEngine.Random.Range(-25f, 25f);
                var angle = angleDegrees * Mathf.Deg2Rad;
                var distance = Mathf.Lerp(minDistance, maxDistance, (attempt + 1f) / (attempts + 1f));
                var candidate = leadPosition + new Vector3(Mathf.Cos(angle) * distance, 0f, Mathf.Sin(angle) * distance);

                if (!McsBenchmarkPlacement.TryResolveOnNavMesh(candidate, leadPosition, out var onNavMesh, out var navReason))
                {
                    reason = navReason;
                    continue;
                }

                if (Vector3.Distance(onNavMesh, leadPosition) < minDistance * 0.5f)
                {
                    reason = "贴到导航网格后离老板太近";
                    continue;
                }

                resolved = onNavMesh;
                return true;
            }

            reason ??= $"连续 {attempts} 次都没找到可用生成点";
            return false;
        }

        /// <summary>给敌对靶子挂"完全不还击"的被动层（老板静止层同款：脑未就绪时挂到 OnSetStrategy 上）。</summary>
        private static void InjectPassiveEnemyLayer(BotOwner botOwner)
        {
            var targetBotOwner = botOwner;
            if (targetBotOwner == null)
            {
                return;
            }

            if (targetBotOwner.Brain?.BaseBrain != null)
            {
                LayerUtils.McsAddCustomLayer(
                    targetBotOwner, typeof(McsBenchmarkPassiveEnemyLayer), McsBenchmarkPassiveEnemyLayer.LayerPriority);
                return;
            }

            Action<BaseBrain> handler = null;
            handler = brain =>
            {
                targetBotOwner.Brain.OnSetStrategy -= handler;
                LayerUtils.McsAddCustomLayer(
                    targetBotOwner, typeof(McsBenchmarkPassiveEnemyLayer), McsBenchmarkPassiveEnemyLayer.LayerPriority);
            };
            targetBotOwner.Brain.OnSetStrategy += handler;
        }

        /// <summary>
        /// 收掉本局生成的全部敌对靶子（战斗类测试跑完就调，别让它们干扰后面的测试项）。
        ///
        /// 直接施加致死伤害 —— 它们**不是 Mcs 护航**，产线的「护航免伤 / 护航锁血」两道闸门只拦
        /// `McsMgr.IsMcsBotPlayer` 的目标，管不到它们，所以不需要走 `McsBenchmarkBotPlayerKill` 的接缝。
        ///
        /// ⚠️ 但必须**临时开一次伤害钳制豁免**：靶子在生成时被登记进 `McsBenchmarkEnemyHealthLock`
        /// （单发上限 1 点，用来让它活到交战线场景跑完），不豁免的话这里这发"致死伤害"会被钳成 1 点、谁也收不掉。
        /// </summary>
        public static int DespawnEnemies()
        {
            var gameWorld = Singleton<GameWorld>.Instance;
            var removed = 0;

            McsBenchmarkEnemyHealthLock.BeginDespawnExemption();
            try
            {
                foreach (var enemyId in _spawnedEnemyIds.ToList())
                {
                    var enemyPlayer = gameWorld?.GetEverExistedPlayerByID(enemyId);
                    if (enemyPlayer == null)
                    {
                        removed++;
                        continue;
                    }

                    try
                    {
                        var healthController = enemyPlayer.ActiveHealthController;
                        if (healthController != null && healthController.IsAlive)
                        {
                            healthController.ApplyDamage(EBodyPart.Head, 100000f, DamageHelper.UndefinedDamage);
                        }

                        removed++;
                    }
                    catch (Exception exception)
                    {
                        McsBenchmarkLog.Warning($"收掉敌对靶子失败（{exception.Message}）—— 不影响结论");
                    }
                }
            }
            finally
            {
                McsBenchmarkEnemyHealthLock.EndDespawnExemption();
            }

            _spawnedEnemyIds.Clear();
            McsBenchmarkEnemyHealthLock.Clear();
            McsBenchmarkPassiveEnemyLayer.ResetStatics();
            return removed;
        }

        /// <summary>
        /// 战局收尾：把假老板从 `McsMgr` 的登记里摘掉。
        /// 不做的话，下一局的 `PlayerDataMgr` 每秒巡检可能读到本局已销毁的假老板（抛 NullReferenceException）。
        /// </summary>
        public static void ReleaseFakeLeadPlayer()
        {
            RestoreSubtitleOverrides();

            if (string.IsNullOrEmpty(LeadPlayerId))
            {
                return;
            }

            try
            {
                MgrAccessor.Get<McsMgr>().RemoveMcsLeadPlayer(_leadPlayerProfileId);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"注销假老板失败（不影响收尾）：{exception.Message}");
            }

            _leadPlayerProfileId = default;
            LeadPlayerId = null;
        }

        /// <summary>与生产 `SpawnMcsBotPlayer` 一致：给护航注入 Mcs 的自定义层。</summary>
        private static void InjectMcsLayers(BotOwner botOwner)
        {
            var brainMgr = MgrAccessor.Get<BrainMgr>();
            var baseBrain = botOwner.Brain?.BaseBrain;
            if (baseBrain != null)
            {
                brainMgr.InjectLayers(baseBrain);
                return;
            }

            Action<BaseBrain> handler = null;
            handler = brain =>
            {
                botOwner.Brain.OnSetStrategy -= handler;
                brainMgr.InjectLayers(brain);
            };
            botOwner.Brain.OnSetStrategy += handler;
        }

        /// <summary>给假老板挂上"静止待命"层。</summary>
        private static void InjectBenchmarkLeadLayer(Player bossPlayer)
        {
            var botOwner = bossPlayer.AIData?.BotOwner;
            if (botOwner == null)
            {
                McsBenchmarkLog.Error("假老板没有 BotOwner，无法注入静止层（它会按原版行为行动）");
                return;
            }

            if (botOwner.Brain?.BaseBrain != null)
            {
                LayerUtils.McsAddCustomLayer(botOwner, typeof(McsBenchmarkLeadLayer), 200);
                return;
            }

            Action<BaseBrain> handler = null;
            handler = brain =>
            {
                botOwner.Brain.OnSetStrategy -= handler;
                LayerUtils.McsAddCustomLayer(botOwner, typeof(McsBenchmarkLeadLayer), 200);
            };
            botOwner.Brain.OnSetStrategy += handler;
        }

        /// <summary>
        /// 给**护航**换上一个够大的、游戏中合法存在的背包。
        ///
        /// 为什么需要（用户 2026-10-05 给出方案 (b)）：战利品测试会一轮一轮把合格件塞给它，
        /// 其中不乏大件（武器 4×2、护甲 3×4…），而 bot 档案自带的背包可能只有几格 ——
        /// 空间一满它就再也取不到目标，整轮变成"环境导致的不通过"。
        ///
        /// 做法：从模板表里挑**格子面积最大**的 `EItemType.Backpack` 模板（不加任何加工），
        /// 用 `Slot.ChangeContainedItemDirectly`（它同时写 `CurrentAddress`）换上去；
        /// **只在比需求小的时候才换**，并打日志说明前后是什么。
        /// 必须在 `botCreationData.AddProfile(botProfile)` **之前**改，bot 生成时用的就是这份档案。
        /// </summary>
        private static void EnsureBotPlayerLargeBackpack(Profile profile)
        {
            try
            {
                var slot = profile?.Inventory?.Equipment?.GetSlot(EquipmentSlot.Backpack);
                if (slot == null)
                {
                    McsBenchmarkLog.Warning("护航档案没有背包槽，跳过「换大背包」");
                    return;
                }

                var oldBackpack = slot.ContainedItem;
                var oldArea = 0;
                if (oldBackpack is ContainerCollection oldCollection)
                {
                    foreach (var grid in oldCollection.Containers.OfType<Grid>())
                    {
                        var area = grid.GridWidth * grid.GridHeight;
                        if (area > oldArea)
                        {
                            oldArea = area;
                        }
                    }
                }

                if (oldArea >= RequiredBotPlayerBackpackArea)
                {
                    McsBenchmarkLog.Info($"护航背包够大（{oldBackpack.TemplateId}，{oldArea} 格 ≥ "
                                       + $"{RequiredBotPlayerBackpackArea} 格），不替换");
                    return;
                }

                var templateId = McsBenchmarkLoot.FindLargestBackpackTemplateId(out var newArea);
                if (string.IsNullOrEmpty(templateId))
                {
                    McsBenchmarkLog.Warning("模板表里找不到任何背包模板，跳过「换大背包」");
                    return;
                }

                var itemFactory = Singleton<ItemFactory>.Instance;
                var newBackpack = itemFactory?.CreateItem(MongoID.Generate(), templateId, null);
                if (newBackpack == null)
                {
                    McsBenchmarkLog.Warning($"背包模板 {templateId} 造不出物品，跳过「换大背包」");
                    return;
                }

                var oldName = oldBackpack == null ? "<空>" : oldBackpack.TemplateId.ToString();
                if (oldBackpack != null)
                {
                    slot.RemoveItemInternal(false, true);
                }

                slot.ChangeContainedItemDirectly(newBackpack);
                McsBenchmarkLog.Info($"护航背包已换成大背包：{oldName}（{oldArea} 格）→ "
                                   + $"{templateId}（{newArea} 格）—— 免得它没空间取不到目标战利品");
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"换大背包失败（{exception.Message}），继续用档案自带的背包");
            }
        }

        /// <summary>
        /// 从 <c>LoadBots</c> 返回的档案里挑一个最匹配的（打分思路照抄 SPT-PitFireTeam）：
        /// 阵营、角色一致优先，难度 normal 次之，同级里偏向更高等级（等级随后会被 Experience 覆写）。
        /// </summary>
        private static Profile PickBestProfile(Profile[] loadedProfiles, EPlayerSide expectedSide, WildSpawnType expectedRole)
        {
            if (loadedProfiles == null || loadedProfiles.Length == 0)
            {
                return null;
            }

            Profile bestProfile = null;
            var bestScore = int.MinValue;
            foreach (var candidate in loadedProfiles)
            {
                if (candidate == null)
                {
                    continue;
                }

                var score = 0;
                if (candidate.Info != null)
                {
                    if (candidate.Info.Side == expectedSide)
                    {
                        score += 1000;
                    }

                    if (candidate.Info.Settings != null && candidate.Info.Settings.Role == expectedRole)
                    {
                        score += 1000;
                    }

                    if (candidate.Info.Settings != null && candidate.Info.Settings.BotDifficulty == BotDifficulty.normal)
                    {
                        score += 75;
                    }

                    score += Mathf.Clamp(candidate.Info.Level, 0, 100);
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestProfile = candidate;
                }
            }

            return bestProfile;
        }

        /// <summary>
        /// 给 bot 档案补齐**非空**的 `Nickname`（老板与护航都补）。
        ///
        /// 为什么必须补：过境界面的左侧玩家列表会逐条渲染护航，而
        /// `ProfileDataContainerExtension.GetCorrectedNickname` 会把昵称交给
        /// `Transliteration.Transliterate`（`Iso.Aggregate(text, (cur, key) =&gt; cur.Replace(...))`）——
        /// 传入 **null** 就在第一句空引用。SPT 的 bot 档案 `Nickname` 可能是 null。
        ///
        /// ⚠️ 另一半风险在 `Side == Savage` 那条分支：它取的是
        /// `MainProfileNickname`（`McsMgr.AddMcsSquadMemberToTransit` 里就是这么拼的），
        /// 而那个字段是 **`readonly`、根本改不了**（`ProfileInfo.cs:324`）。
        /// ⇒ 唯一的解法是**让档案的阵营与请求一致**（`SpawnBotPlayerAsync` 里的强制校正），
        /// 使渲染走"非 Savage"分支、只读 `Nickname`。两件事必须一起做，缺一不可。
        ///
        /// 名字只用 ASCII：`Transliteration` 的替换表作用在它上面，纯字母数字最不容易踩边界。
        /// </summary>
        private static void EnsureBotPlayerNicknames(Profile profile, string tag)
        {
            var info = profile?.Info;
            if (info == null)
            {
                McsBenchmarkLog.Warning($"档案（{tag}）没有 Info，昵称补不了 —— 过境界面渲染它可能报错");
                return;
            }

            if (!string.IsNullOrEmpty(info.Nickname))
            {
                return;
            }

            var idText = profile.Id.ToString();
            var suffix = idText.Length <= 6 ? idText : idText.Substring(idText.Length - 6);
            info.Nickname = "Mcs" + suffix;
        }

        /// <summary>
        /// 把与移动直接相关的通用技能补到指定进度（档案侧与玩家侧各调一次，双保险）：
        /// <c>MovementContext.MaxSpeed</c> 按 <c>Strength.SummaryLevel</c> 查 WalkSpeed 曲线
        ///（MovementContext.cs:1484），档案不带技能进度时曲线取 0 ⇒ 0.65 m/s（"蹲姿慢走"实测根因）。
        /// </summary>
        private static void LogMovementSkills(SkillManager skills, string tag)
        {
            if (skills == null)
            {
                McsBenchmarkLog.Error($"技能快照({tag})：SkillManager 为 null");
                return;
            }

            var strength = skills.Strength;
            McsBenchmarkLog.Info($"技能快照({tag})："
                               + $"力量={(strength == null ? "<null>" : strength.Current.ToString("F0") + "/" + strength.SummaryLevel)}");
        }

        /// <summary>
        /// 基准期间的"说话 / 字幕"覆盖：把老板的 `McsBotPlayerConfig` 里的 `PhrasesSilent` / `EnableSubtitles`
        /// 按配置强制成"不沉默 + 显示字幕"。
        ///
        /// 为什么必须动它：护航的播报与字幕都读**老板的配置**（`ShouldSilencePhrases` / `ShouldShowSubtitles`），
        /// 而这份配置是从插件全局值拷出来的 —— 你要是把插件设成"护航沉默"，基准里就既没声音也没字幕，
        /// 根本没法判断护航到底有没有在正确播报。收尾按备份还原，不动插件自己的配置项。
        /// </summary>
        private static void ApplySubtitleOverrides(McsMgr mcsMgr, Player leadPlayer)
        {
            if (mcsMgr?.McsLeadPlayerConfigs == null
                || !mcsMgr.McsLeadPlayerConfigs.TryGetValue(leadPlayer.ProfileId, out var leadConfig)
                || leadConfig == null)
            {
                McsBenchmarkLog.Warning("取不到老板的 McsBotPlayerConfig，说话/字幕覆盖没生效（护航会沿用插件全局设置）");
                return;
            }

            _overriddenLeadConfig = leadConfig;
            _backupPhrasesSilent = leadConfig.PhrasesSilent;
            _backupEnableSubtitles = leadConfig.EnableSubtitles;

            if (McsBenchmarkConfig.ForceBotPlayersSpeak)
            {
                leadConfig.PhrasesSilent = false;
            }

            if (McsBenchmarkConfig.ForceBotPlayerSubtitles)
            {
                leadConfig.EnableSubtitles = true;
            }

            McsBenchmarkLog.Info($"说话/字幕覆盖：沉默 {_backupPhrasesSilent} → {leadConfig.PhrasesSilent}，"
                               + $"字幕 {_backupEnableSubtitles} → {leadConfig.EnableSubtitles}"
                               + "（收尾自动还原；联机时副机侧的字幕包照常发送）");
        }

        /// <summary>把上面改过的两项还原（幂等，正常路径下已经还原过也不会出问题）。</summary>
        private static void RestoreSubtitleOverrides()
        {
            if (_overriddenLeadConfig == null)
            {
                return;
            }

            _overriddenLeadConfig.PhrasesSilent = _backupPhrasesSilent;
            _overriddenLeadConfig.EnableSubtitles = _backupEnableSubtitles;
            _overriddenLeadConfig = null;
        }

        /// <summary>与生产一致：老板没有配置时按当前插件配置补一份，护航的层会读它。</summary>
        private static void EnsureLeadPlayerConfig(McsMgr mcsMgr, Player leadPlayer)
        {
            if (mcsMgr.McsLeadPlayerConfigs == null)
            {
                McsBenchmarkLog.Error("McsLeadPlayerConfigs 为 null，护航的层可能读不到配置");
                return;
            }

            if (mcsMgr.McsLeadPlayerConfigs.ContainsKey(leadPlayer.ProfileId))
            {
                return;
            }

            var mcsBotPlayerConfig = new McsBotPlayerConfig
            {
                McsLeadPlayerId = leadPlayer.ProfileId,
                EnableLooting = MiyakoCarryServicePlugin.EnableLooting.Value,
                PriceThreshold = MiyakoCarryServicePlugin.PriceThreshold.Value,
                KeywordItemText = MiyakoCarryServicePlugin.KeywordItemText.Value,
                LootingKeywordItem = MiyakoCarryServicePlugin.LootingKeywordItem.Value,
                BlockItemType = (int)MiyakoCarryServicePlugin.BlockItemType.Value,
                EnableKeepFormation = MiyakoCarryServicePlugin.EnableKeepFormation.Value,
                FormationMatrix = MiyakoCarryServicePlugin.FormationMatrix.Value,
                FormationSpacing = MiyakoCarryServicePlugin.FormationSpacing.Value,
                FormationSequentialFill = MiyakoCarryServicePlugin.FormationSequentialFill.Value,
                PhrasesSilent = MiyakoCarryServicePlugin.PhrasesSilent.Value,
                EnableSubtitles = MiyakoCarryServicePlugin.EnableSubtitles.Value,
            };

            mcsMgr.UpdateMcsBotPlayerConfig(mcsBotPlayerConfig.McsLeadPlayerId, mcsBotPlayerConfig);
        }
    }
}
#endif
