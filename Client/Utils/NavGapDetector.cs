using Comfort.Common;
using EFT;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Mgrs;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Utils
{
    public static class NavGapDetector
    {
        private const float BodyRadius = 0.21f;

        internal static bool CanStand(Vector3 point)
        {
            return !Physics.CheckCapsule(point + Vector3.up * 0.32f, point + Vector3.up * 1.45f,
                BodyRadius, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore);
        }

        internal static bool CanWalkToPoint(Vector3 start, Vector3 end)
        {
            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            var direction = end - start;
            if (direction.sqrMagnitude < 0.01f || Physics.CapsuleCast(start + Vector3.up * 0.4f, start + Vector3.up * 1.45f,
                BodyRadius, direction.normalized, direction.magnitude, mask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }
            for (var i = 1; i <= 3; i++)
            {
                var position = Vector3.Lerp(start, end, i / 3f);
                if (!Physics.Raycast(position + Vector3.up * 0.45f, Vector3.down, out var hit, 0.9f, mask, QueryTriggerInteraction.Ignore)
                    || hit.normal.y < 0.7f)
                {
                    return false;
                }
            }
            return true;
        }

        // Sweep across the front plane. A point sampled behind a thin wall misses the wall entirely.
        internal static bool HasOpening(Vector3 start, Vector3 end, float maxHeight)
        {
            var travel = end - start;
            travel.y = 0f;
            var length = travel.magnitude;
            if (length < 0.1f || maxHeight <= 0f) return false;
            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            for (var height = maxHeight; height >= 0.35f; height -= 0.15f)
            {
                var bottom = start + Vector3.up * (height + BodyRadius + 0.02f);
                var top = bottom + Vector3.up * 0.34f;
                if (!Physics.CheckCapsule(bottom, top, BodyRadius, mask, QueryTriggerInteraction.Ignore)
                    && !Physics.CapsuleCast(bottom, top, BodyRadius, travel / length, length, mask, QueryTriggerInteraction.Ignore))
                    return true;
            }
            return false;
        }

        internal static bool CanCrossFace(Vector3 face, Vector3 dir, float ground, float maxHeight)
        {
            face.y = ground;
            return HasOpening(face - dir * 0.45f, face + dir * 0.3f, maxHeight);
        }

        internal static bool ValidVaultRoute(Vector3 near, Vector3 far, Vector3 target, Vector3 face, Vector3 dir,
            NavMeshPath approach, NavMeshPath original, bool climb)
        {
            var moves = Singleton<GlobalConfiguration>.Instance.VaultingSettings.MovesSettings;
            var limits = climb ? moves.ClimbSettings.MoveRestrictions : moves.VaultSettings.MoveRestrictions;
            if (Vector3.Dot(near - face, dir) >= -0.05f || Vector3.Dot(far - face, dir) <= 0.15f
                || Vector3.Dot(far - face, dir) > 2.6f || far.y - near.y > limits.MaxHeight
                || !CanStand(near) || !CanStand(far) || !HasOpening(near, far, limits.MaxHeight)) return false;

            var across = far - near;
            across.y = 0f;
            if (Vector3.Dot(across.normalized, dir) < 0.8f) return false;
            if (!climb && limits.MaxLength > 0f)
            {
                var back = far;
                back.y = face.y;
                if (Physics.Raycast(back, -dir, out var rear, across.magnitude, LayersMaskController.PlayerStaticCollisionsMask,
                    QueryTriggerInteraction.Ignore) && Vector3.Dot(rear.point - face, dir) > limits.MaxLength + 0.05f) return false;
            }

            var onward = new NavMeshPath();
            if (!NavMesh.CalculatePath(far, target, -1, onward) || onward.status != NavMeshPathStatus.PathComplete) return false;
            if (original.status != NavMeshPathStatus.PathComplete) return true;
            var cost = PathLength(approach.corners) + Mathf.Max(2f, Vector3.Distance(near, far)) + PathLength(onward.corners);
            return PathLength(original.corners) - cost >= 2f;
        }

        public static bool TryDetectGap(Vector3 startPos, Vector3 targetPos, NavMeshPath path, out NavGapInfo gap)
        {
            if (TryDetectPlayerHint(startPos, targetPos, path, out gap))
            {
                return true;
            }

            if (TryDetectStepUp(startPos, targetPos, path, out gap))
            {
                return true;
            }

            if (TryDetectVault(startPos, targetPos, path, out gap))
            {
                return true;
            }

            if (path.status == NavMeshPathStatus.PathPartial)
            {
                return TryBridge(startPos, targetPos, path.corners, out gap)
                    || TryDetectStepDownOnPartial(targetPos, path, out gap);
            }

            if (path.status is NavMeshPathStatus.PathInvalid or NavMeshPathStatus.PathComplete)
            {
                return TryDetectStepDownOnDetour(startPos, targetPos, path, out gap);
            }

            gap = null;
            return false;
        }

        internal static bool Supported(Vector3 point, out Vector3 floor)
        {
            floor = default;
            if (!Physics.Raycast(point + Vector3.up * 0.38f, Vector3.down, out var hit, 0.78f,
                LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore)
                || hit.normal.y < 0.75f || hit.collider.GetComponentInParent<EFT.Interactive.Door>() != null) return false;
            floor = hit.point;
            return true;
        }

        internal static bool Corridor(Vector3 from, Vector3 to, float height)
        {
            const float radius = 0.24f;
            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            var steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(from, to) / 0.25f));
            if (steps > 24 || TrapAvoidanceMgr.Blocked(from, to)) return false;
            var last = from;
            for (var i = 0; i <= steps; i++)
            {
                if (!Supported(Vector3.Lerp(from, to, (float)i / steps), out var floor) || Mathf.Abs(floor.y - last.y) > 0.3f) return false;
                var bottom = floor + Vector3.up * (radius + 0.09f);
                var top = floor + Vector3.up * (height - radius);
                var delta = last - floor;
                if (Physics.CheckCapsule(bottom, top, radius, mask, QueryTriggerInteraction.Ignore)
                    || (i > 0 && Physics.CapsuleCast(bottom, top, radius, delta.normalized, delta.magnitude, mask, QueryTriggerInteraction.Ignore))) return false;
                last = floor;
            }
            return Mathf.Abs(last.y - to.y) <= 0.3f;
        }

        internal static bool BridgeSpan(Vector3 near, Vector3 far)
        {
            var delta = far - near;
            return Mathf.Abs(delta.y) <= 0.5f && delta.x * delta.x + delta.z * delta.z is >= 0.01f and <= 6.25f;
        }

        private static bool TryBridge(Vector3 start, Vector3 target, Vector3[] approach, out NavGapInfo gap)
        {
            gap = null;
            if (approach.Length == 0 || (approach[0] - start).sqrMagnitude > 0.16f) return false;
            var near = approach[^1];
            var reverse = new NavMeshPath();
            if ((start - near).sqrMagnitude > 144f || !NavMesh.CalculatePath(target, start, -1, reverse)
                || reverse.status != NavMeshPathStatus.PathPartial || reverse.corners.Length == 0) return false;
            return TryPassage(start, near, reverse.corners[^1], target, out gap);
        }

        internal static bool TryPassage(Vector3 start, Vector3 near, Vector3 far, Vector3 target, out NavGapInfo gap)
        {
            gap = null;
            if (!BridgeSpan(near, far) || NavGapExecutor.IsVaultBlacklisted(near) || !CanStand(far)
                || Vector3.Dot(far - near, target - near) <= 0f) return false;
            Vector3[] approach = [start];
            if (!NavBridge.Arrived(start, near, 0.28f) && !NavBridge.TryLeg(start, near, out approach)) return false;
            if (!NavBridge.Arrived(far, target, 0.4f) && !NavBridge.TryLeg(far, target, out _)) return false;
            var type = Corridor(near, far, 1.75f) ? ENavGapType.Bridge
                : Corridor(near, far, 1.25f) ? ENavGapType.Crouch
                : Corridor(near, far, 0.7f) ? ENavGapType.Crawl : ENavGapType.None;
            if (type == ENavGapType.None) return false;
            gap = new NavGapInfo { Type = type, NearPoint = near, FarPoint = far, Way = BuildWay(approach, far) };
            return true;
        }

        private static bool TryDetectPlayerHint(Vector3 startPos, Vector3 targetPos, NavMeshPath path, out NavGapInfo gap)
        {
            gap = null;
            var toTarget = targetPos - startPos;
            toTarget.y = 0f;
            var targetDistance = toTarget.magnitude;
            if (targetDistance < 1f)
            {
                return false;
            }

            var dir = toTarget / targetDistance;
            if (!PlayerVaultHints.TryFind(startPos, dir, out var hint, 10f))
            {
                return false;
            }

            if (NavGapExecutor.IsVaultBlacklisted(hint.StartPos))
            {
                return false;
            }

            if (!NavMesh.SamplePosition(hint.StartPos, out var nearSample, 0.75f, -1) || !NavMesh.SamplePosition(hint.EndPos, out var farSample, 1f, -1))
            {
                return false;
            }

            if (Vector3.Dot(farSample.position - startPos, dir) <= Vector3.Dot(nearSample.position - startPos, dir))
            {
                return false;
            }

            var toNearPath = new NavMeshPath();
            if (!NavMesh.CalculatePath(startPos, nearSample.position, -1, toNearPath) || toNearPath.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            var forward = farSample.position - nearSample.position;
            forward.y = 0f;
            forward.Normalize();
            var climb = farSample.position.y - nearSample.position.y >= 0.6f;
            if (!TryRaycastObstacle(nearSample.position, forward, out var obstacle)
                || NavGapExecutor.IsVaultBlacklisted(obstacle.point)
                || !ValidVaultRoute(nearSample.position, farSample.position, targetPos, obstacle.point, forward, toNearPath, path, climb)) return false;

            gap = new NavGapInfo
            {
                Type = climb ? ENavGapType.StepUp : ENavGapType.Vault,
                Obstacle = obstacle.collider,
                ObstacleFace = obstacle.point,
                NearPoint = nearSample.position,
                FarPoint = farSample.position,
                Way = BuildWay(toNearPath.corners, farSample.position),
            };
            return true;
        }

        private static bool TryDetectStepUp(Vector3 startPos, Vector3 targetPos, NavMeshPath path, out NavGapInfo gap)
        {
            gap = null;
            if (path.status == NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            var toTarget = targetPos - startPos;
            toTarget.y = 0f;
            var targetDistance = toTarget.magnitude;
            if (targetDistance < 1f)
            {
                return false;
            }

            var dir = toTarget / targetDistance;
            if (!TryRaycastObstacle(startPos, dir, out var hit))
            {
                return false;
            }

            var face = hit.point;
            if (Vector3.Dot(targetPos - face, dir) <= 0.3f)
            {
                return false;
            }

            if (NavGapExecutor.IsVaultBlacklisted(face))
            {
                return false;
            }

            var climbMaxHeight = Singleton<GlobalConfiguration>.Instance.VaultingSettings.MovesSettings.ClimbSettings.MoveRestrictions.MaxHeight;
            if (climbMaxHeight <= 0f)
            {
                return false;
            }

            if (!CanCrossFace(face, dir, startPos.y, climbMaxHeight))
            {
                return false;
            }

            Vector3 farPoint = default;
            var found = false;
            for (var offset = 0.4f; offset <= 2.5f; offset += 0.3f)
            {
                var probe = face + dir * offset + Vector3.up * 2f;
                if (!Physics.Raycast(probe, Vector3.down, out var downHit, 8f, LayersMaskController.PlayerStaticCollisionsMask))
                {
                    continue;
                }

                var stepHeight = downHit.point.y - startPos.y;
                if (stepHeight < 0.6f || stepHeight > climbMaxHeight || downHit.normal.y < 0.7f)
                {
                    continue;
                }

                if (NavMesh.SamplePosition(downHit.point, out var farSample, 1f, -1)
                    && Mathf.Abs(farSample.position.y - downHit.point.y) <= 0.25f
                    && CanStand(farSample.position)
                    && farSample.position.y - startPos.y >= 0.6f
                    && farSample.position.y - startPos.y <= climbMaxHeight
                    && Vector3.Dot(farSample.position - face, dir) > 0.3f)
                {
                    farPoint = farSample.position;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }

            var standQuery = face - dir * 0.4f;
            standQuery.y = startPos.y;
            if (!NavMesh.SamplePosition(standQuery, out var standSample, 0.75f, -1))
            {
                return false;
            }

            var toNearPath = new NavMeshPath();
            if (!NavMesh.CalculatePath(startPos, standSample.position, -1, toNearPath) || toNearPath.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            if (!ValidVaultRoute(standSample.position, farPoint, targetPos, face, dir, toNearPath, path, true)) return false;
            gap = new NavGapInfo
            {
                Type = ENavGapType.StepUp,
                Obstacle = hit.collider,
                ObstacleFace = face,
                NearPoint = standSample.position,
                FarPoint = farPoint,
                Way = BuildWay(toNearPath.corners, farPoint),
            };
            return true;
        }

        private static bool TryDetectVault(Vector3 startPos, Vector3 targetPos, NavMeshPath path, out NavGapInfo gap)
        {
            gap = null;
            var toTarget = targetPos - startPos;
            toTarget.y = 0f;
            var targetDistance = toTarget.magnitude;
            if (targetDistance < 1f)
            {
                return false;
            }

            var dir = toTarget / targetDistance;
            if (!TryRaycastObstacle(startPos, dir, out var hit))
            {
                return false;
            }

            var face = hit.point;
            if (Vector3.Dot(targetPos - face, dir) <= 0.3f)
            {
                return false;
            }

            if (NavGapExecutor.IsVaultBlacklisted(face))
            {
                return false;
            }

            var height = Singleton<GlobalConfiguration>.Instance.VaultingSettings.MovesSettings.VaultSettings.MoveRestrictions.MaxHeight;
            if (!CanCrossFace(face, dir, startPos.y, height))
            {
                return false;
            }

            Vector3 farPoint = default;
            var found = false;
            for (var offset = 0.4f; offset <= 2.5f; offset += 0.3f)
            {
                var probe = face + dir * offset + Vector3.up * 0.6f;
                if (!Physics.Raycast(probe, Vector3.down, out var downHit, 6f, LayersMaskController.PlayerStaticCollisionsMask))
                {
                    continue;
                }

                if (downHit.point.y > startPos.y + 0.2f || downHit.normal.y < 0.7f)
                {
                    continue;
                }

                if (NavMesh.SamplePosition(downHit.point, out var farSample, 1.5f, -1)
                    && Mathf.Abs(farSample.position.y - downHit.point.y) <= 0.25f
                    && CanStand(farSample.position)
                    && Mathf.Abs(farSample.position.y - startPos.y) < 0.6f
                    && Vector3.Dot(farSample.position - face, dir) > 0.3f)
                {
                    farPoint = farSample.position;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }

            var standQuery = face - dir * 0.4f;
            standQuery.y = startPos.y;
            if (!NavMesh.SamplePosition(standQuery, out var standSample, 0.75f, -1))
            {
                return false;
            }

            var toNearPath = new NavMeshPath();
            if (!NavMesh.CalculatePath(startPos, standSample.position, -1, toNearPath) || toNearPath.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            if (!ValidVaultRoute(standSample.position, farPoint, targetPos, face, dir, toNearPath, path, false)) return false;

            gap = new NavGapInfo
            {
                Type = ENavGapType.Vault,
                Obstacle = hit.collider,
                ObstacleFace = face,
                NearPoint = standSample.position,
                FarPoint = farPoint,
                Way = BuildWay(toNearPath.corners, farPoint),
            };
            return true;
        }

        private static bool TryRaycastObstacle(Vector3 startPos, Vector3 dir, out RaycastHit hit)
        {
            hit = default;
            var found = false;
            var nearest = float.MaxValue;
            for (var height = 0.5f; height <= 1.4f; height += 0.3f)
            {
                if (!Physics.Raycast(startPos + Vector3.up * height, dir, out var candidate, 15f, LayersMaskController.PlayerStaticCollisionsMask)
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

        internal static float PathLength(Vector3[] corners)
        {
            var total = 0f;
            for (var i = 0; i < corners.Length - 1; i++)
            {
                total += Vector3.Distance(corners[i], corners[i + 1]);
            }

            return total;
        }

        private static bool TryDetectStepDownOnPartial(Vector3 targetPos, NavMeshPath path, out NavGapInfo gap)
        {
            gap = null;
            if (path.corners.Length == 0)
            {
                return false;
            }

            var edge = path.corners[path.corners.Length - 1];
            var edgeToTarget = targetPos - edge;
            edgeToTarget.y = 0f;
            if (targetPos.y >= edge.y - 0.25f || edgeToTarget.magnitude > 15f)
            {
                return false;
            }

            var drop = edge.y - targetPos.y;
            if (drop > 5f)
            {
                return false;
            }

            if (!TryGetDropLanding(edge, targetPos, out var landing, out _)) return false;
            gap = BuildGap(edge, landing, path.corners);
            return true;
        }

        private static bool TryDetectStepDownOnDetour(Vector3 startPos, Vector3 targetPos, NavMeshPath path, out NavGapInfo gap)
        {
            gap = null;
            var complete = path.status == NavMeshPathStatus.PathComplete;
            if (targetPos.y >= startPos.y - 0.25f)
            {
                return false;
            }

            var dir = targetPos - startPos;
            dir.y = 0f;
            if (dir.magnitude < 0.5f)
            {
                return false;
            }

            dir.Normalize();
            var edge = startPos;
            var edgeDist = 0f;
            var maxProbe = Mathf.Min(15f, Vector3.Dot(targetPos - startPos, dir));
            for (var d = 0.5f; d <= maxProbe; d += 0.5f)
            {
                var q = startPos + dir * d;
                q.y = startPos.y;
                if (!NavMesh.SamplePosition(q, out var sample, 1f, -1) || Mathf.Abs(sample.position.y - startPos.y) > 0.25f)
                {
                    break;
                }

                edge = sample.position;
                edgeDist = d;
            }

            var edgeToTarget = targetPos - edge;
            edgeToTarget.y = 0f;
            if (edgeToTarget.magnitude > 8f)
            {
                return false;
            }

            var drop = edge.y - targetPos.y;
            if (drop < 0.25f || drop > 5f)
            {
                return false;
            }

            Vector3[] toEdgeCorners;
            float toEdgeLen;
            if (edgeDist <= 0.01f)
            {
                toEdgeCorners = new[] { startPos };
                toEdgeLen = 0f;
            }
            else
            {
                var toEdgePath = new NavMeshPath();
                if (!NavMesh.CalculatePath(startPos, edge, -1, toEdgePath) || toEdgePath.status != NavMeshPathStatus.PathComplete)
                {
                    return false;
                }

                toEdgeLen = PathLength(toEdgePath.corners);
                if (toEdgeLen > edgeDist + 2.5f)
                {
                    return false;
                }

                toEdgeCorners = toEdgePath.corners;
            }

            if (!TryGetDropLanding(edge, targetPos, out var landing, out var remaining)) return false;
            if (complete && PathLength(path.corners) - (toEdgeLen + Vector3.Distance(edge, landing) + remaining) < 2f)
            {
                return false;
            }

            gap = BuildGap(edge, landing, toEdgeCorners);
            return true;
        }

        private static bool TryGetDropLanding(Vector3 edge, Vector3 target, out Vector3 landing, out float remaining)
        {
            landing = default;
            remaining = 0f;
            var dir = target - edge;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f || !CanStand(edge)) return false;
            var limit = Mathf.Min(dir.magnitude + 0.35f, 2.5f);
            dir.Normalize();
            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            for (var d = 0.4f; d <= limit; d += 0.3f)
            {
                var probe = edge + dir * d;
                if (!Physics.Raycast(probe + Vector3.up * 0.25f, Vector3.down, out var hit, 5.25f, mask, QueryTriggerInteraction.Ignore)) continue;
                if (hit.normal.y < 0.7f || edge.y - hit.point.y < 0.25f
                    || !NavMesh.SamplePosition(hit.point, out var sample, 0.5f, -1)
                    || Mathf.Abs(sample.position.y - hit.point.y) > 0.2f || edge.y - sample.position.y < 0.25f
                    || edge.y - sample.position.y > 5f || !CanStand(sample.position)) continue;

                var horizontal = sample.position - edge;
                horizontal.y = 0f;
                if (Vector3.Dot(horizontal, dir) < 0.2f) continue;
                if (Physics.CapsuleCast(edge + Vector3.up * 0.32f, edge + Vector3.up * 1.45f, BodyRadius,
                    horizontal.normalized, horizontal.magnitude, mask, QueryTriggerInteraction.Ignore)) return false;
                if (Physics.CheckCapsule(sample.position + Vector3.up * 0.32f, edge + horizontal + Vector3.up * 1.45f,
                    BodyRadius, mask, QueryTriggerInteraction.Ignore)) continue;
                var onward = new NavMeshPath();
                if (!NavMesh.CalculatePath(sample.position, target, -1, onward) || onward.status != NavMeshPathStatus.PathComplete) continue;
                landing = sample.position;
                remaining = PathLength(onward.corners);
                return true;
            }
            return false;
        }

        private static NavGapInfo BuildGap(Vector3 nearPoint, Vector3 farPoint, Vector3[] corners)
        {
            return new NavGapInfo
            {
                Type = ENavGapType.StepDown,
                NearPoint = nearPoint,
                FarPoint = farPoint,
                Way = BuildWay(corners, farPoint),
            };
        }

        private static Vector3[] BuildWay(Vector3[] corners, Vector3 farPoint)
        {
            var way = new Vector3[corners.Length + 1];
            System.Array.Copy(corners, way, corners.Length);
            way[^1] = farPoint;
            return way;
        }
    }
}
