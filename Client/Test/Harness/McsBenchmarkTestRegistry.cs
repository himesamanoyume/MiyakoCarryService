#if DEBUG
using System.Collections.Generic;
using System.Linq;
using MiyakoCarryService.Client.Test.Model;
using MiyakoCarryService.Client.Test.Tests;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 测试项注册表。测试项在注册时构造（不依赖任何战局状态），
    /// 勾选状态（首轮 / 转移）挂在实例上，由配置管理器绘制与修改。
    /// </summary>
    internal static class McsBenchmarkTestRegistry
    {
        private static readonly List<McsBenchmarkTestBase> _tests = new();
        private static bool _isRegistered;

        public static IReadOnlyList<McsBenchmarkTestBase> Tests => _tests;
        internal static bool LiveCombatSelected => _tests.Any(test => test.IsLiveCombat && test.EnabledFirstRound);

        internal static void ClearLiveSelection()
        {
            foreach (var test in _tests)
                if (test.IsLiveCombat) test.EnabledFirstRound = false;
        }

        /// <summary>注册全部内置测试项。幂等。</summary>
        public static void RegisterAll()
        {
            if (_isRegistered)
            {
                return;
            }

            _isRegistered = true;

            // —— 环境类（阶段 3 的地基是否真的搭好了） ——
            Register(new McsBenchmarkSpawnedBotPlayersTest());
            Register(new McsBenchmarkFollowsLeadPlayerTest());

            // —— P0：真玩家透明 + 拾取筛选 ——
            Register(new McsBenchmarkPlayerTransparentTest());
            Register(new McsBenchmarkLootValueTiersTest());
            Register(new McsBenchmarkLootBlockTypesTest());

            // —— 战斗：敌人生成与护航交战 ——
            // 基准战局是 `EBotAmount.NoBots`（场上没有敌人），所以本项**按需**在老板周围刷出
            // "完全不还击"的敌对方 PMC 靶子，验证：敌人生成 → 敌人无视真玩家 → 老板不主动攻击 →
            // 护航主动交战并真的打到敌人。跑完会把靶子收掉（`DespawnEnemies`），不影响后续测试项。
            Register(new McsBenchmarkCombatEngagementTest());

            // —— L2 / Wave 2：交战线**分支覆盖**（与上面那项互补，判据完全不同） ——
            // 上面那项验"敌人生成 / 无视真玩家 / 护航交战"这些**行为**；本项验"决策走了哪条出口"。
            // 它在同一批靶子上依次造三种条件（可见交战 / 战斗+待命 / 战斗+前往），
            // 对"互斥择一"的出口族做分组硬断言（组内任一条命中即该组通过），
            // 并把基准环境下造不出来的出口（BTR / 炮击 / 地雷 / 闪光 / 治疗族）单列 not-applicable。
            Register(new McsBenchmarkCombatBranchTest());

            // —— P0：跨缺口（需要人工标定锚点，未标定会明确报"未标定"） ——
            Register(new McsBenchmarkLedgeWalkOffTest());
            Register(new McsBenchmarkVaultClearanceTest());
            Register(new McsBenchmarkSpawnPassageTest());
            Register(new McsBenchmarkMapRoutesTest());
            Register(new McsBenchmarkVaultWindowTest());

            // —— P0：代理任务（合成任务路线） ——
            Register(new McsBenchmarkProxyRejectUnsupportedTest());
            Register(new McsBenchmarkProxyVisitPlaceTest());
            Register(new McsBenchmarkProxyPlaceBeaconTest());
            Register(new McsBenchmarkProxyLeaveItemTest());

            // —— P0：固定武器（运行时枚举，不需要人工标定） ——
            Register(new McsBenchmarkStationaryUseTest());

            // —— 阶段 7：转移（过境） ——
            // 目的地固定为基准地图（储备站，原地转移），**发起与收尾由 harness 负责**
            //（`McsBenchmarkMgr.TransitCoroutine` → `McsBenchmarkTransitDriver.TransitNowAndWait`），
            // 测试项只做断言、绝不自己发起。凡是勾了「转移测试」的测试项，会在每次转移之后各跑一遍
            //（次数由配置「转移次数」决定）。
            //
            //   · Transit.DestinationPatched —— 只验**前提**（过境点目的地确实被改写回基准地图），
            //     纯逻辑、零世界副作用；首轮与转移相位都可勾（每局开局 `InitTransitPoints` 都会重跑补丁）。
            //   · Transit.FollowBotPlayers  —— **端到端**：过境真的发起 / 真的结束本局 / 下一局仍是基准地图
            //     （R1 判点）/ 护航在新局重新生成并跟随老板。**只勾「转移测试」**（首轮没有过境可断言）。
            Register(new McsBenchmarkTransitDestinationPatchedTest());
            Register(new McsBenchmarkTransitFollowBotPlayersTest());
            Register(new McsBenchmarkLiveCombatTest());
        }

        public static void Register(McsBenchmarkTestBase test)
        {
            if (test == null || _tests.Any(existing => existing.Id == test.Id))
            {
                return;
            }

            _tests.Add(test);
        }

        public static bool AnyEnabled(EMcsBenchmarkPhase phase)
        {
            return _tests.Any(test => test.IsEnabledIn(phase));
        }

        public static List<McsBenchmarkTestBase> EnabledIn(EMcsBenchmarkPhase phase)
        {
            return _tests.Where(test => test.IsEnabledIn(phase)).ToList();
        }
    }
}
#endif
