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
            if (length < 0.1f || maxHeight <= 0f)
            {
                return false;
            }

            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            var minimum = Mathf.Max(0.35f, end.y - start.y);
            for (var height = maxHeight; height >= minimum; height -= 0.15f)
            {
                var bottom = start + Vector3.up * (height + BodyRadius + 0.02f);
                var top = bottom + Vector3.up * 0.34f;
                if (!Physics.CheckCapsule(bottom, top, BodyRadius, mask, QueryTriggerInteraction.Ignore)
                    && !Physics.CapsuleCast(bottom, top, BodyRadius, travel / length, length, mask, QueryTriggerInteraction.Ignore))
                {
                    return true;
                }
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
                || !CanStand(near) || !CanStand(far) || !HasOpening(near, far, limits.MaxHeight))
            {
                return false;
            }

            var across = far - near;
            across.y = 0f;
            if (Vector3.Dot(across.normalized, dir) < 0.8f)
            {
                return false;
            }

            if (!climb && limits.MaxLength > 0f)
            {
                var back = far;
                back.y = face.y;
                if (Physics.Raycast(back, -dir, out var rear, across.magnitude, LayersMaskController.PlayerStaticCollisionsMask,
                    QueryTriggerInteraction.Ignore) && Vector3.Dot(rear.point - face, dir) > limits.MaxLength + 0.05f)
                {
                    return false;
                }
            }

            var onward = new NavMeshPath();
            if (!NavMesh.CalculatePath(far, target, -1, onward) || onward.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            if (original.status != NavMeshPathStatus.PathComplete)
            {
                return true;
            }

            var cost = PathLength(approach.corners) + Mathf.Max(2f, Vector3.Distance(near, far)) + PathLength(onward.corners);
            return PathLength(original.corners) - cost >= 2f;
        }

        public static bool TryDetectGap(Vector3 startPos, Vector3 targetPos, NavMeshPath path, out NavGapInfo gap, BotOwner owner = null)
        {
            if (TryDetectPlayerHint(owner, startPos, targetPos, path, out gap))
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
                return TryBridge(owner, startPos, targetPos, path.corners, out gap)
                    || TryDetectStepDownOnPartial(targetPos, path, out gap);
            }

            if (path.status is NavMeshPathStatus.PathInvalid or NavMeshPathStatus.PathComplete)
            {
                return TryDetectStepDownOnDetour(startPos, targetPos, path, out gap);
            }

            gap = null;
            return false;
        }

        private static readonly (Vector3 Pos, ENavPassage Passage)[] _spawnPoints =
        [
            (new(-2.814f, -2.598f, 18.476f), ENavPassage.Cistern), (new(-4.302f, -2.598f, 14.318f), ENavPassage.Cistern),
            (new(-6.689f, -2.598f, 17.303f), ENavPassage.Cistern), (new(-6.471f, -2.598f, 15.79f), ENavPassage.Cistern),
            (new(-5.58f, -2.598f, 14.757f), ENavPassage.Cistern), (new(12.63f, 1.797f, 60.15f), ENavPassage.Office),
            (new(10.23f, 1.14f, 58.76f), ENavPassage.Office), (new(12.56f, 1.21f, 52.73f), ENavPassage.Office),
            (new(14.018f, 1.19f, 58.119f), ENavPassage.Office), (new(13.76f, 1.1f, 54.64f), ENavPassage.Office),
            (new(274.053f, 4.782f, 518.326f), ENavPassage.Bedroom), (new(273.202f, 4.781f, 516.697f), ENavPassage.Bedroom),
            (new(274.738f, 4.782f, 517.334f), ENavPassage.Bedroom), (new(275.417f, 4.782f, 516.126f), ENavPassage.Bedroom),
            (new(272.043f, 4.773f, 516.173f), ENavPassage.Bedroom)
        ];

        internal static ENavPassage SpawnAt(string map, Vector3 pos)
        {
            if (map is not ("factory4_day" or "factory4_night" or "TarkovStreets"))
            {
                return ENavPassage.None;
            }

            foreach (var point in _spawnPoints)
            {
                if ((map == "TarkovStreets") == (point.Passage == ENavPassage.Bedroom)
                    && (point.Pos - pos).sqrMagnitude <= 0.49f)
                {
                    return point.Passage;
                }
            }

            return ENavPassage.None;
        }

        internal static bool Inside(ENavPassage passage, Vector3 p) => passage switch
        {
            ENavPassage.Cistern => p.x is > -7.6f and < -0.35f && p.y is > -3.15f and < -2f && p.z is > 13f and < 20f,
            ENavPassage.Office or ENavPassage.Crate => p.x is > 7.5f and < 34.5f && p.z is > 44.9f and < 67.5f
                && (p.y is > 0.7f and < 2f || p.y is > 3.7f and < 5.5f && p.z > 48.25f),
            ENavPassage.Bedroom => p.x is > 268f and < 277f && p.z is > 507f and < 521f && p.y is > 4.35f and < 6f,
            _ => false
        };

        internal static bool Beyond(ENavPassage passage, Vector3 p) => passage switch
        {
            ENavPassage.Cistern => p.x > -0.35f && p.y is > -3.1f and < -2f && p.z is > 14.7f and < 16.6f,
            ENavPassage.Office => p.x is > 13.7f and < 15.7f && p.z < 43.95f && p.y is > 0.7f and < 1.8f,
            ENavPassage.OfficeEntry => p.x is > 13.5f and < 15.6f && p.z > 45.2f && p.y is > 0.7f and < 1.8f,
            ENavPassage.Crate => p.x is > 11.2f and < 13.6f && p.z < 48.25f && p.y is > 4.2f and < 5.25f,
            ENavPassage.Bedroom => p.x > 275.4f && p.y is > 3.1f and < 4.2f && p.z is > 507f and < 510f,
            _ => false
        };

        internal static bool TryExit(BotOwner owner, ENavPassage passage, Vector3 start, Vector3 target, out NavGapInfo gap)
        {
            gap = null;
            (Vector3 near, Vector3 far) = passage switch
            {
                ENavPassage.Cistern => (new Vector3(-3.35f, -2.61f, 15.94f), new Vector3(0.3f, -2.66f, 15.69f)),
                ENavPassage.Office => (new Vector3(14.23f, 1.17f, 45.85f), new Vector3(14.5f, 1.25f, 42.5f)),
                ENavPassage.OfficeEntry => (new Vector3(14.5f, 1.25f, 42.5f), new Vector3(14.23f, 1.17f, 45.85f)),
                ENavPassage.Crate => (new Vector3(11.08f, 4.08f, 50.91f), new Vector3(12f, 4.54f, 46.8f)),
                ENavPassage.Bedroom => (new Vector3(271.2208f, 4.8005f, 511.8036f), new Vector3(277.176f, 3.681f, 508.704f)),
                _ => (Vector3.zero, Vector3.zero)
            };
            if (passage == ENavPassage.None || IsBlocked(owner, near, far) || !Supported(near, out near) || !Supported(far, out far)
                || !NavMesh.SamplePosition(near, out var entry, 0.38f, -1) || !NavMesh.SamplePosition(far, out var exit, 0.45f, -1)
                || !CanStand(exit.position) || !Beyond(passage, exit.position))
            {
                return false;
            }

            Vector3[] approach = [start];
            if (!NavBridge.Arrived(start, entry.position, 0.32f) && !NavBridge.TryLeg(start, entry.position, out approach))
            {
                return false;
            }

            if (!NavBridge.Arrived(exit.position, target, 0.65f) && !NavBridge.TryLeg(exit.position, target, out _))
            {
                return false;
            }

            if (TrapAvoidanceMgr.Current != null && !TrapAvoidanceMgr.Current.TryRoute(owner, start, ref approach, 1))
            {
                return false;
            }

            var result = new NavGapInfo
            {
                Passage = passage,
                Type = ENavGapType.Crouch,
                NearPoint = entry.position,
                FarPoint = exit.position,
                Way = BuildWay(approach, exit.position)
            };
            if (passage == ENavPassage.Cistern)
            {
                var bend = new Vector3(-2.7f, -2.61f, 15.94f);
                var lip = new Vector3(-1.45f, -2.61f, 15.69f);
                if (!Corridor(near, bend, 1.25f, owner) || !Corridor(bend, lip, 1.25f, owner) || !Corridor(lip, far, 1.25f, owner))
                {
                    return false;
                }
            }
            else if (passage == ENavPassage.Bedroom)
            {
                if (!Supported(Bed, out _) || !Supported(Sill, out _) || IsBlocked(owner, near, Bed) || IsBlocked(owner, Bed, Sill)
                    || IsBlocked(owner, Sill, far) || !HasOpening(Bed, Sill, 0.5f))
                {
                    return false;
                }

                result.Type = ENavGapType.StepUp;
            }
            else
            {
                var crate = passage == ENavPassage.Crate;
                var delta = (crate ? Crate : far) - near;
                delta.y = 0f;
                var mask = LayersMaskController.PlayerStaticCollisionsMask;
                if (!Physics.Raycast(near + Vector3.up * 0.65f, delta.normalized, out var face, delta.magnitude, mask, QueryTriggerInteraction.Ignore)
                    || face.collider.GetComponentInParent<EFT.Interactive.Door>() != null || !HasOpening(near, near + delta, 1.2f))
                {
                    return false;
                }

                if (crate)
                {
                    if (!Supported(Crate, out _) || !Supported(Window, out _) || IsBlocked(owner, near, Crate) || IsBlocked(owner, Window, far))
                    {
                        return false;
                    }
                }
                else
                {
                    if (face.point.z is < 43.4f or > 45.25f || Physics.SphereCast(near + Vector3.up * 1.55f, 0.12f,
                        delta.normalized, out _, delta.magnitude, mask, QueryTriggerInteraction.Ignore))
                    {
                        return false;
                    }

                    var strip = new Vector3(14.36f, 1.992f, 44.56f);
                    if (Supported(strip, out var top) && (strip - top).sqrMagnitude <= 0.0025f
                        && Physics.Raycast(strip + Vector3.up * 0.2f, Vector3.down, out var sill, 0.3f, mask, QueryTriggerInteraction.Ignore)
                        && (sill.point - strip).sqrMagnitude <= 0.0025f && sill.normal.y >= 0.75f
                        && sill.collider.GetComponentInParent<EFT.Interactive.Door>() == null)
                    {
                        result.Sill = sill.collider;
                    }
                }
                result.Obstacle = face.collider;
                result.ObstacleFace = face.point;
                result.Type = crate ? ENavGapType.StepUp : ENavGapType.Vault;
            }
            gap = result;
            return true;
        }

        internal static readonly Vector3 Crate = new(12.05f, 5.18f, 49.68f);
        internal static readonly Vector3 Window = new(12.35f, 5.18f, 49.55f);
        internal static readonly Vector3 Bed = new(272.602f, 5.62f, 509.696f);
        internal static readonly Vector3 Sill = new(272.8385f, 5.3228f, 508.1544f);
        private static bool IsBlocked(BotOwner owner, Vector3 near, Vector3 far) => NavGapExecutor.IsVaultBlacklisted(near) || TrapAvoidanceMgr.Blocked(near, far, owner);

        internal static float SignalNormal(float degrees) => degrees is > 0f and <= 90f
            ? Mathf.Cos(Mathf.Min(45f, degrees) * Mathf.Deg2Rad) : 0.75f;

        internal static bool Supported(Vector3 point, out Vector3 floor, float minNormal = 0.75f)
        {
            floor = default;
            if (!Physics.Raycast(point + Vector3.up * 0.38f, Vector3.down, out var hit, 0.78f,
                LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore)
                || hit.normal.y < minNormal || hit.collider.GetComponentInParent<EFT.Interactive.Door>() != null)
            {
                return false;
            }

            floor = hit.point;
            return true;
        }

        internal static bool StreetCurb(string map, string exit, Vector3 start, Vector3 end) => map == "TarkovStreets" && exit == "E9_sniper"
            && NavBridge.Arrived(end, new(-202.6806f, 0.5688f, 31.0659f), 0.08f) && start.z < end.z
            && NavBridge.Arrived(start, new(-202.6665f, 0.7412f, 30.2945f), 0.55f);

        internal static bool SignalCorridor(BotOwner owner, string exit, Vector3 from, Vector3 to)
        {
            if (Corridor(from, to, 1.8f, owner, true))
            {
                return true;
            }

            var player = owner.GetPlayer;
            if (!StreetCurb(player.Location, exit, from, to) || TrapAvoidanceMgr.Blocked(from, to, owner))
            {
                return false;
            }

            var body = player.MovementContext.CharacterController;
            var normal = SignalNormal(body.slopeLimit);
            if (!Supported(from, out var top, normal) || !Supported(to, out var floor, normal)
                || top.y - floor.y is < 0.1f or > 0.25f || !NavBridge.Arrived(floor, to, 0.12f)
                || !Supported(Vector3.Lerp(top, floor, 0.5f), out var middle, normal) || Mathf.Abs(middle.y - floor.y) > 0.04f)
            {
                return false;
            }

            var lip = new Vector3(floor.x, top.y, floor.z);
            var radius = Mathf.Max(0.24f, body.radius);
            var bottom = Vector3.up * (radius + 0.09f);
            var head = Vector3.up * (Mathf.Max(1.8f, body.height) - radius);
            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            bool Free(Vector3 p) => !Physics.CheckCapsule(p + bottom, p + head, radius, mask, QueryTriggerInteraction.Ignore);
            bool Sweep(Vector3 a, Vector3 b) => !Physics.CapsuleCast(a + bottom, a + head, radius, (b - a).normalized,
                Vector3.Distance(a, b), mask, QueryTriggerInteraction.Ignore);
            return Free(top) && Free(lip) && Free(floor) && !TrapAvoidanceMgr.Blocked(top, lip, owner)
                && !TrapAvoidanceMgr.Blocked(lip, floor, owner) && Sweep(top, lip) && Sweep(lip, top) && Sweep(lip, floor) && Sweep(floor, lip);
        }

        internal static bool Corridor(Vector3 from, Vector3 to, float height, BotOwner owner = null, bool signal = false)
        {
            var radius = signal ? Mathf.Max(0.24f, owner.GetPlayer.MovementContext.CharacterController.radius) : 0.24f;
            var normal = signal ? SignalNormal(owner.GetPlayer.MovementContext.CharacterController.slopeLimit) : 0.75f;
            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            var steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(from, to) / 0.25f));
            if (steps > (signal ? 40 : 24) || TrapAvoidanceMgr.Blocked(from, to, owner))
            {
                return false;
            }

            var last = from;
            for (var i = 0; i <= steps; i++)
            {
                var expected = Vector3.Lerp(from, to, (float)i / steps);
                if (!Supported(expected, out var floor, normal) || Mathf.Abs(floor.y - last.y) > 0.3f
                    || signal && (Mathf.Abs(floor.y - expected.y) > 0.36f || TrapAvoidanceMgr.Blocked(last, floor, owner)))
                {
                    return false;
                }

                var bottom = floor + Vector3.up * (radius + 0.09f);
                var top = floor + Vector3.up * (height - radius);
                var delta = last - floor;
                if (Physics.CheckCapsule(bottom, top, radius, mask, QueryTriggerInteraction.Ignore)
                    || (i > 0 && Physics.CapsuleCast(bottom, top, radius, delta.normalized, delta.magnitude, mask, QueryTriggerInteraction.Ignore))
                    || signal && i > 0 && Physics.CapsuleCast(bottom + delta, top + delta, radius, -delta.normalized, delta.magnitude, mask, QueryTriggerInteraction.Ignore))
                {
                    return false;
                }

                last = floor;
            }
            return Mathf.Abs(last.y - to.y) <= 0.3f;
        }

        internal static bool UnevenFloor(float first, float second, float third) => Mathf.Abs(first) >= 0.14f
            || Mathf.Abs(second - first) >= 0.14f || Mathf.Abs(third - second) >= 0.14f || Mathf.Abs(third) >= 0.28f;

        internal static float ProbeFraction(float distance, float length) =>
            length > 0.0001f && distance >= 0f && distance <= length ? distance / length : -1f;

        // 只推进采样游标，不推进 BotMover。每个落脚点从上一个实际地面高度继续向前找。
        internal static bool UnevenAhead(Vector3 at, AbstractBotPath path)
        {
            if (!Supported(at, out var start))
            {
                return true;
            }

            var index = path.CurIndex;
            var position = start;
            var previous = 0f;
            for (var sample = 0; sample < 3; sample++)
            {
                var remaining = 0.45f;
                var limit = index + 5;
                while (true)
                {
                    if (index >= path.Length)
                    {
                        return false;
                    }

                    if (index >= limit)
                    {
                        return true;
                    }

                    var leg = path.GetPoint(index) - position;
                    leg.y = 0f;
                    var length = leg.magnitude;
                    var fraction = ProbeFraction(remaining, length);
                    if (fraction >= 0f)
                    {
                        position += leg * fraction;
                        break;
                    }
                    position += leg;
                    remaining -= length;
                    index++;
                }
                if (!Supported(position, out var foot))
                {
                    return true;
                }

                var rise = foot.y - start.y;
                if (Mathf.Abs(rise - previous) >= 0.14f || Mathf.Abs(rise) >= 0.28f)
                {
                    return true;
                }

                previous = rise;
                position = foot;
            }
            return false;
        }

        internal static bool RisingRun(float travelled, float across, float rise) => travelled is >= 4f and <= 12f
            && across >= 3f && across <= travelled + 0.01f && across >= travelled * 0.62f
            && rise >= 1.4f && rise >= across * 0.42f && rise <= travelled;

        internal static bool RisingBends(Vector3 start, Vector3[] road)
        {
            var last = start;
            var length = 0f;
            for (var i = 1; i < road.Length && i <= 8 && length < 11.99f; i++)
            {
                var leg = road[i] - last;
                if (leg.y < -0.8f)
                {
                    break;
                }

                var end = last + Vector3.ClampMagnitude(leg, 12f - length);
                length += Vector3.Distance(last, end);
                if (RisingRun(length, Vector3.ProjectOnPlane(end - start, Vector3.up).magnitude, end.y - start.y))
                {
                    return true;
                }

                last = end;
            }
            return false;
        }

        internal static bool GroundEntry(BotOwner owner, Vector3[] road, float distance)
        {
            if (road.Length < 2 || !Supported(road[0], out var last) || Mathf.Abs(last.y - road[0].y) > 0.32f)
            {
                return false;
            }

            for (var i = 1; i < road.Length && distance > 0.01f; i++)
            {
                var leg = Vector3.ProjectOnPlane(road[i] - last, Vector3.up);
                var length = Mathf.Min(distance, leg.magnitude);
                var count = Mathf.CeilToInt(length / 0.25f);
                if (count == 0)
                {
                    continue;
                }

                var step = leg.normalized * (length / count);
                for (var j = 0; j < count; j++)
                {
                    if (!Supported(last + step, out var floor) || Mathf.Abs(floor.y - last.y) > 0.2f || !CanStand(floor)
                        || !TrainSweep(last, floor, false) || TrapAvoidanceMgr.Blocked(last, floor, owner))
                    {
                        return false;
                    }

                    last = floor;
                }
                if (length >= leg.magnitude && Mathf.Abs(last.y - road[i].y) > 0.4f)
                {
                    return false;
                }

                distance -= length;
            }
            return distance <= 0.01f;
        }

        internal static bool OpenLeaf(Vector3 at, Vector3 next, out RaycastHit hit)
        {
            var delta = next - at;
            var reach = Mathf.Min(1.2f, delta.magnitude);
            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            return (Physics.Raycast(at + Vector3.up, delta, out hit, reach, mask, QueryTriggerInteraction.Ignore)
                || Physics.SphereCast(at + Vector3.up, 0.14f, delta, out hit, reach, mask, QueryTriggerInteraction.Ignore))
                && Mathf.Abs(hit.normal.y) < 0.2f && hit.collider.GetComponentInParent<EFT.Interactive.Door>()?.DoorState == EFT.Interactive.EDoorState.Open;
        }

        internal static bool BusTread(float step, float drift, float height, float rise) => Mathf.Abs(step) <= 0.3f
            && Mathf.Abs(drift) <= 0.4f && height >= Mathf.Min(0f, rise) - 0.1f && height <= Mathf.Max(0f, rise) + 0.1f;

        internal static bool BusSteps(BotOwner owner, Vector3 start, Vector3 end) => BusSteps(owner, start, end, out _);

        internal static bool BusSteps(BotOwner owner, Vector3 start, Vector3 end, out bool wall)
        {
            wall = false;
            var rise = end.y - start.y;
            var count = Mathf.CeilToInt(Vector3.Distance(start, end) / 0.2f);
            if (count is < 1 or > 12 || Mathf.Abs(rise) > 1.3f || !CanStand(start) || !CanStand(end))
            {
                return false;
            }

            var last = start;
            for (var i = 1; i <= count; i++)
            {
                var probe = Vector3.Lerp(start, end, (float)i / count);
                if (!Supported(new(probe.x, last.y, probe.z), out var next) || !BusTread(next.y - last.y, next.y - probe.y, next.y - start.y, rise))
                {
                    return false;
                }

                var bend = next.y >= last.y ? new Vector3(last.x, next.y, last.z) : new Vector3(next.x, last.y, next.z);
                if (!CanStand(bend) || !CanStand(next) || !Clear(last, bend) || !Clear(bend, next))
                {
                    wall = true;
                    return false;
                }
                last = next;
            }
            return (last - end).sqrMagnitude <= 0.0025f;

            bool Clear(Vector3 a, Vector3 b) => !TrapAvoidanceMgr.Blocked(a, b, owner) && ((a - b).sqrMagnitude < 0.000001f
                || !Physics.CapsuleCast(a + Vector3.up * 0.33f, a + Vector3.up * 1.51f, 0.24f, b - a,
                    Vector3.Distance(a, b), LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore));
        }

        internal static bool TrainStep(float run, float rise) => run is >= 0.2f and <= 2.4f && Mathf.Abs(rise) <= 1.3f
            && run * run + rise * rise <= 2.4f * 2.4f;

        internal static bool TrainClimb(float run, float rise, float limit, float alignment) => TrainStep(run, rise)
            && run >= 0.5f && rise >= 0.6f && rise <= limit && alignment >= 0.8f;

        internal static bool TrainBanks(float before, float after) => before >= 0f && after >= 0f
            && Mathf.Min(before, after) <= 0.21f && before + after <= 0.401f;

        internal static bool TrainJumpSpan(float run, float rise) => run is >= 0.55f and <= 2.25f && Mathf.Abs(rise) <= 0.28f;

        private static bool TrainSweep(Vector3 from, Vector3 to, bool crouch)
        {
            var delta = to - from;
            return delta.sqrMagnitude < 0.000001f || !Physics.CapsuleCast(from + Vector3.up * 0.32f,
                from + Vector3.up * (crouch ? 1.02f : 1.45f), 0.23f, delta, delta.magnitude,
                LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore);
        }

        // T398、T400 的门槛存在窄缝。逐点找两边真实踏板，并扫过整个身体高度。
        internal static bool TrainSeam(BotOwner owner, Vector3 start, Vector3 end, bool crouch)
        {
            var high = Mathf.Max(start.y, end.y);
            var a = new Vector3(start.x, high, start.z);
            var b = new Vector3(end.x, high, end.z);
            var length = Vector3.Distance(a, b);
            if (length is < 0.01f or > 2.4f || Mathf.Abs(start.y - end.y) > 0.24f || TrapAvoidanceMgr.Blocked(start, end, owner)
                || !Fits(start) || !Fits(end) || !Fits(a) || !Fits(b) || !TrainSweep(start, a, crouch)
                || !TrainSweep(a, b, crouch) || !TrainSweep(b, end, crouch))
            {
                return false;
            }

            var count = Mathf.CeilToInt(length / 0.05f);
            var axis = (b - a).normalized;
            for (var i = 0; i <= count; i++)
            {
                var p = Vector3.Lerp(a, b, (float)i / count);
                if (!Fits(p))
                {
                    return false;
                }

                if (Tread(p))
                {
                    continue;
                }

                if (!TrainBanks(Bank(p, -axis, Vector3.Distance(p, a)), Bank(p, axis, Vector3.Distance(p, b))))
                {
                    return false;
                }
            }
            return true;

            bool Fits(Vector3 p) => !Physics.CheckCapsule(p + Vector3.up * 0.32f, p + Vector3.up * (crouch ? 1.02f : 1.45f),
                0.23f, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore);
            bool Tread(Vector3 p) => Supported(p, out var foot) && Mathf.Abs(foot.y - high) <= 0.25f && Fits(foot);
            float Bank(Vector3 p, Vector3 dir, float available)
            {
                for (var j = 1; j <= 10; j++)
                {
                    var offset = Mathf.Min(available, j * 0.04f);
                    if (Tread(p + dir * offset))
                    {
                        return offset;
                    }

                    if (offset >= available)
                    {
                        break;
                    }
                }
                return float.PositiveInfinity;
            }
        }

        internal static bool TrainJump(BotOwner owner, Vector3 start, Vector3 end)
        {
            var flat = Vector3.ProjectOnPlane(end - start, Vector3.up);
            if (!TrainJumpSpan(flat.magnitude, end.y - start.y) || !CanStand(start) || !CanStand(end)
                || !Supported(end + flat.normalized * 0.28f, out var beyond) || Mathf.Abs(beyond.y - end.y) > 0.12f
                || !CanStand(beyond) || TrapAvoidanceMgr.Blocked(start, beyond, owner))
            {
                return false;
            }

            var previous = start;
            for (var i = 1; i <= 10; i++)
            {
                var t = i / 10f;
                var point = Vector3.Lerp(start, end, t) + Vector3.up * (2f * t * (1f - t));
                if (!CanStand(point) || !TrainSweep(previous, point, false) || TrapAvoidanceMgr.Blocked(previous, point, owner))
                {
                    return false;
                }

                previous = point;
            }
            return true;
        }

        internal static bool TrainLip(BotOwner owner, Vector3 edge, Vector3 floor, Vector3 outward, out RaycastHit face)
        {
            face = default;
            if (!Singleton<GlobalConfiguration>.Instantiated || owner.GetPlayer.VaultingComponent == null
                || owner.GetPlayer.VaultingGameplayRestrictions == null || TrapAvoidanceMgr.Blocked(edge, floor, owner))
            {
                return false;
            }

            var limit = Singleton<GlobalConfiguration>.Instance.VaultingSettings.MovesSettings.ClimbSettings.MoveRestrictions.MaxHeight;
            var flat = Vector3.ProjectOnPlane(floor - edge, Vector3.up);
            return TrainClimb(flat.magnitude, floor.y - edge.y, limit, Vector3.Dot(flat.normalized, -outward))
                && ClimbOpening(edge, floor, flat, limit, out face, out _) && !NavGapExecutor.IsVaultBlacklisted(face.point);
        }

        internal static bool BusClear(BotOwner owner, Vector3 edge, Vector3 floor, bool sideDoor, out RaycastHit face, out string issue)
        {
            face = default;
            issue = "span";
            var flat = Vector3.ProjectOnPlane(floor - edge, Vector3.up);
            var rise = floor.y - edge.y;
            if (flat.magnitude is < 0.5f or > 2f || TrapAvoidanceMgr.Blocked(edge, floor, owner))
            {
                return false;
            }

            if (sideDoor || Mathf.Abs(rise) <= 0.5f)
            {
                issue = "wallOrSteps";
                return Mathf.Abs(rise) <= 1.3f && (Corridor(edge, floor, 1.75f, owner) || sideDoor && BusSteps(owner, edge, floor));
            }
            issue = "height";
            if (rise < 0.6f || !Singleton<GlobalConfiguration>.Instantiated)
            {
                return false;
            }

            var limit = Singleton<GlobalConfiguration>.Instance.VaultingSettings.MovesSettings.ClimbSettings.MoveRestrictions.MaxHeight;
            if (rise > limit)
            {
                return false;
            }

            return ClimbOpening(edge, floor, flat, limit, out face, out issue);
        }

        private static bool ClimbOpening(Vector3 edge, Vector3 floor, Vector3 flat, float limit, out RaycastHit face, out string issue)
        {
            issue = "face";
            var dir = flat.normalized;
            if (!TryRaycastObstacle(edge, dir, out face) || face.distance < 0.05f || face.distance > flat.magnitude - 0.3f
                || face.collider.GetComponentInParent<EFT.Interactive.Door>() != null
                || Vector3.Dot(dir, Vector3.ProjectOnPlane(-face.normal, Vector3.up).normalized) < 0.8f)
            {
                return false;
            }

            issue = "climbOpening";
            return HasOpening(edge, floor, limit);
        }

        internal static bool BridgeSpan(Vector3 near, Vector3 far)
        {
            var delta = far - near;
            return Mathf.Abs(delta.y) <= 0.5f && delta.x * delta.x + delta.z * delta.z is >= 0.01f and <= 6.25f;
        }

        internal static bool HasPassageAhead(BotOwner owner, Vector3 start, Vector3 edge, Vector3 target)
        {
            var reverse = new NavMeshPath();
            if (!NavMesh.CalculatePath(target, start, -1, reverse) || reverse.status != NavMeshPathStatus.PathPartial
                || reverse.corners is not { Length: > 0 } corners)
            {
                return false;
            }

            var far = corners[^1];
            return BridgeSpan(edge, far) && Vector3.Dot(far - edge, target - edge) > 0f && CanStand(far)
                && Corridor(edge, far, 0.7f, owner) && (NavBridge.Arrived(far, target, 0.4f) || NavBridge.TryLeg(far, target, out _));
        }

        private static bool TryBridge(BotOwner owner, Vector3 start, Vector3 target, Vector3[] approach, out NavGapInfo gap)
        {
            gap = null;
            if (approach.Length == 0 || (approach[0] - start).sqrMagnitude > 0.16f)
            {
                return false;
            }

            var near = approach[^1];
            var reverse = new NavMeshPath();
            if ((start - near).sqrMagnitude > 144f || !NavMesh.CalculatePath(target, start, -1, reverse)
                || reverse.status != NavMeshPathStatus.PathPartial || reverse.corners.Length == 0)
            {
                return false;
            }

            return TryPassage(owner, start, near, reverse.corners[^1], target, out gap);
        }

        internal static bool TryPassage(BotOwner owner, Vector3 start, Vector3 near, Vector3 far, Vector3 target, out NavGapInfo gap)
        {
            gap = null;
            if (!BridgeSpan(near, far) || NavGapExecutor.IsVaultBlacklisted(near) || !CanStand(far)
                || Vector3.Dot(far - near, target - near) <= 0f)
            {
                return false;
            }

            Vector3[] approach = [start];
            if (!NavBridge.Arrived(start, near, 0.28f) && !NavBridge.TryLeg(start, near, out approach))
            {
                return false;
            }

            if (!NavBridge.Arrived(far, target, 0.4f) && !NavBridge.TryLeg(far, target, out _))
            {
                return false;
            }

            var type = Corridor(near, far, 1.75f, owner) ? ENavGapType.Bridge
                : Corridor(near, far, 1.25f, owner) ? ENavGapType.Crouch
                : Corridor(near, far, 0.7f, owner) ? ENavGapType.Crawl : ENavGapType.None;
            if (type == ENavGapType.None)
            {
                return false;
            }

            gap = new NavGapInfo { Type = type, NearPoint = near, FarPoint = far, Way = BuildWay(approach, far) };
            return true;
        }

        private static bool TryDetectPlayerHint(BotOwner owner, Vector3 startPos, Vector3 targetPos, NavMeshPath path, out NavGapInfo gap)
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
            if (!PlayerVaultHints.TryFind(startPos, dir, out var hint, 10f, path.status != NavMeshPathStatus.PathComplete))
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

            if (hint.Type is ENavGapType.Crawl or ENavGapType.Crouch or ENavGapType.Bridge)
            {
                return TryPassage(owner, startPos, nearSample.position, farSample.position, targetPos, out gap);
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
                || !ValidVaultRoute(nearSample.position, farSample.position, targetPos, obstacle.point, forward, toNearPath, path, climb))
            {
                return false;
            }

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

            if (!ValidVaultRoute(standSample.position, farPoint, targetPos, face, dir, toNearPath, path, true))
            {
                return false;
            }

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

            if (!ValidVaultRoute(standSample.position, farPoint, targetPos, face, dir, toNearPath, path, false))
            {
                return false;
            }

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

            if (!TryGetDropLanding(edge, targetPos, out var landing, out _))
            {
                return false;
            }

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

            if (!TryGetDropLanding(edge, targetPos, out var landing, out var remaining))
            {
                return false;
            }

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
            if (dir.sqrMagnitude < 0.01f || !CanStand(edge))
            {
                return false;
            }

            var limit = Mathf.Min(dir.magnitude + 0.35f, 2.5f);
            dir.Normalize();
            var mask = LayersMaskController.PlayerStaticCollisionsMask;
            for (var d = 0.4f; d <= limit; d += 0.3f)
            {
                var probe = edge + dir * d;
                if (!Physics.Raycast(probe + Vector3.up * 0.25f, Vector3.down, out var hit, 5.25f, mask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                if (hit.normal.y < 0.7f || edge.y - hit.point.y < 0.25f
                    || !NavMesh.SamplePosition(hit.point, out var sample, 0.5f, -1)
                    || Mathf.Abs(sample.position.y - hit.point.y) > 0.2f || edge.y - sample.position.y < 0.25f
                    || edge.y - sample.position.y > 5f || !CanStand(sample.position))
                {
                    continue;
                }

                var horizontal = sample.position - edge;
                horizontal.y = 0f;
                if (Vector3.Dot(horizontal, dir) < 0.2f)
                {
                    continue;
                }

                if (Physics.CapsuleCast(edge + Vector3.up * 0.32f, edge + Vector3.up * 1.45f, BodyRadius,
                    horizontal.normalized, horizontal.magnitude, mask, QueryTriggerInteraction.Ignore))
                {
                    return false;
                }

                if (Physics.CheckCapsule(sample.position + Vector3.up * 0.32f, edge + horizontal + Vector3.up * 1.45f,
                    BodyRadius, mask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                var onward = new NavMeshPath();
                if (!NavMesh.CalculatePath(sample.position, target, -1, onward) || onward.status != NavMeshPathStatus.PathComplete)
                {
                    continue;
                }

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
