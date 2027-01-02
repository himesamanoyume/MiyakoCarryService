
using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime.Attributes;
using EFT.GameTriggers;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.SynchronizableObjects;
using UnityEngine.AI;
using System.Collections;
using System.Collections.Generic;
using EFT;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using Il2CppInterop.Runtime.Injection;

namespace MiyakoCarryService.Client.Mgrs
{
    public class TrapAvoidanceMgr : BaseMgr
    {
        public TrapAvoidanceMgr(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        private readonly List<ObstacleData.Area> _areas = new();
        private readonly Dictionary<IntPtr, (IntPtr Path, int Index, float Next)> _checked = new();
        private readonly Dictionary<IntPtr, (Vector3 Point, float Until)> _failed = new();
        private readonly List<ObstacleData> _sources = new();
        private readonly List<ExfilData> _exits = new();
        private Il2CppStructArray<RaycastHit> _hits;
        private NavMeshPath _probe;
        private readonly List<(MineDirectional Mine, MineDirectionalColliders Trigger, Collider Shape)> _mines = new();
        private bool _streets;
        internal static TrapAvoidanceMgr Current
        {
            get; private set;
        }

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
            _hits = new Il2CppStructArray<RaycastHit>(32);
            _mines.Clear();
            _streets = Comfort.Common.Singleton<GameWorld>.Instance?.MainPlayer?.Location == "TarkovStreets";
            if (_streets)
            {
                foreach (var trigger in FindObjectsOfType<MineDirectionalColliders>(true))
                {
                    if (trigger == null || trigger.GetComponentInParent<MineDirectional>(true) is not { } mine)
                    {
                        continue;
                    }

                    foreach (var shape in trigger.GetComponents<Collider>())
                    {
                        _mines.Add((mine, trigger, shape));
                    }
                }
            }
            _probe = new NavMeshPath();
            Current = this;
            StartCoroutine(ScanLoop().McsSafe());
        }

        public override void OnRaidEnded()
        {
            base.OnRaidEnded();
            if (Current == this)
            {
                Current = null;
            }

            _areas.Clear();
            _sources.Clear();
            _exits.Clear();
            _hits = null;
            _mines.Clear();
            _streets = false;
            _probe = null;
            _failed.Clear();
            _checked.Clear();
        }

        private IEnumerator ScanLoop()
        {
            var wait = new WaitForSeconds(0.2f);
            while (true)
            {
                var retry = false;
                if (Gameloop != null && Gameloop.IsVaildGameWorld)
                {
                    try
                    {
                        RefreshAreas();
                    }
                    catch (Exception e)
                    {
                        McsLogger.LogError(e);
                        retry = true;
                    }
                }
                yield return retry ? new WaitForSeconds(1f) : wait;
            }
        }

        internal static bool ArmedMine(bool dummy, bool cleared, bool exploded) => !dummy && !cleared && !exploded;

