#if DEBUG
using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using JsonType;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 阶段 7：把**过境目的地**强制改写回基准地图（储备站）。
    ///
    /// 为什么必须改写：基准测试每跑完一局就要能"再过境一次继续测"，
    /// 而储备站的过境点默认指向别的地图（街区 / 森林…），一旦过境成功，
    /// 下一局就不是储备站了 —— 锚点、测试起点、场景物全部失效。
    ///
    /// 挂点为什么选这里：`TransitController.InitTransitPoints(TransitParameters[] parameters)`
    /// （`TransitController.cs:37-64`）会遍历场景里所有 `TransitPoint`，按 id 把**参数数组里的那一条**
    /// **赋值给** `transitPoint.parameters`（`:49`）。也就是说这个数组就是"目标地图"的唯一来源。
    /// 在它执行**之前**改写数组里的 `location`，之后所有过境点的目的地就都变成储备站了。
    /// 又因为 `TransitController` 是抽象基类、`InitTransitPoints` 是它的公开方法，
    /// **LocalGame 与 CoopGame（Fika）走的是同一处**，所以一个 Prefix 同时覆盖单机与联机。
    ///
    /// 只在基准战局生效（`IsActiveBenchmarkRaid`），产线战局的过境目的地不受影响。
    /// </summary>
    internal sealed class McsBenchmarkTransitPatch : ModulePatch
    {
        /// <summary>
        /// 过境点的组倒计时（秒）。原版默认 30s，过境点每秒 tick 一次、减到 0 才真正 `Transit`。
        /// 基准里跑一次过境要等 30 秒纯属浪费，收到 5 秒 —— 它不影响"过境能不能成"这件事，
        /// 只影响要等多久（`TransitPoint.method_8` 的判断是 `<= 0`，任何正值都等价）。
        /// </summary>
        private const ushort CountdownSeconds = 5;

        /// <summary>最近一次改写的条目数（测试项拿它断言"确实改写到了"）。</summary>
        public static int RewrittenCount { get; private set; }

        /// <summary>最近一次写入的目的地字符串（测试项拿它做一致性断言）。</summary>
        public static string LastAppliedLocation { get; private set; } = string.Empty;

        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(TransitController), nameof(TransitController.InitTransitPoints));
        }

        [PatchPrefix]
        private static void Prefix(LocationSettings.Location.TransitParameters[] parameters)
        {
            RewrittenCount = 0;

            if (!McsBenchmarkBootstrap.IsActiveBenchmarkRaid)
            {
                return;
            }

            if (parameters == null || parameters.Length == 0)
            {
                LastAppliedLocation = string.Empty;
                McsBenchmarkLog.Warning("过境目的地改写：本局没有拿到任何过境点参数（该地图可能没有过境点）");
                return;
            }

            var locationString = McsBenchmarkRaidDriver.ResolveBenchmarkLocationString();
            foreach (var transitParameters in parameters)
            {
                if (transitParameters == null)
                {
                    continue;
                }

                transitParameters.location = locationString;
                // 顺手把它变成"随时可过境"，否则 activateAfterSec 默认 999 秒，测试里根本等不到
                transitParameters.active = true;
                transitParameters.activateAfterSec = 0;
                transitParameters.time = CountdownSeconds;
                RewrittenCount++;
            }

            LastAppliedLocation = locationString;
            McsBenchmarkLog.Info($"过境目的地已改写：{RewrittenCount} 个过境点 → {locationString}"
                               + $"（并把 active=true / activateAfterSec=0 / time={CountdownSeconds}s，"
                               + "否则默认 999 秒才可用、倒计时还要 30 秒）");
        }
    }
}
#endif
