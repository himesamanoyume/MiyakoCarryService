#if DEBUG
using System;
using EFT.Communications;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试的"右下角提示"。
    ///
    /// 为什么需要它：日志里一个测试项的结果常常被前后几百行诊断信息淹掉
    ///（代理任务那种"原地待命很久、然后瞬间切动作"的项尤其明显），
    /// 人在游戏里根本来不及捕捉。这里在**每个测试项收尾**时弹一条通知，
    /// 通过 / 未通过一眼可见，不用再去翻日志。
    ///
    /// 只做展示：任何失败都只记一条 warning，绝不影响测试本身。
    /// </summary>
    internal static class McsBenchmarkNotify
    {
        /// <summary>通过用的颜色（偏绿，与日志里的 ✔ 一致）。</summary>
        private static readonly Color PassColor = new Color(0.45f, 0.94f, 0.55f);

        /// <summary>未通过用的颜色。</summary>
        private static readonly Color FailColor = new Color(1f, 0.45f, 0.45f);

        /// <summary>一个测试项跑完就弹一条：结果 + 通过数 + 耗时（未通过时带上失败的断言 Id）。</summary>
        public static void TestFinished(McsBenchmarkTestResult result)
        {
            if (result == null)
            {
                return;
            }

            var mark = result.Passed ? "✔" : "✘";
            var verdict = result.Passed ? "通过" : "未通过";
            var message = $"{mark} {result.TestId} {verdict}（{result.PassedCount}/{result.Checks.Count}）"
                          + $" {result.DurationSeconds:F1}s";

            if (!result.Passed)
            {
                message += $"\n失败：{result.FailedSummary}";
            }

            Show(
                message,
                result.Passed ? PassColor : FailColor,
                result.Passed ? ENotificationIconType.Default : ENotificationIconType.Alert);
        }

        /// <summary>一条普通信息提示（基准会话开始 / 结束这类节点用它）。</summary>
        public static void Info(string message)
        {
            Show(message, PassColor, ENotificationIconType.Default);
        }

        private static void Show(string message, Color color, ENotificationIconType iconType)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }

            try
            {
                NotificationManager.DisplayMessageNotification(
                    message, ENotificationDurationType.Default, iconType, color);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"右下角提示发送失败（不影响测试）：{exception.Message}");
            }
        }
    }
}
#endif
