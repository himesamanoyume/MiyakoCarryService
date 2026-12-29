#if DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using EFT;
using MiyakoCarryService.Client.Bots.Brain.Layers;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Test.Harness;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Tests
{
    internal sealed class McsBenchmarkLiveCombatTest : McsBenchmarkTestBase
    {
        public override string Id => "Combat.LiveDamage";
        public override string Title => "正常伤害交战与战后复核";
        public override string Description => "独立专项：两名正常反击的 Scav，测试护航临时关闭调试免伤和锁血，可能阵亡。仅单机或主机可用；单独运行一次，保留其他测试的勾选。";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var bots = context.BotPlayers;
            var participants = new List<Player>();
            foreach (var bot in bots)
                if (bot?.HealthController?.IsAlive == true) participants.Add(bot);
            if (!Utils.Tools.IsHost || McsBenchmarkSession.LocalRole == Model.EMcsBenchmarkRole.Client
                || !McsBenchmarkRunState.IsSessionActive || participants.Count == 0 || McsBenchmarkEnvironment.SpawnedEnemyIds.Count != 0
                || McsBenchmarkEnvironment.LiveCombat || McsBenchmarkEnvironment.LiveCombatExpired)
            {
                EnabledFirstRound = false;
                context.Check("live.setup", "单机或主机，有存活测试护航且无其他测试敌人", false);
                yield break;
            }
            var shots = McsBenchmarkObservation.ShotCount;
            var changes = McsBenchmarkObservation.RetargetCount;
            var resumed = McsBenchmarkObservation.ResumedFireCount;
            McsBenchmarkObservation.LiveDamage = 0f;
            var wounded = false;
            var resumedLoot = false;
            var survivors = participants.Count;
            var token = McsBenchmarkEnvironment.BeginLiveCombat();
            try
            {
                var spawn = McsBenchmarkEnvironment.SpawnEnemiesAsync(2, 14f, 26f, token);
                var deadline = Time.realtimeSinceStartup + 40f;
                while (!spawn.IsCompleted && !token.IsCancellationRequested && Time.realtimeSinceStartup < deadline) yield return null;
                var ready = !token.IsCancellationRequested && spawn.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && spawn.Result == 2;
                context.Check("live.enemies", "两名敌人按原生 AI 交战，无被动层和伤害上限", ready, spawn.Exception?.Message);
                if (!ready)
                {
                    if (!spawn.IsCompleted) TasksExtensions.HandleExceptions(spawn);
                    yield break;
                }
                var interval = new WaitForSecondsRealtime(0.2f);
                deadline = Time.realtimeSinceStartup + 45f;
                while (!token.IsCancellationRequested && Time.realtimeSinceStartup < deadline)
                {
                    survivors = 0;
                    foreach (var bot in participants)
                    {
                        if (bot == null || bot.HealthController?.IsAlive != true) continue;
                        survivors++;
                        var state = bot.AIData?.BotOwner?.GetMcsBotPlayerData();
                        if (state?.UrgentWound != true) continue;
                        wounded = true;
                        if (state.IsLooting && !state.IsTaskRunning && !state.HasIntent(Utils.Intents.ShouldLootProxyAction)
                            && state.LootingTarget?.Item is not EFT.InventoryLogic.Meds) resumedLoot = true;
                    }
                    if (survivors == 0) break;
                    yield return interval;
                }
                context.Check("live.shots", "测试护航实际开火", McsBenchmarkObservation.ShotCount > shots,
                    $"开火 {McsBenchmarkObservation.ShotCount - shots} 次，换敌 {McsBenchmarkObservation.RetargetCount - changes} 次，恢复射击 {McsBenchmarkObservation.ResumedFireCount - resumed} 次");
                context.Check("live.hit", "本次生成的敌人造成护航实际扣血", McsBenchmarkObservation.LiveDamage > 0f,
                    $"扣血 {McsBenchmarkObservation.LiveDamage:F2}，存活 {survivors}/{participants.Count}，阵亡 {participants.Count - survivors}");
                context.Check("live.survival", "观测结束时仍有护航存活", survivors > 0 && !token.IsCancellationRequested);
                if (wounded) context.Check("live.wounds", "急需治疗时没有恢复普通自动搜刮", !resumedLoot);
                else McsBenchmarkLog.Warning("live.wounds 未覆盖：现场没有采集到急需治疗状态。");
            }
            finally
            {
                McsBenchmarkEnvironment.EndLiveCombat(token);
            }
        }
    }

    /// <summary>
    /// P0 测试项：敌人生成 + 护航是否能够正常交战（用户 2026-10-07 指定）。
    ///
    /// 为什么要它：基准战局是 `EBotAmount.NoBots`（`McsBenchmarkRaidDriver.BuildBenchmarkRaidSettings`），
    /// 场上**一个敌人都没有** —— 交战线（`McsFightLayer` / `McsBrainLayer` 的 fight 分支）从来没被测过。
    /// 本项人为在老板周围刷出 scav 靶子，把这条链真正跑一遍。
    ///
    /// 覆盖三件事（对应需求 1 / 2 / 3）：
    ///   ① `enemy.spawned` / `enemy.activated` —— 敌人**正常生成**并进入过 Active；
    ///   ② `enemy.notEnemyOfMainPlayer` / `enemy.notGoalEnemyOfMainPlayer` —— 敌人**无视真玩家**；
    ///   ③ `lead.passive`（老板不主动攻击）/ `botPlayers.hostileToEnemy`（护航的敌对表认可靶子）/
    ///      `botPlayers.engageEnemy`（护航主动交战）/ `botPlayers.engagedCombat`（护航真的打到敌人）/
    ///      `enemy.passive`（敌人**完全不还击**，B 方案）/ `enemy.didNotHurtMainPlayer`。
    ///
    /// ⚠️ 上一版红掉的两条（`engageEnemy` / `engagedCombat`）复盘出**三个测试侧缺陷**，本版逐一修掉：
    ///   1. **观测窗开得太晚**：基线血量与采样窗都在"生成 + 静置 2s"之后才开始，而靶子可能在这几秒里
    ///      就已经被打死/打残 ⇒ "掉血"用相对基线比永远是 false（实测 405/354 血、存活=False，却报"没掉血"）。
    ///      现在**生成那一刻**就取基线（并同时按"最大血量"兜底）并开始采样。
    ///   2. **少一条前提断言**：从没验过"护航的敌对表里到底有没有这个靶子"，只有下游的 `GoalEnemy` ——
    ///      不成立时分不清"没被当敌人"还是"当敌人但没去决策"。现在补齐 `botPlayers.hostileToEnemy`。
    ///   3. **不知道是谁打的**：现在订阅靶子的 `BeingHitAction`，把攻击者的 ProfileId 记下来
    ///      （一眼看清是护航、是另一个靶子、还是别的来源）。
    ///
    /// 另外加了前置：开测前对每名护航下发一次「回到老板身边」——
    /// 上一局实测护航的决策时间线在战斗测试**之前**就冻结了（体检持续 `Problem=True`），
    /// BigBrain 的自定义层一旦 `IsCurrentActionEnding()` 返回 false 就会永远重问不到 `GetNextAction`，
    /// 那样它对敌人不可能有任何反应。这是**前置**，不是断言。
    ///
    /// 收尾会把靶子收掉（`McsBenchmarkEnvironment.DespawnEnemies`），避免影响后面的跟随 / 战利品等测试项。
    /// </summary>
    internal sealed class McsBenchmarkCombatEngagementTest : McsBenchmarkTestBase
    {
        /// <summary>生成几名敌对靶子。2 名足以区分"只有一名偶然锁定"与"整队进入交战"。</summary>
        private const int EnemyCount = 2;

        /// <summary>靶子距老板的环带（米）。必须在 `McsFightLayer` 认定的交战距离内（老板 50m / 自身 20m 档）。</summary>
        private const float EnemyMinDistance = 12f;
        private const float EnemyMaxDistance = 20f;

        /// <summary>生成任务的等待上限（秒）。生成要等后端档案 + prefab 入池，给宽一点。</summary>
        private const float SpawnTimeoutSeconds = 40f;

        /// <summary>观测窗口（秒）。**从生成那一刻起算**：护航要"发现 → 判定 → 转向 → 开火"一整套。</summary>
        private const float ObserveSeconds = 45f;

        private const float PollInterval = 0.25f;

        /// <summary>下发「回到老板身边」之后等多久再刷靶子（让 action 真的切换完）。</summary>
        private const float WakeUpWaitSeconds = 1f;

        /// <summary>
        /// 「持有目标敌人」要**连续持有多久**才算数（秒）。
        ///
        /// 为什么不能判"闪过一帧"（2026-10-08 实测踩到）：两个被动层（老板 / 敌人）是在**决策节拍**里
        /// 清掉引擎写进去的 `Memory.GoalEnemy` 的，而引擎的感知系统是**每帧**在写的 ——
        /// 两者之间必然存在亚秒级的"帧间空隙"。以前靶子一两秒就被打死，观察窗小、抓不到；
        /// 靶子被锁血（`McsBenchmarkEnemyHealthLock`）后能活满 45s 观察窗，逐帧采样迟早抓到一帧非空，
        /// 把"顶层压住了"误报成"没压住"（实测 `lead.passive` / `enemy.passive` 双红，
        /// 而行为侧证据全部干净：老板没打中过敌人、敌人没伤到任何人）。
        /// 改为"**连续 ≥0.5s** 仍持有目标"才判红 —— 决策节拍远密于 0.5s，真失效必然超线。
        /// </summary>
        private const float PassiveGoalPersistSeconds = 0.5f;

        public override string Id => "Combat.EnemyEngagement";

        public override string Title => "敌人生成与护航交战";

        public override string Description =>
            "在老板周围刷出 scav 靶子（完全不还击），验证：敌人生成 → 敌人无视真玩家 → "
            + "老板不主动攻击 → 护航主动交战并真的打到敌人";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var mainPlayer = context.MainPlayer;
            var leadPlayer = context.LeadPlayer;
            var botPlayers = context.BotPlayers;

            if (mainPlayer == null || leadPlayer == null || botPlayers.Count == 0)
            {
                context.Check(
                    "combat.setup",
                    "环境齐备（真玩家 / 老板 / 至少 1 名护航）",
                    false,
                    $"真玩家={(mainPlayer == null ? "无" : "有")}，老板={(leadPlayer == null ? "无" : "有")}，"
                    + $"护航={botPlayers.Count} 名");
                yield break;
            }

            // —— ⓪ 前置：把护航从"锁在某个不结束的 action 里"唤醒 ——
            // 理由见类注释第 3 条。生产指令层的「回到老板身边」会把当前 action 结束掉，逼 BigBrain 重问一次。
            foreach (var botPlayer in botPlayers)
            {
                McsBenchmarkCommand.Regroup(leadPlayer, botPlayer);
            }

            McsBenchmarkLog.Info($"战斗测试前置：已对 {botPlayers.Count} 名护航下发「回到老板身边」，"
                               + "逼它们退出可能卡住的旧 action（卡住的话它们不会对敌人重新决策）");

            yield return context.Wait(WakeUpWaitSeconds);

            // —— ⓪-b 前置：补满弹药 ——
            // 起点状态确定化：本项会对"打不死的靶子"（伤害钳制）倾泻大量弹药，
            // 不补的话后面的战斗类测试项会从**空枪**起步（实测：空枪 ⇒ 武器选择器转刀鞘 ⇒
            // `Mcs:MeleeAttack` 抢占所有交战出口）。判据与生产侧 `DetermineWeaponSlotByAmmo` 同源，
            // 详见 `McsBenchmarkAmmoRefill`。
            var ammoSummary = new List<string>();
            var ammoRefilled = true;
            foreach (var botPlayer in botPlayers)
            {
                var refilled = McsBenchmarkAmmoRefill.TryRefill(botPlayer, out var refillReason);
                if (!refilled)
                {
                    ammoRefilled = false;
                }

                ammoSummary.Add($"{botPlayer.ProfileId}：{refillReason}");
            }

            context.Check(
                "botPlayers.ammoRefilled",
                "开跑前把护航弹药补满（起点状态不再依赖前序测试项）",
                ammoRefilled,
                string.Join("；", ammoSummary));

            context.Check("combat.turnCost", "相同距离优先小角度目标，近距离威胁仍可胜出",
                McsBaseLayer.ThreatCost(20f, 20f, false) < McsBaseLayer.ThreatCost(20f, 145f, false)
                && McsBaseLayer.ThreatCost(4f, 140f, true) < McsBaseLayer.ThreatCost(22f, 5f, false));
            var mainHealthBefore = TotalHealth(mainPlayer);

            // —— ① 生成敌对靶子 ——
            // ⚠️ Active 的采样**必须从生成那一刻起**：护航是实弹单位、靶子又完全不还击，
            // 实测（2026-10-07）靶子可能在生成后一两秒内就被打死 —— 若等"全部生成完"再开始采样，
            // 先落地的那名永远采不到 Active（上一版 `enemy.activated` 就是这么红的）。
            // 靶子是一名一名顺序 await 生成的，所以这里在**生成等待循环**里每帧顺手 latch 一次。
            var everActiveIds = new HashSet<string>();

            var spawnTask = McsBenchmarkEnvironment.SpawnEnemiesAsync(
                EnemyCount, EnemyMinDistance, EnemyMaxDistance);

            var spawnDeadline = Time.realtimeSinceStartup + SpawnTimeoutSeconds;
            while (!spawnTask.IsCompleted && Time.realtimeSinceStartup < spawnDeadline)
            {
                LatchActiveEnemies(everActiveIds);
                yield return null;
            }

            LatchActiveEnemies(everActiveIds);

            var enemyPlayers = ResolveSpawnedEnemies();
            context.Check(
                "enemy.spawned",
                $"在老板周围 {EnemyMinDistance:F0}~{EnemyMaxDistance:F0}m 内生成了敌对靶子",
                enemyPlayers.Count > 0,
                $"期望 {EnemyCount} 名、实际 {enemyPlayers.Count} 名"
                + (spawnTask.IsFaulted ? $"；生成任务异常：{spawnTask.Exception}" : string.Empty)
                + (enemyPlayers.Count == 0 ? string.Empty : "；" + DescribeEnemies(enemyPlayers)));

            if (enemyPlayers.Count == 0)
            {
                McsBenchmarkLog.Warning("一名敌对靶子都没生成出来 —— 后续断言无法进行");
                yield break;
            }

            // —— ② 生成即开始采集：满血基线 + "是谁打的"订阅 ——
            // 满血基线同时取"当前值"与"各部位上限之和"：靶子若在采样前就被打残，
            // "当前值 < 上限" 依然能判出"它挨过打"（上一版拿晚 2 秒的基线比，永远读不到掉血）。
            var maxHealth = new float[enemyPlayers.Count];
            var damagedBy = new List<string>();
            for (var index = 0; index < enemyPlayers.Count; index++)
            {
                maxHealth[index] = TotalMaxHealth(enemyPlayers[index]);
                SubscribeBeingHit(enemyPlayers[index], damagedBy);
            }

            // —— ③ 观测窗口：从生成这一刻起持续采样并 latch ——
            var observeStartTime = Time.time;
            var observeDeadline = observeStartTime + ObserveSeconds;

            var allWereActive = false;
            var anyEnemyHadGoalEnemy = false;
            var anyEnemyTargetedMainPlayer = false;
            var anyLeadHadGoalEnemy = false;
            var anyBotPlayerEngagedEnemy = false;
            var anyBotPlayerHostileToEnemy = false;
            var anyEnemyDamaged = false;

            // 「连续持有目标」的辅助记录 —— 判据与理由见 `PassiveGoalPersistSeconds`。
            var enemyGoalStreakStarts = new float[enemyPlayers.Count];
            var longestEnemyGoalStreak = 0f;
            var leadGoalStreakStart = 0f;
            var longestLeadGoalStreak = 0f;

            // 在决策发生时取样。同一条 reason 可连续返回，也可能已经换了目标。
            var attacks = new Dictionary<(string EnemyId, bool Flank), (BotOwner Member, float Time)>();
            var suppressTimes = new Dictionary<BotOwner, float>();
            var conflicts = new List<string>();
            var invalidSuppressions = new List<string>();
            var attackCount = 0;
            var suppressionCount = 0;
            var members = new HashSet<BotOwner>();
            foreach (var bot in botPlayers)
            {
                if (bot?.AIData?.BotOwner is BotOwner owner) members.Add(owner);
            }
            void CheckDecision(BotOwner member, string reason, float time)
            {
                if (!members.Contains(member)) return;
                var goal = member.Memory?.GoalEnemy;
                if (reason == "Mcs:SuppressFire")
                {
                    suppressionCount++;
                    if (goal == null || goal.IsVisible || !goal.HaveSeenPersonal || goal.PersonalLastSeenTime <= 0f
                        || time - goal.PersonalLastSeenTime >= 15f || goal.PersonalLastPos == Vector3.zero
                        || (suppressTimes.TryGetValue(member, out var last) && time - last <= 10f))
                    {
                        invalidSuppressions.Add($"{member.ProfileId}@{time:F2}");
                    }
                    suppressTimes[member] = time;
                    return;
                }
                var flank = reason == "Mcs:FlankForClearShot";
                if (!flank && reason is not ("Mcs:RushEnemyNear" or "Mcs:RushEnemy1" or "Mcs:RushEnemy2")) return;
                var id = goal?.Person?.ProfileId;
                attackCount++;
                if (id == null)
                {
                    conflicts.Add($"{reason} 缺少目标");
                    return;
                }
                var key = (id, flank);
                if (attacks.TryGetValue(key, out var previous) && time - previous.Time < 10f
                    && previous.Member != null && !previous.Member.IsDead && previous.Member.BotState == EBotState.Active
                    && previous.Member.Memory?.GoalEnemy?.Person?.ProfileId == id)
                {
                    if (flank || previous.Member != member) conflicts.Add($"{reason} → {id}，间隔 {time - previous.Time:F2}s");
                    return;
                }
                attacks[key] = (member, time);
            }

            McsBenchmarkObservation.OnDecision += CheckDecision;
            try
            {
                while (Time.time < observeDeadline)
                {
                    SampleCombat();
                    yield return new WaitForSeconds(PollInterval);
                }
            }
            finally
            {
                McsBenchmarkObservation.OnDecision -= CheckDecision;
            }
            if (attackCount > 0 && members.Count > 1)
            {
                context.Check("combat.squadAttack", "同一目标 10 秒内分别限制推进与包抄", conflicts.Count == 0,
                    $"观察到 {attackCount} 次决策。{string.Join("；", conflicts)}");
            }
            else McsBenchmarkLog.Warning("combat.squadAttack 未执行：护航不足两名或本轮未发生推进、包抄。");
            if (suppressionCount > 0)
            {
                context.Check("combat.suppress", "压制需要 15 秒内个人目击，且两次压制间隔超过 10 秒", invalidSuppressions.Count == 0,
                    $"观察到 {suppressionCount} 次决策。{string.Join("；", invalidSuppressions)}");
            }
            else McsBenchmarkLog.Warning("combat.suppress 未执行：本轮未发生压制。");

            void SampleCombat()
            {
                // 与生成等待循环同一套 latch：靶子被打死得很快，必须全程持续采样
                LatchActiveEnemies(everActiveIds);

                var activeCount = 0;
                for (var index = 0; index < enemyPlayers.Count; index++)
                {
                    var enemy = enemyPlayers[index];

                    if (IsActive(enemy))
                    {
                        activeCount++;
                    }

                    if (TotalHealth(enemy) < maxHealth[index] - 0.01f)
                    {
                        anyEnemyDamaged = true;
                    }

                    var enemyGoalPersonId = GoalEnemyPersonId(enemy);
                    if (!string.IsNullOrEmpty(enemyGoalPersonId))
                    {
                        // 连续持有时长（见 `PassiveGoalPersistSeconds`）：闪现不计、超过门限才判红。
                        if (enemyGoalStreakStarts[index] <= 0f)
                        {
                            enemyGoalStreakStarts[index] = Time.time;
                        }

                        var enemyGoalStreak = Time.time - enemyGoalStreakStarts[index];
                        if (enemyGoalStreak > longestEnemyGoalStreak)
                        {
                            longestEnemyGoalStreak = enemyGoalStreak;
                        }

                        if (enemyGoalStreak >= PassiveGoalPersistSeconds)
                        {
                            anyEnemyHadGoalEnemy = true;
                        }

                        if (enemyGoalPersonId == mainPlayer.ProfileId.ToString())
                        {
                            anyEnemyTargetedMainPlayer = true;
                        }
                    }
                    else
                    {
                        enemyGoalStreakStarts[index] = 0f;
                    }
                }

                if (activeCount == enemyPlayers.Count)
                {
                    allWereActive = true;
                }

                if (!string.IsNullOrEmpty(GoalEnemyPersonId(leadPlayer)))
                {
                    // 同 `PassiveGoalPersistSeconds`：老板也只在"连续持有"时才判被动层失效。
                    if (leadGoalStreakStart <= 0f)
                    {
                        leadGoalStreakStart = Time.time;
                    }

                    var leadGoalStreak = Time.time - leadGoalStreakStart;
                    if (leadGoalStreak > longestLeadGoalStreak)
                    {
                        longestLeadGoalStreak = leadGoalStreak;
                    }

                    if (leadGoalStreak >= PassiveGoalPersistSeconds)
                    {
                        anyLeadHadGoalEnemy = true;
                    }
                }
                else
                {
                    leadGoalStreakStart = 0f;
                }

                foreach (var botPlayer in botPlayers)
                {
                    var botOwner = botPlayer?.AIData?.BotOwner;

                    if (!anyBotPlayerHostileToEnemy && botOwner?.BotsGroup != null)
                    {
                        foreach (var enemy in enemyPlayers)
                        {
                            if (enemy != null && botOwner.BotsGroup.IsEnemy(enemy))
                            {
                                anyBotPlayerHostileToEnemy = true;
                                break;
                            }
                        }
                    }

                    if (!anyBotPlayerEngagedEnemy)
                    {
                        var engagedPersonId = GoalEnemyPersonId(botPlayer);
                        if (!string.IsNullOrEmpty(engagedPersonId))
                        {
                            foreach (var enemy in enemyPlayers)
                            {
                                if (enemy != null && engagedPersonId == enemy.ProfileId.ToString())
                                {
                                    anyBotPlayerEngagedEnemy = true;
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            // —— 结论素材：谁打中的、护航有没有重新决策过 ——
            var botPlayerIds = new HashSet<string>();
            foreach (var botPlayer in botPlayers)
            {
                if (botPlayer != null)
                {
                    botPlayerIds.Add(botPlayer.ProfileId.ToString());
                }
            }

            var hitByBotPlayer = false;
            foreach (var attackerId in damagedBy)
            {
                if (botPlayerIds.Contains(attackerId))
                {
                    hitByBotPlayer = true;
                }
            }

            var botPlayerDecisionChanges = 0;
            foreach (var botPlayer in botPlayers)
            {
                var botOwner = botPlayer?.AIData?.BotOwner;
                if (botOwner != null)
                {
                    botPlayerDecisionChanges += McsBenchmarkObservation.CountActionsSince(botOwner, observeStartTime);
                }
            }

            // —— 需求 ①：靶子真的活着被 tick 过（**逐名判"曾经 Active"**，不要求同时） ——
            // 为什么不是"全部同时 Active"：靶子完全不还击、护航是实弹单位，靶子可能秒死；
            // 而需求要的是"敌人是否正常生成（会被引擎 tick）"，逐名 latch 才是它的忠实读法。
            var activeEnemyCount = 0;
            foreach (var enemy in enemyPlayers)
            {
                if (enemy != null && everActiveIds.Contains(enemy.ProfileId.ToString()))
                {
                    activeEnemyCount++;
                }
            }

            context.Check(
                "enemy.activated",
                "每一名敌对靶子都在生成后进入过 Active（会被引擎 tick）",
                enemyPlayers.Count > 0 && activeEnemyCount == enemyPlayers.Count,
                $"{activeEnemyCount}/{enemyPlayers.Count} 名靶子曾进入 Active"
                + $"（采样从生成那一刻起持续 latch；观测 {ObserveSeconds:F0}s 内曾出现全数同时 Active：{allWereActive}）"
                + "。不要求\"同时 Active\" —— 靶子死得快，只要它被引擎 tick 过就算生成正常");

            // —— 需求 ②：敌人无视真玩家 ——
            var enemyOfMainPlayerCount = 0;
            foreach (var enemy in enemyPlayers)
            {
                var enemyGroup = enemy?.AIData?.BotOwner?.BotsGroup;
                if (enemyGroup != null && enemyGroup.IsEnemy(mainPlayer))
                {
                    enemyOfMainPlayerCount++;
                }
            }

            context.Check(
                "enemy.notEnemyOfMainPlayer",
                "敌人不把真玩家登记为敌人（与护航 / 老板无视真玩家同源）",
                enemyOfMainPlayerCount == 0,
                $"{enemyOfMainPlayerCount}/{enemyPlayers.Count} 名敌人的敌对表里有真玩家");

            context.Check(
                "enemy.notGoalEnemyOfMainPlayer",
                "敌人从不把真玩家当作目标敌人",
                !anyEnemyTargetedMainPlayer,
                $"观测 {ObserveSeconds:F0}s 内把真玩家当目标的次数是否 >0：{anyEnemyTargetedMainPlayer}");

            // —— 需求 ③-a：老板不主动攻击 ——
            // 两条一起判：① 从没把敌人设为目标（`McsBenchmarkLeadLayer` 现在与被动敌人层同源，
            // 每轮决策都会把引擎写进去的 `Memory.GoalEnemy` 清掉）；② 从没对敌人造成伤害 ——
            // 后者才是"没主动攻击"的直接证据（只读 `Memory.GoalEnemy` 判的是引擎的"感知"，不是"攻击"）。
            var leadDamagedEnemy = damagedBy.Contains(leadPlayer.ProfileId.ToString());
            context.Check(
                "lead.passive",
                "老板不主动攻击敌人（从不把敌人设为目标，也从不打中敌人）",
                !anyLeadHadGoalEnemy && !leadDamagedEnemy,
                $"观测期内老板**连续 ≥{PassiveGoalPersistSeconds:F1}s** 持有目标敌人的情况：{anyLeadHadGoalEnemy}"
                + $"（最长连续 {longestLeadGoalStreak:F2}s；引擎感知的瞬时闪现不计 —— 被动层按决策节拍清理，两者之间有帧间空隙）"
                + $"；老板是否打中过敌人：{leadDamagedEnemy}"
                + "（老板由 `McsBenchmarkLeadLayer` 静止层驱动，本就不应主动开战）");

            // —— 需求 ③-b：护航主动交战（先验前提，再验结果） ——
            context.Check(
                "botPlayers.hostileToEnemy",
                "护航的队伍把靶子登记为敌人（敌对表认可）",
                anyBotPlayerHostileToEnemy,
                $"护航的 `BotsGroup.IsEnemy(靶子)`：{anyBotPlayerHostileToEnemy}"
                + "；若为 false，说明靶子的 `Role`/阵营没被护航的敌对表接受 —— 这是 `engageEnemy` 的前提条件");

            context.Check(
                "botPlayers.engageEnemy",
                "至少一名护航主动把敌人设为目标（进入交战）",
                anyBotPlayerEngagedEnemy,
                $"{botPlayers.Count} 名护航中出现「以敌人为目标」：{anyBotPlayerEngagedEnemy}"
                + $"；观测期内护航的决策变更次数合计 {botPlayerDecisionChanges}"
                + (botPlayerDecisionChanges == 0
                    ? "（**为 0 ⇒ 它们根本没有重新决策**，多半是锁在某个不结束的 action 里——" 
                      + "见本项前置的 Regroup 说明）"
                    : string.Empty));

            context.Check(
                "botPlayers.engagedCombat",
                "护航真的打到了敌人（敌人挨了护航的伤害）",
                hitByBotPlayer || anyEnemyDamaged,
                $"观测期内敌人掉血：{anyEnemyDamaged}；打中过敌人的攻击者："
                + (damagedBy.Count == 0 ? "（没有记录到任何挨打事件）" : string.Join("、", damagedBy))
                + $"；其中属于本局护航的：{hitByBotPlayer}");

            // —— 需求 ③-c（B 方案）：敌人完全不还击 + 没伤到真玩家 ——
            context.Check(
                "enemy.passive",
                "敌人完全不还击（从不把任何人设为目标）",
                !anyEnemyHadGoalEnemy,
                $"观测期内敌人**连续 ≥{PassiveGoalPersistSeconds:F1}s** 持有目标的情况：{anyEnemyHadGoalEnemy}"
                + $"（最长连续 {longestEnemyGoalStreak:F2}s；瞬时闪现不计）；若为 true，说明被动层没有压住它");

            var mainHealthAfter = TotalHealth(mainPlayer);
            context.Check(
                "enemy.didNotHurtMainPlayer",
                "敌人从未伤到真玩家",
                mainHealthAfter >= mainHealthBefore - 0.01f,
                $"真玩家总血量 {mainHealthBefore:F0} → {mainHealthAfter:F0}");

            // —— 如实记录（不判红）：靶子最终状态 + 打击来源，便于归因 ——
            context.Check(
                "enemy.outcome",
                "敌对靶子的最终状态与打击来源（只记录、不判红）",
                true,
                DescribeEnemies(enemyPlayers)
                + "；被打来源=" + (damagedBy.Count == 0 ? "（无）" : string.Join("、", damagedBy)));

            // —— 分支覆盖（L2 / Wave 1）：只记录、不判红 ——
            // 这一局有敌人，正好看看交战线（Fight region）到底点亮了哪些决策出口，
            // 作为下一波"补空档"的工单。**现在还不设期望集** —— 先看清楚现状，
            // 免得把这条观测和既有的红项（enemy.passive 等）搅在一起归因。
            McsBenchmarkBranchAssert.ReportObserved(
                context,
                "branch.fight.observed",
                "交战线决策出口点亮情况（只记录、不判红）",
                McsBenchmarkBranchManifest.FightReasons);

            // —— 收尾：把靶子收掉，别影响后面的测试项 ——
            try
            {
                yield return CheckHitRetarget(context, botPlayers, enemyPlayers);
            }
            finally
            {
                var removed = McsBenchmarkEnvironment.DespawnEnemies();
                McsBenchmarkLog.Info($"战斗测试收尾：已收掉 {removed} 名敌对靶子（后续测试项不受它们干扰）");
            }
        }

        private static IEnumerator CheckHitRetarget(McsBenchmarkContext context, IReadOnlyList<Player> bots, List<Player> enemies)
        {
            // Inject only the information recorded by ApplyDamagePatch. Do not grant vision or force a decision.
            foreach (var bot in bots)
            {
                var owner = bot?.AIData?.BotOwner;
                var state = owner?.GetMcsBotPlayerData();
                var first = owner?.Memory?.GoalEnemy?.Person;
                if (state == null || first == null || !owner.WeaponManager.HaveBullets) continue;
                foreach (var enemy in enemies)
                {
                    if (enemy == null || enemy.ProfileId == first.ProfileId || enemy.HealthController?.IsAlive != true
                        || !owner.EnemiesController.EnemyInfos.TryGetValue(enemy, out var info) || !info.CanShoot || !info.IsVisible) continue;
                    var oldShooter = state.LastHitShooter;
                    var oldTime = state.LastHitTime;
                    var oldDirection = state.LastHitDirection;
                    var start = Time.time;
                    try
                    {
                        state.LastHitShooter = enemy;
                        state.LastHitDirection = (enemy.Position - bot.Position).normalized;
                        state.LastHitTime = start;
                        var pending = new McsBenchmarkPending();
                        yield return context.WaitUntil(() => owner.Memory.GoalEnemy?.Person?.ProfileId == enemy.ProfileId, 1.5f, pending, 0.05f);
                        context.Check("combat.hitRetarget", "第二名可射击的靶子成为模拟命中者后，护航切换目标",
                            pending.Completed, $"{first.ProfileId} → {enemy.ProfileId}，用时 {pending.ElapsedSeconds:F2}s");
                        if (pending.Completed)
                        {
                            var delay = -1f;
                            yield return context.WaitUntil(() => McsBenchmarkObservation.FiredAfter(owner, enemy.ProfileId, start, out delay),
                                4f, pending, 0.05f);
                            context.Check("combat.reopenFire", "换敌后四秒内对新可见目标恢复开火", pending.Completed && delay <= 4f,
                                delay < 0f ? "未观察到对应目标的实际开火事件" : $"首发耗时 {delay:F3}s");
                        }
                    }
                    finally
                    {
                        if (state.LastHitTime == start)
                        {
                            state.LastHitShooter = oldShooter;
                            state.LastHitTime = oldTime;
                            state.LastHitDirection = oldDirection;
                        }
                    }
                    yield break;
                }
            }
            McsBenchmarkLog.Warning("combat.hitRetarget 未执行：未同时找到当前目标和第二名可见、可射击的靶子。");
        }

        /// <summary>
        /// 把"此刻处于 Active 的敌对靶子"记进 latch 集合。
        ///
        /// 为什么要在**生成等待循环里**就开始调：`SpawnEnemiesAsync` 是**一名一名**顺序 await 生成的，
        /// 而每名生成后立刻就可能被护航打死。只在"全部生成完"之后才采样，会把先落地那名的 Active 窗口整个漏掉
        ///（2026-10-07 实测：`enemy.activated` 就是这么红的）。
        ///
        /// 判据用 `BotState == EBotState.Active`（会被引擎 tick），不是"存活" —— 需求要的就是前者。
        /// </summary>
        private static void LatchActiveEnemies(HashSet<string> everActiveIds)
        {
            var gameWorld = Comfort.Common.Singleton<GameWorld>.Instance;
            if (gameWorld == null)
            {
                return;
            }

            foreach (var enemyId in McsBenchmarkEnvironment.SpawnedEnemyIds)
            {
                var enemyPlayer = gameWorld.GetEverExistedPlayerByID(enemyId);
                if (enemyPlayer != null && IsActive(enemyPlayer))
                {
                    everActiveIds.Add(enemyId.ToString());
                }
            }
        }

        /// <summary>本局已登记的敌对靶子对应的 Player（取不到的跳过）。</summary>
        private static List<Player> ResolveSpawnedEnemies()
        {
            var result = new List<Player>();
            var gameWorld = Comfort.Common.Singleton<GameWorld>.Instance;
            if (gameWorld == null)
            {
                return result;
            }

            foreach (var enemyId in McsBenchmarkEnvironment.SpawnedEnemyIds)
            {
                var enemyPlayer = gameWorld.GetEverExistedPlayerByID(enemyId);
                if (enemyPlayer != null)
                {
                    result.Add(enemyPlayer);
                }
            }

            return result;
        }

        /// <summary>
        /// 订阅"这发伤害是谁打的"。`BeingHitAction` 是 `Player` 上的既有事件（生产也用，见 `GameLoop.cs:495`），
        /// 拿到的 `damageInfo.Player.iPlayer` 就是攻击者 —— 这是把"敌人挨了谁的打"从猜测变成证据的唯一途径。
        /// 订阅无法退订（一次性测试项，靶子随后就被收掉），所以不需要保存 handler。
        /// </summary>
        private static void SubscribeBeingHit(Player enemy, List<string> damagedBy)
        {
            if (enemy == null)
            {
                return;
            }

            try
            {
                enemy.BeingHitAction += (damageInfo, bodyPart, damageValue) =>
                {
                    try
                    {
                        var attacker = damageInfo.Player?.iPlayer;
                        var attackerId = attacker?.ProfileId.ToString();
                        if (!string.IsNullOrEmpty(attackerId) && !damagedBy.Contains(attackerId))
                        {
                            damagedBy.Add(attackerId);
                        }
                    }
                    catch (Exception)
                    {
                        // 记录失败不影响战斗本身
                    }
                };
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"订阅靶子挨打事件失败（{exception.Message}）—— 只会少一条打击来源记录");
            }
        }

        private static bool IsActive(Player enemy)
        {
            var botOwner = enemy?.AIData?.BotOwner;
            return botOwner != null && botOwner.BotState == EBotState.Active;
        }

        /// <summary>这个单位的"当前目标敌人"的 ProfileId；没有目标返回空串。</summary>
        private static string GoalEnemyPersonId(Player player)
        {
            var goalEnemy = player?.AIData?.BotOwner?.Memory?.GoalEnemy;
            var person = goalEnemy?.Person;
            return person == null ? string.Empty : person.ProfileId.ToString();
        }

        /// <summary>单位的总血量（各部位 Current 之和）—— 判"有没有挨打"用它，不依赖任何易变的内部字段。</summary>
        private static float TotalHealth(Player player)
        {
            var healthController = player?.ActiveHealthController;
            if (healthController == null)
            {
                return 0f;
            }

            var total = 0f;
            total += healthController.GetBodyPartHealth(EBodyPart.Head, false).Current;
            total += healthController.GetBodyPartHealth(EBodyPart.Chest, false).Current;
            total += healthController.GetBodyPartHealth(EBodyPart.Stomach, false).Current;
            total += healthController.GetBodyPartHealth(EBodyPart.LeftArm, false).Current;
            total += healthController.GetBodyPartHealth(EBodyPart.RightArm, false).Current;
            total += healthController.GetBodyPartHealth(EBodyPart.LeftLeg, false).Current;
            total += healthController.GetBodyPartHealth(EBodyPart.RightLeg, false).Current;
            return total;
        }

        /// <summary>单位各部位血量**上限**之和。满血基线用它，靶子被打残后仍能判出"它挨过打"。</summary>
        private static float TotalMaxHealth(Player player)
        {
            var healthController = player?.ActiveHealthController;
            if (healthController == null)
            {
                return 0f;
            }

            var total = 0f;
            total += healthController.GetBodyPartHealth(EBodyPart.Head, false).Maximum;
            total += healthController.GetBodyPartHealth(EBodyPart.Chest, false).Maximum;
            total += healthController.GetBodyPartHealth(EBodyPart.Stomach, false).Maximum;
            total += healthController.GetBodyPartHealth(EBodyPart.LeftArm, false).Maximum;
            total += healthController.GetBodyPartHealth(EBodyPart.RightArm, false).Maximum;
            total += healthController.GetBodyPartHealth(EBodyPart.LeftLeg, false).Maximum;
            total += healthController.GetBodyPartHealth(EBodyPart.RightLeg, false).Maximum;
            return total;
        }

        private static string DescribeEnemies(List<Player> enemies)
        {
            var parts = new List<string>();
            foreach (var enemy in enemies)
            {
                if (enemy == null)
                {
                    parts.Add("<已销毁>");
                    continue;
                }

                var profile = enemy.Profile;
                var healthController = enemy.ActiveHealthController;
                parts.Add($"{enemy.ProfileId}"
                          + $"[阵营={profile?.Info?.Side}/角色={profile?.Info?.Settings?.Role}"
                          + $"/GroupId='{profile?.Info?.GroupId}'"
                          + $"/血量={(healthController == null ? "<无>" : TotalHealth(enemy).ToString("F0"))}"
                          + $"/存活={(healthController != null && healthController.IsAlive)}]");
            }

            return parts.Count == 0 ? "（无）" : string.Join("，", parts);
        }
    }
}
#endif