        private void RefreshAreas()
        {
            _areas.Clear();
            _sources.Clear();
            TripwireDataMgr.AppendData(_sources);
            DamageTriggerDataMgr.AppendData(_sources);
            BarbedWireDataMgr.AppendData(_sources);
            BorderZoneDataMgr.AppendData(_sources);
            if (RoomTrapDataMgr.TrapDatas != null)
            {
                foreach (var group in RoomTrapDataMgr.TrapDatas)
                {
                    _sources.AddRange(group.Value);
                }
            }

            _exits.Clear();
            MgrAccessor.Get<ExfilDataMgr>()?.AppendData(_exits);
            foreach (var trap in _sources)
            {
                if (trap == null || !trap.IsActiveObstacle)
                {
                    continue;
                }

                if (trap is TripwireData wire)
                {
                    var source = wire.Tripwire;
                    if (source != null && source.TripwireState is ETripwireState.Wait or ETripwireState.Active or ETripwireState.Exploding)
                    {
                        _areas.Add(ObstacleData.Area.FromWire(source.FromPosition, source.ToPosition));
                    }

                    continue;
                }
                if (trap is DamageTriggerData damage)
                {
                    var source = damage.DamageTrigger;
                    if (source == null || !source.isActiveAndEnabled || source.TryCast<PlatformImpactTrigger>() is { } platform && platform.Locomotive != null
                        && platform.DamagePerSpeed.Evaluate(platform.Locomotive.TravelSpeed) < 1f)
                    {
                        continue;
                    }
                }
                if (trap is TriggerZoneData zone && (zone.TriggerZone == null || !zone.TriggerZone.isActiveAndEnabled
                    || TriggersEmitter.Instance?._ignoreTriggers?.Contains(zone.Id) == true))
                {
                    continue;
                }

                if (trap is BarbedWireData toxic && (toxic.BarbedWire == null || !toxic.BarbedWire.isActiveAndEnabled))
                {
                    continue;
                }

                if (trap is BorderZoneData border && (border.BorderZone == null || !border.BorderZone.gameObject.activeInHierarchy))
                {
                    continue;
                }

                var sniper = (trap as BorderZoneData)?.BorderZone?.TryCast<SniperFiringZone>();
                foreach (var shape in trap.GetColliders())
                {
                    if (shape == null || !shape.enabled || !shape.gameObject.activeInHierarchy)
                    {
                        continue;
                    }

                    var barbed = trap is BarbedWireData || trap is DamageTriggerData wireData && wireData.DamageTrigger?.TryCast<BarbedWire>() != null;
                    var box = shape.TryCast<BoxCollider>();
                    if (box != null && (sniper != null || trap is BorderZoneData field && field.BorderZone?.TryCast<Minefield>() != null))
                    {
                        _areas.Add(ObstacleData.Area.BorderBox(box, sniper));
                    }
                    else if (box != null)
                    {
                        _areas.Add(new ObstacleData.Area(box.transform.localToWorldMatrix, box.transform.TransformPoint(box.center), box.size, barbed, sniper,
                            trap is DamageTriggerData fire && fire.DamageTrigger?.TryCast<FlameDamageTrigger>() != null, toxic: trap is BarbedWireData));
                    }
                    else if (barbed)
                    {
                        _areas.Add(ObstacleData.Area.WorldBody(shape.bounds.center, shape.bounds.size, true, trap is BarbedWireData));
                    }
                    else
                    {
                        _areas.Add(new ObstacleData.Area(Matrix4x4.identity, shape.bounds.center, shape.bounds.size, false, sniper));
                    }
                }
            }
            foreach (var (mine, trigger, shape) in _mines)
            {
                if (mine == null || trigger == null || !trigger.isActiveAndEnabled || shape == null || !shape.enabled || !shape.isTrigger
                    || !ArmedMine(mine._mineData.IsDummy, mine._cleared, mine._exploded))
                {
                    continue;
                }

                _areas.Add(ObstacleData.Area.WorldBody(shape.bounds.center, shape.bounds.size, false));
            }
            var world = Comfort.Common.Singleton<GameWorld>.Instance;
            var includeMines = _streets || world?.MainPlayer?.Location is "Woods" or "Shoreline";
            var zones = world?.BorderZones;
            if (zones == null)
            {
                return;
            }

            foreach (var zone in zones)
            {
                if (zone == null || !zone.gameObject.activeInHierarchy || zone.Collider is not { enabled: true } box
                    || !box.gameObject.activeInHierarchy)
                {
                    continue;
                }

                var sniper = zone.TryCast<SniperFiringZone>();
                if (sniper == null && (!includeMines || zone.TryCast<Minefield>() == null))
                {
                    continue;
                }

                var center = box.transform.TransformPoint(box.center);
                var recorded = false;
                foreach (var area in _areas)
                {
                    if (area.Minefield == (sniper == null) && area.Sniper == sniper && area.Center == center)
                    {
                        recorded = true;
                        break;
                    }
                }

                if (!recorded)
                {
                    _areas.Add(ObstacleData.Area.BorderBox(box, sniper));
                }
            }
        }

        internal static bool Blocked(Vector3 from, Vector3 to, BotOwner owner = null) => Current != null && Current.Hit(owner, from, to, out _, out _);

        internal static bool Cleared(SniperFiringZone zone, BotOwner owner)
        {
            var player = owner?.GetPlayer;
            if (zone == null || player?.HealthController?.IsAlive != true || owner.IsDead || !owner.IsMcsBotPlayer)
            {
                return false;
            }

            var collector = zone._playersWithImmuneToFire?.TryCast<PlayersWithImmuneToSniperFireFlareCollector>();
            if (collector?.flareTypeForImmune == FlareEventType.ExitActivate)
            {
                return zone.Collider != null && zone.Collider.enabled && zone.Collider.gameObject.activeInHierarchy
                    && collector.IsPlayerImmuneForFire(player.ProfileId);
            }

            return zone.IsSniperImmuneBot(player) || zone.IsInBtr(player) || !zone.IsPlayerCanBeDamaged(player);
        }

