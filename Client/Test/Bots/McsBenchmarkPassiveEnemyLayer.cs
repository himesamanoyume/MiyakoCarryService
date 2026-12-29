#if DEBUG
using System.Collections.Generic;
using DrakiaXYZ.BigBrain.Brains;
using EFT;

namespace MiyakoCarryService.Client.Test.Bots
{
    /// <summary>
    /// 战斗测试用的"敌对靶子"层：让被登记的敌人**完全不还击**（用户 2026-10-07 选定的 B 方案）。
    ///
    /// 做法与假老板的静止层同源：动作复用 Mcs 的 `HoldPositionLogic`（`McsBenchmarkLeadIdleLogic`），
    /// 唯一多出的一件事是**把敌人自己的目标敌人清掉**（`Memory.GoalEnemy = null`）——
    /// 引擎的交战 / 射击动作都建立在 `GoalEnemy` 上，把它清掉，这个 bot 就只是"站着挨打的靶子"。
    ///
    /// 与静止层的另一处差别在 <see cref="IsCurrentActionEnding"/>：只在**出现目标敌人时**才结束当前动作
    ///（结束 ⇒ BigBrain 重问 `GetNextAction` ⇒ 我们顺手把它清掉）；没敌人时一直挂着待命动作，不做无谓的重问。
    ///
    /// ⚠️ 清掉它自己的目标敌人**不影响**护航把它当敌人 —— 两侧的敌对判定各自独立：
    /// 护航要不要打它，取决于护航自己的感知与敌对表，与它看不看得见护航无关。
    ///
    /// `IsActive()` 比对静态登记表，所以即使这一层被挂到别的 bot 上也是空转，不会污染护航 / 老板。
    /// </summary>
    internal sealed class McsBenchmarkPassiveEnemyLayer : CustomLayer
    {
        /// <summary>被动层优先级。**必须高于引擎自带层** —— 假老板用的是 200，这里取 210。</summary>
        public const int LayerPriority = 210;

        private static readonly HashSet<string> _trackedEnemyIds = new();

        public McsBenchmarkPassiveEnemyLayer(BotOwner botOwner, int priority) : base(botOwner, priority)
        {
        }

        /// <summary>把一名敌人登记为"被动靶子"（挂层之前先登记，`IsActive()` 才会为真）。</summary>
        public static void Track(BotOwner botOwner)
        {
            if (botOwner == null)
            {
                return;
            }

            _trackedEnemyIds.Add(botOwner.ProfileId.ToString());
        }

        public static bool IsTracked(BotOwner botOwner)
        {
            return botOwner != null && _trackedEnemyIds.Contains(botOwner.ProfileId.ToString());
        }

        /// <summary>清掉全部跨局状态。战局开始与结束时都要调。</summary>
        public static void ResetStatics()
        {
            _trackedEnemyIds.Clear();
        }

        public override string GetName()
        {
            return nameof(McsBenchmarkPassiveEnemyLayer);
        }

        public override bool IsActive()
        {
            return BotOwner != null && !BotOwner.IsDead && IsTracked(BotOwner);
        }

        public override Action GetNextAction()
        {
            // 被动靶子：先把引擎刚给它的目标敌人清掉，再交给"原地站住"的成熟逻辑
            BotOwner.Memory.GoalEnemy = null;
            return new Action(typeof(McsBenchmarkLeadIdleLogic), "McsBenchmark:PassiveEnemyHold");
        }

        public override bool IsCurrentActionEnding()
        {
            // 出现目标敌人 ⇒ 结束当前动作、让 BigBrain 重问；下一轮 GetNextAction 会把它清掉。
            // 没敌人时保持"不结束"，避免每帧重问。
            return BotOwner != null && BotOwner.Memory.GoalEnemy != null;
        }
    }
}
#endif
