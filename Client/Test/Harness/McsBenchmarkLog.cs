#if DEBUG
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试的日志出口。
    ///
    /// 每条日志都带"会话相对时间"前缀（形如 `[McsBenchmark][+37.42s]`）。没有它就无法判断两行日志
    /// 之间隔了多久 —— 一个测试"耗时 0.0s"到底是正常的还是环境根本没搭好，只能靠时间看。
    ///
    /// 用会话相对时间（从按下「开始基准测试」起算）而不是墙上时间：基准测试的全部阶段
    /// （进图等待 → 生成单位 → 开测前等待 → 测试项 → 收尾前等待 → 撤离）都在同一个会话里，
    /// 单一时钟就能把所有行串成一条时间线。
    /// </summary>
    internal static class McsBenchmarkLog
    {
        private static float _sessionStartTime;
        private static bool _hasSessionStartTime;

        /// <summary>会话开始（由 McsBenchmarkMgr.BeginSession 调用）。</summary>
        public static void BeginSession(float time)
        {
            _sessionStartTime = time;
            _hasSessionStartTime = true;
        }

        /// <summary>相对会话开始的秒数；会话尚未开始时返回 -1。</summary>
        public static float ElapsedSeconds => _hasSessionStartTime ? Time.time - _sessionStartTime : -1f;

        public static void Info(object data)
        {
            McsLogger.LogInfo(Prefix(data));
        }

        public static void Warning(object data)
        {
            McsLogger.LogWarning(Prefix(data));
        }

        public static void Error(object data)
        {
            McsLogger.LogError(Prefix(data));
        }

        /// <summary>把秒数格式化成 `+12.34s`；没有会话时钟时返回空串。</summary>
        public static string FormatElapsed(float seconds)
        {
            return seconds < 0f ? string.Empty : $"+{seconds:F2}s";
        }

        /// <summary>把世界坐标格式化成可直接粘进 C# 的 `new Vector3(x, y, z)` 片段。</summary>
        public static string FormatVector(Vector3 position)
        {
            return $"new Vector3({position.x:F3}f, {position.y:F3}f, {position.z:F3}f)";
        }

        private static string Prefix(object data)
        {
            var elapsed = FormatElapsed(ElapsedSeconds);
            var timePart = elapsed.Length == 0 ? string.Empty : $"[{elapsed}]";
            return $"[McsBenchmark]{timePart} {data}";
        }
    }
}
#endif