        internal static bool FlareExit(string map, string name) => (map, name) is
            ("bigmap", "ex_customs_pmc_flare") or ("Interchange", "ex_interchange_pmc_sniper") or ("Woods", "wood_sniper_exit")
            or ("Sandbox" or "Sandbox_high", "Sniper_exit") or ("TarkovStreets", "E9_sniper");

        internal bool HasClearance(BotOwner owner, string exit)
        {
            var map = owner?.GetPlayer?.Location;
            if (!FlareExit(map, exit))
            {
                return false;
            }

            var road = Bots.Navigation.NavBridge.SignalRoad(map, exit);
            if (road == null)
            {
                var state = owner.GetMcsBotPlayerData();
                if (state?.EscortZone is not ExfilData data || data.ExfiltrationPoint?.Settings?.Name != exit || data.IsDisabled()
                    || data.ExfiltrationPoint.GetComponent<BoxCollider>() is not { enabled: true, isTrigger: true } trigger
                    || !trigger.gameObject.activeInHierarchy)
                {
                    return false;
                }
                // 没有同版末段时只用当前主盒定位射区。直线仅用于复核免疫，不能作为行走路径。
                var goal = state.TargetPos is Vector3 p && data.Inside(p) ? p : trigger.bounds.center;
                if (!Bots.Navigation.NavBridge.TryLeg(owner.Position, goal, out road) || road.Length < 2 || !data.Inside(road[^1]))
                {
                    road = [owner.Position, goal];
                }
            }
            var zones = Comfort.Common.Singleton<GameWorld>.Instance?.BorderZones;
            if (zones == null)
            {
                return false;
            }

            var found = false;
            foreach (var zone in zones)
            {
                var sniper = zone?.TryCast<SniperFiringZone>();
                if (sniper == null || !sniper.gameObject.activeInHierarchy
                    || sniper.Collider is not { enabled: true } box || !box.gameObject.activeInHierarchy)
                {
                    continue;
                }

                var area = ObstacleData.Area.BorderBox(box, sniper);
                for (var i = 1; i < road.Length; i++)
                {
                    if (!area.Intersect(road[i - 1], road[i], out _, out _))
                    {
                        continue;
                    }

                    if (!Cleared(sniper, owner))
                    {
                        return false;
                    }

                    found |= sniper._playersWithImmuneToFire?.TryCast<PlayersWithImmuneToSniperFireFlareCollector>()?.flareTypeForImmune == FlareEventType.ExitActivate;
                    break;
                }
            }
            return found;
        }

        [HideFromIl2Cpp]
        internal bool TryBoundary(BotOwner owner, Vector3[] path, out Vector3 stop)
        {
            stop = default;
            if (path == null || path.Length < 2)
            {
                return false;
            }

            var index = FirstHit(owner, owner.Position, path, 1, out var area, out _);
            if (index < 1 || area.Sniper == null || !area.Intersect(path[index - 1], path[index], out var entry, out _))
            {
                return false;
            }

            var at = Vector3.Lerp(path[index - 1], path[index], entry);
            var back = 3f;
            for (var j = index - 1; j >= 0; j--)
            {
                var distance = Vector3.Distance(at, path[j]);
                if (distance >= back)
                {
                    var p = Vector3.MoveTowards(at, path[j], back);
                    if (!NavMesh.SamplePosition(p, out var hit, 0.4f, -1) || !NavGapDetector.CanStand(hit.position)
                        || Blocked(hit.position, hit.position, owner))
                    {
                        return false;
                    }

                    stop = hit.position;
                    if (Bots.Navigation.NavBridge.Arrived(owner.Position, stop, 0.5f))
                    {
                        return true;
                    }

                    return Bots.Navigation.NavBridge.TryLeg(owner.Position, stop, out var leg)
                        && FirstHit(owner, owner.Position, leg, 1, out _, out _) < 0 && ClearDetour(owner, leg, string.Empty);
                }
                back -= distance;
                at = path[j];
            }
            return false;
        }

        internal static bool Contains(Collider box, Vector3 point) => box != null && box.enabled && box.gameObject.activeInHierarchy
            && box.bounds.Contains(point) && (box.ClosestPoint(point) - point).sqrMagnitude < 0.0001f;

        [HideFromIl2Cpp]
        internal BoxCollider BasementBox()
        {
            foreach (var data in _exits)
            {
                if (data.ExfiltrationPoint?.TryCast<ScavExfiltrationPoint>() is { } point && point != null && point.isActiveAndEnabled && !data.IsDisabled()
                    && point.Settings?.Name == "Adm Basement" && point.GetComponent<BoxCollider>() is { enabled: true, isTrigger: true } box
                    && box.gameObject.activeInHierarchy && Bots.Navigation.NavBridge.Arrived(box.bounds.center, new(-256.87f, -7.708f, -149.782f), 0.5f))
                {
                    return box;
                }
            }

            return null;
        }

