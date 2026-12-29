#if DEBUG
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Bots
{
    /// <summary>
    /// 基准测试"假老板"的行为层。两种状态，**动作本身都复用现成的成熟逻辑，这里只负责切换**：
    ///   · <see cref="WalkTarget"/> 为 null → 待命。交给 Mcs 的 `HoldPositionLogic`
    ///     （`McsBenchmarkLeadIdleLogic` 继承它，只会多喊一次 `SetPose(1f)`）；
    ///   · <see cref="WalkTarget"/> 有值 → 真实走到那个点。先 `GoToSomePointData.SetPoint(...)`，
    ///     再交给包着 EFT `GoToSomePoint` 的 `McsBenchmarkLeadWalkLogic`。
    /// 用于"跟随"这类要求老板**真的位移**的测试：老板不动的跟随测试等于什么都没测。
    ///
    /// 只对这个老板自己生效：`IsActive()` 比对静态字段，其他 bot（包括测试护航）一律返回 false。
    /// 所以即使它被 `LayerUtils.InjectLayers` 加到别的 bot 上也是空转，不会污染护航行为。
    /// </summary>
    internal sealed class McsBenchmarkLeadLayer : CustomLayer
    {
        /// <summary>当前基准假老板的 ProfileId（字符串）。为 null 表示这局没有假老板。</summary>
        public static string CurrentLeadProfileId;

        /// <summary>
        /// 假老板当前要走到的点；为 null 表示原地待命。
        /// 由测试项设置（见 `McsBenchmarkContext.LeadWalkTo`），到位后由测试项清掉。
        /// </summary>
        public static Vector3? WalkTarget;

        /// <summary>到达判定半径（米）。</summary>
        public static float ArriveRadius = 1.5f;

        public McsBenchmarkLeadLayer(BotOwner botOwner, int priority) : base(botOwner, priority)
        {
        }

        /// <summary>清掉全部跨局状态。战局开始与结束时都要调，避免上一局的假老板/目标残留。</summary>
        public static void ResetStatics()
        {
            CurrentLeadProfileId = null;
            WalkTarget = null;
        }

        public override string GetName()
        {
            return nameof(McsBenchmarkLeadLayer);
        }

        public override bool IsActive()
        {
            if (CurrentLeadProfileId == null || BotOwner == null || BotOwner.IsDead)
            {
                return false;
            }

            return BotOwner.ProfileId.ToString() == CurrentLeadProfileId;
        }

        /// <summary>上一次 <see cref="GetNextAction"/> 给出的动作是否为"行走"。</summary>
        private bool _currentActionIsWalk;

        public override Action GetNextAction()
        {
            // 与被动敌人层（`McsBenchmarkPassiveEnemyLayer`）同源：把引擎写进去的"目标敌人"清掉。
            //
            // 为什么必须清：`Memory.GoalEnemy` 是**引擎自己**写的 —— 唯一写入点是 `BotCalcGoal.CalcGoalForBot()`
            //（`BotCalcGoal.cs:29/35/54`），由 `BotOwner.CalcGoal()` 驱动（`BotMemory.cs:1084`、`BotOwner.cs:2807`、
            // `LookSensor.cs:332`），**完全不经过 BigBrain 的层**。也就是说"返回待命 Action"压不住它 ——
            // 老板是陪测单位，不该因为"看见了敌人"而留下任何战斗相关状态（2026-10-07 实测：`lead.passive` 就是这么红的）。
            BotOwner.Memory.GoalEnemy = null;

            _currentActionIsWalk = ShouldWalk();
            if (_currentActionIsWalk)
            {
                // 与 Mcs 各层同款：先设点，再把"移动"交给复用的逻辑（McsEscortLayer.cs:63 等）。
                // SetPoint 内部只在目标变化超过 1m² 时才重算路径，重复调用是安全的。
                BotOwner.GoToSomePointData.SetPoint(WalkTarget.Value);
                return new Action(typeof(McsBenchmarkLeadWalkLogic), "McsBenchmark:LeadWalk");
            }

            // 待命复用 Mcs 的 HoldPositionLogic（见 McsBenchmarkLeadIdleLogic）
            return new Action(typeof(McsBenchmarkLeadIdleLogic), "McsBenchmark:LeadHold");
        }

        /// <summary>
        /// 结束当前 action 的两种情形：① "期望动作"与当前动作不一致；② 出现了目标敌人（见下）。
        /// 结束之后 BigBrain 下一帧才会重新调 <see cref="GetNextAction"/>。
        ///
        /// 旧实现是"只有走到目标附近才结束"（没目标时直接 `return false`），配合
        /// <c>CustomLayerWrapper.ShallEndCurrentDecision</c>（CustomLayerWrapper.cs:76-82：不结束就 `continueAction`，
        /// **绝不会重问 GetNextAction**）会死锁：
        /// 战局一开始 `WalkTarget` 为 null ⇒ 选中 Idle 且永不结束 ⇒ 之后测试设上 20m 外的目标也没人重问
        /// ⇒ **`McsBenchmarkLeadWalkLogic` 一次都不执行**，老板要么站着不动、要么只被 Mover 推着漂移几米
        /// （实测：25.2s 只漂 2.4m，`DestSpeed` 恒 0）。
        /// </summary>
        public override bool IsCurrentActionEnding()
        {
            // 出现"目标敌人"也必须结束当前动作：结束 ⇒ BigBrain 重问 `GetNextAction` ⇒ 那里把它清掉。
            // 少了这一条，待命动作会一直挂着（无 `WalkTarget` 时下面的比较恒为 false）、`GetNextAction` 再也不被调用，
            // 引擎写进去的 `GoalEnemy` 就**永远擦不掉** —— 这正是 `lead.passive` 判红的机理。
            // 与 `McsBenchmarkPassiveEnemyLayer` 的写法保持一致（那一层也是"发现非 null 就结束"）。
            if (BotOwner != null && BotOwner.Memory.GoalEnemy != null)
            {
                return true;
            }

            return _currentActionIsWalk != ShouldWalk();
        }

        private bool ShouldWalk()
        {
            return WalkTarget.HasValue
                && Vector3.Distance(BotOwner.Position, WalkTarget.Value) > ArriveRadius;
        }
    }
}
#endif
