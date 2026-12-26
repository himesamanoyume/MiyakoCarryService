using System;
using System.Linq;
using EFT.Interactive;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;
using EFT;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Bots.Navigation;

namespace MiyakoCarryService.Client.Datas
{
    public class TransitData : TriggerData
    {
        private WeakReference<TransitPoint> _transitRef;
        public TransitPoint TransitPoint => _transitRef != null && _transitRef.TryGetTarget(out var transit) ? transit : null;

        public TransitData(TransitPoint transitPoint) : base()
        {
            _transitRef = new WeakReference<TransitPoint>(transitPoint);
            _colliders = transitPoint.transform.GetComponentsInChildren<Collider>().ToList();
        }

        internal bool TryWoodsLanding(BotOwner owner, Vector3 start, Vector3 target, float limit, out Vector3[] route)
        {
            route = null;
            var point = TransitPoint;
            if (point == null || !point.IsActive || point.parameters.id != 19 || point.parameters.location != "Woods"
                || NavBridge.ReserveTransit(owner.GetPlayer.Location, point.parameters.name, target) != 19
                || point.GetComponent<BoxCollider>() is not { enabled: true, isTrigger: true } box || !box.gameObject.activeInHierarchy
                || !TrapAvoidanceMgr.Contains(box, target + Vector3.up * 0.75f) || TrapAvoidanceMgr.Current is not { } traps) return false;

            var best = float.PositiveInfinity;
            for (var i = 0; i < 9; i++)
            {
                if (i == 4) continue;
                var probe = Probe(box, i);
                probe.y = target.y;
                if (!NavMesh.SamplePosition(probe, out var mesh, 0.45f, -1) || !NavGapDetector.Supported(mesh.position, out var floor)
                    || !NavBridge.Arrived(mesh.position, floor, 0.25f) || !NavGapDetector.CanStand(floor)
                    || (floor - target).sqrMagnitude <= 1f || !TrapAvoidanceMgr.Contains(box, floor + Vector3.up * 0.75f)
                    || !NavBridge.TryLeg(start, mesh.position, out var leg) || !TrapAvoidanceMgr.Contains(box, leg[^1] + Vector3.up * 0.75f)
                    || !NavBridge.Arrived(leg[^1], floor, 0.25f) || !NavGapDetector.CanStand(leg[^1])) continue;
                var length = NavGapDetector.PathLength(leg);
                if (length > limit || length >= best || traps.FirstBarrier(owner, start, leg, out _)
                    || !traps.ClearDetour(owner, leg, string.Empty)) continue;
                route = leg;
                best = length;
            }
            return route != null;
        }

        internal static bool CustomsBus(string map, string name, int id, string destination, Vector3 center) =>
            map == "bigmap" && name == "CUS_TRANSIT_42" && id == 42 && destination == "Shoreline"
            && NavBridge.Arrived(center, new(20.944f, -0.578f, 139.606f), 0.5f);

        internal bool IsCustomsBus(string map) => map == "bigmap" && TransitPoint?.parameters.name == "CUS_TRANSIT_42";

        internal BoxCollider BusTrigger(string map)
        {
            var point = TransitPoint;
            if (map != "bigmap" || point == null || !point.IsActive || point.parameters.name != "CUS_TRANSIT_42") return null;
            var box = point.GetComponent<BoxCollider>();
            return box != null && box.enabled && box.isTrigger && box.gameObject.activeInHierarchy
                && CustomsBus(map, point.parameters.name, point.parameters.id, point.parameters.location, box.bounds.center) ? box : null;
        }

        internal static Vector3 LandingProbe(int index) => index switch
        {
            0 => new(22.25f, 0f, 135.80f),
            1 => new(21.60f, 0f, 135.80f),
            2 => new(22.25f, 0f, 134.65f),
            3 => new(21.60f, 0f, 137f),
            _ => new(21.30f - (index - 4) / 3 * 0.3f, 0f, 135.80f + ((index - 4) % 3 - 1) * 0.55f)
        };

        internal static (float Side, float Along) BusDoor(int index)
        {
            var row = index / 2;
            return (index % 2 == 0 ? 1f : -1f, (row + 1) / 2 * (row % 2 == 0 ? -0.4f : 0.4f));
        }

