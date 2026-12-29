#if DEBUG
using System.Collections.Concurrent;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 「这件战利品为什么没进背包」的动作结果收集器 —— **只用于报告，不是断言判据**。
    ///
    /// 为什么需要它：能证明"真的捡起来了"的唯一铁证是 `_pickUpedItems`（`McsBotBaseLogic.cs:33`
    /// 在事务成功回调里 Add）；而它前面那一长串"放弃"分支全是**静默 return**、不留任何痕迹 ——
    ///   · `GoToLootTargetLogic.Update` 的重试耗尽 / `IsLocked()` 失效（`:71` / `:80`）；
    ///   · `StartLooting` 的 `item.Parent == null` / `rootItem.Owner == null` /
    ///     `GameWorld.ItemOwners` 查不到 / 目标是任务物品（`:143` / `:149` / `:160` / `:191`）；
    ///   · `HandleLootAction` 的"没有 LootProp" / "没有可用容器分支"（`:64` / `:118`）；
    ///   · `Take` 的 `QuickFindAppropriatePlace` 失败（`McsBotBaseLogic.cs:302-317`，就是"没空间"）。
    /// 由 <see cref="Patches.McsBenchmarkLootActionPatch"/> 采集后，`loot.picked` 的 evidence 就能直接写出
    /// "是哪一类"，不必再猜 —— 历史上写进 evidence 的未验证结论已经翻车两次。
    ///
    /// ⚠️ 记录发生在事务回调 / `ContinueWith` 的**线程池线程**上，与主线程的拾取逻辑并发
    /// ⇒ 必须用 `ConcurrentDictionary`。
    /// </summary>
    internal static class McsBenchmarkLootOutcome
    {
        private static readonly ConcurrentDictionary<string, string> _reasons = new();

        /// <summary>
        /// 记一条"某件物品的动作结果"。
        /// 同一 id 只留**首次** —— 首次最有信息量（它决定"到底走没走到动作"），
        /// 后续的重复记录（例如同一轮里试两次）只会把结论搅浑。
        /// </summary>
        public static void Record(string itemId, string reason)
        {
            if (string.IsNullOrEmpty(itemId) || string.IsNullOrEmpty(reason))
            {
                return;
            }

            _reasons.TryAdd(itemId, reason);
        }

        /// <summary>
        /// 取走某件物品的动作结果（**取走即删**，避免跨轮 / 跨局残留）。没有记录时返回 null。
        /// </summary>
        public static string Take(string itemId)
        {
            if (string.IsNullOrEmpty(itemId))
            {
                return null;
            }

            return _reasons.TryRemove(itemId, out var reason) ? reason : null;
        }

        /// <summary>开测前清一次，给会话一个干净的起点。</summary>
        public static void Reset()
        {
            _reasons.Clear();
        }
    }
}
#endif
