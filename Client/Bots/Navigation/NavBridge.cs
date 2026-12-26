using System.Collections.Generic;
using Comfort.Common;
using EFT;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Bots.Navigation
{
    public class NavBridge
    {
        private readonly NavGapExecutor _executor = new NavGapExecutor();
        private NavGapInfo _gap;
        private Vector3 _gapTarget;
        private ENavPassage? _spawn;
        private int _spawnAttempts;
        private readonly NavMeshPath _detourPath = new NavMeshPath();
        private Vector3 _detourTarget;
        private Vector3 _detourPoint;
        private Vector3 _detourStart;
        private float _reuseDetourUntil;
        private Vector3 _lastBlockedPoint;
        private float _nextDetourTime;
        private float _detourEndTime;
        private float _avoidUntil;
        private float _nextReconnectTime;
        private Vector3 _reconnectTarget;

        public bool IsCrossing => _executor.IsCrossing;
        public bool IsApproaching => IsCrossing && !_executor.IsHoppingNow;
        public bool NeedsReplan => _gap != null && !IsCrossing;
        public Vector3[] Way => _gap?.Way;

        public bool HasDetour => _detourEndTime > 0f;

        internal static bool Arrived(Vector3 at, Vector3 target, float radius) =>
            Mathf.Abs(at.y - target.y) <= 0.65f && (at - target).sqrMagnitude <= radius * radius;

        internal static bool Connected(Vector3[] corners, Vector3 start, Vector3 end) => corners is { Length: > 1 }
            && (corners[0] - start).sqrMagnitude <= 0.16f && (corners[^1] - end).sqrMagnitude <= 0.16f;

        internal static bool TryLeg(Vector3 start, Vector3 end, out Vector3[] corners) =>
            BotPathFinderCorePoints.FindPath(start, end, out corners) && Connected(corners, start, end);

        internal static bool TryVia(Vector3 start, Vector3 target, Vector3[] via, out Vector3[] corners)
        {
            corners = null;
            var points = new List<Vector3> { start };
            for (var i = 0; i <= via.Length; i++)
            {
                var next = i == via.Length ? target : via[i];
                if ((points[^1] - next).sqrMagnitude < 0.04f) continue;
                if (!NavMesh.SamplePosition(next, out var hit, 0.4f, -1) || !TryLeg(points[^1], hit.position, out var leg)) return false;
                for (var j = 1; j < leg.Length; j++)
                    if ((points[^1] - leg[j]).sqrMagnitude > 0.000001f) points.Add(leg[j]);
            }
            corners = points.ToArray();
            return Connected(corners, start, target) && NavGapDetector.PathLength(corners) <= Vector3.Distance(start, target) * 2f + 120f;
        }

        internal bool TryRoute(BotOwner owner, Vector3 start, Vector3 target, NavMeshPath path, bool travel, out Vector3[] corners)
        {
            corners = path.corners;
            var complete = path.status == NavMeshPathStatus.PathComplete && Connected(corners, start, target);
            if (!complete && Arrived(start, target, 0.4f))
            {
                corners = [start];
                complete = true;
            }
            if (!complete && travel && (Time.time >= _nextReconnectTime || (target - _reconnectTarget).sqrMagnitude > 4f))
            {
                _nextReconnectTime = Time.time + 0.75f;
                _reconnectTarget = target;
                complete = TryReconnect(owner, start, target, corners, out corners);
            }
            if (!complete && Tools.BetterDestination(1.25f, target, out var nearby) && Arrived(nearby, target, 0.85f)
                && !Physics.Linecast(nearby + Vector3.up, target + Vector3.up, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore))
                complete = TryLeg(start, nearby, out corners);
            if (!complete) return false;
            return TrapAvoidanceMgr.Current == null || TrapAvoidanceMgr.Current.TryRoute(start, ref corners, corners.Length > 1 ? 1 : 0);
        }

        private bool TryReconnect(BotOwner owner, Vector3 start, Vector3 target, Vector3[] partial, out Vector3[] corners)
        {
            corners = null;
            var distance = Vector3.Distance(start, target);
            if (distance < 3f || !NavMesh.SamplePosition(start, out var origin, 0.4f, -1)
                || !NavMesh.SamplePosition(target, out var end, 0.4f, -1)) return false;
            var at = origin.position;
            var legs = new List<Vector3[]>();
            var remaining = distance;
            for (var i = 0; i < 6 && partial.Length > 1; i++)
            {
                var frontier = partial[^1];
                var nextDistance = Vector3.Distance(frontier, end.position);
                if (remaining - nextDistance < 1.5f || !TryLeg(at, frontier, out var leg)) break;
                legs.Add(leg);
                at = leg[^1];
                remaining = nextDistance;
                if (!NavMesh.CalculatePath(at, end.position, -1, _detourPath)) break;
                partial = _detourPath.corners;
                if (_detourPath.status != NavMeshPathStatus.PathComplete || !Connected(partial, at, end.position)) continue;
                legs.Add(partial);
                corners = BotPathFinderCorePoints.LinkWays(legs);
                if (ValidJoinedPath(start, target, ref corners)) return true;
                break;
            }
            var covers = Singleton<IBotGame>.Instance?.BotsController?.CoversData;
            var cores = covers?.AICorePointsHolder?.CorePoints;
            if (cores is { Count: > 0 } && owner.StartCorePoint != null)
            {
                try
                {
                    if (BotPathFinderCorePoints.CalculatePathFull(owner.StartCorePoint.ConnectionGroupId, start, target, covers, out corners)
                        == EPathCalcResult.PathComplete && ValidJoinedPath(start, target, ref corners)) return true;
                }
                catch (System.Exception e)
                {
                    McsLogger.LogDebug(e.Message);
                }
            }
            if (distance < 30f) return false;
            // 反向查询只提供候选位置，所有实际路段仍按前进方向验证。
            if (NavMesh.CalculatePath(end.position, origin.position, -1, _detourPath))
            {
                var reverse = _detourPath.corners;
                if (reverse.Length > 1 && (TryVia(start, target, [reverse[^1]], out corners)
                    || TryVia(start, target, [reverse[reverse.Length / 2]], out corners))) return true;
            }
            var middle = (target + start) * 0.5f;
            var offset = Vector3.Cross(Vector3.up, target - start).normalized * Mathf.Min(80f, distance * 0.15f);
            for (var i = -1; i <= 1; i++)
            {
                var probe = middle + offset * i;
                var anchor = probe;
                var best = distance * distance * 0.0625f;
                if (cores != null)
                {
                    foreach (var core in cores)
                    {
                        if (core == null || (core.Position - probe).sqrMagnitude >= best) continue;
                        best = (core.Position - probe).sqrMagnitude;
                        anchor = core.Position;
                    }
                }
                if (NavMesh.SamplePosition(anchor, out var hit, 2f, -1) && TryVia(start, target, [hit.position], out corners)) return true;
            }
            return false;
        }

        private static bool ValidJoinedPath(Vector3 start, Vector3 end, ref Vector3[] corners)
        {
            if (!Connected(corners, start, end)) return false;
            var compact = new List<Vector3> { corners[0] };
            for (var i = 1; i < corners.Length; i++)
                if ((corners[i] - compact[^1]).sqrMagnitude > 0.000001f) compact.Add(corners[i]);
            corners = compact.ToArray();
            return corners.Length > 1 && NavGapDetector.PathLength(corners) >= Vector3.Distance(start, end) * 0.5f;
        }

        internal static void ApplyRoute(BotOwner owner, Vector3[] corners, Vector3 point)
        {
            if (corners == null || corners.Length == 0 || (owner.Position - corners[0]).sqrMagnitude > 0.25f) return;
            if (corners.Length == 1)
            {
                owner.StopMove();
                owner.GoToSomePointData._pointhRefreshed = false;
                return;
            }
            var leg = new List<Vector3> { owner.Position };
            for (var i = 1; i < corners.Length; i++)
            {
                var delta = corners[i] - corners[i - 1];
                if (delta.sqrMagnitude < 0.000001f) continue;
                var t = Mathf.Clamp01(Vector3.Dot(point - corners[i - 1], delta) / delta.sqrMagnitude);
                if ((corners[i - 1] + delta * t - point).sqrMagnitude < 0.0001f)
                {
                    if ((leg[^1] - point).sqrMagnitude > 0.000001f) leg.Add(point);
                    if (leg.Count > 1)
                    {
                        owner.GoToByWay(leg.ToArray(), 0.22f);
                        owner.GoToSomePointData._pointhRefreshed = false;
                        owner.GoToSomePointData._lastRecalc = point;
                    }
                    return;
                }
                leg.Add(corners[i]);
            }
        }

        public bool CanContinueDetour(Vector3 target)
        {
            return Time.time < _detourEndTime && (target - _detourTarget).sqrMagnitude < 1f;
        }

        public bool FinishDetour(Vector3 position)
        {
            // 到达侧向点时，重新确认后半程没有被门或动态障碍截断。
            var valid = NavMesh.CalculatePath(position, _detourTarget, NavMesh.AllAreas, _detourPath)
                && _detourPath.status == NavMeshPathStatus.PathComplete
                && !ReturnsToBlockedPoint(_detourStart, _detourPath.corners);
            EndDetour(!valid);
            if (valid) _reuseDetourUntil = Time.time + 5f;
            return valid;
        }

        public void EndDetour(bool failed)
        {
            if (failed && HasDetour)
            {
                _reuseDetourUntil = 0f;
                _lastBlockedPoint = _detourPoint;
                _avoidUntil = Time.time + 10f;
            }
            _detourEndTime = 0f;
        }

        public bool TryPlanDetour(BotOwner botOwner, Vector3 target, out Vector3 point)
        {
            point = default;
            var time = Time.time;
            if (IsCrossing || time < _nextDetourTime || HasDetour)
            {
                return false;
            }
            _nextDetourTime = time + 3f;
            var start = botOwner.Position;
            var forward = botOwner.Mover.NormDirCurPoint;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f)
            {
                forward = target - start;
                forward.y = 0f;
            }
            if (forward.sqrMagnitude < 0.01f || !NavMesh.SamplePosition(target, out var end, 1f, NavMesh.AllAreas))
            {
                return false;
            }
            forward.Normalize();
            var right = Vector3.Cross(Vector3.up, forward);
            var minLength = float.MaxValue;
            // 4.1 没有中层导航图。以两侧的可达点拆分路径，拒绝把护航带回卡点的路段。
            var reuse = time < _reuseDetourUntil && (start - _detourStart).sqrMagnitude < 1f
                && (target - _detourTarget).sqrMagnitude < 1f;
            for (var i = reuse ? -1 : 0; i < 4; i++)
            {
                var side = (i % 2 == 0 ? 1f : -1f) * (i < 2 ? 2f : 4f);
                var query = i < 0 ? _detourPoint : start + right * side + forward * 0.5f;
                if (!NavMesh.SamplePosition(query, out var hit, 0.75f, NavMesh.AllAreas)
                    || Mathf.Abs(hit.position.y - start.y) > 0.5f || !NavGapDetector.CanStand(hit.position)
                    || (time < _avoidUntil && (hit.position - _lastBlockedPoint).sqrMagnitude < 2.25f)
                    || NavMesh.Raycast(start, hit.position, out _, NavMesh.AllAreas)
                    || TrapAvoidanceMgr.Blocked(start, hit.position)
                    || !NavGapDetector.CanWalkToPoint(start, hit.position)
                    || !NavMesh.CalculatePath(hit.position, end.position, NavMesh.AllAreas, _detourPath)
                    || _detourPath.status != NavMeshPathStatus.PathComplete)
                {
                    continue;
                }
                var corners = _detourPath.corners;
                if (corners.Length < 2 || ReturnsToBlockedPoint(start, corners))
                {
                    continue;
                }
                var length = Vector3.Distance(start, hit.position) + NavGapDetector.PathLength(corners);
                if (length < minLength)
                {
                    point = hit.position;
                    minLength = length;
                    if (i < 0) break;
                }
            }
            if (minLength == float.MaxValue)
            {
                return false;
            }
            _reuseDetourUntil = 0f;
            _detourStart = start;
            _detourTarget = target;
            _detourPoint = point;
            _detourEndTime = time + 5f;
            return true;
        }

        public static float GetRemainingDistance(BotOwner botOwner, Vector3 target)
        {
            var path = botOwner.Mover.ActualPathController?.CurPath;
            if (path == null || path.CurIndex < 0 || path.CurIndex >= path.Length
                || (path.LastCorner() - botOwner.GoToSomePointData.Point).sqrMagnitude > 4f)
            {
                return float.PositiveInfinity;
            }
            var distance = Vector3.Distance(botOwner.Position, path.CurrentCorner());
            for (var i = path.CurIndex + 1; i < path.Length; i++)
            {
                distance += Vector3.Distance(path.GetPoint(i - 1), path.GetPoint(i));
            }
            // 远处目标按段接近，不能把中间点的剩余距离当成全程。
            return distance + Vector3.Distance(path.LastCorner(), target);
        }

        internal static bool ReturnsToBlockedPoint(Vector3 blocked, Vector3[] corners)
        {
            for (var i = 1; i < corners.Length; i++)
            {
                var dir = corners[i] - corners[i - 1];
                if (dir.sqrMagnitude < 0.0001f)
                {
                    continue;
                }
                var t = Mathf.Clamp01(Vector3.Dot(blocked - corners[i - 1], dir) / dir.sqrMagnitude);
                if ((corners[i - 1] + dir * t - blocked).sqrMagnitude < 1f)
                {
                    return true;
                }
            }
            return false;
        }

        private bool TrySpawnExit(BotOwner owner, Vector3 target, out NavGapInfo gap)
        {
            gap = null;
            var start = owner.Position;
            var map = owner.GetPlayer.Location;
            if (!_spawn.HasValue)
            {
                _spawn = NavGapDetector.SpawnAt(map, start);
                var lead = owner.GetMcsBotPlayerData()?.McsAILeadPlayer;
                if (_spawn == ENavPassage.None && lead != null && (lead.SpawnPosition - start).sqrMagnitude <= 36f)
                    _spawn = NavGapDetector.SpawnAt(map, lead.SpawnPosition);
                if (!NavGapDetector.Inside(_spawn.Value, start)) _spawn = ENavPassage.None;
            }
            if (_spawn != ENavPassage.None && !NavGapDetector.Inside(_spawn.Value, start)) _spawn = ENavPassage.None;
            if (_spawn != ENavPassage.None && _spawnAttempts < 4 && !NavGapDetector.Inside(_spawn.Value, target))
            {
                var site = _spawn.Value;
                if (site == ENavPassage.Office && _executor.FailedOffice) site = ENavPassage.Crate;
                if (NavGapDetector.TryExit(site, start, target, out gap)
                    || site == ENavPassage.Office && NavGapDetector.TryExit(ENavPassage.Crate, start, target, out gap))
                {
                    _spawnAttempts++;
                    return true;
                }
            }
            return map == "factory4_day" && start.z < 44f && start.y is > 0.65f and < 1.9f
                && (start - new Vector3(14.5f, 1.25f, 42.5f)).sqrMagnitude < 144f
                && (NavGapDetector.Inside(ENavPassage.Office, target) || (target - new Vector3(23.764f, 1.362f, 68.938f)).sqrMagnitude < 4f)
                && NavGapDetector.TryExit(ENavPassage.OfficeEntry, start, target, out gap);
        }

        public bool TryPlanStepDown(BotOwner botOwner, Vector3 targetPos, NavMeshPath path)
        {
            if (IsCrossing || HasDetour)
            {
                return false;
            }

            if (Time.time < _executor.NextPlanCooldownUntil)
            {
                return false;
            }

            var start = botOwner.Position;
            if (path.corners.Length > 0 && (path.corners[0] - start).sqrMagnitude > 0.25f)
            {
                // Compare both options from the same real starting point, not a velocity projection.
                path = new NavMeshPath();
                NavMesh.CalculatePath(start, targetPos, -1, path);
            }
            var disconnected = path.status != NavMeshPathStatus.PathComplete || !Connected(path.corners, start, targetPos);
            if (!(disconnected && TrySpawnExit(botOwner, targetPos, out var gap)) && !NavGapDetector.TryDetectGap(start, targetPos, path, out gap)
                || TrapAvoidanceMgr.Blocked(gap.NearPoint, gap.FarPoint))
            {
                return false;
            }

            _gapTarget = targetPos;
            _gap = gap;
            _executor.Begin(gap, botOwner);
            return true;
        }

        public bool ShouldAbort(Vector3 targetPos)
        {
            if (_gap == null)
            {
                return true;
            }

            if (_executor.IsHoppingNow || (targetPos - _gapTarget).sqrMagnitude < 1f)
            {
                return false;
            }

            var edge = _gap.NearPoint;
            var toTarget = targetPos - edge;
            toTarget.y = 0f;

            var across = _gap.FarPoint - edge;
            across.y = 0f;
            return Vector3.Dot(toTarget, across) <= 0f || (_gap.Type == ENavGapType.StepDown && targetPos.y > edge.y - 0.25f)
                || toTarget.magnitude > 20f;
        }

        public void Cancel()
        {
            _nextReconnectTime = 0f;
            _executor.Cancel();
            _gap = null;
            _detourEndTime = 0f;
            _reuseDetourUntil = 0f;
        }
    }
}
