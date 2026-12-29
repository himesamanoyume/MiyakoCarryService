#if DEBUG
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MiyakoCarryService.Client.Bots.Brain.Logics;
using MiyakoCarryService.Client.Datas;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 战利品动作诊断补丁：挂在 `McsBotBaseLogic.HandleLootAction` 的 Postfix 上，
    /// 把"这件物品的动作结果"记进 <see cref="McsBenchmarkLootOutcome"/>。
    ///
    /// 为什么挂这里：它是 `GoToLootTargetLogic.StartLooting` 里唯一"决定要不要真的取"的那一步
    ///（`GoToLootTargetLogic.cs:201`），返回值直接区分了"判定失败（多半没空间）"与"已发起事务"。
    /// 有了它，`loot.picked` 报红时就能直接写出是哪一类，而不是像以前那样把推断写进 evidence。
    ///
    /// ⚠️ 它是 `protected async Task&lt;bool&gt;`：Harmony 挂的是编译器生成的 stub，
    /// Postfix 拿到的 `__result` 是**尚未完成的 Task** ⇒ 必须 `ContinueWith` 才能读到真正的返回值
    ///（`ContinueWith` 在线程池上跑 ⇒ 收集器是 `ConcurrentDictionary`）。
    ///
    /// 只读、不改行为：不碰任何参数、不改 `__result`；且只对本局基准生成的护航记录，
    /// 避免被满地图的野生 bot 灌爆。Debug-only（`Client\Test\**` 在 Release 被 csproj 整目录剔除）。
    /// </summary>
    internal sealed class McsBenchmarkLootActionPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            // `HandleLootAction` 是 protected，`nameof` 在外部类里取不到 ⇒ 只能写字面量
            return AccessTools.Method(
                typeof(McsBotBaseLogic),
                "HandleLootAction",
                new[] { typeof(McsBotPlayerData), typeof(LootData), typeof(System.Threading.CancellationToken) });
        }

        [PatchPostfix]
        private static void Postfix(McsBotPlayerData mcsBotPlayerData, LootData targetLootData, Task<bool> __result)
        {
            var botPlayer = mcsBotPlayerData?.Player;
            var itemId = targetLootData?.Item?.Id.ToString();
            if (botPlayer == null || string.IsNullOrEmpty(itemId))
            {
                return;
            }

            // 只对本局基准生成的护航记录，别被野生 bot 灌爆
            if (!McsBenchmarkEnvironment.IsSpawnedBotPlayer(botPlayer.ProfileId))
            {
                return;
            }

            if (__result == null)
            {
                McsBenchmarkLootOutcome.Record(itemId, "HandleLootAction 返回 null Task");
                return;
            }

            if (__result.IsCompleted)
            {
                McsBenchmarkLootOutcome.Record(itemId, Describe(__result));
                return;
            }

            __result.ContinueWith(
                completed => McsBenchmarkLootOutcome.Record(itemId, Describe(completed)),
                TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>把 `HandleLootAction` 的结果翻成一句人话（含"接下来该查哪儿"）。</summary>
        private static string Describe(Task<bool> task)
        {
            if (task.IsCanceled)
            {
                return "HandleLootAction 被取消";
            }

            if (task.IsFaulted)
            {
                var exception = task.Exception?.GetBaseException();
                return "HandleLootAction 抛异常："
                     + (exception == null ? "<未知>" : exception.GetType().Name + "：" + exception.Message);
            }

            return task.Result
                ? "HandleLootAction 返回 true（收到成功回调）"
                : "HandleLootAction 返回 false（拾取条件不满足或库存事务失败）";
        }
    }
}
#endif
