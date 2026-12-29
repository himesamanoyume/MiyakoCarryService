#if DEBUG
using System.Collections.Generic;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准会话的**跨战局**状态。
    ///
    /// 为什么必须单独抽出来：阶段 7 的过境会把当前战局整个结束掉、再开一局新的
    ///（储备站原地过境，目的地被 <c>McsBenchmarkTransitPatch</c> 改写回储备站）。
    /// 两局是两次战局加载、`GameWorld` 与战局内的对象全部换新，
    /// 所以"会话还在不在""结果攒到哪儿了""这一局是不是过境接续进来的"必须放在静态字段里，
    /// 否则过境一过，第一局的测试结果就跟着一起没了。
    ///
    /// `McsBenchmarkMgr.IsBenchmarkRaid` 直接读这里的 <see cref="IsSessionActive"/> ——
    /// 这样在两局之间的加载窗口里它也是 true，
    /// `SuppressProductionBotPlayerSpawn` / `McsBenchmarkTransitPatch` 等接缝才不会在第二局开局时漏掉。
    /// </summary>
    internal static class McsBenchmarkRunState
    {
        /// <summary>会话是否活跃（跨战局保持；等价于"当前处在基准战局"）。</summary>
        public static bool IsSessionActive;

        /// <summary>是否已经请求过境、正在等"过境后的那一局"接续。</summary>
        public static bool IsAwaitingTransferRaid;

        /// <summary>本次过境的目的地字符串（写进日志与报告）。</summary>
        public static string PendingTransferLocation = string.Empty;

        /// <summary>本局是不是"由基准过境接续进来的"（转移相位的测试项靠它确认链路真的走通了）。</summary>
        public static bool ArrivedByBenchmarkTransit;

        /// <summary>本次会话配置的转移次数（1~5，来自配置项「转移次数」）。</summary>
        public static int TransferTarget;

        /// <summary>已经完成了几次转移（每次"过境 + 跑完那一轮的转移测试"算一次）。</summary>
        public static int CompletedTransfers;

        /// <summary>
        /// "本局是基准战局，结算时必须自动跳过结算界面回主菜单" —— **故意不被 <see cref="EndSession"/> 清掉**。
        ///
        /// ⚠️ 为什么必须活过会话：`McsBenchmarkMgr.ExfilCoroutine` 是
        /// `yield return ExfilNow(); FinishRun();`，而 `FinishRun()` 会调 `EndSession()` 把
        /// <see cref="IsSessionActive"/> 置 false —— **结算界面出现得比它更晚**
        ///（战局 `Stop` → `LocalRaidEnded` → `TarkovApplication.OnGameEnd` → `ShowSessionResult`）。
        /// 所以"会话还在不在"这个判据在那个时刻必然已经失效。
        ///
        /// 为什么过境不会把它漏掉：过境走 `ExitStatus.Transit`，`OnGameEnd` 里那条分支
        /// **直接 `ComebackToMainMenu()`、根本不显示结算界面**，于是这个标记会一路留到
        /// "过境后的那一局"，直到那一局真正撤离、结算界面出现时被消费。
        /// </summary>
        public static bool AutoReturnToMainMenuArmed;

        /// <summary>开一次全新会话时武装（只有首轮这么走；转移相位要保留它）。</summary>
        public static void ArmAutoReturnToMainMenu()
        {
            AutoReturnToMainMenuArmed = true;
        }

        /// <summary>
        /// 结算界面补丁消费它：武装着就解除并返回 true（**一次性**，避免误伤之后的普通战局）。
        /// </summary>
        public static bool TryConsumeAutoReturnToMainMenu()
        {
            if (!AutoReturnToMainMenuArmed)
            {
                return false;
            }

            AutoReturnToMainMenuArmed = false;
            return true;
        }

        /// <summary>显式解除（「停止并重置」这类明确的用户收尾）。</summary>
        public static void DisarmAutoReturnToMainMenu()
        {
            AutoReturnToMainMenuArmed = false;
        }

        /// <summary>
        /// 上一次过境是否**真的发起**了（`TransitPoint.method_7` 之后 `alreadyTransits` 里留下了 profile）。
        ///
        /// 为什么必须放在静态字段里：过境会把这一局整个结束、再开一局新的 ——
        /// "发起了没有"发生在**旧局**，而断言"到达了没有"的测试项跑在**新局**，
        /// 中间 `GameWorld` 与所有战局内对象全部换新。
        /// </summary>
        public static bool LastTransitInitiated;

        /// <summary>
        /// 上一次过境是否**真的把战局结束掉**了（`GameLoop.IsVaildGameWorld` 由 true 变 false）。
        ///
        /// 为什么要单列：`method_7` 只改 `transitionStatus`、**它自己不会结束战局**
        ///（实测发起后 13.4 秒战局仍在跑），所以"发起了"与"结束了"是两件事，必须分开断言。
        /// </summary>
        public static bool LastRaidEndedByTransit;

        /// <summary>上一次过境用的过境点 id（写进报告与日志）。</summary>
        public static string LastTransitPointId = string.Empty;

        /// <summary>上一次过境的目的地（应为基准地图）。</summary>
        public static string LastTransitDestination = string.Empty;

        // ============================================================================================
        // 过境的「护航死亡过滤」探针（2026-10-07 加）
        //
        // 为什么需要：产线的护航转移逻辑挂在 `TransitPointPatch1`（`method_7` 的 Prefix）上，而它只认
        // `McsMgr.IsMcsLeadPlayer(playerId)` + `GetAllMcsSquadMembersByMcsLeadId(playerId)` —— 基准里
        // 护航登记在**假老板**名下、而转移用的 id 是**真玩家**，那条 Prefix 于是一个都不加：
        // 转移队列（也就是过境界面左侧列表的数据源）永远是空的，护航在下一局被整批重生、**无视死亡**。
        // 现在转移前会把护航**临时登记到真玩家名下**、并打死其中一名，这几项就是"过滤到底有没有生效"的证据。
        // ============================================================================================

        /// <summary>转移发起前，本局护航总数（不含老板）。</summary>
        public static int TransitBotPlayerTotal;

        /// <summary>转移发起前，**活着**的护航数。</summary>
        public static int TransitBotPlayerAlive;

        /// <summary>被基准打死的那名护航（空串 = 本次没杀，例如存活不足 2 名）。</summary>
        public static string TransitKilledBotPlayerId = string.Empty;

        /// <summary>转移前把护航临时登记到了哪个老板名下（应为真玩家的 ProfileId）。</summary>
        public static string TransitReattachedLeadId = string.Empty;

        /// <summary>转移发起后、战局结束前抓到的转移队列成员（`McsMgr.McsTransitBotPlayers[真玩家]` 的键）。</summary>
        public static readonly List<string> TransitQueueIds = new();

        /// <summary>被杀的那名是否被产线登记进了死亡名单（`McsMgr.McsBotPlayerDead`）。</summary>
        public static bool TransitDeadMarked;

        /// <summary>
        /// 下一局应当**少生成**几名护航 —— 产线"死亡护航不重生"（`GameLoop.cs:571` 按
        /// `IsMcsBotPlayerDead` 跳过）在基准里的等价物。基准的重生是自建的
        /// （`McsBenchmarkEnvironment.SpawnTestUnitsAsync`，每次都是全新档案、全新 ProfileId，
        /// 复用不了产线那条"按档案重生并跳过死亡者"的路径），所以这里用**同一份死亡名单**决定少生成几名。
        /// 会话级累计，`BeginFreshSession` 清。
        /// </summary>
        public static int FilteredBotPlayerCount;

        /// <summary>每次**发起过境之前**清一次，保证读到的只反映这一次。</summary>
        public static void ResetTransitProbes()
        {
            LastTransitInitiated = false;
            LastRaidEndedByTransit = false;
            LastTransitPointId = string.Empty;
            LastTransitDestination = string.Empty;

            TransitBotPlayerTotal = 0;
            TransitBotPlayerAlive = 0;
            TransitKilledBotPlayerId = string.Empty;
            TransitReattachedLeadId = string.Empty;
            TransitQueueIds.Clear();
            TransitDeadMarked = false;
        }

        /// <summary>
        /// 本次会话累计的测试结果。**跨战局累积**：首轮相位的在过境前加进来，
        /// 转移相位的在过境后的那一局加进来，最后一次性写一份报告（两个相位都在同一份里）。
        /// </summary>
        public static readonly List<McsBenchmarkTestResult> Results = new();

        /// <summary>开一次全新会话：清空并置位。</summary>
        public static void BeginFreshSession()
        {
            Results.Clear();
            IsAwaitingTransferRaid = false;
            ArrivedByBenchmarkTransit = false;
            PendingTransferLocation = string.Empty;
            TransferTarget = 0;
            CompletedTransfers = 0;
            FilteredBotPlayerCount = 0;
            IsSessionActive = true;

            // 这一局的收尾要自动跳过结算界面回主菜单（见字段注释：它必须活过 EndSession）
            ArmAutoReturnToMainMenu();
        }

        /// <summary>会话结束（撤离收尾 / 手动重置）。</summary>
        public static void EndSession()
        {
            IsSessionActive = false;
            IsAwaitingTransferRaid = false;
            ArrivedByBenchmarkTransit = false;
            PendingTransferLocation = string.Empty;
            TransferTarget = 0;
            CompletedTransfers = 0;
        }
    }
}
#endif
