
using EFT.GameTriggers;
using EFT.Interactive;
using EFT.SynchronizableObjects;
using MiyakoCarryService.Client.Extensions;
using UnityEngine.AI;
using System.Collections;
using System.Collections.Generic;
using EFT;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Mgrs
{
    public class TrapAvoidanceMgr : BaseMgr
    {
        private readonly List<ObstacleData.Area> _areas = new();
        private readonly Dictionary<BotOwner, (AbstractBotPath Path, int Index, float Next)> _checked = new();
        private readonly Dictionary<BotOwner, (Vector3 Point, float Until)> _failed = new();
        private NavMeshPath _probe;
        internal static TrapAvoidanceMgr Current { get; private set; }

        private TripwireDataMgr TripwireDataMgr => field ??= MgrAccessor.Get<TripwireDataMgr>();
        private RoomTrapDataMgr RoomTrapDataMgr => field ??= MgrAccessor.Get<RoomTrapDataMgr>();
        private DamageTriggerDataMgr DamageTriggerDataMgr => field ??= MgrAccessor.Get<DamageTriggerDataMgr>();
        private BarbedWireDataMgr BarbedWireDataMgr => field ??= MgrAccessor.Get<BarbedWireDataMgr>();
        private BorderZoneDataMgr BorderZoneDataMgr => field ??= MgrAccessor.Get<BorderZoneDataMgr>();

        public override void OnRaidStarted()
        {
            base.OnRaidStarted();
            if (!Tools.IsHost)
            {
                return;
            }
            _probe = new NavMeshPath();
            Current = this;
            StartCoroutine(ScanLoop());
        }

        public override void OnRaidEnded()
        {
            base.OnRaidEnded();
            if (Current == this) Current = null;
            _areas.Clear();
            _probe = null;
            _failed.Clear();
            _checked.Clear();
        }

        private IEnumerator ScanLoop()
        {
            var wait = new WaitForSeconds(0.2f);
            while (true)
            {
                if (Gameloop.IsVaildGameWorld) RefreshAreas();
                yield return wait;
            }
        }

        private void RefreshAreas()
        {
            _areas.Clear();
            foreach (var trap in GetAllObstacles())
            {
                if (trap == null || !trap.IsActiveObstacle) continue;
                if (trap is TripwireData wire)
                {
                    var source = wire.Tripwire;
                    if (source != null && source.TripwireState is ETripwireState.Wait or ETripwireState.Active or ETripwireState.Exploding)
                        _areas.Add(ObstacleData.Area.FromWire(source.FromPosition, source.ToPosition));
                    continue;
                }
                if (trap is DamageTriggerData damage)
                {
                    var source = damage.DamageTrigger;
                    if (source == null || !source.isActiveAndEnabled || source is PlatformImpactTrigger platform && platform.Locomotive != null
                        && platform.DamagePerSpeed.Evaluate(platform.Locomotive.TravelSpeed) < 1f) continue;
                }
                if (trap is TriggerZoneData zone && TriggersEmitter.Instance?._ignoreTriggers.Contains(zone.Id) == true) continue;
                foreach (var shape in trap.GetColliders())
                {
                    if (shape == null || !shape.enabled || !shape.gameObject.activeInHierarchy) continue;
                    var barbed = trap is BarbedWireData || trap is DamageTriggerData { DamageTrigger: BarbedWire };
                    if (shape is BoxCollider box)
                        _areas.Add(new ObstacleData.Area(box.transform.localToWorldMatrix, box.transform.TransformPoint(box.center), box.size, barbed));
                    else
                        _areas.Add(new ObstacleData.Area(Matrix4x4.identity, shape.bounds.center, shape.bounds.size, barbed));
                }
            }
        }

        internal static bool Blocked(Vector3 from, Vector3 to) => Current != null && Current.Hit(from, to, out _, out _);

        private bool Hit(Vector3 from, Vector3 to, out ObstacleData.Area hit, out float height)
        {
            hit = default;
            height = 0f;
            var earliest = float.PositiveInfinity;
            foreach (var area in _areas)
            {
                if (!area.Intersect(from, to, out var enter, out var leave) || enter >= earliest) continue;
                if (enter == 0f && area.MovingOut(from, to)) continue;
                earliest = enter;
                hit = area;
                height = Mathf.Lerp(from.y, to.y, (enter + leave) * 0.5f);
            }
            return earliest < float.PositiveInfinity;
        }

        private int FirstHit(Vector3 from, Vector3[] path, int index, out ObstacleData.Area hit, out float height)
        {
            for (var i = index; i < path.Length; i++)
            {
                if (Hit(from, path[i], out hit, out height)) return i;
                from = path[i];
            }
            hit = default;
            height = 0f;
            return -1;
        }

        internal bool HitsWire(Vector3 start, Vector3[] path) => path.Length > 1
            && FirstHit(start, path, 1, out var area, out _) >= 0 && area.Wire;

        private bool Leg(Vector3 start, Vector3 end, out Vector3[] corners, ref int budget)
        {
            corners = null;
            if (budget-- <= 0 || !NavMesh.CalculatePath(start, end, -1, _probe) || _probe.status != NavMeshPathStatus.PathComplete) return false;
            corners = _probe.corners;
            return corners.Length > 1 && (corners[0] - start).sqrMagnitude <= 0.16f && (corners[^1] - end).sqrMagnitude <= 0.0625f;
        }

        private Vector3[] Around(Vector3 start, Vector3 end, ObstacleData.Area hit, float height, float limit, bool second, ref int budget)
        {
            var section = hit.Section(height);
            if (section.Count < 3) return null;
            Vector3[] best = null;
            for (var i = 0; i < section.Count && budget > 0; i++)
            {
                var a = section[i];
                var b = section[(i + 1) % section.Count];
                if ((a - start).sqrMagnitude > (b - start).sqrMagnitude) (a, b) = (b, a);
                if (!NavMesh.SamplePosition(a, out var near, 0.4f, -1) || !NavMesh.SamplePosition(b, out var far, 0.4f, -1)
                    || Mathf.Abs(near.position.y - height) > 0.4f || Mathf.Abs(far.position.y - height) > 0.4f
                    || !Leg(start, near.position, out var approach, ref budget) || FirstHit(start, approach, 1, out _, out _) >= 0
                    || !Leg(approach[^1], far.position, out var side, ref budget) || FirstHit(approach[^1], side, 1, out _, out _) >= 0
                    || !Leg(side[^1], end, out var tail, ref budget)) continue;
                var length = NavGapDetector.PathLength(approach) + NavGapDetector.PathLength(side);
                if (FirstHit(side[^1], tail, 1, out var next, out var y) >= 0)
                {
                    if (!second || next.Center == hit.Center || length >= limit) continue;
                    tail = Around(side[^1], end, next, y, limit - length, false, ref budget);
                    if (tail == null) continue;
                }
                length += NavGapDetector.PathLength(tail);
                if (length > limit) continue;
                var joined = new List<Vector3> { start };
                Append(joined, approach);
                Append(joined, side);
                Append(joined, tail);
                var candidate = joined.ToArray();
                if (FirstHit(start, candidate, 1, out _, out _) >= 0) continue;
                best = candidate;
                limit = length;
            }
            return best;
        }

        private static void Append(List<Vector3> points, Vector3[] leg)
        {
            for (var i = 1; i < leg.Length; i++)
                if ((leg[i] - points[^1]).sqrMagnitude > 0.000001f) points.Add(leg[i]);
        }

        internal bool TryRoute(Vector3 start, ref Vector3[] corners, int index = 0)
        {
            if (_areas.Count == 0 || index >= corners.Length) return true;
            var blocked = FirstHit(start, corners, index, out var area, out var height);
            if (blocked < 0) return true;
            var end = corners[^1];
            if (Hit(end, end, out _, out _)) return false;
            var length = Vector3.Distance(start, corners[index]);
            for (var i = index + 1; i < corners.Length; i++) length += Vector3.Distance(corners[i - 1], corners[i]);
            var budget = 30;
            var result = Around(start, end, area, height, length + 30f, true, ref budget);
            if (result == null) return false;
            corners = result;
            return true;
        }

        // 最终使用的是 EFT 交给各自 BotMover 的路线。战斗换位、重新开门及动态绊雷也要复核。
        internal void CheckPath(BotOwner owner, BotPathController controller)
        {
            var path = controller?.CurPath;
            if (path == null || path.CurIndex < 0 || path.CurIndex >= path.Length || _areas.Count == 0) return;
            var now = Time.time;
            if (_checked.TryGetValue(owner, out var previous) && previous.Path == path && previous.Index == path.CurIndex && previous.Next > now) return;
            _checked[owner] = (path, path.CurIndex, now + 0.2f);
            var corners = path._path;
            var index = path.CurIndex;
            if (index + 1 < corners.Length && (corners[index] - owner.Position).sqrMagnitude <= 0.01f) index++;
            if (_failed.TryGetValue(owner, out var failure) && now < failure.Until && (failure.Point - corners[^1]).sqrMagnitude < 0.25f
                && FirstHit(owner.Position, corners, index, out _, out _) >= 0)
            {
                controller.SetCurPath(null);
                return;
            }
            if (!TryRoute(owner.Position, ref corners, index))
            {
                _failed[owner] = (corners[^1], now + 1f);
                controller.SetCurPath(null);
                var state = owner.GetMcsBotPlayerData();
                if (state != null) state.MoveResetRequested = true;
                return;
            }
            if (corners != path._path) controller.GoToByWay(corners, Mathf.Clamp(path.ReachDist, 0.1f, 0.25f));
        }

        private List<ObstacleData> GetAllObstacles()
        {
            var result = new List<ObstacleData>();

            foreach (var data in TripwireDataMgr.GetDatas<TripwireData>())
            {
                result.Add(data);
            }

            if (RoomTrapDataMgr.TrapDatas != null)
            {
                foreach (var trapDatas in RoomTrapDataMgr.TrapDatas.Values)
                {
                    foreach (var data in trapDatas)
                    {
                        result.Add(data);
                    }
                }
            }

            foreach (var data in DamageTriggerDataMgr.GetDatas<DamageTriggerData>())
            {
                result.Add(data);
            }

            foreach (var data in BarbedWireDataMgr.GetDatas<BarbedWireData>())
            {
                result.Add(data);
            }

            foreach (var data in BorderZoneDataMgr.GetDatas<BorderZoneData>())
            {
                result.Add(data);
            }

            return result;
        }
    }
}