        [HideFromIl2Cpp]
        internal bool ClearDetour(BotOwner owner, Vector3[] path, string allowedExit = null) => ClearDetour(owner, path, allowedExit, out _);

        [HideFromIl2Cpp]
        internal bool ClearDetour(BotOwner owner, Vector3[] path, string allowedExit, out string issue) =>
            ClearDetour(owner, path, allowedExit, out issue, out _, out _);

        [HideFromIl2Cpp]
        internal bool ClearDetour(BotOwner owner, Vector3[] path, string allowedExit, out string issue, out BoxCollider blocker, out int segment)
        {
            blocker = null;
            segment = -1;
            issue = "invalidDetour";
            if (path == null || path.Length < 2)
            {
                return false;
            }

            var state = owner?.GetMcsBotPlayerData();
            if (allowedExit == null && state?.EscortStop != null && state.EscortZone?.Crosses(path) == true)
            {
                issue = "escortBoundary";
                return false;
            }
            allowedExit ??= state?.EscortStop == null ? state?.EscortExit : string.Empty;
            for (var i = 1; i < path.Length; i++)
            {
                var from = path[i - 1] + Vector3.up * 0.85f;
                var to = path[i] + Vector3.up * 0.85f;
                var delta = to - from;
                var length = delta.magnitude;
                if (length < 0.01f)
                {
                    continue;
                }

                var ray = new Ray(from, delta / length);
                if (allowedExit == SwitchData.D2Exit && owner?.GetPlayer?.Location == "RezervBase")
                {
                    var countShutter = Physics.CapsuleCastNonAlloc(from - Vector3.up * 0.4f, from + Vector3.up * 0.6f,
                        0.36f, ray.direction, _hits, length, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore);
                    if (countShutter == _hits.Length)
                    {
                        issue = "shutterBudget";
                        return false;
                    }
                    for (var j = 0; j < countShutter; j++)
                    {
                        if (_hits[j].collider?.name == "reserve_Bunker_Shutter_Door_COLLIDER")
                        {
                            issue = "d2ShutterOpening";
                            return false;
                        }
                    }
                }
                foreach (var data in _exits)
                {
                    var exit = data.ExfiltrationPoint;
                    if (exit == null || !exit.isActiveAndEnabled || exit.Settings.Name == allowedExit || data.IsDisabled())
                    {
                        continue;
                    }

                    foreach (var shape in data.GetColliders())
                    {
                        if (shape?.TryCast<BoxCollider>() is not { } box || !box.enabled || !box.gameObject.activeInHierarchy || Contains(box, from))
                        {
                            continue;
                        }

                        if (Contains(box, to) || box.bounds.IntersectRay(ray, out var distance) && distance <= length && box.Raycast(ray, out _, length))
                        {
                            if (state?.EscortZone is TransitData transit && state.TargetPos.HasValue && (exit.Settings.Name == "EXFIL_Train"
                                ? transit.PassingTrain(owner.GetPlayer, exit, box)
                                : !Bots.Navigation.NavGapExecutor.IsHopping(owner) && transit.Inside(state.TargetPos.Value)
                                    && transit.CanPass(owner.GetPlayer, exit, box)))
                            {
                                continue;
                            }

                            blocker = box;
                            segment = i;
                            issue = $"otherExit={exit.Settings.Name} segment={i} center={box.bounds.center:F2}";
                            return false;
                        }
                    }
                }
                var count = Physics.RaycastNonAlloc(ray, _hits, length, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore);
                if (count == _hits.Length)
                {
                    issue = "colliderBudget";
                    return false;
                }
                for (var j = 0; j < count; j++)
                {
                    var door = _hits[j].collider?.GetComponentInParent<Door>();
                    if (door != null && door.DoorState != EDoorState.Open && (!door.Operatable || door.DoorState != EDoorState.Shut))
                    {
                        issue = $"door={door.Id} state={door.DoorState} segment={i}";
                        return false;
                    }
                }
            }
            issue = null;
            return true;
        }

