#if DEBUG
using System.Reflection;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Models;
using SPT.Reflection.Patching;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 「翻越/跨缺口规划」的诊断补丁：挂在 `NavBridge.TryPlanStepDown` 的 Postfix 上。
    ///
    /// 为什么挂这里：它是 Mcs 每次"刷新移动目标"时唯一会问"要不要跨缺口"的入口
    ///（`McsBaseLayer.CanGetPathToRun` 里无条件调用，`McsBaseLayer.cs:1822`），
    /// 而且**第一个参数就是 `BotOwner`** —— 这是把"诊断"精确归到某个测试单位的唯一位置。
    ///
    /// 只读、不改行为：Postfix 不碰任何参数、不改 `__result`。
    /// 只有"本局基准生成的护航"才记录，避免被满地图的野生 bot 灌爆。
    /// </summary>
    internal sealed class McsBenchmarkNavPlanPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(NavBridge), nameof(NavBridge.TryPlanStepDown));
        }

        [PatchPostfix]
        public static void Postfix(
            NavBridge __instance, BotOwner botOwner, Vector3 targetPos, NavMeshPath path, bool __result)
        {
            if (botOwner == null || !McsBenchmarkEnvironment.IsSpawnedBotPlayer(botOwner.ProfileId))
            {
                return;
            }

            // 规划成功时把实际的缺口类型也带上 —— NavBridge._gap 是 private，只能反射
            var gap = __result ? Traverse.Create(__instance).Field("_gap").GetValue<NavGapInfo>() : null;
            McsBenchmarkVaultProbe.Record(botOwner, targetPos, path, __result, gap);
        }
    }

    // ⚠️ 这里原本还有一个 `McsBenchmarkVaultBlacklistPatch`（Postfix 打在 `NavGapExecutor.BlacklistVault` 上，
    // 单纯记录"某处被拉进翻越黑名单"）。**已删除，不要再加回来**（2026-10-07）：
    //   · 它是**冗余**的 —— 黑名单信息本来就由上面那条 `翻越诊断` 的「闸门4✘」直接给出
    //     （`McsBenchmarkVaultProbe.Explain` 读的是实时状态 `NavGapExecutor.IsVaultBlacklisted(face)`）；
    //   · 更要命的是它**确定性崩溃**：脚本重载之后，`Install()` 走到它这一步时
    //     MonoMod 在 `Detour.Apply → GetFunctionPointer` 上把进程搞崩（两次日志逐字相同，见 SKILL §4.40）。
}
#endif
