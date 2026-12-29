#if DEBUG
using System.Reflection;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Models;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 记录"AI 开始跨过一处缺口"：Prefix 打在 `NavGapExecutor.Begin(NavGapInfo gap, BotOwner botOwner)` 上。
    ///
    /// 为什么必须有它：翻越 / 走下沿这类测试**只看位移是分不出"会翻"和"会绕"的** ——
    /// 绕楼梯一样能走到目标点，甚至位移更大。唯一确知"它正在跨缺口、跨的是哪一类"的地方就是
    /// `NavGapExecutor`（它内部的 `_type` 是 private，实例也只按 bot 存在，
    /// 没有稳定的公开入口可查）。所以在这里把 `gap.Type`（`StepDown` / `Vault` / `StepUp`）记进观测总线，
    /// 测试项再按 "有没有 `StepDown` / `Vault` 记录" 下断言。
    ///
    /// 只读、不改行为：Prefix 不返回 bool、不碰任何参数。
    /// </summary>
    internal sealed class McsBenchmarkNavGapBeginPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(NavGapExecutor), nameof(NavGapExecutor.Begin));
        }

        [PatchPrefix]
        public static void Prefix(NavGapInfo gap, BotOwner botOwner)
        {
            if (gap == null || !McsBenchmarkObservation.IsRecording)
            {
                return;
            }

            // 位置（当时 bot 在哪）、缺口近侧边缘、**远侧落点**三者一起记：
            //  · `Position` 只说明"它当时站在哪"（`Begin` 是**开始规划**那一刻，所以常在起点旁边）；
            //  · `FarPoint` 才是"它打算跨到哪里" —— 判"跨的是不是我们标的那个缺口"必须用它，
            //    否则"距起点够远"这类几何护栏会把真事件误杀（实测 1.455m 撞上 1.5m 门槛 ⇒ 假红）。
            var position = botOwner == null ? Vector3.zero : botOwner.Position;
            McsBenchmarkObservation.RecordNavGap(
                botOwner, gap.Type, Time.time, position, gap.NearPoint, gap.FarPoint);
        }
    }
}
#endif
