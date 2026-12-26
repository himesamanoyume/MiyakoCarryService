using EFT;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Bots.Navigation
{
    public class NavBridge
    {
        private readonly NavGapExecutor _executor = new NavGapExecutor();
        private NavGapInfo _gap;
        private readonly NavMeshPath _detourPath = new NavMeshPath();
        private Vector3 _detourTarget;
        private Vector3 _detourPoint;
        private Vector3 _detourStart;
        private float _reuseDetourUntil;
        private Vector3 _lastBlockedPoint;
        private float _nextDetourTime;
        private float _detourEndTime;
        private float _avoidUntil;

        public bool IsCrossing => _executor.IsCrossing;
        public bool IsApproaching => IsCrossing && !_executor.IsHoppingNow;
        public bool NeedsReplan => _gap != null && !IsCrossing;
        public Vector3[] Way => _gap?.Way;

        public float CrossingSince { get; private set; } = -999f;
        public bool HasDetour => _detourEndTime > 0f;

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
            // 仅在卡住后尝试侧向绕行，拒绝把护航带回卡点的路段。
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
            if (!NavGapDetector.TryDetectGap(start, targetPos, path, out var gap)
                || (gap.Type != ENavGapType.StepDown && gap.Type != ENavGapType.StepUp && gap.Type != ENavGapType.Vault))
            {
                return false;
            }

            _gap = gap;
            _executor.Begin(gap, botOwner);
            CrossingSince = Time.time;
            return true;
        }

        public bool ShouldAbort(Vector3 targetPos)
        {
            if (_gap == null)
            {
                return true;
            }

            if (_executor.IsHoppingNow)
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
            _executor.Cancel();
            _gap = null;
            _detourEndTime = 0f;
            _reuseDetourUntil = 0f;
            CrossingSince = -999f;
        }

        public void CancelFor(float cooldownSeconds)
        {
            Cancel();
            _executor.SetNextPlanCooldown(cooldownSeconds);
        }
    }
}
