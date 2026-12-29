#if DEBUG
using System.Reflection;
using DrakiaXYZ.BigBrain.Brains;
using HarmonyLib;
using MiyakoCarryService.Client.Bots.Brain.Layers;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 核心动作锚点：Postfix 打在 McsBrainLayer.GetNextAction() 上。
    ///
    /// 运行时只注入了 McsBrainLayer 这一个自定义层（BrainMgr.InitCustomLayerMaps），
    /// 所以这一个补丁就能捕获全部 Mcs 决策，不需要往任何一个 Logic 里塞代码。
    /// </summary>
    internal sealed class McsBrainActionAnchorPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(McsBrainLayer), nameof(McsBrainLayer.GetNextAction));
        }

        [PatchPostfix]
        public static void Postfix(McsBrainLayer __instance, CustomLayer.Action __result)
        {
            if (__result == null || !McsBenchmarkObservation.IsRecording) return;
            McsBenchmarkObservation.RecordAction(__instance.BotOwner, __result.Type, __result.Reason, Time.time);
        }
    }
}
#endif
