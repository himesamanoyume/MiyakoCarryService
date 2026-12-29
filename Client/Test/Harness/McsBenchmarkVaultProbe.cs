#if DEBUG
using System.Collections.Generic;
using System.Text;
using Comfort.Common;
using MiyakoCarryService.Client.Utils;
using EFT;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Models;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 「为什么不翻」的诊断探针。
    ///
    /// 为什么需要它：`NavGapDetector.TryDetectVault` 有 8 道闸门，任何一道不过都会**静默返回 false**，
    /// 表现就是"护航一路绕过去"，日志里一个字都没有。翻越测试因此长期处于"不知道卡在哪一关"的状态。
    /// 这里把每一道闸门的**实测结果**摊开，让一次实跑就能定案。
    ///
    /// 两条入口：
    ///   · <see cref="Record"/> —— 由 `NavBridge.TryPlanStepDown` 的 Postfix 调用（每次刷新移动目标时一次），
    ///     只在"没规划出跨缺口"时做解释（那次才需要解释），并节流打日志；
    ///   · <see cref="Explain"/> —— 复刻 <c>NavGapDetector.TryDetectVault</c> 的闸门顺序并返回人话。
    ///
    /// ⚠️ `Explain` 是**复刻**：生产那份改了这里不会自动同步，所以它只用于诊断，
    /// 绝不能拿它的结果替代 `NavGapExecutor` 的真实记录（结论仍以 `NavGapExecutor.Begin` 为准）。
    /// </summary>
    internal static class McsBenchmarkVaultProbe
    {
        /// <summary>
        /// 同一个单位、**同一结论**两次诊断日志的最小间隔（秒）。
        ///
        /// ⚠️ 用户 2026-10-07："日志太长"。移动目标刷新在 ~1Hz，原来 3 秒节流 ⇒ 一次导航测试能刷 60 条。
        /// 现在改成"**结论没变就按这个间隔复述**"，而**结论一变立刻打一条**（见 <see cref="Record"/>）——
        /// 于是 60 条通常压到 1~3 条，且该看见的转折一条不少。
        /// </summary>
        private const float RepeatLogIntervalSeconds = 15f;

        /// <summary>诊断时最多回溯展示多少条规划记录。</summary>
        private const int MaxTracesShown = 8;

        internal readonly struct McsNavPlanTrace
        {
            public readonly float Time;
            public readonly string BotPlayerId;
            public readonly bool Planned;
            public readonly string Detail;

            public McsNavPlanTrace(float time, string botPlayerId, bool planned, string detail)
            {
                Time = time;
                BotPlayerId = botPlayerId;
                Planned = planned;
                Detail = detail;
            }
        }

        private static readonly List<McsNavPlanTrace> _traces = new();
        private static readonly Dictionary<BotOwner, float> _nextLogTimeByBot = new();

        /// <summary>每个单位上一次打日志时的"结论签名"，用于"结论没变就不重复打"。</summary>
        private static readonly Dictionary<BotOwner, string> _lastConclusionByBot = new();

        /// <summary>记一次"移动目标刷新时的跨缺口规划"结果。</summary>
        public static void Record(BotOwner botOwner, Vector3 targetPos, NavMeshPath path, bool planned, NavGapInfo gap)
        {
            if (botOwner == null)
            {
                return;
            }

            string detail;
            if (planned)
            {
                detail = $"已规划跨缺口（{gap?.Type.ToString() ?? "<未知类型>"}，"
                       + $"落点 {McsBenchmarkLog.FormatVector(gap?.FarPoint ?? targetPos)}）";
                _traces.Add(new McsNavPlanTrace(Time.time, botOwner.ProfileId.ToString(), true, detail));
                return;
            }

            // 只有"没规划出来"才值得解释 —— 这也顺带避免了每帧做一堆射线检测。
            // （所以"成功规划"这条路径**一条日志都不打**，见用户 2026-10-07 的"日志太长"。）
            detail = Explain(botOwner.Position, targetPos, path);
            _traces.Add(new McsNavPlanTrace(Time.time, botOwner.ProfileId.ToString(), false, detail));

            // 降噪：结论**变了**立刻打一条；结论没变则每 `RepeatLogIntervalSeconds` 秒才复述一次。
            // 原来只按 3 秒节流、不看到结论，一次导航测试能刷 60 条内容几乎一样的诊断。
            var now = Time.time;
            var signature = BuildConclusionSignature(detail);
            var conclusionChanged = !_lastConclusionByBot.TryGetValue(botOwner, out var lastSignature)
                                    || lastSignature != signature;

            if (!conclusionChanged
                && _nextLogTimeByBot.TryGetValue(botOwner, out var nextTime)
                && now < nextTime)
            {
                return;
            }

            _lastConclusionByBot[botOwner] = signature;
            _nextLogTimeByBot[botOwner] = now + RepeatLogIntervalSeconds;

            // 只打"结论"：起终点、路径长度、拐点、单位实测位置与指令目标**都已经在 `detail` 里**
            //（`Explain` 拼好了），前缀再写一遍"单位位置 / 指令目标"是纯重复（每行省 ~120 字符）。
            McsBenchmarkLog.Info($"翻越诊断 +{McsBenchmarkLog.ElapsedSeconds:F1}s "
                               + $"[{ShortId(botOwner.ProfileId.ToString())}] {detail}");
        }

        /// <summary>
        /// 把某个单位在本项期间的规划诊断列出来（不通过时拼进 evidence）。
        /// </summary>
        public static string Describe(BotOwner botOwner, float sinceTime)
        {
            if (botOwner == null)
            {
                return "（单位无效）";
            }

            var botPlayerId = botOwner.ProfileId.ToString();
            var parts = new List<string>();
            for (var index = _traces.Count - 1; index >= 0 && parts.Count < MaxTracesShown; index--)
            {
                var trace = _traces[index];
                if (trace.Time < sinceTime)
                {
                    continue;
                }

                if (trace.BotPlayerId != botPlayerId && trace.BotPlayerId != "<全局>")
                {
                    continue;
                }

                parts.Add($"[+{McsBenchmarkObservation.RaidRelativeTime(trace.Time):F1}s] "
                          + (trace.Planned ? "✔ " : "✘ ") + trace.Detail);
            }

            if (parts.Count == 0)
            {
                return "（本项期间没有规划记录 —— 说明它连「刷新移动目标」都没走到）";
            }

            parts.Reverse();
            return "\n      " + string.Join("\n      ", parts);
        }

        /// <summary>
        /// Match NavBridge's start point and keep the requested destination, even on partial paths.
        /// </summary>
        public static string Explain(Vector3 unitPos, Vector3 targetPos, NavMeshPath path)
        {
            var startPos = unitPos;
            var effectiveTarget = targetPos;
            var pathNote = $"路径：无（生产没给出 NavMeshPath）；"
                         + $"单位实测位置 {McsBenchmarkLog.FormatVector(unitPos)}，"
                         + $"指令目标 {McsBenchmarkLog.FormatVector(targetPos)}";

            if (path?.corners != null && path.corners.Length >= 2)
            {
                if ((path.corners[0] - unitPos).sqrMagnitude > 0.25f)
                {
                    path = new NavMeshPath();
                    NavMesh.CalculatePath(unitPos, targetPos, -1, path);
                }
                pathNote = $"路径 {PathLength(path.corners):F1}m / {path.corners.Length} 个拐点"
                         + $"（{McsBenchmarkLog.FormatVector(startPos)} → {McsBenchmarkLog.FormatVector(effectiveTarget)}，"
                         + $"status={path.status}）；单位实测位置 {McsBenchmarkLog.FormatVector(unitPos)}，"
                         + $"指令目标 {McsBenchmarkLog.FormatVector(targetPos)}";
            }

            return ExplainGates(startPos, effectiveTarget, path) + "；" + pathNote;
        }

        /// <summary>
        /// 逐道闸门的实现 —— 只接受"已经统一过来源"的起终点（见 <see cref="Explain"/>）。
        /// </summary>
        private static string ExplainGates(Vector3 startPos, Vector3 targetPos, NavMeshPath path)
        {
            var toTarget = targetPos - startPos;
            toTarget.y = 0f;
            var targetDistance = toTarget.magnitude;
            if (targetDistance < 1f)
            {
                return $"闸门1✘ 目标太近（{targetDistance:F2}m < 1m）";
            }

            var dir = toTarget / targetDistance;

            // 闸门2：正前方 15m 内要有"竖直的静态碰撞"（normal.y ≤ 0.7）
            if (!TryRaycastObstacle(startPos, dir, out var hit))
            {
                return "闸门2✘ 正前方 15m 内没打到竖直静态碰撞（打不到墙 ⇒ 不认为有可翻的障碍）";
            }

            var face = hit.point;
            var wallDistance = Vector3.Distance(startPos, face);
            var normalY = hit.normal.y;

            // 闸门3：目标必须在墙的另一侧
            var beyond = Vector3.Dot(targetPos - face, dir);
            if (beyond <= 0.3f)
            {
                return $"闸门3✘ 目标不在墙后（Dot={beyond:F2} ≤ 0.3，墙距 {wallDistance:F1}m）";
            }

            // 闸门4：不在黑名单
            if (NavGapExecutor.IsVaultBlacklisted(face))
            {
                return $"闸门4✘ 该墙位在翻越黑名单内（60s / 半径 1.5m）—— 墙距 {wallDistance:F1}m";
            }

            var height = Singleton<GlobalConfiguration>.Instance.VaultingSettings.MovesSettings.VaultSettings.MoveRestrictions.MaxHeight;
            if (!NavGapDetector.CanCrossFace(face, dir, startPos.y, height))
            {
                return $"闸门5✘ 障碍物正面没有可通过的开口（最大高度 {height:F2}m），墙距 {wallDistance:F1}m";
            }

            // 闸门6：墙后 0.4~2.5m 扫出"同层、且在墙后"的落点
            Vector3 farPoint = default;
            var found = false;
            var scanNote = new StringBuilder();
            for (var offset = 0.4f; offset <= 2.5f; offset += 0.3f)
            {
                var probe = face + dir * offset + Vector3.up * 0.6f;
                if (!Physics.Raycast(probe, Vector3.down, out var downHit, 6f, LayersMaskController.PlayerStaticCollisionsMask))
                {
                    scanNote.Append($"[{offset:F1}:无地面]");
                    continue;
                }

                if (downHit.point.y > startPos.y + 0.2f || downHit.normal.y < 0.7f)
                {
                    scanNote.Append($"[{offset:F1}:地面高出 {downHit.point.y - startPos.y:F2}m]");
                    continue;
                }

                if (NavMesh.SamplePosition(downHit.point, out var farSample, 1.5f, -1)
                    && Mathf.Abs(farSample.position.y - downHit.point.y) <= 0.25f
                    && NavGapDetector.CanStand(farSample.position)
                    && Mathf.Abs(farSample.position.y - startPos.y) < 0.6f
                    && Vector3.Dot(farSample.position - face, dir) > 0.3f)
                {
                    farPoint = farSample.position;
                    found = true;
                    break;
                }

                scanNote.Append($"[{offset:F1}:不在网格上/不同层]");
            }

            if (!found)
            {
                return $"闸门6✘ 墙后 0.4~2.5m 没找到同层落点（{scanNote}），墙距 {wallDistance:F1}m";
            }

            // 闸门7：站立点（墙前 0.4m）必须可达
            var standQuery = face - dir * 0.4f;
            standQuery.y = startPos.y;
            if (!NavMesh.SamplePosition(standQuery, out var standSample, 0.75f, -1))
            {
                return $"闸门7✘ 站立点（墙前 0.4m）不在导航网格上，墙距 {wallDistance:F1}m";
            }

            var toNearPath = new NavMeshPath();
            if (!NavMesh.CalculatePath(startPos, standSample.position, -1, toNearPath)
                || toNearPath.status != NavMeshPathStatus.PathComplete)
            {
                return $"闸门7✘ 从当前位置到站立点算不出完整路径（status={toNearPath.status}），墙距 {wallDistance:F1}m";
            }

            // 闸门8：翻了要"更省"（≥2m）—— 这一段是"主动选择绕路"的唯一合法理由
            if (path == null || !NavGapDetector.ValidVaultRoute(standSample.position, farPoint, targetPos, face, dir, toNearPath, path, false))
                return "闸门8✘ 起落空间、障碍厚度、后续路径或捷径收益不满足要求";
            var vaultLength = PathLength(toNearPath.corners) + Mathf.Max(2f, Vector3.Distance(standSample.position, farPoint));
            var drop = farPoint.y - startPos.y;
            if (path == null || path.status != NavMeshPathStatus.PathComplete)
            {
                return $"闸门1~7 全过 ⇒ 应当翻越（绕路路径状态={path?.status}，不做「省 2m」检查；"
                     + $"墙距 {wallDistance:F1}m，落点落差 {drop:F2}m）";
            }

            var fromFarPath = new NavMeshPath();
            if (!NavMesh.CalculatePath(farPoint, targetPos, -1, fromFarPath))
            {
                return $"闸门8✘ 从墙后落点算不出到目标的路径（墙距 {wallDistance:F1}m）";
            }

            vaultLength += PathLength(fromFarPath.corners);
            var walkLength = PathLength(path.corners);
            var saving = walkLength - vaultLength;
            if (saving < 2f)
            {
                return $"闸门8✘ 翻了不划算：绕路 {walkLength:F1}m vs 翻越 {vaultLength:F1}m，只省 {saving:F1}m（要求 ≥2m）"
                     + $" ⇒ Mcs 主动选择绕路（墙距 {wallDistance:F1}m，落点落差 {drop:F2}m）";
            }

            return $"闸门1~8 全过 ⇒ 应当翻越（绕路 {walkLength:F1}m vs 翻越 {vaultLength:F1}m，省 {saving:F1}m；"
                 + $"墙距 {wallDistance:F1}m，墙法线 y={normalY:F2}，落点落差 {drop:F2}m）";
        }

        public static void Reset()
        {
            _traces.Clear();
            _nextLogTimeByBot.Clear();
            _lastConclusionByBot.Clear();
        }

        /// <summary>
        /// 把结论压成一个"签名"（首段，例如 `闸门2✘`），用于"只在结论变化时立刻打一条"。
        /// 结论没变时只按 <see cref="RepeatLogIntervalSeconds"/> 复述一次，不再每 3 秒刷一遍。
        /// </summary>
        private static string BuildConclusionSignature(string detail)
        {
            if (string.IsNullOrEmpty(detail))
            {
                return "<空>";
            }

            var spaceIndex = detail.IndexOf(' ');
            var head = spaceIndex > 0 ? detail.Substring(0, spaceIndex) : detail;
            return head.Length <= 24 ? head : head.Substring(0, 24);
        }

        /// <summary>ProfileId 太长，日志里只留后 6 位。</summary>
        private static string ShortId(string profileId)
        {
            if (string.IsNullOrEmpty(profileId) || profileId.Length <= 6)
            {
                return profileId ?? "<null>";
            }

            return profileId.Substring(profileId.Length - 6);
        }

        /// <summary>与 `NavGapDetector.TryRaycastObstacle` 同款：在 0.5~1.4m 高度上朝目标方向打，取最近的非水平面。</summary>
        private static bool TryRaycastObstacle(Vector3 startPos, Vector3 dir, out RaycastHit hit)
        {
            hit = default;
            var found = false;
            var nearest = float.MaxValue;
            for (var height = 0.5f; height <= 1.4f; height += 0.3f)
            {
                if (!Physics.Raycast(startPos + Vector3.up * height, dir, out var candidate, 15f,
                        LayersMaskController.PlayerStaticCollisionsMask)
                    || candidate.collider == null)
                {
                    continue;
                }

                if (candidate.normal.y > 0.7f)
                {
                    continue;
                }

                if (candidate.distance < nearest)
                {
                    nearest = candidate.distance;
                    hit = candidate;
                    found = true;
                }
            }

            return found;
        }

        private static float PathLength(Vector3[] corners)
        {
            var total = 0f;
            for (var index = 0; index < corners.Length - 1; index++)
            {
                total += Vector3.Distance(corners[index], corners[index + 1]);
            }

            return total;
        }
    }
}
#endif
