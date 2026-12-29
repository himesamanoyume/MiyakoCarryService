#if DEBUG
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using MiyakoCarryService.Client.Events;
using MiyakoCarryService.Client.Extensibility;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Test.Config;
using MiyakoCarryService.Client.Test.Harness.Patches;
using MiyakoCarryService.Client.Utils;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试的装配入口。
    ///
    /// 用 [ModuleInitializer] 在程序集加载时订阅 McsSubsystemBootstrap，这样生产代码不需要引用
    /// 任何基准测试类型（Release 构建会通过 csproj 的 Compile Remove 把整个 Test 目录剔除）。
    /// </summary>
    internal static class McsBenchmarkBootstrap
    {
        private static McsBrainActionAnchorPatch _brainActionAnchorPatch;
        private static RaidTimerFreezePatch _raidTimerFreezePatch;
        private static MainPlayerTransparentPatch _mainPlayerTransparentPatch;
        private static bool _isInstalled;

        [ModuleInitializer]
        internal static void RegisterModule()
        {
            McsSubsystemBootstrap.OnClientStarted += Install;
        }

        private static void Install()
        {
            if (_isInstalled)
            {
                return;
            }

            _isInstalled = true;

            // ⭐ 先自清，再装。必须这个顺序：
            // 基准的补丁是**手工 `new X().Enable()`** 启用的，不在 ScriptEngine 的重载清理名单里
            // （实测日志：`Disabled patch Mcs*` 0 命中、`Enabled patch McsBenchmark*` 每轮都在），
            // 而 `ModulePatch` 的 Harmony Id 就是类名 ⇒ 直接重启用只顶得掉"同一个目标方法"上的旧补丁，
            // 挂在我们自己类型（旧 `McsBrainLayer` / `NavBridge` / `McsBotBaseLogic`）上的那份会一直留着，
            // 而旧层/旧管理器仍在被 tick ⇒ 旧补丁照跑、往旧程序集那些**再也清不掉**的静态表里写。
            // 详见 `McsBenchmarkReloadCleaner` 的类注释（含取证）。
            var reloadCleanupSummary = McsBenchmarkReloadCleaner.CleanBeforeInstall();
            if (!string.IsNullOrEmpty(reloadCleanupSummary))
            {
                McsBenchmarkLog.Info(reloadCleanupSummary);
            }

            // ⚠️ **先注册测试项与配置，再装补丁**（2026-10-07 调整顺序）：
            // 下面"AI 链路诊断补丁组"要不要装，取决于配置项 `输出 AI 链路诊断`；
            // 若把 `Register()` 留在最后，这里读到的永远是 null（= 默认值），开关就形同虚设。
            McsBenchmarkTestRegistry.RegisterAll();
            McsBenchmarkConfig.Register();

            _brainActionAnchorPatch = new McsBrainActionAnchorPatch();
            _brainActionAnchorPatch.Enable();

            _raidTimerFreezePatch = new RaidTimerFreezePatch();
            _raidTimerFreezePatch.Enable();

            // 真玩家对全部测试 AI 透明：基准战局内任何 bot 都无法把主角色登记为敌人
            _mainPlayerTransparentPatch = new MainPlayerTransparentPatch();
            _mainPlayerTransparentPatch.Enable();

            // —— AI 链路诊断补丁组（**默认不装**，见 `McsBenchmarkConfig.OutputAiChainDiagnostics`）——
            //
            // 这 13 个补丁的作用只有一个：把 `移动观测` / `链路计数` 的计数器填出来，
            // 用来回答"AI 决策链到底跑没跑、哪一环停了"。它们**不参与任何断言**，
            // 而代价是启动时要连续 apply 13 次 ILHook —— 2026-10-07 实测：
            // **脚本重载之后**这条连装链路会在 `NavGapExecutor.BlacklistVault` 那一步
            // 让 Mono 在 `MonoMod…Detour.Apply → RuntimeMethodHandle.GetFunctionPointer` 处**原生崩溃**
            //（两次日志逐字相同，见 SKILL §4.40）。所以默认关，要排查链路时再在 CM 里打开。
            if (McsBenchmarkConfig.OutputAiChainDiagnostics)
            {
                EnableDiagnosticPatch(new McsBenchmarkBotOwnerUpdateManualPatch(), "BotOwner.UpdateManual");
                EnableDiagnosticPatch(new McsBenchmarkBotOwnerCalcGoalPatch(), "BotOwner.CalcGoal");
                EnableDiagnosticPatch(new McsBenchmarkBotOwnerSetPosePatch(), "BotOwner.SetPose");
                EnableDiagnosticPatch(new McsBenchmarkBotOwnerSetTargetMoveSpeedPatch(), "BotOwner.SetTargetMoveSpeed");
                EnableDiagnosticPatch(new McsBenchmarkBotOwnerActivatePatch(), "BotOwner.method_10");
                EnableDiagnosticPatch(new McsBenchmarkBotMoverManualUpdatePatch(), "BotMover.ManualUpdate");
                EnableDiagnosticPatch(new McsBenchmarkBotMoverManualFixedUpdatePatch(), "BotMover.ManualFixedUpdate");
                EnableDiagnosticPatch(new McsBenchmarkBotMoverPoseInterpolatePatch(), "BotMover.method_18");
                EnableDiagnosticPatch(new McsBenchmarkBotMoverSpeedInterpolatePatch(), "BotMover.method_19");
                EnableDiagnosticPatch(new McsBenchmarkPatrollingDataUpdatePatch(), "PatrollingData.ManualUpdate");
                EnableDiagnosticPatch(new McsBenchmarkBotPlayerFollowDataUpdatePatch(), "BotPlayerFollowData.UpdateFromNode");
                EnableDiagnosticPatch(new McsBenchmarkCharacterMovementSpeedPatch(), "MovementContext.SetCharacterMovementSpeed");
                EnableDiagnosticPatch(new McsBenchmarkAiCoreControllerUpdatePatch(), "AICoreController.Update");

                McsBenchmarkLog.Info("AI 链路诊断补丁组已启用（13 个：BotOwner / BotMover / PatrollingData / "
                                   + "FollowData / CharacterMovementSpeed / AICoreController）—— "
                                   + "对应的 `移动观测` / `链路计数` 才有意义");
            }
            else
            {
                McsBenchmarkLog.Info("AI 链路诊断补丁组未启用（配置项「输出 AI 链路诊断」为关）—— "
                                   + "`移动观测` / `链路计数` 不会有数据；要排查链路问题请在 CM 里打开后重载脚本");
            }

            // —— 下面这些是**测试断言依赖**的补丁，无条件装（不要挪进上面的开关）——

            // 跨缺口（走下沿 / 翻越）的事件源 —— 只看位移分不出"翻过去"和"绕过去"
            EnableDiagnosticPatch(new McsBenchmarkNavGapBeginPatch(), "NavGapExecutor.Begin");

            // 靶子伤害钳制：把打在基准靶子身上的单发伤害压到 1 点。
            // 不加的话靶子会在生成后一两秒内被护航打死 ⇒ `Memory.GoalEnemy` 清空 ⇒ `fightActive` 塌掉
            // ⇒ 交战线 37 条出口**整块不可达**（2026-10-08 实测：一局只点亮了 `Mcs:DogFight` 一条）。
            // 收尾 `DespawnEnemies` 会临时豁免（`McsBenchmarkEnemyHealthLock.BeginDespawnExemption`）。
            EnableDiagnosticPatch(new McsBenchmarkEnemyDamageCapPatch(), "ActiveHealthController.ApplyDamage（靶子伤害钳制）");

            // 「为什么不翻」的诊断：把跨缺口规划的每一道闸门摊开
            EnableDiagnosticPatch(new McsBenchmarkNavPlanPatch(), "NavBridge.TryPlanStepDown");

            // 阶段 7：过境目的地强制改写回基准地图（储备站），否则过境一次就跑到别的地图、锚点全废
            EnableDiagnosticPatch(new McsBenchmarkTransitPatch(), "TransitController.InitTransitPoints");

            // 战利品诊断：把「这件战利品为什么没进背包」按物品 id 记下来（只采集、不改行为）。
            // `HandleLootAction` 的返回值区分了"判定失败（多半没空间）"与"已发起事务"，
            // 是 `loot.picked` 报红时唯一能给出确切原因的地方（见 `McsBenchmarkLootOutcome`）。
            EnableDiagnosticPatch(new McsBenchmarkLootActionPatch(), "McsBotBaseLogic.HandleLootAction");

            // 基准战局收尾：跳过结算界面自动回主菜单（撤离 / 过境 / 手动 F8 任一收尾都生效）
            EnableDiagnosticPatch(new McsBenchmarkSessionResultExitStatusPatch(), "SessionResultExitStatus.Show");

            // —— 覆盖率（L1）——
            // ① 决策层**不需要**额外补丁：`McsBrainLayer.GetNextAction` 的每条 return 现在都带唯一 reason 串，
            //    `McsBrainActionAnchorPatch` 的 Postfix 已经能精确区分（分母见 `McsBenchmarkBranchManifest`）。
            // ②③ 动作层 / 收尾层没有任何字符串可对 ⇒ 走分支探针（transpiler 逐 ret 打点）。
            if (McsBenchmarkConfig.BranchCoverageEnabled)
            {
                // 逐 ret 打点：收集靶子方法后由 `McsBenchmarkMgr.Update` 每帧推进一批。
                // "返回的 action 真的被执行"不再单独挂观测补丁 —— ② 的某个 `Update` 分支被点亮
                // 就等价于"这个 action 真跑了一帧"，报告里由 `CollectHitTypeNames` 反推（见报告 `executedLogics`）。
                // （原先那版挂在 `CustomLogicWrapper.UpdateNodeByMain` 上，2026-10-08 实测 HarmonyX 报警：
                //   该类型在本版 BigBrain 里并没有 override 它，我们挂到基类声明上 ⇒ 永远不触发。）
                McsBenchmarkBranchAnchorPatch.BeginInstall();
            }
            else
            {
                McsBenchmarkLog.Info("分支覆盖探针未启用（配置项「分支覆盖采集」为关）—— "
                                   + "报告的 coverage.branches 里 ②③ 两层不会有数据；① 决策层不受影响");
            }

            McsSubsystemBootstrap.SuppressProductionBotPlayerSpawn = IsBenchmarkRaid;

            // 基准战局里压掉护航的「应急补给拾取」：那个分支在 EnableLooting 判断之前，
            // 护航缺弹匣/缺药就会自己跑出去捡，实测能把跟随 / 跨缺口 / 代理类测试全搅乱。
            // 只在基准战局 + 开关打开时生效，产线（含 Debug 构建的普通战局）不受影响。
            McsSubsystemBootstrap.SuppressEmergencyLootNeed = _ =>
                IsBenchmarkRaid() && McsBenchmarkConfig.SuppressEmergencyLooting && !McsBenchmarkEnvironment.LiveCombat;

            // 基准战局的老板是**假 AI 老板**，护航的 squad 挂在它名下，
            // `SubtitlesMgr` 按"真玩家 == 老板"判定会把护航认成"对端玩家的"，
            // 字幕于是走 Fika 通知发出去、单机没人接 → 字幕整条丢失。
            // 这里只对"本局基准生成的护航"接管辖权，其余（真实联机对端的护航）返回 null 沿用产线判定。
            McsSubsystemBootstrap.ResolveLocalMcsBotPlayerOwnership = (myPlayerId, mcsBotPlayerId) =>
                McsBenchmarkEnvironment.IsSpawnedBotPlayer(mcsBotPlayerId) ? true : (bool?)null;

            // 假老板取代了真玩家的位置，"本机老板"也要跟着换 —— 否则
            // `McsMgr.IsMcsMemberPlayer` 认不出护航是本机的：代理完成会走
            // `FikaInstalled && !isMySquadMember` 分支，把任务完成发包给不存在的对端，
            // `ShouldHoldPosition` 于是永不释放（实测 hold 58s，代理三项全挂）。
            // 非基准战局返回 null，产线判定不变。
            McsSubsystemBootstrap.ResolveLocalLeadPlayer = () =>
                IsBenchmarkRaid() ? McsBenchmarkEnvironment.ResolveLeadPlayer() : null;

            // 只放行测试布置，开始行走后保持生产保护并记录实际落地和传送。
            McsSubsystemBootstrap.SuppressHopTeleportGuard = () => McsBenchmarkPlacement.IsPlacing;
            McsSubsystemBootstrap.OnNavLanded = McsBenchmarkObservation.RecordLanding;
            McsSubsystemBootstrap.OnNavTeleport = McsBenchmarkObservation.RecordTeleport;
            McsSubsystemBootstrap.OnRouteReview = McsBenchmarkObservation.RecordRoute;
            McsSubsystemBootstrap.OnRetarget = McsBenchmarkObservation.RecordRetarget;
            McsSubsystemBootstrap.OnShot = McsBenchmarkObservation.RecordShot;
            McsSubsystemBootstrap.NormalDamage = player => McsBenchmarkRunState.IsSessionActive && McsBenchmarkEnvironment.LiveCombat
                && McsBenchmarkEnvironment.IsSpawnedBotPlayer(player.ProfileId);

            // 基准要"真的打死一名护航"（验转移的死亡过滤：活的进队列 / 死的记死亡名单、下一局不重生），
            // 以及"给护航造成非致死伤害"（验治疗族分支：`needHeal` 恒 false 时那 12 条出口根本不可达）时，
            // 临时绕过产线的「护航免伤 / 护航锁血」两道调试闸门 —— 那两道默认都开，会把伤害改成 0 / 留 1 滴血。
            // 开关由 `McsBenchmarkDamageGuardSuppression` 共享持有（可重入），只在施加伤害的一瞬间为真；
            // 产线不设 ⇒ 行为不变（也不碰用户的 cfg）。
            McsSubsystemBootstrap.SuppressMcsBotPlayerDamageGuard = () => McsBenchmarkDamageGuardSuppression.IsSuppressing;

            EventMgr.Subscribe<GameWorldEndedEvent>(OnGameWorldEnded);

            McsBenchmarkMgr.Enable();

            McsBenchmarkLog.Info("基准测试已挂载：动作锚点 + 战局计时器冻结 + 真玩家透明 + 调度器 + 配置入口"
                               + $"（AI 链路诊断补丁组：{(McsBenchmarkConfig.OutputAiChainDiagnostics ? "已启用" : "未启用")}）");

            LogBranchManifestCoverage();
        }

        /// <summary>
        /// 决策层分母的**归口检查**：确认全部 reason 都被某个 region 分组认领了。
        ///
        /// 为什么要打这条日志：region 分组是"测试项猜自己会走哪一块"的候选集来源，
        /// 漏掉一条就等于那条出口**永远不会出现在任何账本里**（表现为"Wave 2 工单里看不见它"），
        /// 而这种缺口比报红更难发现。非空即打 Warning。
        /// </summary>
        private static void LogBranchManifestCoverage()
        {
            var unassigned = McsBenchmarkBranchManifest.CollectUnassignedReasons();
            var total = McsBenchmarkBranchManifest.DecisionReasons.Length;

            if (unassigned.Count == 0)
            {
                McsBenchmarkLog.Info($"决策层分母归口检查：{total} 条 reason 全部被 region 分组认领");
                return;
            }

            McsBenchmarkLog.Warning($"决策层分母有 {unassigned.Count}/{total} 条 reason **没有被任何 region 分组认领**"
                                  + $"（它们不会出现在任何测试项的账本里）：{string.Join(", ", unassigned)}");
        }

        /// <summary>
        /// 当前是不是"基准战局"。补丁（比如过境目的地改写）用它决定要不要介入 ——
        /// 产线战局与 Debug 构建下的普通战局都必须保持原样。
        /// </summary>
        public static bool IsActiveBenchmarkRaid => IsBenchmarkRaid();

        /// <summary>启用一个诊断补丁；失败只 Warning，绝不影响基准测试。</summary>
        private static void EnableDiagnosticPatch(ModulePatch patch, string displayName)
        {
            try
            {
                patch.Enable();
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"AI 链路诊断补丁「{displayName}」启用失败（已跳过）：{exception.Message}");
            }
        }

        private static bool IsBenchmarkRaid()
        {
            return McsBenchmarkMgr.Instance != null && McsBenchmarkMgr.Instance.IsBenchmarkRaid;
        }

        /// <summary>
        /// 第一版的观测出口：战局结束时把动作时间线与决策种类打进日志，
        /// 便于在游戏里直接验证锚点是否生效。后续由基准测试的 JSON 报告取代，此出口保留作兜底。
        /// 时间戳是"战局相对时间"（从 McsBenchmarkObservation.BeginRaid 记下的时刻起算）。
        /// </summary>
        private static void OnGameWorldEnded(GameWorldEndedEvent gameWorldEndedEvent)
        {
            McsBenchmarkEnvironment.EndLiveCombat();
            // 战局结束：停采集、退订异常观察器，再清掉假老板标记与行走目标
            McsBenchmarkDiagnostics.EndCapture();
            McsBenchmarkFirstChanceObserver.Detach();
            Bots.McsBenchmarkLeadLayer.ResetStatics();
            Bots.McsBenchmarkPassiveEnemyLayer.ResetStatics();

            var timeline = McsBenchmarkObservation.ActionTimeline;
            if (timeline.Count == 0)
            {
                McsBenchmarkObservation.Reset();
                return;
            }

            var botPlayerIds = new HashSet<string>();
            for (var index = 0; index < timeline.Count; index++)
            {
                botPlayerIds.Add(timeline[index].BotPlayerId);
            }

            var builder = new StringBuilder();
            builder.Append("[McsBenchmark] 动作时间线：共 ").Append(timeline.Count)
                   .Append(" 条 / ").Append(botPlayerIds.Count).Append(" 个护航 / ")
                   .Append(McsBenchmarkObservation.UsedReasons.Count).Append(" 种决策");

            // 只留最近 40 条（用户 2026-10-07："日志太长"）：原来一次可以打 200 行，
            // 而完整清单本来就在报告 JSON 里；这里给的是"肉眼扫一眼"的摘要。
            const int maxLoggedLines = 40;
            var loggedLineCount = timeline.Count <= maxLoggedLines ? timeline.Count : maxLoggedLines;
            for (var index = 0; index < loggedLineCount; index++)
            {
                var actionRecord = timeline[index];
                builder.Append('\n')
                       .Append("  +").Append(McsBenchmarkObservation.RaidRelativeTime(actionRecord.Time).ToString("F2")).Append("s ")
                       .Append(actionRecord.BotPlayerId).Append(' ')
                       .Append(actionRecord.Reason).Append(" (").Append(actionRecord.LogicType).Append(')');
            }

            if (timeline.Count > loggedLineCount)
            {
                builder.Append("\n  …另有 ").Append(timeline.Count - loggedLineCount).Append(" 条已省略");
            }

            builder.Append("\n[McsBenchmark] 全部决策种类：")
                   .Append(string.Join(", ", McsBenchmarkObservation.UsedReasons));

            McsLogger.LogInfo(builder.ToString());
            McsBenchmarkObservation.Reset();
        }
    }
}
#endif