        [HideFromIl2Cpp]
        private bool Hit(BotOwner owner, Vector3 from, Vector3 to, out ObstacleData.Area hit, out float height)
        {
            hit = default;
            height = 0f;
            var earliest = float.PositiveInfinity;
            foreach (var area in _areas)
            {
                if (!area.Intersect(from, to, out var enter, out var leave) || enter >= earliest)
                {
                    continue;
                }

                if (enter == 0f && area.MovingOut(from, to) || area.Sniper != null && Cleared(area.Sniper, owner))
                {
                    continue;
                }

                earliest = enter;
                hit = area;
                height = Mathf.Lerp(from.y, to.y, (enter + leave) * 0.5f);
            }
            return earliest < float.PositiveInfinity;
        }

        [HideFromIl2Cpp]
        private int FirstHit(BotOwner owner, Vector3 from, Vector3[] path, int index, out ObstacleData.Area hit, out float height)
        {
            for (var i = index; i < path.Length; i++)
            {
                if (Hit(owner, from, path[i], out hit, out height))
                {
                    return i;
                }

                from = path[i];
            }
            hit = default;
            height = 0f;
            return -1;
        }

        [HideFromIl2Cpp]
        internal bool TransitBarrier(BotOwner owner, int rail, Vector3[] path, out int index, out ObstacleData.Area hit, out float height)
        {
            index = FirstHit(owner, owner.Position, path, 1, out hit, out height);
            return index > 0 && hit.Wire && Bots.Navigation.NavBridge.LandingWire(rail, hit.Center);
        }

        [HideFromIl2Cpp]
        internal bool TryTransitTurn(BotOwner owner, int rail, ref Vector3[] path, float limit)
        {
            if (!TransitBarrier(owner, rail, path, out var index, out var hit, out var height))
            {
                return false;
            }

            var prefix = new List<Vector3> { owner.Position };
            for (var j = 1; j < index; j++)
            {
                prefix.Add(path[j]);
            }

            var remaining = limit - NavGapDetector.PathLength(prefix.ToArray());
            if (remaining <= 0f)
            {
                return false;
            }

            var budget = 12;
            var tail = Around(owner, prefix[^1], path[^1], hit, height, remaining, false, ref budget, true);
            if (tail == null)
            {
                return false;
            }

            Append(prefix, tail);
            var joined = prefix.ToArray();
            if (!Bots.Navigation.NavBridge.Arrived(joined[^1], path[^1], 0.25f) || NavGapDetector.PathLength(joined) > limit
                || FirstBarrier(owner, owner.Position, joined, out _) || !ClearDetour(owner, joined, string.Empty))
            {
                return false;
            }

            path = joined;
            return true;
        }

        [HideFromIl2Cpp]
        internal bool FirstBarrier(BotOwner owner, Vector3 start, Vector3[] path, out ObstacleData.Area area) =>
            FirstHit(owner, start, path, 1, out area, out _) >= 0;

