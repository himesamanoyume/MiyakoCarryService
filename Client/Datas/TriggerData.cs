
using System.Collections.Generic;
using EFT;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Datas
{
    public abstract class TriggerData : WorldData
    {
        protected List<Collider> _colliders;

        public override Vector3 GetPos()
        {
            return TryFloor(null, null, out var floor) ? floor : Vector3.zero;
        }

        private static bool ValidTrigger(Collider shape) => shape != null && shape.enabled && shape.gameObject.activeInHierarchy
            && shape.isTrigger && shape.TryCast<MeshCollider>() is not { convex: false };

        internal static bool BodyContact(Player player, Collider shape, Vector3 feet)
        {
            if (player == null || !ValidTrigger(shape))
            {
                return false;
            }

            var body = player.MovementContext.CharacterController;
            var radius = Mathf.Min(body.radius, body.height * 0.5f);
            var center = body.bounds.center + (feet - player.Position);
            return radius > 0f && (shape.ClosestPoint(center) - center).sqrMagnitude < radius * radius;
        }

        internal static bool LiveContact(Player player, Collider shape)
        {
            if (player == null || !ValidTrigger(shape))
            {
                return false;
            }

            var search = player.GetTriggerColliderSearcher();
            var layer = 1 << shape.gameObject.layer;
            if (search == null || !search.IsEnabled || search._collider == null || (search._castLayerMask.value & layer) == 0)
            {
                return false;
            }

            var body = player.CharacterController.bounds;
            foreach (var hit in Physics.OverlapBox(body.center, body.extents, search._collider.transform.rotation, layer, QueryTriggerInteraction.Collide))
            {
                if (hit == shape)
                {
                    return true;
                }
            }

            return false;
        }

        internal bool Inside(Vector3 at)
        {
            if (_colliders == null)
            {
                return false;
            }

            foreach (var shape in _colliders)
            {
                if (ValidTrigger(shape) && ContainsBody(shape, at))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsBody(Collider shape, Vector3 floor) => TrapAvoidanceMgr.Contains(shape, floor + Vector3.up * 0.75f)
            || TrapAvoidanceMgr.Contains(shape, floor + Vector3.up * 0.1f);

        internal static Vector3 Probe(BoxCollider box, int index)
        {
            var cell = index % 9;
            var fraction = index < 9 ? 0.4f : 0.2f;
            return box.transform.TransformPoint(box.center + new Vector3((cell % 3 - 1) * box.size.x * fraction,
                0f, (cell / 3 - 1) * box.size.z * fraction));
        }

        internal bool TryFloor(BotOwner owner, Vector3? preferred, out Vector3 result)
        {
            result = default;
            if (_colliders == null)
            {
                return false;
            }

            var best = float.PositiveInfinity;
            var budget = 48;
            var pathBudget = 6;
            var reachable = false;
            foreach (var shape in _colliders)
            {
                if (!ValidTrigger(shape))
                {
                    continue;
                }

                var bounds = shape.bounds;
                var box = shape.TryCast<BoxCollider>();
                for (var i = -1; i < 18 && budget > 0; i++)
                {
                    if (i == -1 && !preferred.HasValue || i == 13)
                    {
                        continue;
                    }

                    budget--;
                    var probe = i == -1 ? preferred.Value : box != null ? Probe(box, i) : bounds.center;
                    if (i > 0 && box == null)
                    {
                        break;
                    }

                    var origin = probe;
                    origin.y = i < 0 ? probe.y + 0.45f : bounds.max.y + 0.1f;
                    if (!Physics.Raycast(origin, Vector3.down, out var hit, Mathf.Max(0.5f, origin.y - bounds.min.y + 0.45f),
                        LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore) || hit.normal.y < 0.75f
                        || hit.collider.GetComponentInParent<EFT.Interactive.Door>() != null || !NavMesh.SamplePosition(hit.point, out var mesh, 0.4f, -1)
                        || !ContainsBody(shape, mesh.position) || !NavGapDetector.CanStand(mesh.position)
                        || TrapAvoidanceMgr.Blocked(mesh.position, mesh.position, owner))
                    {
                        continue;
                    }

                    var score = (mesh.position - (preferred ?? bounds.center)).sqrMagnitude;
                    if (score >= best && reachable)
                    {
                        continue;
                    }

                    var connected = owner == null || NavBridge.Arrived(owner.Position, mesh.position, 0.35f)
                        || pathBudget-- > 0 && NavBridge.TryLeg(owner.Position, mesh.position, out _);
                    // 保留特殊通道另一侧的真实地面，交给 NavBridge 做分段接续。
                    if (!connected && (reachable || score >= best))
                    {
                        continue;
                    }

                    reachable = connected;
                    result = mesh.position;
                    best = score;
                    if (score < 0.16f && connected)
                    {
                        return true;
                    }
                }
            }
            return best < float.PositiveInfinity;
        }

        internal static float ReviewDistance(float inside, int index)
        {
            if (!(inside >= 0f) || inside > 21f || index is < 0 or > 4)
            {
                return -1f;
            }

            var first = inside + 3f;
            var span = Mathf.Min(16f, 24f - first);
            var count = Mathf.Min(4, Mathf.FloorToInt(span / 0.5f));
            if (index > count)
            {
                return -1f;
            }

            return index == 0 ? first : first + span * index / count;
        }

        internal static bool FirstEntry(Collider box, Vector3[] path, out float inside)
        {
            inside = 0f;
            for (var i = 1; i < path.Length; i++)
            {
                var delta = path[i] - path[i - 1];
                if (delta.sqrMagnitude < 0.0001f)
                {
                    continue;
                }

                var ray = new Ray(path[i - 1] + Vector3.up * 0.75f, delta.normalized);
                var low = new Ray(path[i - 1] + Vector3.up * 0.1f, delta.normalized);
                var entry = box.Raycast(ray, out var hit, delta.magnitude) ? hit.distance : float.PositiveInfinity;
                if (box.Raycast(low, out var foot, delta.magnitude))
                {
                    entry = Mathf.Min(entry, foot.distance);
                }

                if (entry > delta.magnitude)
                {
                    continue;
                }

                inside = delta.magnitude - entry;
                for (var j = i + 1; j < path.Length; j++)
                {
                    inside += Vector3.Distance(path[j - 1], path[j]);
                }

                return true;
            }
            return false;
        }

        internal bool CanAdvanceOutside(Vector3[] route, float distance)
        {
            if (_colliders == null || route == null || route.Length < 2 || Inside(route[0]))
            {
                return false;
            }

            var length = NavGapDetector.PathLength(route);
            var first = float.PositiveInfinity;
            foreach (var shape in _colliders)
            {
                if (ValidTrigger(shape) && FirstEntry(shape, route, out var rest))
                {
                    first = Mathf.Min(first, length - rest);
                }
            }

            return first < float.PositiveInfinity && first > distance + 10f;
        }

        internal bool TryWaitPoint(McsBotPlayerData state, Vector3[] route, out Vector3 stop)
        {
            stop = default;
            if (_colliders == null || route == null || route.Length < 2 || Inside(route[0]))
            {
                return false;
            }

            var owner = state.BotOwner;
            var inside = -1f;
            foreach (var shape in _colliders)
            {
                if (!ValidTrigger(shape))
                {
                    continue;
                }

                if (FirstEntry(shape, route, out var remainder))
                {
                    inside = Mathf.Max(inside, remainder);
                }
            }
            if (inside < 0f)
            {
                return false;
            }

            var index = Mathf.Max(0, Tools.GetMcsBotPlayerIndex(owner.ProfileId) - 5);
            var teammates = new List<Vector3>();
            foreach (var member in MgrAccessor.Get<McsMgr>().GetAllAliveMcsSquadMembersByMcsLeadId(state.LeadPlayer.ProfileId))
            {
                var other = member.AIData?.BotOwner?.GetMcsBotPlayerData();
                if (other != null && other != state && other.EscortStop is Vector3 reserved)
                {
                    teammates.Add(reserved);
                }
            }
            for (var probe = 0; probe < 5; probe++)
            {
                var back = ReviewDistance(inside, probe);
                if (back < 0f)
                {
                    break;
                }

                for (var j = route.Length - 1; j > 0; j--)
                {
                    var delta = route[j - 1] - route[j];
                    if (delta.magnitude < back)
                    {
                        back -= delta.magnitude;
                        continue;
                    }
                    var center = route[j] + delta.normalized * back;
                    var right = Vector3.Cross(Vector3.up, delta).normalized;
                    for (var k = 0; k < 3; k++)
                    {
                        var lane = (index + k) % 3;
                        var at = center + right * (lane == 0 ? 0f : lane == 1 ? 1.4f : -1.4f);
                        if (!NavMesh.SamplePosition(at, out var mesh, 0.45f, -1) || !NavGapDetector.Supported(mesh.position, out _)
                            || !NavGapDetector.CanStand(mesh.position) || !Outside(mesh.position, 2f)
                            || teammates.Exists(p => (p - mesh.position).sqrMagnitude < 1.44f))
                        {
                            continue;
                        }

                        var candidate = mesh.position;
                        if (!ClearLeg(owner, owner.Position, candidate, string.Empty, float.PositiveInfinity, this)
                            || !ClearLeg(owner, candidate, state.TargetPos ?? route[^1], state.EscortExit ?? string.Empty, 25f))
                        {
                            continue;
                        }

                        stop = candidate;
                        return true;
                    }
                    break;
                }
            }
            return false;
        }

        internal bool ReadyToFollow(McsBotPlayerData state)
        {
            var lead = state.LeadPlayer;
            if (lead == null)
            {
                return false;
            }

            if (this is TransitData bus && bus.IsCustomsBus(lead.Location))
            {
                return bus.BusTrigger(lead.Location) is { } box && LiveContact(lead, box);
            }

            if (this is TransitData { SurveyName: not null } special)
            {
                return (!special.IsPort || special.PortAccess(lead)) && special.Touching(lead);
            }

            if (!Inside(lead.Position))
            {
                return false;
            }

            if (this is ExfilData exit)
            {
                var point = exit.ExfiltrationPoint;
                if (point == null || !point.isActiveAndEnabled || exit.IsDisabled())
                {
                    return false;
                }

                if (lead.Location == "laboratory" && ExfilData.LiftName(point.Settings?.Name))
                {
                    return SwitchData.Called(point) && point.InfiltrationMatch(lead) && ExfilData.InCabin(lead, point, point.GetComponent<BoxCollider>());
                }

                if (ExfilData.CooperationExit(lead.Location, point.Settings.Name))
                {
                    return exit.CooperationEntered(lead);
                }

                foreach (var unmet in point.UnmetRequirements(lead))
                {
                    return false;
                }
            }
            return this is not TransitData transit || transit.TransitPoint != null && transit.TransitPoint.IsActive;
        }

        internal bool Crosses(Vector3[] path)
        {
            if (_colliders == null || path == null || path.Length == 0)
            {
                return true;
            }

            if (Inside(path[0]))
            {
                return true;
            }

            foreach (var shape in _colliders)
            {
                if (ValidTrigger(shape) && FirstEntry(shape, path, out _))
                {
                    return true;
                }
            }

            return false;
        }

        internal bool Outside(Vector3 at, float clearance)
        {
            if (_colliders == null)
            {
                return false;
            }

            var body = at + Vector3.up * 0.75f;
            var found = false;
            foreach (var shape in _colliders)
            {
                if (!ValidTrigger(shape))
                {
                    continue;
                }

                found = true;
                var foot = at + Vector3.up * 0.1f;
                if ((shape.ClosestPoint(body) - body).sqrMagnitude < clearance * clearance
                    || (shape.ClosestPoint(foot) - foot).sqrMagnitude < clearance * clearance)
                {
                    return false;
                }
            }
            return found;
        }

        internal static bool ClearLeg(BotOwner owner, Vector3 from, Vector3 to, string allowed, float limit, TriggerData avoid = null)
        {
            if (NavBridge.Arrived(from, to, 0.35f))
            {
                return !TrapAvoidanceMgr.Blocked(from, to, owner);
            }

            if (!NavBridge.TryLeg(from, to, out var leg) || NavGapDetector.PathLength(leg) > limit
                || avoid?.Crosses(leg) == true || TrapAvoidanceMgr.Current?.ClearDetour(owner, leg, allowed) == false)
            {
                return false;
            }

            for (var i = 1; i < leg.Length; i++)
            {
                if (TrapAvoidanceMgr.Blocked(leg[i - 1], leg[i], owner))
                {
                    return false;
                }
            }

            return true;
        }

        public List<Collider> GetColliders()
        {
            return _colliders;
        }

        public override void Dispose()
        {
            base.Dispose();
            if (_colliders != null)
            {
                _colliders.Clear();
            }
        }
    }
}