        // T142 车内平台约 -0.33m；排除触发盒内的车底公路和车顶。
        internal static bool BusLevel(float y) => Mathf.Abs(y + 0.33f) <= 0.4f;

        private bool BusFloor(BotOwner owner, BoxCollider box, Vector3 probe, out Vector3 floor)
        {
            floor = default;
            var bounds = box.bounds;
            probe.y = bounds.max.y;
            if (!Physics.Raycast(probe, Vector3.down, out var hit, bounds.size.y, LayersMaskController.PlayerStaticCollisionsMask,
                QueryTriggerInteraction.Ignore) || hit.normal.y < 0.75f || hit.collider.GetComponentInParent<Door>() != null
                || !BusLevel(hit.point.y) || !TrapAvoidanceMgr.Contains(box, hit.point + Vector3.up * 0.75f)
                || !NavGapDetector.CanStand(hit.point) || TrapAvoidanceMgr.Blocked(hit.point, hit.point, owner)) return false;
            floor = hit.point;
            return true;
        }

        internal bool OnBusFloor(BotOwner owner, BoxCollider box, Vector3 at) => Inside(at)
            && BusFloor(owner, box, at, out var floor) && NavBridge.Arrived(at, floor, 0.3f);

        internal bool TryBusFloor(BotOwner owner, out Vector3 floor)
        {
            floor = default;
            var box = BusTrigger(owner.GetPlayer.Location);
            if (box == null) return false;
            for (var i = 0; i < 10; i++)
                if (BusFloor(owner, box, LandingProbe(i), out floor)) return true;
            if (BusFloor(owner, box, box.bounds.center, out floor)) return true;
            for (var i = 10; i < 68; i++)
                if (BusEntrance(owner, box, i, out _, out floor, out _, out _)) return true;
            return false;
        }

        internal bool BusEntrance(BotOwner owner, BoxCollider box, int index, out Vector3 edge, out Vector3 floor, out RaycastHit face, out string issue)
        {
            edge = floor = default;
            face = default;
            var sideDoor = index >= 10;
            var outer = new Vector3(22.9f, -1.3f, 135.8f);
            var inner = sideDoor ? default : LandingProbe(index);
            if (sideDoor)
            {
                var transform = box.transform;
                var axis = box.size.x * Mathf.Abs(transform.lossyScale.x) > box.size.z * Mathf.Abs(transform.lossyScale.z)
                    ? transform.right : transform.forward;
                axis = Vector3.ProjectOnPlane(axis, Vector3.up).normalized;
                var (side, along) = BusDoor(index - 10);
                var row = box.bounds.center + axis * along;
                var across = Vector3.Cross(Vector3.up, axis) * side;
                outer = row + across * 1.95f;
                outer.y = -1.3f;
                inner = row + across * 0.4f;
            }
            issue = "floor";
            if (!BusFloor(owner, box, inner, out floor)) return false;
            if (!sideDoor && (!Inside(floor + Vector3.right * 0.4f) || !Inside(floor - Vector3.right * 0.4f)
                || !Inside(floor + Vector3.forward * 0.4f) || !Inside(floor - Vector3.forward * 0.4f))) return false;
            issue = "edge";
            if (!NavMesh.SamplePosition(outer, out var mesh, sideDoor ? 0.65f : 0.4f, -1)
                || !NavGapDetector.Supported(mesh.position, out edge) || Mathf.Abs(edge.y - outer.y) > 0.6f
                || Inside(edge) || !NavGapDetector.CanStand(edge) || NavGapExecutor.IsVaultBlacklisted(edge)) return false;
            return NavGapDetector.BusClear(owner, edge, floor, sideDoor, out face, out issue);
        }

        public override string GetActionName() => TransitPoint.parameters.description.McsLocalized();

        public override string GetActionTargetName(Vector3 myPlayerPos) => string.Format(Locales.GETACTIONTARGETNAME_TARGETNAME.McsLocalized(), Mathf.RoundToInt(Vector3.Distance(myPlayerPos, TransitPoint.gameObject.transform.position)));
        
        public override bool IsDisabled() => !TransitPoint.IsActive;

        public override void Dispose()
        {
            base.Dispose();
            _transitRef = null;
        }
    }
}
