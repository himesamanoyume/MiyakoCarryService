#if DEBUG
using System;
using System.Collections.Generic;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// ① 决策层（`McsBrainLayer.GetNextAction`）的**分支全集**。
    ///
    /// 为什么这份清单是"手写常量"而不是运行时枚举：决策层的每条 `return` 都带一条**唯一的 reason 串**
    ///（2026-10-08 已把全部重复名加数字后缀唯一化），所以"分母"就是这些 reason；
    /// 运行时只需要拿 `McsBenchmarkObservation.UsedReasons` 与它对账，就能得出"哪些决策分支从未被走到"。
    ///
    /// 记法：`McsBrainLayer.GetNextAction` try 块里的全部唯一 reason（catch 里的 `Mcs:Exception` 按定义不计），
    /// 另外 3 条 `Mcs:GoToBtr` / `Mcs:BtrStay` / `Mcs:LeaveBtr` 由 `McsBaseLayer.TryGetBtrFollowAction` 产出、
    /// 经 `return btrAction` 间接返回，也是决策层出口，一并计入。
    ///
    /// ⚠️ 生产源码里改/加 reason 之后，这份清单要同步更新，否则"从未触发"列表会失真。
    /// </summary>
    internal static class McsBenchmarkBranchManifest
    {
        /// <summary>决策层的全部出口 reason。</summary>
        public static readonly string[] DecisionReasons =
        {
            "Mcs:Flashed",
            "Mcs:TurnAwayLight",
            "Mcs:RunAwayArtillery",
            "Mcs:RunAwayGrenade",
            "Mcs:RunAwayBTR",
            "Mcs:PeaceSmoke",
            "Mcs:DeactivateMine",
            "Mcs:LeadPosNull",
            "Mcs:LeadPlayerNull",
            "Mcs:HoldPositionForProxyAction",
            "Mcs:LootCommand",
            "Mcs:HealWhileProxy",
            "Mcs:GoToExcuteProxyAction",
            "Mcs:HealWhileEscort1",
            "Mcs:EscortToBtr",
            "Mcs:HealWhileEscort2",
            "Mcs:EscortToPoint",
            "Mcs:StationaryHealing",
            "Mcs:GoToStationaryPos1",
            "Mcs:GoToStationaryPos2",
            "Mcs:UseStationaryWeapon",
            "Mcs:ScanSector",
            "Mcs:FightNoEnemy",
            "Mcs:ReactToHit",
            "Mcs:ShiftCover",
            "Mcs:CoverPeak",
            "Mcs:MeleeAttack",
            "Mcs:SmokeGrenad",
            "Mcs:DogFight",
            "Mcs:AttackMovingClose",
            "Mcs:SuppressedSeekCover",
            "Mcs:SeekCover",
            "Mcs:AttackMoving",
            "Mcs:StandAndShoot",
            "Mcs:RushEnemyNear",
            "Mcs:SuppressFire",
            "Mcs:RushEnemy1",
            "Mcs:GoToPointCommand1",
            "Mcs:GoToLootTargetPosNotFound1",
            "Mcs:FightHealing1",
            "Mcs:HoldPositionCommand1",
            "Mcs:FightHealing2",
            "Mcs:TooClose1",
            "Mcs:TooFar1",
            "Mcs:Partoling1",
            "Mcs:FightHealing3",
            "Mcs:MonitorBlockedLine",
            "Mcs:TurnCover",
            "Mcs:MoveOutFriend",
            "Mcs:FlankForClearShot",
            "Mcs:BlindFireBlockedLine",
            "Mcs:ReloadInCover",
            "Mcs:RushEnemy2",
            "Mcs:GoToPointCommand2",
            "Mcs:GoToLootTargetPosNotFound2",
            "Mcs:FightHealing4",
            "Mcs:HoldPositionCommand2",
            "Mcs:FightHealing5",
            "Mcs:TooClose2",
            "Mcs:TooFar2",
            "Mcs:Partoling2",
            "Mcs:FightHealing6",
            "Mcs:GotoExit",
            "Mcs:ClearAreaDone1",
            "Mcs:ClearAreaLookAround",
            "Mcs:ClearAreaDone2",
            "Mcs:ClearAreaGoToPoint",
            "Mcs:DropTargetLootCommand",
            "Mcs:GoToPointCommand3",
            "Mcs:CommonHealing1",
            "Mcs:HoldPositionCommand3",
            "Mcs:UseStim",
            "Mcs:CommonHealing2",
            "Mcs:GoToLootTarget",
            "Mcs:WoundedCover",
            "Mcs:WoundedHold",
            "Mcs:TooClose3",
            "Mcs:TooFar3",
            "Mcs:Partoling3",
            "Mcs:Default",

            // —— 由 `McsBaseLayer.TryGetBtrFollowAction` 间接返回的三条（不在 GetNextAction 的字面量里） ——
            "Mcs:GoToBtr",
            "Mcs:BtrStay",
            "Mcs:LeaveBtr",
        };

        private static readonly HashSet<string> DecisionReasonSet = new(DecisionReasons);

        // ============================================================================================
        // 按 region 分组 —— 给测试项的"本项账本"提供现成的候选集
        // ============================================================================================
        //
        // 分组口径**不是手工分类**：它由 `McsBrainLayer.GetNextAction` 源码里的 `#region` 边界机械解析得出
        // 各组唯一 reason 的并集应与 `DecisionReasons` 完全对齐。
        //
        // 用途：每个测试项声明"我这一项会走哪一块"，然后用 `ReportObserved` 把这组的候选摊进报告。
        // **只记录、不判红** —— 它的产出是下一轮做硬断言的工单，不是失败点。
        // 漏写某个 reason 由 `CollectUnassignedReasons()` 在安装时兜底（见 `McsBenchmarkBootstrap`）。

        /// <summary>AvoidDanger 层（7 条）。全部依赖引擎侧的危险源状态，基准里造不出来。</summary>
        public static readonly string[] AvoidDangerReasons =
        {
            "Mcs:Flashed",
            "Mcs:TurnAwayLight",
            "Mcs:RunAwayArtillery",
            "Mcs:RunAwayGrenade",
            "Mcs:RunAwayBTR",
            "Mcs:PeaceSmoke",
            "Mcs:DeactivateMine",
        };

        /// <summary>顶部守卫与兜底（3 条）：`GetNextAction` 最前面的两条"取不到老板"守卫 + 最后的 `Default`。</summary>
        public static readonly string[] GuardAndFallbackReasons =
        {
            "Mcs:LeadPosNull",
            "Mcs:LeadPlayerNull",
            "Mcs:Default",
        };

        /// <summary>代理层（4 条）：需要 `ShouldQuestProxyAction` 等代理意图。</summary>
        public static readonly string[] ProxyReasons =
        {
            "Mcs:LootCommand",
            "Mcs:HoldPositionForProxyAction",
            "Mcs:HealWhileProxy",
            "Mcs:GoToExcuteProxyAction",
        };

        /// <summary>护送层（4 条）：需要 `ShouldEscort` / `ShouldEscortToBtr` 意图。</summary>
        public static readonly string[] EscortReasons =
        {
            "Mcs:HealWhileEscort1",
            "Mcs:EscortToBtr",
            "Mcs:HealWhileEscort2",
            "Mcs:EscortToPoint",
        };

        /// <summary>固定武器层（5 条）：需要 `ShouldUseStationaryWeapon` 意图。</summary>
        public static readonly string[] StationaryReasons =
        {
            "Mcs:StationaryHealing",
            "Mcs:GoToStationaryPos1",
            "Mcs:GoToStationaryPos2",
            "Mcs:UseStationaryWeapon",
            "Mcs:ScanSector",
        };

        /// <summary>交战线：需要 `fightActive`。</summary>
        public static readonly string[] FightReasons =
        {
            "Mcs:FightNoEnemy", "Mcs:ReactToHit", "Mcs:ShiftCover", "Mcs:CoverPeak", "Mcs:MeleeAttack", "Mcs:SmokeGrenad",
            "Mcs:DogFight", "Mcs:AttackMovingClose", "Mcs:SuppressedSeekCover", "Mcs:SeekCover",
            "Mcs:AttackMoving", "Mcs:StandAndShoot", "Mcs:RushEnemyNear", "Mcs:SuppressFire",
            "Mcs:RushEnemy1", "Mcs:RushEnemy2",
            "Mcs:GoToPointCommand1", "Mcs:GoToPointCommand2",
            "Mcs:GoToLootTargetPosNotFound1", "Mcs:GoToLootTargetPosNotFound2",
            "Mcs:FightHealing1", "Mcs:FightHealing2", "Mcs:FightHealing3",
            "Mcs:FightHealing4", "Mcs:FightHealing5", "Mcs:FightHealing6",
            "Mcs:HoldPositionCommand1", "Mcs:HoldPositionCommand2",
            "Mcs:MonitorBlockedLine", "Mcs:TurnCover", "Mcs:MoveOutFriend", "Mcs:FlankForClearShot", "Mcs:BlindFireBlockedLine",
            "Mcs:ReloadInCover",
            "Mcs:TooClose1", "Mcs:TooFar1", "Mcs:Partoling1",
            "Mcs:TooClose2", "Mcs:TooFar2", "Mcs:Partoling2",
        };

        /// <summary>撤离层（1 条）。</summary>
        public static readonly string[] ExfilReasons =
        {
            "Mcs:GotoExit",
        };

        /// <summary>清区层（4 条）。</summary>
        public static readonly string[] ClearAreaReasons =
        {
            "Mcs:ClearAreaDone1",
            "Mcs:ClearAreaLookAround",
            "Mcs:ClearAreaDone2",
            "Mcs:ClearAreaGoToPoint",
        };

        /// <summary>通用层（12 条）：指令、拾取、用药、距离/巡逻——绝大多数测试项都会走到这一块。</summary>
        public static readonly string[] CommonReasons =
        {
            "Mcs:DropTargetLootCommand",
            "Mcs:GoToPointCommand3",
            "Mcs:CommonHealing1",
            "Mcs:HoldPositionCommand3",
            "Mcs:UseStim",
            "Mcs:CommonHealing2",
            "Mcs:GoToLootTarget",
            "Mcs:WoundedCover",
            "Mcs:WoundedHold",
            "Mcs:TooClose3",
            "Mcs:TooFar3",
            "Mcs:Partoling3",
        };

        /// <summary>
        /// BTR 跟随（3 条）：由 `McsBaseLayer.TryGetBtrFollowAction` 产出、经 `return btrAction` **间接返回**，
        /// 不在 `GetNextAction` 的 reason 字面量里。基准战局无 BTR 实体 ⇒ 恒不可达。
        /// </summary>
        public static readonly string[] BtrReasons =
        {
            "Mcs:GoToBtr",
            "Mcs:BtrStay",
            "Mcs:LeaveBtr",
        };

        /// <summary>全部 region 分组（归口检查用）。</summary>
        public static IEnumerable<string[]> AllRegionGroups
        {
            get
            {
                yield return AvoidDangerReasons;
                yield return GuardAndFallbackReasons;
                yield return ProxyReasons;
                yield return EscortReasons;
                yield return StationaryReasons;
                yield return FightReasons;
                yield return ExfilReasons;
                yield return ClearAreaReasons;
                yield return CommonReasons;
                yield return BtrReasons;
            }
        }

        /// <summary>
        /// `DecisionReasons` 里**没有任何 region 认领**的那些。
        ///
        /// 为什么要有它：region 分组是"给测试项选候选集"用的，漏掉一条就等于那条出口**永远不会出现在
        /// 任何账本里** —— 表现为"Wave 2 的工单里看不见它"，而这比报红更难发现。
        /// 安装时由 `McsBenchmarkBootstrap` 打一条日志兜底（非空就打 Warning）。
        /// </summary>
        public static List<string> CollectUnassignedReasons()
        {
            var assigned = new HashSet<string>();
            foreach (var group in AllRegionGroups)
            {
                foreach (var reason in group)
                {
                    assigned.Add(reason);
                }
            }

            var result = new List<string>();
            foreach (var reason in DecisionReasons)
            {
                if (!assigned.Contains(reason))
                {
                    result.Add(reason);
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        /// <summary>
        /// 这条 label 是不是**① 决策层**的出口（即 `Mcs:` 系列的 reason）。
        ///
        /// 为什么必须能判：① 的覆盖走 `McsBenchmarkObservation.UsedReasons`，
        /// ②③ 走 `McsBenchmarkBranchProbe` 的探针登记表 —— **两条完全独立的数据源**。
        /// 断言助手必须按 label 路由到正确的那个，否则会把 `Mcs:` 开头的 label 一律误报成"未登记"。
        /// </summary>
        public static bool Contains(string reason)
        {
            return reason != null && DecisionReasonSet.Contains(reason);
        }

        /// <summary>
        /// 全部三层分母的**指纹**：① 的 DecisionReasons + ②③ 探针登记到的全部 label。
        ///
        /// 为什么要它：②③ 的 label 形如 `XxxLogic.Update#3`，序号是**按 IL 顺序**给的 ——
        /// 生产源码里在某个 `return` 前面插几行，后面所有 `#N` 就整体漂移。
        /// 报告里不带指纹的话，"这次的 12/193" 和 "上次的 13/193" 会被误当成同一把尺子。
        /// 指纹一变，就该在报告里标注"分母已变，历史覆盖率不可比"。
        /// </summary>
        public static string ComputeUniverseFingerprint()
        {
            var labels = new List<string>(DecisionReasons);
            labels.AddRange(McsBenchmarkBranchProbe.CollectAllLabels());
            labels.Sort(StringComparer.Ordinal);
            return ComputeFingerprint(labels);
        }

        /// <summary>
        /// 稳定指纹（FNV-1a 32 位，十六进制小写）。
        ///
        /// 不用 `string.GetHashCode()` / `HashSet` 的默认哈希：.NET 里字符串哈希**每进程随机化**，
        /// 同一个分母在不同局里会算出不同的值，跨局比对直接失效。
        /// </summary>
        public static string ComputeFingerprint(IEnumerable<string> labels)
        {
            unchecked
            {
                var hash = 2166136261u;
                foreach (var label in labels)
                {
                    if (label == null)
                    {
                        continue;
                    }

                    foreach (var ch in label)
                    {
                        hash ^= ch;
                        hash *= 16777619u;
                    }

                    // 用换行当分隔符，避免 ["ab","c"] 和 ["a","bc"] 撞同一个哈希
                    hash ^= '\n';
                    hash *= 16777619u;
                }

                return hash.ToString("x8");
            }
        }
    }
}
#endif