        [HideFromIl2Cpp]
        private bool Leg(Vector3 start, Vector3 end, out Vector3[] corners, ref int budget)
        {
            corners = null;
            if (budget-- <= 0 || !NavMesh.CalculatePath(start, end, -1, _probe) || _probe.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            corners = _probe.corners;
            return corners.Length > 1 && (corners[0] - start).sqrMagnitude <= 0.16f && (corners[^1] - end).sqrMagnitude <= 0.0625f;
        }

        [HideFromIl2Cpp]
        private Vector3[] Around(BotOwner owner, Vector3 start, Vector3 end, ObstacleData.Area hit, float height, float limit, bool second, ref int budget, bool single = false, float margin = 0f)
        {
            // 连续毒网的第二次绕行也要独立留出转向余量，不能退回贴边路线。
            if (hit.Toxic && margin == 0f)
            {
                for (var pass = 0; pass < 3 && budget > 0; pass++)
                {
                    var turn = Around(owner, start, end, hit, height, limit, second, ref budget, single,
                        pass == 0 ? 0.75f : pass == 1 ? 1.15f : 0.55f);
                    if (turn != null)
                    {
                        return turn;
                    }
                }
                return null;
            }
            var section = hit.Toxic ? hit.Outer(height, margin) : hit.Section(height);
            if (section.Count < 3)
            {
                return null;
            }

            Vector3[] best = null;
            for (var i = 0; i < section.Count && budget > 0; i++)
            {
                var a = section[i];
                var b = single ? a : section[(i + 1) % section.Count];
                Vector3[] side = null;
                if ((a - start).sqrMagnitude > (b - start).sqrMagnitude)
                {
                    (a, b) = (b, a);
                }

                if (!NavMesh.SamplePosition(a, out var near, 0.4f, -1) || !NavMesh.SamplePosition(b, out var far, 0.4f, -1)
                    || hit.Toxic && ((a - near.position).sqrMagnitude > 0.04f || (b - far.position).sqrMagnitude > 0.04f
                        || !NavGapDetector.CanStand(near.position) || !NavGapDetector.CanStand(far.position))
                    || Mathf.Abs(near.position.y - height) > 0.4f || Mathf.Abs(far.position.y - height) > 0.4f
                    || !Leg(start, near.position, out var approach, ref budget) || FirstHit(owner, start, approach, 1, out _, out _) >= 0
                    || !single && (!Leg(approach[^1], far.position, out side, ref budget) || FirstHit(owner, approach[^1], side, 1, out _, out _) >= 0))
                {
                    continue;
                }

                side ??= [approach[^1]];
                if (!Leg(side[^1], end, out var tail, ref budget))
                {
                    continue;
                }

                var length = NavGapDetector.PathLength(approach) + NavGapDetector.PathLength(side);
                if (FirstHit(owner, side[^1], tail, 1, out var next, out var y) >= 0)
                {
                    if (!second || next.Center == hit.Center || length >= limit)
                    {
                        continue;
                    }

                    tail = Around(owner, side[^1], end, next, y, limit - length, false, ref budget);
                    if (tail == null)
                    {
                        continue;
                    }
                }
                length += NavGapDetector.PathLength(tail);
                if (length > limit)
                {
                    continue;
                }

                var joined = new List<Vector3> { start };
                Append(joined, approach);
                Append(joined, side);
                Append(joined, tail);
                var candidate = joined.ToArray();
                if (FirstHit(owner, start, candidate, 1, out _, out _) >= 0 || !ClearDetour(owner, candidate))
                {
                    continue;
                }

                best = candidate;
                limit = length;
            }
            return best;
        }

        [HideFromIl2Cpp]
        private static void Append(List<Vector3> points, Vector3[] leg)
        {
            for (var i = 1; i < leg.Length; i++)
            {
                if ((leg[i] - points[^1]).sqrMagnitude > 0.000001f)
                {
                    points.Add(leg[i]);
                }
            }
        }

        [HideFromIl2Cpp]
        internal bool TryRoute(BotOwner owner, Vector3 start, ref Vector3[] corners, int index = 0, bool retreatOnly = false)
        {
            if (_areas.Count == 0 || index >= corners.Length)
            {
                return true;
            }

            var blocked = FirstHit(owner, start, corners, index, out var area, out var height);
            if (blocked < 0)
            {
                return true;
            }

            var end = corners[^1];
            if (Hit(owner, end, end, out _, out _))
            {
                return false;
            }

            var length = Vector3.Distance(start, corners[index]);
            for (var i = index + 1; i < corners.Length; i++)
            {
                length += Vector3.Distance(corners[i - 1], corners[i]);
            }

            if (area.Intersect(start, start, out _, out _) && TryBackOut(owner, start, end, area, out var back, retreatOnly))
            {
                corners = back;
                return true;
            }
            var budget = 30;
            var result = Around(owner, start, end, area, height, length + 30f, true, ref budget);
            if (result == null)
            {
                return false;
            }

            corners = result;
            return true;
        }

        [HideFromIl2Cpp]
        private bool TryBackOut(BotOwner owner, Vector3 start, Vector3 target, ObstacleData.Area area, out Vector3[] route, bool retreatOnly)
        {
            route = null;
            if (!area.AllowBackOut || Bots.Navigation.NavGapExecutor.IsHopping(owner))
            {
                return false;
            }

            if (area.Minefield)
            {
                return TryLeaveMines(owner, start, target, out route, retreatOnly);
            }

            var forward = Vector3.ProjectOnPlane(target - start, Vector3.up).normalized;
            var budget = 12;
            for (var i = 0; i < 12 && budget > 0; i++)
            {
                var probe = start + Quaternion.Euler(0f, i * 30f, 0f) * forward * (i % 2 == 0 ? 1f : 2f);
                if (!NavMesh.SamplePosition(probe, out var mesh, 0.35f, -1) || !area.MovingOut(start, mesh.position)
                    || !NavGapDetector.Supported(mesh.position, out _) || !NavGapDetector.CanStand(mesh.position)
                    || !NavGapDetector.Corridor(start, mesh.position, 1.75f, owner) || NavMesh.Raycast(start, mesh.position, out _, -1)
                    || !Leg(mesh.position, target, out var tail, ref budget) || FirstBarrier(owner, mesh.position, tail, out _))
                {
                    continue;
                }

                Vector3[] candidate = [start, mesh.position, .. tail[1..]];
                if (FirstBarrier(owner, start, candidate, out _) || !ClearDetour(owner, candidate))
                {
                    continue;
                }

                route = candidate;
                return true;
            }
            return false;
        }

        private static readonly float[] _retreatLengths = [2.4f, 1.9f, 1.6f, 1.2f, 0.85f, 0.6f];

        [HideFromIl2Cpp]
        internal static float RetreatGain(List<ObstacleData.Area> fields, Vector3 from, Vector3 to)
        {
            var gain = float.PositiveInfinity;
            foreach (var field in fields)
            {
                if (!field.Minefield || !field.Intersect(from, from, out _, out _))
                {
                    continue;
                }

                gain = Mathf.Min(gain, field.MineGain(from, to));
                if (gain <= 0.005f)
                {
                    return 0f;
                }
            }
            return float.IsPositiveInfinity(gain) ? 0f : gain;
        }

        [HideFromIl2Cpp]
        private bool TryLeaveMines(BotOwner owner, Vector3 start, Vector3 target, out Vector3[] route, bool retreatOnly)
        {
            route = null;
            var path = new List<Vector3>(6) { start };
            var budget = 24;
            var fields = new List<ObstacleData.Area>();
            for (var step = 0; step < 4; step++)
            {
                var at = path[^1];
                fields.Clear();
                foreach (var field in _areas)
                {
                    if (field.Minefield && field.Intersect(at, at, out _, out _))
                    {
                        fields.Add(field);
                    }
                }

                var directions = new List<(float Score, Vector3 Dir)>(32);
                for (var i = 0; i < 32; i++)
                {
                    var dir = Quaternion.Euler(0f, i * 11.25f, 0f) * Vector3.forward;
                    var gain = RetreatGain(fields, at, at + dir * 2.8f);
                    if (gain > 0f)
                    {
                        directions.Add((gain, dir));
                    }
                }
                directions.Sort((a, b) => b.Score.CompareTo(a.Score));
                var moved = false;
                foreach (var (_, dir) in directions)
                {
                    foreach (var length in _retreatLengths)
                    {
                        if (--budget < 0)
                        {
                            return false;
                        }

                        if (!NavMesh.SamplePosition(at + dir * length, out var mesh, 0.2f, -1))
                        {
                            continue;
                        }

                        var next = mesh.position;
                        var slide = next + Vector3.ProjectOnPlane(next - at, Vector3.up).normalized * 0.8f;
                        if (RetreatGain(fields, at, next) <= 0f || NavMesh.Raycast(at, next, out _, -1)
                            || !NavGapDetector.CanStand(next) || !NavGapDetector.Corridor(at, next, 1.75f, owner)
                            || !NavGapDetector.Corridor(next, slide, 1.75f, owner) || !ClearDetour(owner, [at, next, slide], string.Empty))
                        {
                            continue;
                        }

                        path.Add(next);
                        moved = true;
                        break;
                    }
                    if (moved)
                    {
                        break;
                    }
                }
                if (!moved)
                {
                    return false;
                }

                if (Hit(owner, path[^1], path[^1], out _, out _))
                {
                    continue;
                }
                // 只有会保留原目标再规划的移动指令可单独执行退让段。门把、列车和通行接近仍要求整段连通。
                if (retreatOnly)
                {
                    route = path.ToArray();
                    return !FirstBarrier(owner, start, route, out _) && ClearDetour(owner, route, string.Empty);
                }
                var probes = 16;
                if (!Leg(path[^1], target, out var tail, ref probes))
                {
                    return false;
                }

                if (FirstHit(owner, path[^1], tail, 1, out var hit, out var y) >= 0)
                {
                    tail = Around(owner, path[^1], target, hit, y, NavGapDetector.PathLength(tail) + 30f, false, ref probes);
                }

                if (tail == null)
                {
                    return false;
                }

                Append(path, tail);
                route = path.ToArray();
                return !FirstBarrier(owner, start, route, out _) && ClearDetour(owner, route);
            }
            return false;
        }

        internal static bool SharpTurn(float distance, float dot) => distance is >= 0f and <= 3f && dot < 0.75f;

        [HideFromIl2Cpp]
        private void Brake(BotOwner owner, Vector3[] corners, int index)
        {
            if (Bots.Navigation.NavGapExecutor.ControlsMovement(owner))
            {
                return;
            }

            var at = owner.Position;
            if (owner.GetPlayer.Location == "Labyrinth")
            {
                foreach (var area in _areas)
                {
                    if (area.NearToxic(at))
                    {
                        SlowDown(owner);
                        return;
                    }
                }
            }

            if (index + 1 >= corners.Length)
            {
                return;
            }

            var corner = corners[index];
            var delta = corner - at;
            if (delta.sqrMagnitude > 9f)
            {
                return;
            }

            var incoming = delta.normalized;
            if (!SharpTurn(delta.magnitude, Vector3.Dot(incoming, (corners[index + 1] - corner).normalized)))
            {
                return;
            }

            var after = Vector3.MoveTowards(corner, corners[index + 1], 1.5f);
            if (!Blocked(at, after, owner) && !Blocked(corner, corner + incoming * 1.5f, owner)
                && !Blocked(corner - incoming * 1.5f, after, owner))
            {
                return;
            }

            SlowDown(owner);
        }

        private static void SlowDown(BotOwner owner)
        {
            var state = owner.GetMcsBotPlayerData();
            if (state != null)
            {
                state.BrakeUntil = Mathf.Max(state.BrakeUntil, Time.time + 0.6f);
            }

            if (owner.GetPlayer.MovementContext.IsSprintEnabled)
            {
                owner.Mover.Sprint(false);
            }

            owner.Mover.SprintPause(0.6f);
            owner.SetTargetMoveSpeed(0.45f);
        }

        [HideFromIl2Cpp]
        private bool TrainPath(BotOwner owner, McsBotPlayerData state, Vector3[] points, int index)
        {
            if (index < 0 || index >= points.Length)
            {
                return false;
            }

            Vector3[] remaining = [owner.Position, .. points[index..]];
            if (!ClearDetour(owner, remaining, "EXFIL_Train"))
            {
                return false;
            }

            if (state.TrainPlan is { } plan && (plan.Type == Enums.ENavGapType.None || Bots.Navigation.NavGapExecutor.IsHopping(owner)))
            {
                return true;
            }

            return ExfilData.OutsideCar(state.TrainExit.GetComponent<BoxCollider>(), remaining);
        }

        // 最终使用的是 EFT 交给各自 BotMover 的路线。战斗换位、重新开门及动态绊雷也要复核。
        internal void CheckPath(BotOwner owner, BotPathController controller)
        {
            var path = controller?.CurPath;
            if (path == null || path.CurIndex < 0 || path.CurIndex >= path.Length)
            {
                return;
            }

            var escort = owner.GetMcsBotPlayerData();
            var train = escort?.TrainExit;
            if (_areas.Count == 0 && train == null)
            {
                return;
            }

            var now = Time.time;
            if (_checked.TryGetValue(owner.Pointer, out var previous) && previous.Path == path.Pointer && previous.Index == path.CurIndex && previous.Next > now)
            {
                return;
            }

            _checked[owner.Pointer] = (path.Pointer, path.CurIndex, now + 0.2f);
            var points = path._path;
            var index = path.CurIndex;
            if (points == null || index >= points.Length)
            {
                return;
            }

            Vector3[] corners = points;
            var original = corners;
            if (index + 1 < corners.Length && (corners[index] - owner.Position).sqrMagnitude <= 0.01f)
            {
                index++;
            }

            Brake(owner, corners, index);
            if (!Bots.Navigation.NavGapExecutor.ControlsMovement(owner))
            {
                var at = owner.Position;
                foreach (var field in _areas)
                {
                    if (field.Minefield && field.Intersect(at, at, out _, out _))
                    {
                        SlowDown(owner);
                        break;
                    }
                }
            }
            if (_failed.TryGetValue(owner.Pointer, out var failure) && now < failure.Until && (failure.Point - corners[^1]).sqrMagnitude < 0.25f
                && FirstHit(owner, owner.Position, corners, index, out _, out _) >= 0)
            {
                controller.SetCurPath(null);
                return;
            }
            if ((Bots.Navigation.NavGapExecutor.IsHopping(owner) && FirstHit(owner, owner.Position, corners, index, out _, out _) >= 0)
                || !TryRoute(owner, owner.Position, ref corners, index)
                || train != null && !TrainPath(owner, escort, corners, corners == original ? index : 1))
            {
                _failed[owner.Pointer] = (corners[^1], now + 1f);
                controller.SetCurPath(null);
                var state = owner.GetMcsBotPlayerData();
                if (state != null)
                {
                    state.MoveResetRequested = true;
                }

                return;
            }
            if (corners != original)
            {
                controller.GoToByWay(corners, Mathf.Clamp(path.ReachDist, 0.1f, 0.25f));
            }
        }
    }
}
