#if DEBUG
using System.Reflection;
using DrakiaXYZ.BigBrain.Brains;
using HarmonyLib;
using MiyakoCarryService.Client.Bots.Brain.Layers;
using SPT.Reflection.Patching;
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
            if (__result == null)
            {
                return;
            }

            // ⚠️ 必须有采集闸门：这一条是唯一"没有闸门"的补丁，而它挂在**每次决策**上。
            // 没有闸门时，非基准战局也在往时间线里写；更糟的是脚本重载后**旧程序集那份补丁**仍在跑
            //（它挂在旧 `McsBrainLayer` 上，而旧层依旧被 BigBrain tick），往旧程序集的时间线里追加，
            // 而那份时间线的清理入口在旧程序集里、早已订阅不上任何事件 ⇒ **只增不减**。
            // 保留旧程序集那份由 `McsBenchmarkReloadCleaner` 去摘；这里把本程序集的行为收进基准会话。
            if (!McsBenchmarkRunState.IsSessionActive)
            {
                return;
            }

            McsBenchmarkObservation.RecordAction(__instance.BotOwner, __result.Type, __result.Reason, Time.time);
        }
    }
}
#endif
