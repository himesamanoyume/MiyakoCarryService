#if DEBUG
using System.Collections;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using MiyakoCarryService.Client.Test.Harness;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Tests
{
    /// <summary>
    /// L2 / Wave 2：**交战线**（`McsBrainLayer.GetNextAction` 的 `#region McsFightLayer`）
    /// 的逐分支场景。
    ///
    /// 为什么要单独一项，而不是并进 `Combat.EnemyEngagement`：
    ///   · 那一项验的是"敌人生成 / 无视真玩家 / 护航交战"这些**行为**，它的断言已经全绿，不该被搅动；
    ///   · 这一项验的是**决策走了哪条出口**（分支覆盖），判据完全不同，且必然要多花几次"造条件"的动作。
    /// 两者分开跑，红了也能一眼归因到哪一类。
    ///
    /// ## 四个子场景与判据
    ///
    /// ```
    /// A 可见交战  Regroup 唤醒 → 刷 1 名靶子（老板 20~24m）→ 等交战 → 观测 25s
    ///            硬断言「可见交战族」≥1 命中
    /// B 战斗+待命 把护航甩开（背离敌人那侧，距离从 45m 递减试）→ 等敌人真的不可见
    ///            → 下「原地待命」→ 观测 12s
    ///            组1「战斗线仍在决策」≥1（保底）+ 组2「待命意图被战斗线接住」≥1
    /// C 战斗+前往 下「前往地点」（侧向 25m）→ 观测 12s
    ///            组1「战斗线仍在决策」≥1（保底）+ 组2「前往意图被战斗线接住」≥1
    /// D 战斗+受伤+待命 用 `McsBenchmarkBotPlayerHurt` 给护航**造伤**（左腿）→ 等 `needHeal` 成立
    ///            → 确保敌人不可见 → 下「原地待命」→ 观测 12s
    ///            组1 保底 + 组2「治疗族」≥1
    /// ```
    ///
    /// **D 为什么必须排在三者之后**：造伤会改变 B 的产出 —— 同一个"不可见支 + 待命意图"的位置上，
    /// `needHeal` 为真时走的是 `Mcs:FightHealing4`、为假时走的是 `Mcs:HoldPositionCommand2`。
    /// 先跑完 B 再打伤，两边的内容才都测得到。**这不是顺序洁癖，是两条不同的分支。**
    ///
    /// **每个子场景各打一次基线**（`McsBenchmarkBranchAssert.BeginScenario()`）——
    /// 调度器只在"每个测试项"开跑前打点（那是**测试项级**基线），共用一份的话 B/C/D 的保底组会被前面的命中带绿（假绿）。
    /// 而收尾的 `branch.fight.observed` 走**测试项级**口径 —— 它要回答的是"这一项到底盖了多少"，
    /// 用场景级的话账本就只剩最后一个子场景的视野（2026-10-08 实测：真实并集 8 条，账本只报了 3 条）。
    ///
    /// **三个前提单独断言**，否则"场景没造出来"会被误读成"护航行为不对"：
    /// `fightbranches.enemyAlive`（靶子仍存活 ⇒ 交战线还可达）、`fightbranches.breakaway`（敌人已不可见）、
    /// `fightbranches.hurt`（`needHeal` 成立 ⇒ 治疗族可达）。
    ///
    /// ## 为什么 A 可以硬断言而 B/C/D 要分两组
    ///
    /// A 的族是**结构性穷尽**的：源码里 `safeFire` 为真、`haveBullets` 为真、`goalEnemy.IsVisible` 为真时，
    /// 出口必然落在 `Mcs:AttackMovingClose` / `Mcs:AttackMoving` / `Mcs:StandAndShoot` 三者之一
    ///（前两条被 `Mcs:SeekCover` / `Mcs:SuppressedSeekCover` / `Mcs:CoverPeak` / `Mcs:DogFight` 抢先）。
    /// 所以"这一族全灭"**只可能**意味着"没交战、或压根没进 fight 区块" —— 那两条都是真故障。
    ///
    /// B/C/D 不然：`Mcs:HoldPositionCommand1` 这类出口在源码里排在 `Mcs:SuppressFire` / `Mcs:RushEnemy1`
    /// 等**之后**，刚失去视野的那几秒会先被它们截胡。所以把判据拆成两组：
    /// 组1 保底（"战斗线还在决策"），组2 才是真正想验的意图出口。红了之后看组1 的颜色就能分清
    /// "整条链没进战斗"与"进了战斗但意图没被接住"。
    ///
    /// ## 不在本项覆盖范围内的出口（`NotApplicableLabels`，附理由）
    ///
    /// · **BTR 族**（`EscortToBtr` / `GoToBtr` / `BtrStay` / `LeaveBtr` / `RunAwayBTR`）——
    ///   基准战局是 `EBotAmount.NoBots`，地图上没有 BTR 实体，`BtrController.BtrView` 恒无效；
    /// · **`RunAwayArtillery`** —— 要有引擎侧炮击危险区（`ArtilleryDangerPlace.ShallRunAway()`），
    ///   基准战局不产生炮击事件，也无从外部注入；
    /// · **`DeactivateMine`** —— 要一枚真地雷 + 护航自己进入 `BewarePlantedMine`，两者都没有造法；
    /// · **`Flashed` / `TurnAwayLight`** —— 要有闪光弹效果落在护航身上，基准里没有"制造闪光状态"的原语。
    ///
    /// ⚠️ **治疗族 `FightHealing1..6` 已从这份清单里移除**（2026-10-08）：子场景 D 用
    /// `McsBenchmarkBotPlayerHurt` 主动造伤让 `needHeal` 成立 —— 它们从"不可得"变成了"可测"。
    /// 原语一补齐，口径就要跟着改，别按老清单办事。
    /// （另外别把 **`Mcs:UseStim`** 也算进"不可得" —— 实测它在 raid `+2.84s` 就由 `HealStimulatorsLogic` 触发过，
    ///   属于 Common 层的"主动用药"，**与 `needHeal` 无关，是可达的**。2026-10-08 已证。）
    ///
    /// 这些不是"没测"，而是"在基准环境下不存在" —— 它们必须以 `not-applicable` 的形式出现，
    /// 否则 L3 的"从未触发"清单里会永远躺着几条无法归因的项。
    /// </summary>
    internal sealed class McsBenchmarkCombatBranchTest : McsBenchmarkTestBase
    {
        /// <summary>
        /// 靶子相对老板的环带（米）。
        ///
        /// ⚠️ 下界**必须明显大于 15m**（2026-10-08 实测两次踩到）：`Mcs:DogFight` 的前置是"距敌 ≤15m 且可见"，
        /// 它在可见支里排在最前面 —— 生成在 12.7m 那次一选就是 `DogFight`；改成 16~20m（实测落点 16.4m）后
        /// 护航**走两步就进了 15m 内**，仍然是 `DogFight`。要让 `Mcs:AttackMovingClose` / `Mcs:AttackMoving`
        /// 那两条出口有机会，必须让它**来不及**在第一次决策前把距离压到 15m 以内，所以取 20~24m。
        /// </summary>
        private const float SpawnDistanceMin = 20f;
        private const float SpawnDistanceMax = 24f;

        /// <summary>生成任务的等待上限（秒）。生成要等后端档案 + prefab 入池。</summary>
        private const float SpawnTimeoutSeconds = 40f;

        /// <summary>前往地点的距离（米）。相对老板取侧向，避免又走回敌人那边。</summary>
        private const float GoToPointDistance = 25f;

        private const float PollInterval = 0.25f;

        /// <summary>子场景 A 的观测窗口（秒）：护航要"发现 → 判定 → 转向 → 开火"一整套。</summary>
        private const float EngageObserveSeconds = 25f;

        /// <summary>子场景 B/C/D 的观测窗口（秒）：只需抓到一次决策切换。</summary>
        private const float CommandObserveSeconds = 12f;

        /// <summary>下发指令之后等一拍再开始观测（让 action 切换完）。</summary>
        private const float SettleSeconds = 1.5f;

        /// <summary>等 `needHeal` 成立（造伤后由引擎刷新 `Damaged`）的上限（秒）。</summary>
        private const float HealReadyTimeoutSeconds = 8f;

        public override string Id => "Combat.FightBranches";

        public override string Title => "交战线分支场景";

        public override string Description =>
            "在「有敌人」的前提下依次造三种条件（可见交战 / 战斗+待命 / 战斗+前往），"
            + "验证交战线的决策出口能被走到；造不出来的出口单列不适用并给出理由";

        /// <summary>
        /// 可见交战族：`safeFire` 为真、`haveBullets` 为真、`goalEnemy.IsVisible` 为真时，出口**必然**落在这一族里。
        /// 依据见类注释「为什么 A 可以硬断言」。
        /// </summary>
        private static readonly string[] VisibleEngagementFamily =
        {
            "Mcs:AttackMovingClose",
            "Mcs:TurnCover",
            "Mcs:AttackMoving",
            "Mcs:StandAndShoot",
            "Mcs:SeekCover",
            "Mcs:SuppressedSeekCover",
            "Mcs:CoverPeak",
            "Mcs:DogFight",
        };

        /// <summary>
        /// "战斗线仍在决策"保底族：fight 区块里**不依赖任何指令意图**的出口。
        /// 用它当 B/C 的组1 —— 只要战斗线还在工作，这一族必然有命中。
        /// </summary>
        private static readonly string[] FightLineAliveFamily =
        {
            "Mcs:FightNoEnemy", "Mcs:ReactToHit", "Mcs:ShiftCover", "Mcs:CoverPeak", "Mcs:MeleeAttack", "Mcs:SmokeGrenad",
            "Mcs:DogFight", "Mcs:AttackMovingClose", "Mcs:SuppressedSeekCover", "Mcs:SeekCover",
            "Mcs:AttackMoving", "Mcs:StandAndShoot", "Mcs:RushEnemyNear", "Mcs:SuppressFire",
            "Mcs:RushEnemy1", "Mcs:RushEnemy2", "Mcs:MonitorBlockedLine", "Mcs:TurnCover", "Mcs:MoveOutFriend", "Mcs:FlankForClearShot",
            "Mcs:BlindFireBlockedLine", "Mcs:ReloadInCover",
            "Mcs:TooClose1", "Mcs:TooFar1", "Mcs:Partoling1",
            "Mcs:TooClose2", "Mcs:TooFar2", "Mcs:Partoling2",
        };

        /// <summary>「原地待命」在战斗线里的两个出口（分别属于"敌人不可见支"与"兜底支"）。</summary>
        private static readonly string[] HoldCommandFamily =
        {
            "Mcs:HoldPositionCommand1",
            "Mcs:HoldPositionCommand2",
        };

        /// <summary>
        /// 「前往地点」在战斗线里的四个出口 —— 含两条"目标点找不到"的兜底，
        /// 因为 `Tools.GetPosNearTarget` 的落点未必总能刷出可用巡逻目标。
        /// </summary>
        private static readonly string[] GoToCommandFamily =
        {
            "Mcs:GoToPointCommand1",
            "Mcs:GoToPointCommand2",
            "Mcs:GoToLootTargetPosNotFound1",
            "Mcs:GoToLootTargetPosNotFound2",
        };

        /// <summary>
        /// 治疗族（6 条）：全部以 `needHeal` 为前置。
        ///
        /// 走哪一条取决于"敌人可见 / 不可见"与"有没有待命意图"的组合 ——
        /// 本子场景造的是"不可见 + 有待命"，对应 `FightHealing1`（不可见支）或 `FightHealing4`（兜底支），
        /// 但整族都在候选里：能命中哪一条本身就是信息，不该在此处收窄。
        /// </summary>
        private static readonly string[] HealingFamily =
        {
            "Mcs:FightHealing1",
            "Mcs:FightHealing2",
            "Mcs:FightHealing3",
            "Mcs:FightHealing4",
            "Mcs:FightHealing5",
            "Mcs:FightHealing6",
        };

        /// <summary>
        /// 基准环境下**造不出来**的出口（理由见类注释）。
        ///
        /// ⚠️ **治疗族 `FightHealing1..6` 已从这份清单里移除**（2026-10-08）：子场景 D 用
        /// `McsBenchmarkBotPlayerHurt` 主动造伤，让 `needHeal` 成立 —— 它们从"不可得"变成了"可测"。
        /// 这正是原语补齐带来的口径变化，别再按老清单办事。
        /// </summary>
        private static readonly string[] NotApplicableLabels =
        {
            "Mcs:EscortToBtr", "Mcs:RunAwayBTR",
            "Mcs:GoToBtr", "Mcs:BtrStay", "Mcs:LeaveBtr",
            "Mcs:RunAwayArtillery",
            "Mcs:DeactivateMine",
            "Mcs:Flashed", "Mcs:TurnAwayLight",
        };

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            context.Check("combat.woundRisk", "出血、要害低血量和持续失血均阻止普通搜刮",
                Datas.McsBotPlayerData.CriticalWound(true, 1f, 1f, false)
                && Datas.McsBotPlayerData.CriticalWound(false, 0.64f, 1f, false)
                && Datas.McsBotPlayerData.CriticalWound(false, 1f, 0.64f, false)
                && Datas.McsBotPlayerData.CriticalWound(false, 1f, 1f, true)
                && !Datas.McsBotPlayerData.CriticalWound(false, 0.65f, 1f, false));
            var leadPlayer = context.LeadPlayer;
            var botPlayers = context.BotPlayers;

            if (leadPlayer == null || botPlayers.Count == 0)
            {
                context.Check(
                    "fightbranches.setup",
                    "环境齐备（老板 + 至少 1 名护航）",
                    false,
                    $"老板={(leadPlayer == null ? "无" : "有")}，护航={botPlayers.Count} 名");
                yield break;
            }

            var botPlayer = botPlayers[0];

            // 弹药轨迹：靶子被"锁血"（`McsBenchmarkEnemyHealthLock`）之后，护航会**持续对打不死的靶子倾泻弹药**，
            // 几十秒后就会打空 —— 而 `Mcs:ReloadInCover` 的前置正是 `!haveBullets`。
            // 记下来是为了：以后看到某一拍的主导出口变成 `ReloadInCover` 时，能一眼分清
            // "这是战斗决策"还是"没子弹了"，不至于误读成产品问题。
            // ⚠️ 本项**开跑前会先补满**（`McsBenchmarkAmmoRefill`）—— 所以 A/B/C/D 四个起点都应是「有子弹」；
            // 若某起点又显示「没子弹」，说明补弹没生效、或者锁血靶子在这一项里就把弹药耗尽了。
            var ammoTrail = new List<string>();

            // —— 前置：把护航从"锁在某个不结束的 action 里"唤醒 ——
            // 与 `Combat.EnemyEngagement` 同源：BigBrain 的自定义层只要 `IsCurrentActionEnding()` 返回 false，
            // 就永远重问不到 `GetNextAction`，那样它对敌人不可能有任何反应。
            foreach (var candidate in botPlayers)
            {
                McsBenchmarkCommand.Regroup(leadPlayer, candidate);
            }

            yield return context.Wait(SettleSeconds);

            // —— 前置：补满弹药 ——
            // 空枪起步会让交战线**整块退化**（2026-10-08 实测）：
            //   · 武器选择器"没弹 ⇒ 转刀鞘" ⇒ `ShouldUseMeleeAttack` 第三条恒真且不看距离 ⇒
            //     `Mcs:MeleeAttack` 抢掉「可见交战族」的全部出口（A 窗口 0/7）；
            //   · `fightActive` 的 15s 维持窗口依赖"最后能射击"的时间，空枪时不刷新 ⇒
            //     敌人一失去视野，整个战斗区块都进不去（B 窗口 0/27）。
            // 前一项 `Combat.EnemyEngagement` 会对着锁血的靶子把弹药打空，所以本项必须自己把起点恢复。
            var ammoSummary = new List<string>();
            var ammoRefilled = true;
            foreach (var candidate in botPlayers)
            {
                var refilled = McsBenchmarkAmmoRefill.TryRefill(candidate, out var refillReason);
                if (!refilled)
                {
                    ammoRefilled = false;
                }

                ammoSummary.Add($"{candidate.ProfileId}：{refillReason}");
            }

            context.Check(
                "fightbranches.ammoRefill",
                "开跑前把护航弹药补满（空枪会让交战线整块退化 —— 见 `McsBenchmarkAmmoRefill`）",
                ammoRefilled,
                string.Join("；", ammoSummary));

            // —— 刷靶子（也是子场景 A 的条件） ——
            var spawnTask = McsBenchmarkEnvironment.SpawnEnemiesAsync(
                1, SpawnDistanceMin, SpawnDistanceMax);

            var spawnDeadline = Time.realtimeSinceStartup + SpawnTimeoutSeconds;
            while (!spawnTask.IsCompleted && Time.realtimeSinceStartup < spawnDeadline)
            {
                yield return null;
            }

            var enemy = McsBenchmarkCombatEnvironment.ResolveFirstEnemy();
            context.Check(
                "fightbranches.enemy",
                $"在老板周围 {SpawnDistanceMin:F0}~{SpawnDistanceMax:F0}m 内生成 1 名敌对靶子",
                enemy != null,
                enemy == null
                    ? "一名靶子都没生成出来 —— 后续子场景无法进行"
                    : $"已生成 {enemy.ProfileId}，距老板 {Vector3.Distance(enemy.Position, leadPlayer.Position):F1}m");

            if (enemy == null)
            {
                yield break;
            }

            // ==================================================================================
            // 子场景 A：可见交战
            // ==================================================================================
            // ⚠️ 每个子场景**各打一次基线**：调度器只在"每个测试项"开跑前打点，
            // 三个子场景共用一份基线的话，B/C 的"保底组"会被 A 的命中带绿（假绿）。
            McsBenchmarkBranchAssert.BeginScenario();
            ammoTrail.Add($"A={McsBenchmarkCombatEnvironment.DescribeAmmo(botPlayer)}");

            yield return McsBenchmarkCombatEnvironment.WaitForFightEngagement(botPlayer, EngageObserveSeconds);

            McsBenchmarkBranchAssert.ExpectGroups(
                context,
                "fight.engage",
                "有可见敌人时，护航必然走进「可见交战族」的某一条出口",
                new[]
                {
                    McsBenchmarkBranchAssert.Group("可见交战族", VisibleEngagementFamily),
                });

            // —— 前提：靶子必须还活着 ——
            // 靶子被打死 ⇒ `Memory.GoalEnemy` 清空 ⇒ `fightActive` 塌掉 ⇒ 交战线整块不可达。
            // 这条前提是 B/C 能不能成立的关键，所以必须单独断言（它的守卫是 `McsBenchmarkEnemyDamageCapPatch`）。
            context.Check(
                "fightbranches.enemyAlive",
                "子场景跑完后靶子仍存活（否则交战线会整个区块不可达）",
                McsBenchmarkCombatEnvironment.IsEnemyAlive(enemy),
                McsBenchmarkCombatEnvironment.IsEnemyAlive(enemy)
                    ? $"靶子 {enemy.ProfileId} 仍存活（`McsBenchmarkEnemyDamageCapPatch` 生效中）"
                    : $"靶子 {enemy.ProfileId} 已死亡 —— 交战线随 `fightActive` 一起塌掉，"
                      + "B/C/D 会退化成 Common 层的判断。检查「靶子伤害钳制」补丁是否装上");

            // ==================================================================================
            // 子场景 B：战斗 + 原地待命（关键是把敌人变成"不可见"）
            // ==================================================================================
            // 为什么要传送：`Mcs:HoldPositionCommand1/2` 在源码里分别位于"敌人不可见支"与"兜底支"——
            // 敌人一直可见的话，可见支会在到达它们之前就返回。把护航甩到**背离敌人**那一侧，
            // 敌人才会从视野里消失（同时 `fightActive` 靠 `_lastCanShootTime` 的 15s 窗口还挂着）。
            McsBenchmarkBranchAssert.BeginScenario();
            ammoTrail.Add($"B={McsBenchmarkCombatEnvironment.DescribeAmmo(botPlayer)}");

            var breakawayPosition = McsBenchmarkCombatEnvironment.TryResolveAwayFrom(
                leadPlayer.Position, enemy.Position, out var usedBreakawayDistance, out var breakawayReason);
            var teleported = breakawayPosition.HasValue && context.Teleport(botPlayer, breakawayPosition.Value);

            // 传送只是**手段**；本子场景真正要造出来的条件是"敌人真的从视野里消失"。
            // 45m 未必够（多层结构里近处也可能被墙挡住），所以判据直接读 `GoalEnemy.IsVisible`。
            var invisibilityPending = new McsBenchmarkPending();
            if (teleported)
            {
                yield return context.WaitUntil(
                    () => !McsBenchmarkCombatEnvironment.IsEnemyVisible(botPlayer),
                    McsBenchmarkCombatEnvironment.EnemyInvisibleTimeoutSeconds,
                    invisibilityPending,
                    PollInterval);
            }

            var enemyWentInvisible = teleported && invisibilityPending.Completed;

            context.Check(
                "fightbranches.breakaway",
                "把护航甩开（背离敌人那侧），让它失去对敌人的视野",
                enemyWentInvisible,
                teleported
                    ? $"落点距老板 {Vector3.Distance(botPlayer.Position, leadPlayer.Position):F1}m、"
                      + $"距敌人 {Vector3.Distance(botPlayer.Position, enemy.Position):F1}m"
                      + $"（用的候选距离 {usedBreakawayDistance:F0}m）；"
                      + $"敌人是否已不可见：{enemyWentInvisible}"
                      + (enemyWentInvisible ? string.Empty : $"（等了 {invisibilityPending.ElapsedSeconds:F1}s 仍是可见）")
                    : $"没找到可用的落点/传送失败 —— {breakawayReason ?? "未知原因"}");

            if (enemyWentInvisible)
            {
                context.CommandHoldPosition(botPlayer);
                yield return context.Wait(SettleSeconds);
                yield return context.Wait(CommandObserveSeconds);

                McsBenchmarkBranchAssert.ExpectGroups(
                    context,
                    "fight.holdcommand",
                    "战斗 +「原地待命」：待命意图被交战线接住",
                    new[]
                    {
                        McsBenchmarkBranchAssert.Group("战斗线仍在决策", FightLineAliveFamily),
                        McsBenchmarkBranchAssert.Group("待命意图被接住", HoldCommandFamily),
                    });
            }
            else
            {
                // 条件没造出来时**也要发一条**，否则报告里这条 check 直接缺席、计数读起来会误导
                //（上一局就是 4/6，而实际是 6 条里有一条压根没登记）。
                context.Check(
                    "fight.holdcommand",
                    "战斗 +「原地待命」：待命意图被交战线接住",
                    false,
                    "未执行：前置（护航失去对敌人的视野）没造出来 —— **这是场景条件问题，不是护航行为问题**，"
                    + "先修 `fightbranches.breakaway` 再看这条");
            }

            // ==================================================================================
            // 子场景 C：战斗 + 前往地点
            // ==================================================================================
            // ⚠️ 顺序有讲究：源码里 `HasIntent(ShouldGoToPoint)` 排在 `HasIntent(ShouldHoldPosition)` **之前**，
            // 所以即使 B 留下的待命意图还在，这里也会先走「前往地点」那条分支 —— 不需要先清意图。
            McsBenchmarkBranchAssert.BeginScenario();
            ammoTrail.Add($"C={McsBenchmarkCombatEnvironment.DescribeAmmo(botPlayer)}");

            var enemyAliveForC = McsBenchmarkCombatEnvironment.IsEnemyAlive(enemy);
            var goToPosition = McsBenchmarkCombatEnvironment.ResolveSidePosition(
                leadPlayer.Position, enemy.Position, GoToPointDistance);
            var goToIssued = enemyAliveForC && goToPosition.HasValue;
            if (goToIssued)
            {
                context.CommandGoToPoint(botPlayer, goToPosition.Value);
                yield return context.Wait(SettleSeconds);
                yield return context.Wait(CommandObserveSeconds);
            }

            context.Check(
                "fightbranches.gotopoint",
                "已通过生产指令层下发「前往地点」（且靶子仍存活）",
                goToIssued,
                goToIssued
                    ? $"目标点距老板 {Vector3.Distance(goToPosition.Value, leadPlayer.Position):F1}m"
                    : enemyAliveForC
                        ? "没找到可用的目标点 —— 子场景 C 的条件没造出来"
                        : "靶子已死亡 ⇒ 交战线不可达，跳过（先看 `fightbranches.enemyAlive`）");

            if (goToIssued)
            {
                McsBenchmarkBranchAssert.ExpectGroups(
                    context,
                    "fight.gotocommand",
                    "战斗 +「前往地点」：前往意图被交战线接住",
                    new[]
                    {
                        McsBenchmarkBranchAssert.Group("战斗线仍在决策", FightLineAliveFamily),
                        McsBenchmarkBranchAssert.Group("GoToPoint 意图被接住", GoToCommandFamily),
                    });
            }
            else
            {
                context.Check(
                    "fight.gotocommand",
                    "战斗 +「前往地点」：前往意图被交战线接住",
                    false,
                    "未执行：前置（靶子存活 + 目标点可用）没造出来 —— **这是场景条件问题，"
                    + "不是护航行为问题**");
            }

            // ==================================================================================
            // 子场景 D：战斗 + 受伤 + 待命（治疗族）
            // ==================================================================================
            // 为什么要单独造伤：`needHeal` 是 12 条决策出口的共同前置（`McsBrainLayer.cs:113` 的
            // `(FirstAid.Damaged && FirstAid.HaveSmth2Use) || (SurgicalKit.Damaged && SurgicalKit.HaveSmth2Use)`），
            // 而基准里的靶子挂的是"完全不还击"被动层 ⇒ 护航永远不掉血 ⇒ 那 12 条**一条都到不了**。
            // `McsBenchmarkBotPlayerHurt` 就是为这里准备的。
            //
            // 为什么放在 B/C **之后**：造伤会改变 B 的产出 —— 同一个"不可见支 + 待命意图"的位置上，
            // `needHeal` 为真时走的是 `Mcs:FightHealing4`、为假时走的是 `Mcs:HoldPositionCommand2`。
            // 先跑完 B 再打伤，两边的内容才都测得到。
            McsBenchmarkBranchAssert.BeginScenario();
            ammoTrail.Add($"D={McsBenchmarkCombatEnvironment.DescribeAmmo(botPlayer)}");

            var botOwner = botPlayer?.AIData?.BotOwner;
            var hurtApplied = McsBenchmarkBotPlayerHurt.TryHurt(botPlayer, out var hurtReason);

            var healReadyPending = new McsBenchmarkPending();
            if (hurtApplied)
            {
                yield return context.WaitUntil(
                    () => McsBenchmarkBotPlayerHurt.IsHealReady(botOwner),
                    HealReadyTimeoutSeconds,
                    healReadyPending,
                    PollInterval);
            }

            var healReady = hurtApplied && healReadyPending.Completed;
            context.Check(
                "fightbranches.hurt",
                "已给护航造出「需要治疗」的伤，且 needHeal 成立（治疗族 12 条出口的前提）",
                healReady,
                healReady
                    ? $"造伤成功（左腿），{McsBenchmarkBotPlayerHurt.DescribeHealReadiness(botOwner)}，"
                      + $"用时 {healReadyPending.ElapsedSeconds:F1}s"
                    : hurtApplied
                        ? $"造伤成功但 `needHeal` 在 {healReadyPending.ElapsedSeconds:F1}s 内没成立："
                          + McsBenchmarkBotPlayerHurt.DescribeHealReadiness(botOwner)
                          + McsBenchmarkBotPlayerHurt.DescribeHealHint(botOwner)
                        : $"造伤失败：{hurtReason}");

            // 治疗出口在"敌人不可见支"与"兜底支"里各有一条待命版本（`FightHealing1` / `FightHealing4`），
            // 所以还得保持"看不见敌人 + 有待命意图"这两个条件。
            var enemyVisibleForD = McsBenchmarkCombatEnvironment.IsEnemyVisible(botPlayer);
            var repositioned = false;
            if (healReady && enemyVisibleForD)
            {
                var awayPosition = McsBenchmarkCombatEnvironment.TryResolveAwayFrom(
                    leadPlayer.Position, enemy.Position, out _, out _);
                repositioned = awayPosition.HasValue && context.Teleport(botPlayer, awayPosition.Value);
                if (repositioned)
                {
                    var reinvisibilityPending = new McsBenchmarkPending();
                    yield return context.WaitUntil(
                        () => !McsBenchmarkCombatEnvironment.IsEnemyVisible(botPlayer),
                        McsBenchmarkCombatEnvironment.EnemyInvisibleTimeoutSeconds,
                        reinvisibilityPending,
                        PollInterval);
                }
            }

            var invisibilityForD = !McsBenchmarkCombatEnvironment.IsEnemyVisible(botPlayer);
            var healScenarioReady = healReady && invisibilityForD;
            if (healScenarioReady)
            {
                context.CommandHoldPosition(botPlayer);
                yield return context.Wait(SettleSeconds);
                yield return context.Wait(CommandObserveSeconds);

                McsBenchmarkBranchAssert.ExpectGroups(
                    context,
                    "fight.healing",
                    "战斗 + 受伤 +「原地待命」：治疗出口被交战线接住",
                    new[]
                    {
                        McsBenchmarkBranchAssert.Group("战斗线仍在决策", FightLineAliveFamily),
                        McsBenchmarkBranchAssert.Group("治疗族", HealingFamily),
                    });
            }
            else
            {
                context.Check(
                    "fight.healing",
                    "战斗 + 受伤 +「原地待命」：治疗出口被交战线接住",
                    false,
                    $"未执行：前置（needHeal 成立 + 敌人不可见）没造出来（needHeal={healReady}，"
                    + $"敌人不可见={invisibilityForD}，重新甩开={repositioned}）"
                    + " —— **这是场景条件问题，不是护航行为问题**，先修 `fightbranches.hurt` 再看这条");
            }

            // ==================================================================================
            // 全量观测（不判红）：剩下那些没被硬断言的出口到底走没走到，就是下一波的工单
            // ==================================================================================
            // 口径是**本测试项**（不是最后一个子场景）—— 见 `McsBenchmarkBranchProbe._testItemStartTime` 的注释。
            context.Check(
                "fightbranches.ammo",
                "四个子场景起点时护航的弹药状态（只记录、不判红）",
                true,
                string.Join("，", ammoTrail)
                + " —— 本项已在开跑前补满弹药（见 `fightbranches.ammoRefill`）；若某起点仍显示「没子弹」，"
                + "优先怀疑补弹没生效（锁血靶子会把弹药耗尽，`Mcs:ReloadInCover` 会随之接管出口）");

            McsBenchmarkBranchAssert.ReportObserved(
                context,
                "branch.fight.observed",
                $"交战线全部 {McsBenchmarkBranchManifest.FightReasons.Length} 条出口的点亮情况（只记录、不判红）",
                McsBenchmarkBranchManifest.FightReasons,
                NotApplicableLabels);

            // —— 收尾：把伤治好、把护航叫回老板身边、再收掉靶子 ——
            // 治伤是必须的：腿伤会让护航**跛行**，不治的话后面依赖走位的测试项会从一个带移动惩罚的状态开始。
            var restored = McsBenchmarkBotPlayerHurt.RestoreFull(botPlayer, out var restoreReason);

            foreach (var candidate in botPlayers)
            {
                McsBenchmarkCommand.Regroup(leadPlayer, candidate);
            }

            var removed = McsBenchmarkEnvironment.DespawnEnemies();
            McsBenchmarkLog.Info($"交战线分支场景收尾：已让 {botPlayers.Count} 名护航归位，"
                               + $"治疗还原={(restored ? "已调用" : $"失败（{restoreReason}）")}，"
                               + $"收掉 {removed} 名敌对靶子");
        }
    }
}
#endif
