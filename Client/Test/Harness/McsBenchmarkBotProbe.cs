#if DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using MiyakoCarryService.Client.Test.Config;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 测试单位（假老板 / 护航）的"激活体检"：诊断它们为什么站着不动，并在能修的范围内修好。
    ///
    /// 已实测定案的事实（2026-10-03，储备站基准战局，3 个测试单位全部卡住）：
    ///   · bot 一定进了 tick 列表（Tick列表=3 待入列表=0），"没被 tick"这条路排除；
    ///   · BotsGroup.BotZone 非 null（ZoneBarrack）、NavMesh 0.6m 取得到点、CanStandBy=False，
    ///     <c>method_10</c> 里会炸的那两处（CoversData / BotZone.Modifier）排除；
    ///   · 真正的闸门是 <c>WeaponManager.IsReady == false</c>：
    ///     <c>BotOwner.UpdateManual</c>（BotOwner.cs:2842）要求 PreActive 且 IsReady 才会调 method_10；
    ///     IsReady 只在 <c>BotWeaponManager.UpdateFirearmsController</c>（:493）被置 true —— 全源码唯一赋值点，
    ///     之后从不回置 false。IsReady 恒为 false ⇒ 武器从没成功上手。
    ///
    /// 武器上手的链路（BotWeaponSelector.cs）：
    ///   TakeMainWeapon() → SetSlotItem(onSpawn, true) → <b>FindItemsInSlots(false)</b> → Player.SetSlotItem(...)
    ///   → 回调 OnWeaponTaken → WeaponManager.UpdateHandsController → UpdateFirearmsController → IsReady = true。
    ///   关键陷阱：<b>FindItemsInSlots 有 _isFound 缓存</b>（:329），一旦为 true，除非 anyway:true 否则不再重扫。
    ///   若首次扫描发生在 bot 装备就绪之前，槽位永远是 null，后续所有 TakeMainWeapon 都在空转。
    ///
    /// 因此这里<b>不做强制激活</b> —— 上一版曾反射调 method_10 硬推成 Active，结果大脑带着一个
    /// 没初始化的武器管理器跑起来，McsBrainLayer.GetNextAction 每 tick 在 BotWeaponManager.get_Reload
    /// 上抛 NullReferenceException（一次实测刷了 5136 条）。只做：① 把状态打全（含武器槽/手部控制器），
    /// ② 用 UpdateWeaponsList()（唯一 anyway:true 入口）强制重扫武器槽后再 TakeMainWeapon，把机会交还引擎。
    /// </summary>
    internal static class McsBenchmarkBotProbe
    {
        private static readonly List<BotOwner> _trackedBotOwners = new();

        /// <summary>上一次采样的位置与时刻，用来算"每秒真实位移"（唯一不受各种速度系数干扰的硬指标）。</summary>
        private static readonly Dictionary<string, (Vector3 Position, float Time)> _lastSample = new();

        private static FieldInfo _selectorIsFoundField;

        /// <summary>登记一个本局生成的测试单位，之后由 <see cref="WaitForActivationCoroutine"/> 体检。</summary>
        public static void Track(BotOwner botOwner)
        {
            if (botOwner == null)
            {
                return;
            }

            _trackedBotOwners.Add(botOwner);
            McsBenchmarkDiagnostics.Track(botOwner);
        }

        /// <summary>新一局开始前清空登记表（生成单位之前调用）。</summary>
        public static void Reset()
        {
            _trackedBotOwners.Clear();
            _lastSample.Clear();
            _wasAbnormal = false;
            _nextAbnormalReportTime = 0f;
        }

        /// <summary>
        /// 生成完测试单位后的"激活体检"：每轮先补前置条件，把机会留给引擎自己走 UpdateManual；
        /// 走不到就一轮轮把卡点打出来，绝不替引擎激活。
        /// </summary>
        public static IEnumerator WaitForActivationCoroutine()
        {
            DropDeadReferences();

            if (_trackedBotOwners.Count == 0)
            {
                McsBenchmarkLog.Warning("激活体检：本局没有登记到任何测试单位，跳过");
                yield break;
            }

            McsBenchmarkLog.Info($"激活体检：{_trackedBotOwners.Count} 个测试单位，{DescribeEnvironment()}");

            AuditSpawnedSkills("生成后");

            for (var round = 1; round <= 3; round++)
            {
                yield return new WaitForSeconds(1.5f);

                DropDeadReferences();

                var pending = CollectPending();
                if (pending.Count == 0)
                {
                    McsBenchmarkLog.Info($"激活体检第 {round} 轮：{_trackedBotOwners.Count} 个测试单位全部 Active");
                    yield break;
                }

                McsBenchmarkLog.Warning($"激活体检第 {round} 轮：{pending.Count}/{_trackedBotOwners.Count} 个尚未 Active");
                foreach (var botOwner in pending)
                {
                    McsBenchmarkLog.Warning($"  · {Describe(botOwner)}");
                }

                foreach (var botOwner in pending)
                {
                    FixPreconditions(botOwner);
                }
            }

            yield return new WaitForSeconds(1.5f);

            AuditSpawnedSkills("体检收尾");

            ReportFinalState();
        }

        /// <summary>把已经失效（Unity 对象已销毁）的登记项清掉。</summary>
        private static void DropDeadReferences()
        {
            for (var index = _trackedBotOwners.Count - 1; index >= 0; index--)
            {
                var botOwner = _trackedBotOwners[index];
                if (botOwner == null || botOwner.GetPlayer == null)
                {
                    _trackedBotOwners.RemoveAt(index);
                }
            }
        }

        private static List<BotOwner> CollectPending()
        {
            var pending = new List<BotOwner>();
            foreach (var botOwner in _trackedBotOwners)
            {
                if (botOwner.BotState != EBotState.Active)
                {
                    pending.Add(botOwner);
                }
            }

            return pending;
        }

        /// <summary>补激活前置条件；每一步独立 try，一处失败不影响其他补救。</summary>
        private static void FixPreconditions(BotOwner botOwner)
        {
            TryFixBotZone(botOwner);
            TryRefreshWeapons(botOwner);

            try
            {
                if (!TrySampleNavMesh(botOwner.Position, 0.6f, out _) && TrySampleNavMesh(botOwner.Position, 5f, out var navMeshHit))
                {
                    botOwner.Mover.Teleport(navMeshHit.position);
                    McsBenchmarkLog.Warning($"  · {ShortId(botOwner.ProfileId)} 脚下不在 NavMesh 上，已拉到 {McsBenchmarkLog.FormatVector(navMeshHit.position)}");
                }
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"  · {ShortId(botOwner.ProfileId)} NavMesh 修正失败：{exception.Message}");
            }
        }

        /// <summary>
        /// 把武器重新交到 bot 手上。原版 TakeMainWeapon 走 FindItemsInSlots(false)，
        /// 而 _isFound 一旦为 true 就不再重扫 —— 若首次扫描发生在装备就绪之前，槽位会一直是 null，
        /// 后面所有 TakeMainWeapon 都在空转。UpdateWeaponsList() 是唯一带 anyway:true 的强制重扫入口，
        /// 所以先重扫再取武器。
        /// </summary>
        private static void TryRefreshWeapons(BotOwner botOwner)
        {
            try
            {
                if (botOwner.WeaponManager == null || botOwner.WeaponManager.IsReady)
                {
                    return;
                }

                var selector = botOwner.WeaponManager.Selector;
                if (selector == null)
                {
                    McsBenchmarkLog.Error($"  · {ShortId(botOwner.ProfileId)} 的 WeaponManager.Selector 为 null，无法重取武器");
                    return;
                }

                selector.UpdateWeaponsList();

                var firstWeaponId = selector.FirstPrimaryWeaponItem == null ? "<null>" : selector.FirstPrimaryWeaponItem.TemplateId.ToString();
                var secondWeaponId = selector.SecondPrimaryWeaponItem == null ? "<null>" : selector.SecondPrimaryWeaponItem.TemplateId.ToString();
                McsBenchmarkLog.Warning($"  · {ShortId(botOwner.ProfileId)} 重扫武器槽：First={firstWeaponId} Second={secondWeaponId}"
                                      + $" IsFound={GetSelectorIsFound(selector).ToString().ToLowerInvariant()}");

                if (selector.FirstPrimaryWeaponItem == null && selector.SecondPrimaryWeaponItem == null)
                {
                    McsBenchmarkLog.Error($"  · {ShortId(botOwner.ProfileId)} 重扫后主武器槽仍为空 —— bot 档案里没有可持武器，"
                                        + "IsReady 永远不会变 true（这正是它站着不动的直接原因）");
                    return;
                }

                selector.TakeMainWeapon();
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"  · {ShortId(botOwner.ProfileId)} 重取武器失败：{exception.Message}");
            }
        }

        /// <summary><c>BotsGroup.BotZone</c> 为 null 时补一个开着的 BotZone（<c>method_10</c> 2744 会读它的 Modifier）。</summary>
        private static void TryFixBotZone(BotOwner botOwner)
        {
            try
            {
                if (botOwner.BotsGroup == null || botOwner.BotsGroup.BotZone != null)
                {
                    return;
                }

                var fallbackZone = ResolveFallbackZone();
                if (fallbackZone == null)
                {
                    McsBenchmarkLog.Error($"  · {ShortId(botOwner.ProfileId)} 的 BotsGroup.BotZone 为 null，且找不到任何可用 BotZone 可补");
                    return;
                }

                // BotZone 只有 getter（BotsGroup.cs:425），要改只能动它的 backing field
                var field = AccessTools.Field(typeof(BotsGroup), "<BotZone>k__BackingField");
                if (field == null)
                {
                    McsBenchmarkLog.Error($"  · 取不到 BotsGroup.BotZone 的 backing field，无法补 zone");
                    return;
                }

                field.SetValue(botOwner.BotsGroup, fallbackZone);
                McsBenchmarkLog.Warning($"  · {ShortId(botOwner.ProfileId)} 的 BotsGroup.BotZone 为 null，已补 {fallbackZone.name}");
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"  · {ShortId(botOwner.ProfileId)} 补 BotZone 失败：{exception.Message}");
            }
        }

        private static void ReportFinalState()
        {
            var pending = CollectPending();
            if (pending.Count == 0)
            {
                McsBenchmarkLog.Info($"激活体检收尾：{_trackedBotOwners.Count} 个测试单位全部 Active");
                return;
            }

            McsBenchmarkLog.Error($"激活体检收尾：仍有 {pending.Count}/{_trackedBotOwners.Count} 个测试单位不处于 Active，"
                                + "它们不会被 tick（不会移动、不会有动作时间线）。下面逐条是它们的最终状态：");
            foreach (var botOwner in pending)
            {
                McsBenchmarkLog.Error($"  · {Describe(botOwner)}");
            }
        }

        /// <summary>
        /// 移动 / 链路诊断：**默认静默，只在"确实有问题"时才输出**（用户 2026-10-07："日志太长"）。
        ///
        /// 原先每 2.5s 无条件打两条（`移动观测` + `链路计数`，后者还自带 5~6 行），一局下来约 200 条消息 /
        /// 约 600 物理行 / 约 18 万字符，把日志刷爆。现在改成**三个异常判据**成立才打：
        ///   ① 某个被跟踪单位的 `BotState != Active`（本该被 tick 却没 tick）；
        ///   ② AI 链路计数器整段没有推进（<see cref="McsBenchmarkDiagnostics.HasCounterProgress"/>）；
        ///   ③ 某个单位的决策脑卡在同一个节点（<see cref="McsBenchmarkDiagnostics.TryGetBrainProblem"/>）。
        /// 异常期间每 <see cref="AbnormalReportIntervalSeconds"/> 秒复述一次（免得变成另一种刷屏），恢复正常时补一行。
        ///
        /// 链路**异常**（`FormatExceptions`，没异常就不打）不受本节影响，照常输出。
        /// </summary>
        public static IEnumerator MovementWatchCoroutine(int maxTicks = 20, float intervalSeconds = 2.5f)
        {
            // 计数器只有"AI 链路诊断补丁组"装上才有数据（默认不装，见 `McsBenchmarkConfig.OutputAiChainDiagnostics`）。
            // 没装时计数器恒 0，`HasCounterProgress()` 会把"恒 0 且不变"误判成"整段没推进" ⇒ 每 30s 刷一条假异常。
            var countersAvailable = McsBenchmarkConfig.OutputAiChainDiagnostics;

            for (var tick = 1; tick <= maxTicks; tick++)
            {
                yield return new WaitForSeconds(intervalSeconds);

                DropDeadReferences();
                if (_trackedBotOwners.Count == 0)
                {
                    yield break;
                }

                var botGame = Singleton<IBotGame>.Instance;
                if (botGame == null || botGame.Status.ToString() != "Started")
                {
                    McsBenchmarkLog.Info($"移动/链路诊断：战局不再是 Started，停止观测（第 {tick} 次采样）");
                    yield break;
                }

                var abnormality = DescribeAbnormality(countersAvailable);
                var isAbnormal = abnormality != null;

                if (isAbnormal)
                {
                    if (!_wasAbnormal || Time.time >= _nextAbnormalReportTime)
                    {
                        _nextAbnormalReportTime = Time.time + AbnormalReportIntervalSeconds;
                        McsBenchmarkLog.Warning($"移动/链路诊断 #{tick}：{abnormality}"
                                              + $"（异常期间每 {AbnormalReportIntervalSeconds:F0}s 复述一次）");

                        // 完整快照只在真异常时打 —— 平时它只是噪音，此刻它才是"诊断"
                        var parts = new List<string> { DescribeMainPlayer() };
                        foreach (var botOwner in _trackedBotOwners)
                        {
                            parts.Add(DescribeMovement(botOwner));
                        }

                        McsBenchmarkLog.Info($"移动观测 #{tick}：{string.Join(" | ", parts)}");

                        if (countersAvailable)
                        {
                            McsBenchmarkLog.Info(McsBenchmarkDiagnostics.FormatCounters(tick));
                        }
                    }
                }
                else if (_wasAbnormal)
                {
                    McsBenchmarkLog.Info($"移动/链路诊断 #{tick}：已恢复正常（常规快照默认不再输出）");
                }

                _wasAbnormal = isAbnormal;

                var exceptionSnapshot = McsBenchmarkDiagnostics.FormatExceptions();
                if (exceptionSnapshot.Length > 0)
                {
                    McsBenchmarkLog.Error(exceptionSnapshot);
                }
            }
        }

        /// <summary>异常期间两次诊断输出之间的最小间隔（秒）。</summary>
        private const float AbnormalReportIntervalSeconds = 30f;

        private static float _nextAbnormalReportTime;
        private static bool _wasAbnormal;

        /// <summary>
        /// 返回"现在哪里不对"；一切正常时返回 null（于是不输出任何常规快照）。
        /// 判据见 <see cref="MovementWatchCoroutine"/> 的说明。
        ///
        /// <paramref name="countersAvailable"/> 为 false 时**跳过计数器判据** ——
        /// 那 13 个"AI 链路"诊断补丁默认不装（见 `McsBenchmarkConfig.OutputAiChainDiagnostics`），
        /// 计数器恒 0，会把"没数据"误读成"链路整段停了"。
        /// </summary>
        private static string DescribeAbnormality(bool countersAvailable)
        {
            foreach (var botOwner in _trackedBotOwners)
            {
                if (botOwner == null || botOwner.GetPlayer == null)
                {
                    continue;
                }

                if (botOwner.BotState != EBotState.Active)
                {
                    return $"{ShortId(botOwner.ProfileId)} 不在 Active（State={botOwner.BotState}）";
                }
            }

            if (countersAvailable && !McsBenchmarkDiagnostics.HasCounterProgress())
            {
                return "AI 链路计数器整段没有推进（被跟踪单位的链路都停了）";
            }

            foreach (var botOwner in _trackedBotOwners)
            {
                if (McsBenchmarkDiagnostics.TryGetBrainProblem(botOwner, out var brainText))
                {
                    return $"{ShortId(botOwner.ProfileId)} 的决策脑卡在同一个节点（{brainText}）";
                }
            }

            return null;
        }

        /// <summary>
        /// 一个测试单位的移动旋钮快照。
        ///
        /// ⚠️ 只留 4 个关键字段（用户 2026-10-07 要求精简）：`Pose`（实际姿势）、`Speed`（配置值）、
        /// `DestSpeed`（Mover 给的目标速度）、`实测`（两次采样之间的真实位移速度 —— 唯一不受系数干扰的度量）。
        /// `CharSpeed` 与 `Speed` 基本重复；`MaxSpeed/力量/WSL` 是已知常量；`Prone/TargetPose/Lay` 只在查姿势问题时才需要。
        /// </summary>
        private static string DescribeMovement(BotOwner botOwner)
        {
            try
            {
                var player = botOwner.GetPlayer;
                var movementContext = player?.MovementContext;
                var mover = botOwner.Mover;
                var isLead = botOwner.BotFollower == null || botOwner.BotFollower.BossToFollow == null;

                return $"{(isLead ? "老板" : "护航")}[{ShortId(botOwner.ProfileId)}]"
                     + $" Pose={FormatOrNull(movementContext?.PoseLevel)}"
                     + $" Speed={FormatOrNull(player?.Speed)}"
                     + $" DestSpeed={FormatOrNull(mover?.DestMoveSpeed)}"
                     + $" 实测={MeasureMetersPerSecond(botOwner.ProfileId.ToString(), botOwner.Position):F2}m/s";
            }
            catch (Exception exception)
            {
                return $"{ShortId(botOwner.ProfileId)} 读取移动状态失败：{exception.Message}";
            }
        }

        /// <summary>
        /// 技能核对：把每个测试单位"档案侧设的值"和"玩家实际读到的值"摊开，
        /// 并再补一次技能后复核 —— 用于定位"技能设了却不生效"（MaxSpeed 恒 0.66）到底卡在哪一环。
        /// </summary>
        private static void AuditSpawnedSkills(string tag)
        {
            foreach (var botOwner in _trackedBotOwners)
            {
                try
                {
                    var player = botOwner.GetPlayer;
                    var profile = player?.Profile;
                    var skills = player?.Skills;

                    if (profile == null || skills == null)
                    {
                        McsBenchmarkLog.Error($"技能核对({tag})：{ShortId(botOwner.ProfileId)} profile={(profile == null ? "<null>" : "ok")}"
                                            + $" skills={(skills == null ? "<null>" : "ok")} —— 读不到技能，MaxSpeed 只能是曲线最小值");
                        continue;
                    }

                    McsBenchmarkLog.Info($"技能核对({tag})：{ShortId(botOwner.ProfileId)} Id={profile.Id}"
                                       + $" 力量={DescribeStrength(player)}"
                                       + $" MaxSpeed={FormatOrNull(player.MovementContext?.MaxSpeed)}"
                                       + $" WalkSpeedLimit={FormatOrNull(player.Physical?.WalkSpeedLimit)}"
                                       + $" Overweight={FormatOrNull(player.Physical?.Overweight)}");
                }
                catch (Exception exception)
                {
                    McsBenchmarkLog.Error($"技能核对({tag})失败：{exception.Message}");
                }
            }
        }

        private static string DescribeStrength(Player player)
        {
            var strength = player?.Skills?.Strength;
            if (strength == null)
            {
                return "<null>";
            }

            return strength.Current.ToString("F0") + "/" + strength.SummaryLevel;
        }

        /// <summary>
        /// 真玩家对照组。它和 bot 共用同一个 `MovementContext.MaxSpeed` 公式，
        /// 所以它的"读数值 vs 实测位移"就是判断 `MaxSpeed≈0.65` 到底是正常还是被压的唯一硬证据。
        /// </summary>
        private static string DescribeMainPlayer()
        {
            try
            {
                var gameWorld = Singleton<GameWorld>.Instance;
                var mainPlayer = gameWorld == null ? null : gameWorld.MainPlayer;
                if (mainPlayer == null)
                {
                    return "玩家=<null>";
                }

                var movementContext = mainPlayer.MovementContext;
                return $"玩家[{(mainPlayer.Profile == null ? "<null>" : ShortId(mainPlayer.Profile.Id))}]"
                     + $" Pose={FormatOrNull(movementContext?.PoseLevel)}"
                     + $" Speed={mainPlayer.Speed:F2}"
                     + $" 实测={MeasureMetersPerSecond("__mainPlayer__", mainPlayer.Position):F2}m/s";
            }
            catch (Exception exception)
            {
                return $"玩家=读取失败({exception.Message})";
            }
        }

        /// <summary>两次观测之间的平均位移速度（m/s）。这是"快 / 慢"唯一不受系数干扰的度量。</summary>
        private static float MeasureMetersPerSecond(string key, Vector3 position)
        {
            var now = Time.time;
            if (!_lastSample.TryGetValue(key, out var last))
            {
                _lastSample[key] = (position, now);
                return 0f;
            }

            _lastSample[key] = (position, now);

            var deltaTime = now - last.Time;
            if (deltaTime <= 0.01f)
            {
                return 0f;
            }

            return Vector3.Distance(position, last.Position) / deltaTime;
        }

        private static string FormatOrNull<T>(T? value) where T : struct
        {
            if (value == null)
            {
                return "<null>";
            }

            if (value.Value is float floatValue)
            {
                return floatValue.ToString("F2");
            }

            return value.Value.ToString();
        }

        /// <summary>一个测试单位的一行体检结论。</summary>
        private static string Describe(BotOwner botOwner)
        {
            try
            {
                var botsGroup = botOwner.BotsGroup;
                var botZone = botsGroup?.BotZone;
                var weaponManager = botOwner.WeaponManager;
                var isReady = weaponManager != null && weaponManager.IsReady;
                var baseBrain = botOwner.Brain?.BaseBrain;
                var standBy = botOwner.StandBy;

                return $"{ShortId(botOwner.ProfileId)} State={botOwner.BotState} IsReady={isReady} "
                     + $"Group={(botsGroup == null ? "<null>" : "ok")} Zone={(botZone == null ? "<null>" : botZone.name)} "
                     + $"NavMesh0.6m={TrySampleNavMesh(botOwner.Position, 0.6f, out _)} "
                     + $"Brain={(baseBrain == null ? "<null>" : baseBrain.GetType().Name)} "
                     + $"StandBy={(standBy == null ? "<null>" : standBy.StandByType.ToString())} "
                     + $"CanStandBy={(standBy != null && standBy.CanDoStandBy)} "
                     + $"Alive={(botOwner.GetPlayer != null && botOwner.GetPlayer.HealthController.IsAlive)} "
                     + $"Pos={McsBenchmarkLog.FormatVector(botOwner.Position)}{DescribeWeapons(botOwner)}";
            }
            catch (Exception exception)
            {
                return $"{ShortId(botOwner.ProfileId)} 读取状态失败：{exception.Message}";
            }
        }

        /// <summary>武器链路的关键状态。IsReady 为 false 时，答案就藏在这几项里。</summary>
        private static string DescribeWeapons(BotOwner botOwner)
        {
            try
            {
                var weaponManager = botOwner.WeaponManager;
                if (weaponManager == null)
                {
                    return " 武器=<WeaponManager 为 null>";
                }

                if (weaponManager.IsReady)
                {
                    return string.Empty;
                }

                var selector = weaponManager.Selector;
                var player = botOwner.GetPlayer;
                var equipment = player?.InventoryController?.Inventory?.Equipment;
                var handsController = player?.HandsController;
                var shootController = weaponManager.ShootController;

                return " 武器[槽 " + DescribeSlot(equipment, EquipmentSlot.FirstPrimaryWeapon)
                     + "/" + DescribeSlot(equipment, EquipmentSlot.SecondPrimaryWeapon)
                     + "/" + DescribeSlot(equipment, EquipmentSlot.Holster)
                     + "/" + DescribeSlot(equipment, EquipmentSlot.Scabbard) + "]"
                     + $" Selector[F={(selector?.FirstPrimaryWeaponItem == null ? "-" : "ok")}"
                     + $" S={(selector?.SecondPrimaryWeaponItem == null ? "-" : "ok")}"
                     + $" IsFound={GetSelectorIsFound(selector).ToString().ToLowerInvariant()}]"
                     + $" Hands={(handsController == null ? "<null>" : handsController.GetType().Name + "/" + (handsController.Item == null ? "<null>" : handsController.Item.TemplateId.ToString()))}"
                     + $" Shoot={(shootController == null ? "<null>" : "ok")}"
                     + $" SelWeaponReady={(selector != null && selector.IsWeaponReady)}";
            }
            catch (Exception exception)
            {
                return $" 武器=读取失败({exception.Message})";
            }
        }

        private static string DescribeSlot(InventoryEquipment equipment, EquipmentSlot slot)
        {
            if (equipment == null)
            {
                return "<无装备>";
            }

            var containedItem = equipment.GetSlot(slot)?.ContainedItem;
            if (containedItem == null)
            {
                return "-";
            }

            return containedItem.TemplateId.ToString();
        }

        private static bool GetSelectorIsFound(BotWeaponSelector selector)
        {
            if (selector == null)
            {
                return false;
            }

            try
            {
                if (_selectorIsFoundField == null)
                {
                    _selectorIsFoundField = AccessTools.Field(typeof(BotWeaponSelector), "_isFound");
                }

                if (_selectorIsFoundField == null)
                {
                    return false;
                }

                return (bool)_selectorIsFoundField.GetValue(selector);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>bot 系统这一侧的整体环境（判断是"没 tick"还是"没激活"的关键分水岭）。</summary>
        private static string DescribeEnvironment()
        {
            var botGame = Singleton<IBotGame>.Instance;
            var botsController = botGame?.BotsController;
            var bots = botsController?.Bots;
            var tickCount = bots == null ? -1 : bots.BotOwners.Count();
            var waitingCount = bots == null ? -1 : bots._botsToAdd.Count;

            return $"Status={(botGame == null ? "<无 IBotGame>" : botGame.Status.ToString())} "
                 + $"BotSpawner={(botsController?.BotSpawner == null ? "<null>" : "ok")} "
                 + $"Tick列表={tickCount} 待入列表={waitingCount}";
        }

        private static BotZone ResolveFallbackZone()
        {
            var botGame = Singleton<IBotGame>.Instance;
            var botSpawner = botGame?.BotsController?.BotSpawner;
            if (botSpawner == null)
            {
                return null;
            }

            return botSpawner.GetRandomBotZone(false);
        }

        private static bool TrySampleNavMesh(Vector3 position, float maxDistance, out NavMeshHit navMeshHit)
        {
            return NavMesh.SamplePosition(position, out navMeshHit, maxDistance, -1);
        }

        private static string ShortId(object profileId)
        {
            var text = profileId?.ToString();
            if (string.IsNullOrEmpty(text) || text.Length <= 6)
            {
                return text ?? "<null>";
            }

            return text.Substring(text.Length - 6);
        }
    }
}
#endif
