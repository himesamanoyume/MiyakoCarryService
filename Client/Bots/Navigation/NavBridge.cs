using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Bots.Navigation
{
    public partial class NavBridge
    {
        private readonly NavGapExecutor _executor = new NavGapExecutor();
        private NavGapInfo _gap;
        private Vector3 _gapTarget;
        private ENavPassage? _spawn;
        private Vector3 _activation;
        private int _spawnAttempts;
        private readonly NavMeshPath _detourPath = new NavMeshPath();
        private Vector3 _detourTarget;
        private Vector3 _detourPoint;
        private Vector3 _detourStart;
        private float _reuseDetourUntil;
        private Vector3 _lastBlockedPoint;
        private float _nextDetourTime;
        private float _nextLeafCheck;
        private float _leafSince;
        private Vector3 _leafOrigin;
        private int _leafIntent = -1;
        private float _detourEndTime;
        private float _avoidUntil;
        private float _nextReconnectTime;
        private Vector3 _reconnectTarget;
        private Vector3[] _escortRoad;
        private Vector3[] _groundEntry;
        private int _groundIntent = -1;
        private int _roadIntent;
        private float _nextBypass;
        private int _powerAttempt;
        private bool _usedRoad;

        public bool IsCrossing => _executor.IsCrossing;
        internal bool CoolingDown => Time.time < _executor.NextPlanCooldownUntil;
        public bool IsApproaching => IsCrossing && !_executor.IsHoppingNow;
        public bool NeedsReplan => _gap != null && !IsCrossing;
        public Vector3[] Way => _gap?.Way;

        public float CrossingSince { get; private set; } = -999f;
        public bool HasDetour => _detourEndTime > 0f;

        internal static bool Arrived(Vector3 at, Vector3 target, float radius) =>
            Mathf.Abs(at.y - target.y) <= 0.65f && (at - target).sqrMagnitude <= radius * radius;

        internal static bool Connected(Vector3[] corners, Vector3 start, Vector3 end) => corners is { Length: > 1 }
            && (corners[0] - start).sqrMagnitude <= 0.16f && (corners[^1] - end).sqrMagnitude <= 0.16f;

        internal static bool TryLeg(Vector3 start, Vector3 end, out Vector3[] corners)
        {
            corners = null;
            if (!BotPathFinderCorePoints.FindPath(start, end, out var path) || path == null)
            {
                return false;
            }

            corners = path;
            return Connected(corners, start, end);
        }

        private string _routeFailure;
        private string _firstFailure;
        private int _failedIntent;
        private Vector3 _failedTarget;

        internal static float EscortRetryDelay(int failures) => failures switch
        {
            1 => 0.8f,
            2 => 1.2f,
            3 => 1.5f,
            _ => 2f
        };

        internal void ReportAbandoned(BotOwner owner, Vector3 target)
        {
#if DEBUG
            var detail = string.Empty;
            if (_escortRoad != null && owner.GetMcsBotPlayerData()?.IntentVersion == _roadIntent)
            {
                var index = NextRoadCorner(_escortRoad, owner.Position);
                if (index > 0 && index < _escortRoad.Length)
                {
                    detail = $" corner={index}/{_escortRoad.Length} next={_escortRoad[index]:F2}";
                }
            }
            Trace(owner, $"abandoned first={_firstFailure}{detail}", owner.Position, target, true);
#endif
            _escortRoad = null;
            _firstFailure = null;
            ClearHints();
        }
#if DEBUG
        private float _nextRouteLog;
#endif
        private int _recoveryQueries;
        private int _detours;

        internal void Trace(BotOwner owner, string action, Vector3 from, Vector3 to, bool important = false)
        {
#if DEBUG
            if (!important && Time.time < _nextRouteLog)
            {
                return;
            }

            _nextRouteLog = Time.time + 1f;
            var text = $"{action} from={from:F2} to={to:F2} recoveryQueries={_recoveryQueries} detours={_detours} {_routeFailure}";
            McsLogger.LogDebug($"[Nav] {owner.ProfileId} {text}");
            Extensibility.McsSubsystemBootstrap.OnRouteReview?.Invoke(owner, text);
#endif
        }

        private bool RejectLeg(string cause, int index, int count, Vector3 from, Vector3 to, Vector3? end)
        {
#if DEBUG
            _routeFailure ??= $"leg={index + 1}/{count} reason={cause} start={from:F2} target={to:F2} end={end:F2}";
#endif
            return false;
        }

        internal bool TryVia(Vector3 start, Vector3 target, Vector3[] via, out Vector3[] corners)
        {
            corners = null;
            var points = new List<Vector3> { start };
            for (var i = 0; i <= via.Length; i++)
            {
                var next = i == via.Length ? target : via[i];
                if ((points[^1] - next).sqrMagnitude < 0.04f)
                {
                    continue;
                }

                if (!NavMesh.SamplePosition(next, out var hit, 0.4f, -1))
                {
                    return RejectLeg("noMesh", i, via.Length + 1, points[^1], next, null);
                }

                _recoveryQueries++;
                NavMesh.CalculatePath(points[^1], hit.position, -1, _detourPath);
                Vector3[] leg = _detourPath.corners;
                if (_detourPath.status != NavMeshPathStatus.PathComplete || !Connected(leg, points[^1], hit.position))
                {
                    return RejectLeg(_detourPath.status == NavMeshPathStatus.PathComplete ? "endpointMismatch" : _detourPath.status.ToString(),
                        i, via.Length + 1, points[^1], hit.position, leg.Length > 0 ? leg[^1] : null);
                }

                for (var j = 1; j < leg.Length; j++)
                {
                    if ((points[^1] - leg[j]).sqrMagnitude > 0.000001f)
                    {
                        points.Add(leg[j]);
                    }
                }
            }
            corners = points.ToArray();
            if (!Connected(corners, start, target))
            {
                return RejectLeg("joinedEndpointMismatch", via.Length, via.Length + 1, start, target, points[^1]);
            }

            return NavGapDetector.PathLength(corners) <= Vector3.Distance(start, target) * 2f + 120f
                || RejectLeg("lengthLimit", via.Length, via.Length + 1, start, target, points[^1]);
        }

        private readonly List<(Vector3 point, float score)> _hints = new(16);
        private readonly List<(Vector3 from, Vector3 end, float time)> _misses = new(32);
        private TriggerData _hintZone;
        private Vector3 _hintTarget;
        private int _hintFrame = -1;

        internal static bool ForwardHint(float level, float join, float along, float gain) => level is >= 0f and <= 1.2f
            && join is >= 0f and <= 9f && along >= join && along <= 45f && gain >= 2f;

        internal static bool RecentMiss(float age, float drift, float error) => age is >= 0f and < 300f
            && drift is >= 0f and < 2f && error is >= 0f and < 1.25f;

        private void ClearHints()
        {
            _hintZone = null;
            _misses.Clear();
            _hints.Clear();
        }

        internal static Vector3[] ExitHints(string map, string name, Vector3 center, Vector3 start) => (map, name) switch
        {
            ("Woods", "un-sec") when ExfilData.ExitFloor(map, name, center).HasValue => Tracks.InnerSlope,
            ("Interchange", "ex_interchange_pmc_saferoom") when start.y < 24f && start.z < 25f
                && Arrived(center, new(-47.73f, 22.97f, 44.055f), 0.5f) => Tracks.Parking,
            _ => null
        };

        // 同一条护送指令每帧至多查四个中间点。只接收从当前位置正向算通、直达原目标的整条路线。
        private bool TryTracks(BotOwner owner, McsBotPlayerData state, Vector3 start, Vector3 target, out Vector3[] route)
        {
            route = null;
            if (_hintFrame == Time.frameCount || state?.TargetPos != target || state.TrainExit != null || state.IsTaskRunning
                || state.EscortStop != null || state.ClearanceStop != null || state.ProxyDoor != null || IsCrossing || HasDetour
                || state.EscortZone is not (ExfilData or TransitData) || state.EscortZone.IsDisabled() || !state.EscortZone.Inside(target)
                || !owner.GetPlayer.MovementContext.IsGrounded || TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            _hintFrame = Time.frameCount;
            if (state.EscortZone != _hintZone || !Arrived(target, _hintTarget, 0.1f))
            {
                ClearHints();
                _hintZone = state.EscortZone;
                _hintTarget = target;
            }
            var map = owner.GetPlayer.Location;
            var mall = map == "Interchange" && state.EscortExit == "ex_interchange_pmc_saferoom" && _hintZone is ExfilData exit
                && exit.MatchesGoal(state.EscortExit, new(-47.73f, 22.97f, 44.055f), target);
            var now = Time.time;
            var distance = Vector3.Distance(start, target);
            _hints.Clear();
            if (_hintZone is ExfilData goal && goal.ExfiltrationPoint?.GetComponent<BoxCollider>() is { } box
                && ExitHints(map, state.EscortExit, box.bounds.center, start) is { } anchors
                && goal.MatchesGoal(state.EscortExit, box.bounds.center, target) && state.LeadPlayer != null
                && goal.ExfiltrationPoint.InfiltrationMatch(state.LeadPlayer))
            {
                foreach (var p in anchors)
                {
                    if (anchors == Tracks.Parking && p.z < start.z + 5f || Vector3.Distance(start, p) < 5f
                        || anchors == Tracks.InnerSlope && Vector3.Distance(p, target) >= distance
                        || _misses.Exists(m => RecentMiss(now - m.time, Vector3.Distance(start, m.from), Vector3.Distance(p, m.end))))
                    {
                        continue;
                    }

                    _hints.Add((p, float.MaxValue));
                }
            }
            foreach (var (location, source, xyz) in Tracks.Routes)
            {
                if (!string.Equals(map, location, System.StringComparison.OrdinalIgnoreCase)
                    || !mall && source.StartsWith("ORBIT:", System.StringComparison.Ordinal))
                {
                    continue;
                }

                Vector3 Point(int n) => new(xyz[n], xyz[n + 1], xyz[n + 2]);
                var nearest = 9.01f;
                var join = -1;
                for (var i = 0; i < xyz.Length; i += 3)
                {
                    var p = Point(i);
                    if (Mathf.Abs(p.y - start.y) > 1.2f || (p - start).sqrMagnitude >= nearest * nearest)
                    {
                        continue;
                    }

                    nearest = Vector3.Distance(p, start);
                    join = i;
                }
                if (join < 0 || nearest > 9f)
                {
                    continue;
                }

                var along = nearest;
                for (var j = join + 3; j < xyz.Length; j += 3)
                {
                    var p = Point(j);
                    along += Vector3.Distance(p, Point(j - 3));
                    if (along > 45f)
                    {
                        break;
                    }

                    var gain = distance - Vector3.Distance(p, target);
                    if (!ForwardHint(Mathf.Abs(Point(join).y - start.y), nearest, along, gain))
                    {
                        continue;
                    }

                    var score = gain - 0.1f * along;
                    if (_hints.Count == 16 && score <= _hints[^1].score)
                    {
                        continue;
                    }

                    var skip = false;
                    foreach (var miss in _misses)
                    {
                        if (RecentMiss(now - miss.time, Vector3.Distance(start, miss.from), Vector3.Distance(p, miss.end)))
                        {
                            skip = true;
                            break;
                        }
                    }

                    if (skip)
                    {
                        continue;
                    }

                    foreach (var hint in _hints)
                    {
                        if ((p - hint.point).sqrMagnitude < 1.5625f)
                        {
                            skip = true;
                            break;
                        }
                    }

                    if (skip)
                    {
                        continue;
                    }

                    var slot = _hints.Count;
                    while (slot > 0 && _hints[slot - 1].score < score)
                    {
                        slot--;
                    }

                    if (_hints.Count == 16)
                    {
                        _hints.RemoveAt(15);
                    }

                    _hints.Insert(slot, (p, score));
                }
            }
            for (var i = 0; i < _hints.Count && i < 4; i++)
            {
                var point = _hints[i].point;
                if (NavGapDetector.Supported(point, out var floor) && Arrived(point, floor, 0.35f) && NavGapDetector.CanStand(floor)
                    && TryVia(start, target, [floor], out var way) && Arrived(way[^1], target, 0.1f) && _hintZone.Inside(way[^1])
                    && !traps.FirstBarrier(owner, start, way, out _) && traps.ClearDetour(owner, way, state.EscortExit ?? string.Empty)
                    && !(map == "TarkovStreets" && state.EscortExit == "E3" && RouteHazards(way, RouteHazard.StreetsExit) != 0)
                    && !(map == "Lighthouse" && _hintZone is TransitData transit && transit.TransitPoint?.parameters.name == "LIG_TRANSIT_23"
                        && RouteHazards(way, RouteHazard.WoodsTransit) != 0))
                {
                    route = way;
                    _usedRoad = true;
                    Trace(owner, $"trackJoin via={floor:F2}", start, target);
                    return true;
                }
                if (_misses.Count == 32)
                {
                    _misses.RemoveAt(0);
                }

                _misses.Add((start, point, now));
            }
            return false;
        }

        internal bool TryRoute(BotOwner owner, Vector3 start, Vector3 target, NavMeshPath path, bool travel, out Vector3[] corners,
            TransitData bus = null, BoxCollider box = null)
        {
            _routeFailure = null;
            _recoveryQueries = 0;
            var order = owner.GetMcsBotPlayerData();
            var intent = order?.IntentVersion ?? -1;
            if (_failedIntent != intent || !Arrived(target, _failedTarget, 0.4f))
            {
                _firstFailure = null;
            }

            if (_roadIntent != intent)
            {
                _roadIntent = intent;
                _powerAttempt = 0;
                ClearHints();
                _escortRoad = null;
                _nextBypass = 0f;
            }
            _usedRoad = false;
            var detours = _detours;
            corners = null;
            var result = bus == null || box != null;
            if (result && bus != null && !TransitData.BusLevel(target.y))
            {
                result = false;
            }

            if (result)
            {
                result = PlanRoute(owner, start, target, path, travel, out corners);
            }

            if (result && travel && order?.TargetPos == target && order.EscortZone is ExfilData signalGoal
                && order.EscortStop == null && order.ClearanceStop == null && TrapAvoidanceMgr.FlareExit(owner.GetPlayer.Location, order.EscortExit)
                && (!signalGoal.Inside(corners[^1]) || !Arrived(corners[^1], target, 0.4f))
                && !TrapAvoidanceMgr.Blocked(start, start, owner))
            {
                result = false;
            }

            if (!result && travel && bus == null && TryGroundExit(owner, start, target, out var groundRoute))
            {
                result = true;
                corners = groundRoute;
            }
            if (!result && travel && bus == null && CabinTarget(owner.GetMcsBotPlayerData(), target) == null && TryTracks(owner, owner.GetMcsBotPlayerData(), start, target, out var recovered))
            {
                result = true;
                corners = recovered;
            }
            if (result && order?.EscortZone is TransitData special)
            {
                if (special.IsPort && (special.SurveyBox(owner.GetPlayer.Location) == null
                    || !special.PortAccess(order.LeadPlayer) && (special.Crosses(corners) || TrapAvoidanceMgr.Current is not { } guard
                        || guard.FirstBarrier(owner, start, corners, out _) || !guard.ClearDetour(owner, corners, string.Empty))))
                {
                    return RejectLeg("portRestricted", 0, 1, start, target, corners[^1]);
                }

                if (order.TargetPos == target && order.EscortStop == null && order.ClearanceStop == null
                    && special.IsWoodsEnd && !ForestRoute(owner, special, start, target, ref corners))
                {
                    return RejectLeg("woodsEndBlocked", 0, 1, start, target, corners[^1]);
                }
            }
            if (bus != null)
            {
                if (box == null)
                {
                    _routeFailure = "busUnavailable";
                }
                else
                {
                    if (result && !bus.OnBusFloor(owner, box, corners[^1]))
                    {
                        _routeFailure = "busFloor";
                        result = false;
                    }
                    if (!result && travel)
                    {
                        result = TryBus(owner, owner.GetMcsBotPlayerData(), bus, box, out corners);
                    }
                }
            }
            if (!result)
            {
                Vector3[] original = path.corners;
                RejectLeg(path.status == NavMeshPathStatus.PathComplete ? "endpointMismatch" : path.status.ToString(),
                    0, 1, start, target, original.Length > 0 ? original[^1] : null);
                _failedIntent = intent;
                _failedTarget = target;
                _firstFailure ??= _routeFailure;
                Trace(owner, "failed", start, target);
            }
            else
            {
                _routeFailure = null;
                var state = owner.GetMcsBotPlayerData();
                if (travel && bus == null && !IsCrossing && state?.EscortZone is ExfilData or TransitData
                    && state.EscortStop == null && state.ClearanceStop == null && state.TargetPos == target)
                {
                    _escortRoad = (_usedRoad || _detours != detours) && Connected(corners, start, target)
                        && Arrived(corners[^1], target, 0.1f) && state.EscortZone.Inside(corners[^1]) ? corners : null;
                }
                if (_firstFailure != null)
                {
                    Trace(owner, $"resumed first={_firstFailure}", start, target, true);
                    _firstFailure = null;
                }
                else if (_recoveryQueries > 0 && detours == _detours)
                {
                    Trace(owner, Connected(corners, start, target) ? "reconnected" : "approach", start, target);
                }
            }
            return result;
        }

        private int _handleIntent = -1, _handleSteps;
        private float _lastHandleDistance;
        private Vector3 _handleAnchor;
        private bool TryHandleLeg(BotOwner owner, McsBotPlayerData state, Vector3 start, Vector3 target, Vector3[] partial, out Vector3[] way)
        {
            way = null;
            if (state?.ProxyDoor?.Door is not { } door || owner.GetPlayer.Location != "Shoreline" || door.Id != "door_Shoreline_Sanatorium_indoor_00289"
                || door.KeyId != "679b9716597ba2ed120c3d3f" || door.Id != state.ProxyTargetId || state.DoorDeadline > 0f
                || door.DoorState is not (EDoorState.Locked or EDoorState.Shut) || state.TargetPos is not Vector3 original || !Arrived(original, target, 0.4f)
                || TrapAvoidanceMgr.Current is not { } traps || partial is not { Length: > 1 } || !Arrived(start, partial[0], 0.4f))
            {
                return false;
            }

            if (_handleIntent != state.IntentVersion)
            {
                _handleIntent = state.IntentVersion;
                _handleSteps = 0;
                _lastHandleDistance = float.PositiveInfinity;
            }
            var initial = Vector3.Distance(start, target);
            // 实际移动按 30 米分段。中途刷新只重验上一落点，不提前耗掉下一段的进度预算。
            if (_handleSteps > 0 && !Arrived(start, _handleAnchor, 0.5f) && TryLeg(start, _handleAnchor, out var active)
                && Arrived(active[^1], _handleAnchor, 0.1f) && NavGapDetector.PathLength(active) <= 180f
                && !traps.FirstBarrier(owner, start, active, out _) && traps.ClearDetour(owner, active, string.Empty))
            {
                way = active;
                return true;
            }
            var length = Mathf.Min(168f, NavGapDetector.PathLength(partial));
            for (var i = 0; i < 6 && _handleSteps < 12; i++)
            {
                var candidate = TrimApproach(partial, length * (6 - i) / 6f)[^1];
                if (!TryLeg(start, candidate, out var leg) || !Arrived(leg[^1], candidate, 0.1f))
                {
                    continue;
                }

                var left = Vector3.Distance(leg[^1], target);
                if (!DoorData.HandleLeg(_handleSteps, initial, left, _lastHandleDistance, NavGapDetector.PathLength(leg))
                    || !NavGapDetector.Supported(leg[^1], out _) || !NavGapDetector.CanStand(leg[^1]) || traps.FirstBarrier(owner, start, leg, out _)
                    || !traps.ClearDetour(owner, leg, string.Empty))
                {
                    continue;
                }

                _handleSteps++;
                _lastHandleDistance = left;
                _handleAnchor = leg[^1];
                way = leg;
                Trace(owner, $"handleLeg={_handleSteps}", start, candidate);
                return true;
            }
            return false;
        }

        // 规划阶段允许改变目标（如电梯门外停靠）；TryRoute 负责恢复与提交，不能在候选检查时提前提交。
        private bool PlanRoute(BotOwner owner, Vector3 start, Vector3 target, NavMeshPath path, bool travel, out Vector3[] corners)
        {
            corners = path.corners;
            var approaching = false;
            var powerApproach = false;
            var site = owner.GetMcsBotPlayerData();
            var map = owner.GetPlayer.Location;
            var d2 = map == "RezervBase" && site?.D2Switch != null && site.TargetPos.HasValue && Arrived(target, site.TargetPos.Value, 0.4f);
            var complete = path.status == NavMeshPathStatus.PathComplete && Connected(corners, start, target);
            if (d2 && travel && site.ProxyTargetId == SwitchData.D2Lever && site.D2Deadline == 0f
                && site.HasIntent(Intents.ShouldInteractionProxyAction) && Arrived(target, D2LeverFloor, 0.5f)
                && TrapAvoidanceMgr.Current is { } powerGuard)
            {
                var local = D2Local(start);
                if ((local != null || !complete || powerGuard.FirstBarrier(owner, start, corners, out _))
                    && site.D2Switch.D2Ready(map, site.D2Next != null, out var linked) && linked == site.D2Next
                    && site.D2Switch.D2Stance(out var stance) && Arrived(target, stance, 0.3f))
                {
                    var options = local != null ? new[] { local } : D2Rail(start);
                    // 每次只查两条完整候选，后续重试轮换入口，避免同帧遍历全部铁路接法。
                    for (var i = 0; i < Mathf.Min(2, options.Length); i++)
                    {
                        var via = options[_powerAttempt++ % options.Length];
                        if (!TryVia(start, target, via, out var supply) || !Arrived(supply[^1], target, 0.3f)
                            || NavGapDetector.PathLength(supply) > (local != null ? 300f : 620f)
                            || D2Corner(start, supply) || powerGuard.FirstBarrier(owner, start, supply, out _)
                            || !powerGuard.ClearDetour(owner, supply, string.Empty))
                        {
                            continue;
                        }

                        corners = supply;
                        _powerAttempt = 0;
                        Trace(owner, "d2Stairs", start, target);
                        return true;
                    }
                    if (local != null && !complete)
                    {
                        return RejectLeg("d2AisleBlocked", 0, 1, start, target, null);
                    }
                }
            }
            // 轿厢内外没有连续网格。远处只走门外接近段，不能把门外停靠点当成已经入厢。
            if (map == "laboratory" && CabinTarget(site, target) is { } liftPoint && !liftPoint.GetData().Inside(start))
            {
                var lift = liftPoint.GetData();
                if (!travel || !SwitchData.Called(liftPoint) || liftPoint.GetComponent<BoxCollider>() is not { enabled: true, isTrigger: true } box
                    || !ExfilData.CabinSill(liftPoint.Settings.Name, box.bounds.center, out var outside, out _) || TrapAvoidanceMgr.Current is not { } liftGuard)
                {
                    return false;
                }

                if (Arrived(start, outside, 0.35f))
                {
                    if (site.EscortZone != lift || lift.ReadyToFollow(site))
                    {
                        return false;
                    }

                    corners = [start];
                    site.EscortStop = start;
                    site.RetryEscortStop = true;
                    site.NextEscortReview = Time.time + 0.5f;
                    return true;
                }
                if (!TryLeg(start, outside, out var approach) || !Arrived(approach[^1], outside, 0.25f)
                    || lift.Crosses(approach) || liftGuard.FirstBarrier(owner, start, approach, out _) || !liftGuard.ClearDetour(owner, approach, string.Empty))
                {
                    return false;
                }

                corners = approach;
                return true;
            }
            if (map == "laboratory" && owner.GetPlayer.ExfiltrationPoint is { } currentLift
                && ExfilData.LiftName(currentLift.Settings?.Name) && !currentLift.GetData().Inside(target))
            {
                return false;
            }

            if (!complete && travel && map == "RezervBase" && Arrived(target, PowerSwitch, 0.5f)
                && site?.ProxyTargetId == PowerSwitchId && (start - ReserveRoutes.PowerEntrance).sqrMagnitude > 100f)
            {
                powerApproach = true;
                target = ReserveRoutes.PowerEntrance;
                path = new NavMeshPath();
                NavMesh.CalculatePath(start, target, -1, path);
                corners = path.corners;
                complete = path.status == NavMeshPathStatus.PathComplete && Connected(corners, start, target);
            }
            if (!complete && Arrived(start, target, 0.4f) && !TrapAvoidanceMgr.Blocked(target, target, owner)
                && !Physics.Linecast(start + Vector3.up, target + Vector3.up, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore))
            {
                corners = [start];
                complete = true;
            }
            if (!complete && travel && (Time.time >= _nextReconnectTime || (target - _reconnectTarget).sqrMagnitude > 4f))
            {
                _nextReconnectTime = Time.time + 0.75f;
                _reconnectTarget = target;
                if (path.status == NavMeshPathStatus.PathPartial && TryRejoin(owner, start, target, site, out var joined))
                {
                    corners = joined;
                    complete = true;
                }
                else
                {
                    complete = TryReconnect(owner, start, target, corners, out corners);
                }

                if (!complete && site?.TargetPos == target && site.EscortStop == null && site.ClearanceStop == null
                    && site.EscortZone is TransitData ridge && ridge.TransitPoint is { IsActive: true } transfer
                    && transfer.GetComponent<BoxCollider>() is { enabled: true, isTrigger: true } zone
                    && LighthouseRidge(map, transfer.parameters.id, transfer.parameters.location, transfer.parameters.name, zone.bounds.center, start)
                    && TrapAvoidanceMgr.Contains(zone, target + Vector3.up * 0.75f) && TrapAvoidanceMgr.Current is { } guard
                    && TryVia(start, new(-289.575f, 15.826f, -147.049f), RidgeRoad(), out var downhill)
                    && TrapAvoidanceMgr.Contains(zone, downhill[^1] + Vector3.up * 0.75f) && ridge.Inside(downhill[^1])
                    && NavGapDetector.CanStand(downhill[^1]) && !guard.FirstBarrier(owner, start, downhill, out _)
                    && guard.ClearDetour(owner, downhill, string.Empty))
                {
                    corners = downhill;
                    site.TargetPos = target = downhill[^1];
                    complete = true;
                    Trace(owner, "lighthouseRidge", start, target);
                }
                _usedRoad = complete;
                if (complete && site?.EscortZone != null && site.TargetPos == target)
                {
                    _nextReconnectTime = 0f;
                }
            }
            if (!complete && travel && OfficeTarget(owner.GetPlayer.Location, start, target) && !NearWindow(start)
                && NavGapDetector.TryExit(owner, ENavPassage.OfficeEntry, start, target, out var window))
            {
                // 只下发窗外这一段，保留原指令。到达近侧后再占用通道并重验窗沿。
                corners = new Vector3[window.Way.Length - 1];
                System.Array.Copy(window.Way, corners, corners.Length);
                approaching = complete = Connected(corners, start, window.NearPoint);
            }
            if (!complete && travel && site?.ProxyDoor != null && path.status == NavMeshPathStatus.PathPartial
                && TryHandleLeg(owner, site, start, target, path.corners, out var prefix))
            {
                corners = prefix;
                return true;
            }
            if (!complete && !d2 && Tools.BetterDestination(1.25f, target, out var nearby) && Arrived(nearby, target, 0.85f)
                && NavGapDetector.CanStand(nearby) && !TrapAvoidanceMgr.Blocked(nearby, nearby, owner)
                && !Physics.Linecast(nearby + Vector3.up, target + Vector3.up, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore))
            {
                complete = TryLeg(start, nearby, out corners);
            }
            // 远端缺口先走到入口前，再用近距离碰撞检测复核，不能把断路边缘当成最终目标。
            if (!complete && !d2 && travel && path.status == NavMeshPathStatus.PathPartial && path.corners is { Length: > 1 } partial
                && (partial[^1] - start).sqrMagnitude > 100f && Connected(partial, start, partial[^1])
                && NavGapDetector.HasPassageAhead(owner, start, partial[^1], target))
            {
                approaching = true;
                corners = partial;
                complete = true;
            }
            if (!complete && d2 && travel && site.ProxyTargetId == SwitchData.D2Button && _recoveryQueries > 0
                && path.status == NavMeshPathStatus.PathPartial && path.corners is { Length: > 1 } native
                && native[^1].y - target.y > 10f && site.D2Switch.TryPanelFloor(owner, target, out var nearbyPanel))
            {
                site.TargetPos = nearbyPanel[^1];
                corners = nearbyPanel;
                Trace(owner, "d2PanelFloor", start, nearbyPanel[^1]);
                return true;
            }
            if (!complete && d2 && site.ProxyTargetId == SwitchData.D2Lever && travel && start.x < -140f && start.y > -10f)
            {
                complete = TryVia(start, target, [new(-159.35f, -6.30f, 67.02f)], out corners);
            }

            if (!complete)
            {
                return false;
            }

            if (d2 && (corners.Length == 0 || !Arrived(corners[^1], site.TargetPos.Value, 0.45f)))
            {
                return RejectLeg("d2Endpoint", 0, 1, start, target, corners.Length > 0 ? corners[^1] : null);
            }

            _routeFailure = null;
            var traps = TrapAvoidanceMgr.Current;
            var escort = travel && !approaching && site?.EscortZone is ExfilData or TransitData && site.TargetPos == target
                && site.ClearanceStop == null && site.EscortStop == null && site.EscortZone.Inside(target);
            var platform = site?.TrainExit != null && !site.BoardingTrain && site.TargetPos == target;
            var car = platform ? site.TrainExit.GetComponent<BoxCollider>() : null;
            if (platform && (traps == null || approaching || site.TrainExit.Settings?.Name != "EXFIL_Train"
                || car == null || !car.isTrigger || !ExfilData.Platform(map, car.bounds.center, out var wait)
                || !Arrived(wait, target, 0.5f) || !Arrived(corners[^1], target, 0.4f)
                || !ExfilData.OutsideCar(car, corners)))
            {
                return false;
            }

            if (escort && site.EscortZone.IsDisabled())
            {
                return RejectLeg("siteDisabled", 0, 1, start, target, corners[^1]);
            }

            if (corners.Length > 1 && (platform || escort || powerApproach || path.status != NavMeshPathStatus.PathComplete || _recoveryQueries > 0)
                && traps != null && !traps.ClearDetour(owner, corners, platform ? "EXFIL_Train" : null, out var issue, out var blocker, out var segment))
            {
                if (!escort || blocker == null)
                {
                    return RejectLeg(issue, 0, 1, start, target, corners[^1]);
                }

                if (!TryRejoin(owner, start, target, site, out var bypass)
                    && !TryExitBypass(owner, site.EscortZone, start, target, corners, blocker, segment, out bypass))
                {
                    return RejectLeg(issue, 0, 1, start, target, corners[^1]);
                }

                corners = bypass;
                _detours++;
                Trace(owner, $"aroundExit {issue}", start, target);
            }
            if ((d2 || escort) && traps == null)
            {
                return false;
            }

            var lever = d2 && site.ProxyTargetId == SwitchData.D2Lever && Arrived(target, D2LeverFloor, 0.5f);
            var turn = lever && D2Corner(start, corners);
            var gate = lever && Arrived(start, new(-60.61f, -6.43f, -4.84f), 1f) && corners.Length > 1 && D2MeshGate(corners[1]);
            var name = site?.EscortZone is TransitData transit ? transit.TransitPoint?.parameters.name : site?.EscortExit ?? site?.ProxyTargetId;
            var goal = approaching ? corners[^1] : target;
            var rail = escort && site.EscortZone is TransitData railSite && railSite.MatchesRail(ReserveTransit(map, name, goal))
                ? ReserveTransit(map, name, goal) : 0;
            bool Landing(Vector3[] route, float budget, out Vector3[] result)
            {
                result = null;
                if (rail is not (19 or 20) || !traps.TransitBarrier(owner, rail, route, out var index, out _, out _)
                    || !((TransitData)site.EscortZone).TryRailLanding(owner, rail, route, index, budget, out result))
                {
                    return false;
                }

                site.TargetPos = result[^1];
                _detours++;
                Trace(owner, $"transitInterior site={name}", start, result[^1]);
                return true;
            }
            if (rail != 0 && Landing(corners, NavGapDetector.PathLength(corners) + 30f, out var landing))
            {
                corners = landing;
                return true;
            }
            var power = map == "RezervBase" && (Arrived(goal, ReserveRoutes.PowerEntrance, 0.5f) || Arrived(goal, PowerSwitch, 0.5f));
            var fromEast = power && name == PowerSwitchId && start.x > 113f && start.z is > -65f and < -10f;
            var outer = escort && StreetOuter(map, name, start, goal);
            var street = escort && (StreetTurn(map, name, start, corners) || outer && RouteHazards(corners, RouteHazard.OuterTurn) != 0) && (site.EscortZone is TransitData streetTransit
                ? streetTransit.TransitPoint is { IsActive: true } point && point.parameters.id == 1 && point.parameters.location == "TarkovStreets"
                : site.EscortZone is ExfilData coop && coop.CooperationGoal(site.LeadPlayer, target));
            if (street && traps == null)
            {
                return false;
            }

            var woodsYard = escort && map == "Lighthouse" && name == "LIG_TRANSIT_23" && Arrived(goal, new(108.93f, 4.647f, -957.116f), 0.5f)
                && site.EscortZone is TransitData { TransitPoint: { IsActive: true } woodsPoint }
                && woodsPoint.parameters.id == 23 && woodsPoint.parameters.location == "Woods";
            var inspect = RouteHazard.None;
            if (travel && fromEast && traps != null)
            {
                inspect = RouteHazard.EastPower;
            }
            else if (escort && map == "TarkovStreets" && name == "E3" && start.z < 191.556f
                && site.LeadPlayer?.Side is EPlayerSide.Usec or EPlayerSide.Bear && site.EscortZone is ExfilData e3
                && e3.MatchesGoal(name, new(-247.81f, 6.71f, 344.578f), target) && e3.ExfiltrationPoint.InfiltrationMatch(site.LeadPlayer))
            {
                inspect = start.x > -28.56f && start.z < 180f ? RouteHazard.StreetsExit : RouteHazard.Railing;
            }
            else if (map == "Lighthouse" && (platform || woodsYard))
            {
                inspect = RouteHazard.Yard;
                if (woodsYard && start.x < -260f && start.z > -573.8f)
                {
                    inspect |= RouteHazard.WestRidge;
                }
                if (platform && start.x < -258f && start.z > -680.4f)
                {
                    inspect |= RouteHazard.TrainSlope;
                }
            }
            var hazards = RouteHazards(corners, inspect);
            var railing = (hazards & RouteHazard.StreetsExit) != 0;
            var before = corners;
            var forced = hazards != 0 || street || gate || turn;
            var mayRetreat = travel && !platform && !d2 && site?.TargetPos == target && site.EscortZone is ExfilData
                && site.HasIntent(Intents.ShouldEscort) && site.EscortStop == null && site.ClearanceStop == null && !site.IsTaskRunning;
            if (!forced && (traps == null || traps.TryRoute(owner, start, ref corners, corners.Length > 1 ? 1 : 0, mayRetreat)))
            {
                if (platform && corners != before && (!ExfilData.OutsideCar(car, corners)
                    || !traps.ClearDetour(owner, corners, "EXFIL_Train")))
                {
                    return false;
                }

                if (d2 && corners.Length > 1 && (!traps.ClearDetour(owner, corners, string.Empty)
                    || lever && D2Corner(start, corners)))
                {
                    return RejectLeg("d2Barrier", 0, 1, start, target, corners[^1]);
                }

                if (corners != before)
                {
                    if (mayRetreat && !Arrived(corners[^1], before[^1], 0.4f))
                    {
                        if (site.EscortZone.Crosses(corners))
                        {
                            return false;
                        }

                        site.WalkUntil = Mathf.Max(site.WalkUntil, Time.time + 2.1f);
                    }
                    _detours++;
                    Trace(owner, "hazardDetour", start, target);
                }
                return true;
            }
            _routeFailure = turn ? "d2Turn" : "hazardBlocked";
            if (!travel)
            {
                return false;
            }

            var blocked = traps.FirstBarrier(owner, start, corners, out var obstacle);
            if (!forced && (!blocked || !obstacle.Wire))
            {
                return false;
            }

            // 绕开长椅时也不能回到栏杆；绕开坡面或山脊时不能重新进入车场受阻点。
            var avoid = hazards;
            if (railing)
            {
                avoid |= RouteHazard.StreetsExit;
            }
            if ((hazards & (RouteHazard.TrainSlope | RouteHazard.WestRidge)) != 0)
            {
                avoid |= RouteHazard.Yard;
            }
            if (outer)
            {
                avoid |= RouteHazard.OuterTurn;
            }
            if (gate)
            {
                avoid |= RouteHazard.MeshGate;
            }
            var limit = NavGapDetector.PathLength(corners) + (railing ? 60f : 180f);
            var tries = 0;
            string first = null;
            var central = false;
            var triedCentral = false;
            var checkedTail = false;
            bool Try(Vector3[] via, out Vector3[] route)
            {
                route = null;
                if (via == null || tries >= 5)
                {
                    return false;
                }

                tries++;
                _routeFailure = null;
                if (TryVia(start, goal, via, out var candidate))
                {
                    var repeated = RouteHazards(candidate, avoid);
                    if (NavGapDetector.PathLength(candidate) > limit)
                    {
                        _routeFailure = "detourLimit";
                    }
                    else if (!Arrived(candidate[^1], goal, 0.4f))
                    {
                        _routeFailure = "detourEndpoint";
                    }
                    else if (escort && (!site.EscortZone.Inside(candidate[^1]) || site.EscortZone.IsDisabled()))
                    {
                        _routeFailure = "outsideTarget";
                    }
                    else if ((repeated & RouteHazard.EastPower) != 0)
                    {
                        _routeFailure = "powerTurn";
                    }
                    else if ((repeated & RouteHazard.WestRidge) != 0)
                    {
                        _routeFailure = "westRidge";
                    }
                    else if ((repeated & RouteHazard.OuterTurn) != 0)
                    {
                        _routeFailure = "outerTurn";
                    }
                    else if ((repeated & RouteHazard.StreetsExit) != 0)
                    {
                        _routeFailure = "streetRailing";
                    }
                    else if (platform && !ExfilData.OutsideCar(car, candidate))
                    {
                        _routeFailure = "prematureEntry";
                    }
                    else if ((repeated & RouteHazard.TrainSlope) != 0)
                    {
                        _routeFailure = "trainSlope";
                    }
                    else if ((repeated & RouteHazard.Yard) != 0)
                    {
                        _routeFailure = "yardTurn";
                    }
                    else if (street && StreetTurn(map, name, start, candidate))
                    {
                        _routeFailure = "streetTurn";
                    }
                    else if (lever && D2Corner(start, candidate) || (repeated & RouteHazard.MeshGate) != 0)
                    {
                        _routeFailure = "d2Turn";
                    }
                    else if (traps.FirstBarrier(owner, start, candidate, out var hit))
                    {
                        if (!checkedTail && hit.Wire && LandingWire(rail, hit.Center))
                        {
                            checkedTail = true;
                            if (Landing(candidate, Mathf.Min(limit, NavGapDetector.PathLength(candidate) + 30f), out route))
                            {
                                return true;
                            }

                            if (traps.TryTransitTurn(owner, rail, ref candidate, Mathf.Min(limit, NavGapDetector.PathLength(candidate) + 30f))
                                && Arrived(candidate[^1], goal, 0.25f))
                            {
                                route = candidate;
                                _detours++;
                                Trace(owner, $"transitTurn site={name}", start, goal);
                                return true;
                            }
                        }
                        central |= rail != 0 && hit.Wire && ReserveWire(hit.Center, rail) == 2;
                        _routeFailure = hit.Wire ? "wireBlocked" : "hazardBlocked";
#if DEBUG
                        _routeFailure += $"@{hit.Center:F2}";
#endif
                    }
                    else if (!traps.ClearDetour(owner, candidate, platform ? "EXFIL_Train" : null, out var barrier))
                    {
                        _routeFailure = barrier;
                    }
                    else
                    {
                        route = candidate;
                        _detours++;
                        var reason = turn ? "d2Turn" : (hazards & RouteHazard.TrainSlope) != 0 ? "trainSlope"
                            : (hazards & RouteHazard.Yard) != 0 ? "trainYard" : railing ? "streetRailing" : "wireBypass";
                        Trace(owner, $"{reason} site={name} tries={tries}", start, goal);
                        return true;
                    }
                }
                first ??= _routeFailure;
                return false;
            }

            // 同一障碍的备用路只在首选失败时尝试；两条都失败不能改走其他目标的路线。
            (Vector3[] Primary, Vector3[] Alternate) bypassRoutes = map switch
            {
                "RezervBase" when hazards == RouteHazard.EastPower || fromEast && Arrived(obstacle.Center, ReserveRoutes.EastPowerWire, 0.5f) =>
                    (ReserveRoutes.EastPowerDirect, ReserveRoutes.EastPowerBypass),
                "TarkovStreets" when (hazards & RouteHazard.Bench) != 0 =>
                    (StreetsRoutes.BenchBypass, start.x > -12f ? StreetsRoutes.BenchFromEast : null),
                "TarkovStreets" when railing => (StreetsRoutes.Railing, StreetsRoutes.RailingBypass),
                "Lighthouse" when (hazards & RouteHazard.WestRidge) != 0 => (LighthouseRoutes.WestRidge, LighthouseRoutes.WestRidgeBypass),
                "Lighthouse" when woodsYard && (hazards & RouteHazard.Yard) != 0 => (LighthouseRoutes.WoodsYard, LighthouseRoutes.WoodsYardShort),
                "Lighthouse" when escort && name == "LIG_TRANSIT_22" && start.z > -605f
                    && site.EscortZone is TransitData { TransitPoint: { IsActive: true } reservePoint }
                    && reservePoint.parameters.id == 22 && reservePoint.parameters.location == "RezervBase"
                    && Arrived(goal, new(-283.0974f, 14.001f, -786.2858f), 0.5f) && Arrived(obstacle.Center, new(-191.34f, 6.99f, -747.50f), 0.5f) =>
                    (LighthouseRoutes.ReserveTransit, LighthouseRoutes.ReserveTransitBypass),
                "Lighthouse" when (hazards & RouteHazard.TrainSlope) != 0 => (LighthouseRoutes.TrainSlope, LighthouseRoutes.TrainSlopeBypass),
                "Lighthouse" when (hazards & RouteHazard.Yard) != 0 => (LighthouseRoutes.TrainYard, LighthouseRoutes.TrainYardBypass),
                _ => default
            };
            if (bypassRoutes.Primary != null)
            {
                return Try(bypassRoutes.Primary, out corners) || bypassRoutes.Alternate != null && Try(bypassRoutes.Alternate, out corners);
            }
            if (platform && map == "RezervBase" && PlatformWire(obstacle.Center))
            {
                if (CentralFence(obstacle.Center))
                {
                    var west = RailRoad(19, 2);
                    var join = new Vector3(119.4f, -7.064f, -157.8f);
                    if (Try([.. west[..3], new(42.10f, -6.914f, -144.2f), join], out corners)
                        || Try([west[0], new(-43.15f, -6.95f, -124.33f), new(5.74f, -6.88f, -136.22f), join], out corners))
                    {
                        return true;
                    }
                }
                var east = ReserveWire(obstacle.Center) == 3;
                for (var i = 0; i < 3; i++)
                {
                    if (Try(PlatformRoad(east, i), out corners))
                    {
                        return true;
                    }
                }

                return false;
            }
            if (street && outer)
            {
                return Try([new(108.35f, 23.18f, 195.21f), new(107.13f, 23.23f, 194.42f), new(106.51f, 22.73f, 186.78f), .. StreetRoad()[2..]], out corners);
            }

            if (map is "Sandbox" or "Sandbox_high" && obstacle.Wire && Arrived(obstacle.Center, new(13.45f, 23f, 326.71f), 0.5f))
            {
                var north = obstacle.Center.z + obstacle.Extent.z + 0.85f;
                if (start.x < obstacle.Center.x && Arrived(start, obstacle.Center, 5f) && Mathf.Abs(start.y - obstacle.Center.y) <= 0.6f && goal.x > obstacle.Center.x + 5f)
                {
                    foreach (var x in new[] { 14.97f, 15.41f, 14.62f })
                    {
                        if (Try([new(start.x, start.y, north), new(x, start.y, north), new(15.41f, 22.83f, 327.24f), new(18.58f, 22.79f, 323.17f)], out corners))
                        {
                            return true;
                        }
                    }
                }
                else if (escort && name == "Nakatani_stairs_free_exit" && Arrived(goal, new(-16.011f, 14.48f, 335.182f), 0.5f))
                {
                    var side = obstacle.Extent.x + 0.85f;
                    if (Try([new(obstacle.Center.x + side, 22.82f, north), new(obstacle.Center.x - side, 22.82f, north), new(6.07f, 22.78f, 329.44f)], out corners))
                    {
                        return true;
                    }
                }
            }
            if (escort && map == "Shoreline" && name == "Road_at_railbridge" && site.LeadPlayer?.Side is EPlayerSide.Usec or EPlayerSide.Bear
                && site.EscortZone is ExfilData bridge && bridge.MatchesGoal(name, new(-1029.29f, -60.79f, 307.59f), goal)
                && (Arrived(obstacle.Center, new(-561.04f, -32.08f, -87.16f), 0.5f) || Arrived(obstacle.Center, new(-508.09f, -25.53f, -226.82f), 0.5f)))
            {
                return start.z < -226f && Try(ShorelineRoutes.RailBridgeFromSouth, out corners)
                    || Try(ShorelineRoutes.RailBridge, out corners) || Try(ShorelineRoutes.RailBridgeBypass, out corners);
            }
            if (street)
            {
                return Try(StreetRoad(), out corners);
            }

            if (escort && map == "Shoreline" && name == "Road to Customs" && site.LeadPlayer?.Side is EPlayerSide.Usec or EPlayerSide.Bear
                && site.EscortZone is ExfilData shore && shore.MatchesGoal(name, new(-859.05f, -42.07f, 0.49f), goal)
                && Arrived(obstacle.Center, new(-597.59f, -33.89f, -77.99f), 0.5f))
            {
                return Try(ShoreRoad(false), out corners) || Try(ShoreRoad(true), out corners);
            }

            if (escort && map == "Interchange" && name == "ex_interchange_coop_basement" && site.EscortZone is ExfilData mall
                && mall.CooperationGoal(site.LeadPlayer, goal) && Arrived(obstacle.Center, new(4.52f, 27.57f, -56.16f), 0.5f))
            {
                return Try(MallRoad(false), out corners) || Try(MallRoad(true), out corners);
            }

            if (escort && map == "RezervBase" && name == "Exit3" && site.LeadPlayer?.Side == EPlayerSide.Savage
                && site.EscortZone is ExfilData scav && scav.MatchesGoal(name, new(120.78f, -10.27f, -120.352f), goal)
                && (ReserveWire(obstacle.Center) == 2 || Arrived(obstacle.Center, new(7.23f, -5.90f, -43.04f), 0.5f)))
            {
                var west = RailRoad(19, 2);
                return Try(west[..3], out corners) || Try(west[..4], out corners) || Try(RailRoad(20, 2)[..4], out corners);
            }
            if (turn)
            {
                return Try(D2Road(true, false), out corners) || Try(D2Road(true, true), out corners);
            }

            if (gate)
            {
                return Try([new(-56.78f, -6.62f, -1.64f), .. _d2Aisle], out corners);
            }

            if (lever && Arrived(obstacle.Center, new(-33.75f, -5.75f, 100.84f), 0.5f))
            {
                return Try(ReserveRoutes.LeverFromNorthFence, out corners);
            }
            if (lever && (ReserveWire(obstacle.Center) == 2 || Arrived(obstacle.Center, new(54.06f, -5.90f, -55.59f), 0.5f)))
            {
                return Try(D2Road(false, false), out corners) || Try(D2Road(false, true), out corners);
            }

            if (rail != 0)
            {
                var approach = ReserveApproach(rail, start, obstacle.Center);
                if (Try(approach, out corners))
                {
                    return true;
                }

                if (rail == 18 && approach != null)
                {
                    return Try(ReserveRoutes.CustomsTransitBypass, out corners);
                }
                var region = ReserveWire(obstacle.Center, rail);
                if (rail == 19 && StationWire(obstacle.Center) && Try(ReserveRoutes.WoodsTransitFromStation, out corners))
                {
                    return true;
                }
                triedCentral = region == 2;
                if (Try(RailRoad(rail, region), out corners)
                    || region == 3 && rail == 20 && Try(RailRoad(rail, region, true), out corners))
                {
                    return true;
                }
            }
            if (power && name == PowerSwitchId && Arrived(obstacle.Center, new(-11.96f, -5.71f, 60.58f), 0.5f)
                && (Try(NorthPowerRoad(false), out corners) || Try(NorthPowerRoad(true), out corners)))
            {
                return true;
            }

            var bunker = map == "RezervBase" && Arrived(goal, new(62.1f, -6.914f, -189.6f), 0.5f);
            if (power && name == PowerSwitchId && start.z < -90f && (Arrived(obstacle.Center, new(53.25f, -5.90f, -58.41f), 0.5f)
                || Arrived(obstacle.Center, new(-13.54f, -5.90f, -40.52f), 0.5f)))
            {
                var west = WestRoad();
                System.Array.Reverse(west);
                Vector3[] north = [new(35.38f,-6.90f,-157.61f), new(13.20f,-6.87f,-138.96f), new(1.70f,-5.06f,-129.73f),
                    new(-12.16f,-5.05f,-117.70f), new(-19.92f,-5.10f,-92.08f), .. west, new(-24.22f,-6.92f,35.67f),
                    new(-40.27f,-6.98f,52.20f), new(-58.07f,-6.94f,66.13f)];
                if (Try(north[System.Array.FindIndex(north, p => p.z > start.z + 1f)..], out corners))
                {
                    return true;
                }
            }
            if (bunker && name == "EXFIL_Bunker" && start.z > -40f && Arrived(obstacle.Center, new(-13.54f, -5.90f, -40.52f), 0.5f))
            {
                var west = WestRoad();
                if (Try([.. west[System.Array.FindIndex(west, p => p.z < start.z - 1f)..], new(8.86f,-5.11f,-84.57f),
                    new(56.21f,-5.06f,-97.52f), new(84.16f,-6.49f,-146.98f)], out corners))
                {
                    return true;
                }
            }
            var road = power && name != PowerSwitchId || bunker && name != "EXFIL_Bunker"
                || map == "bigmap" && name != "tr_customs_reserve" || map == "Interchange" && name != "Shopping_Mall_DesignStuff_00055"
                ? null : Road(map, start, goal, true);
            if (road != null)
            {
                if (Try(road, out corners))
                {
                    return true;
                }

                var other = Road(map, start, goal, true, true);
                if (other != null && other[0] != road[0] && Try(other, out corners))
                {
                    return true;
                }
            }
            if (central && !triedCentral && Try(RailRoad(rail, 2), out corners))
            {
                return true;
            }
#if DEBUG
            _routeFailure = $"wire@{obstacle.Center:F2} site={name} tries={tries} first={first} last={_routeFailure}";
#endif
            return false;
        }

        internal static bool LighthouseRidge(string map, int id, string destination, string point, Vector3 center, Vector3 at) =>
            (map, id, destination, point) == ("Lighthouse", 21, "Shoreline", "LIG_TRANSIT_21")
            && Arrived(center, new(-338.347f, 17.54f, -165.531f), 0.5f) && at.x is >= -102f and <= -70f
            && at.y is >= 30f and <= 38f && at.z is >= 405f and <= 445f;

        internal static Vector3[] RidgeRoad() => [new(-102.4f, 36.247f, 432.9f), new(-110.7f, 26.847f, 445.3f),
            new(-120.3f, 18.847f, 443.6f), new(-131.6f, 9.147f, 450.7f), new(-138.3f, 6.747f, 452.2f),
            new(-59.78f, 5.99f, 332.25f), new(-19.41f, 3.31f, 295.65f)];

        internal static bool StreetOuter(string map, string name, Vector3 at, Vector3 goal) => map == "Sandbox_high" && name == "SAN_TRANSIT_1"
            && at.x is >= 107.5f and <= 115f && at.y is >= 22.8f and <= 23.6f && at.z is > 185f and <= 197f && Arrived(goal, new(229.601f, 16.056f, 65.363f), 0.5f);

        internal static bool CentralFence(Vector3 p) => Arrived(p, new(-12.83f, -5.90f, -37.66f), 0.5f);

        internal static bool PlatformWire(Vector3 p) => CentralFence(p) || ReserveWire(p) == 3 || Arrived(p, new(54.06f, -5.90f, -55.59f), 0.5f);

        internal static Vector3[] PlatformRoad(bool east, int choice)
        {
            Vector3 join = new(119.4f, -7.064f, -157.8f);
            return (east, choice) switch
            {
                (true, 0) => [new(98.46f, -6.96f, -41.92f), new(98.28f, -6.93f, -54.85f), new(107.21f, -6.95f, -68.76f), new(110.70f, -6.95f, -80.02f), join],
                (true, 1) => [new(99.39f, -6.87f, -28.68f), new(97.84f, -6.93f, -50.65f), new(100.58f, -6.93f, -58.55f),
                    new(110.70f, -6.95f, -80.02f), new(116.04f, -6.89f, -96.33f), join],
                (true, 2) => [new(19.21f, -6.95f, -65.87f), new(42.10f, -6.914f, -144.2f), join],
                (false, 0) => [new(19.21f, -6.95f, -65.87f), new(42.10f, -6.914f, -144.2f), new(82.4f, -6.864f, -152.3f), join],
                (false, 1) => [new(98.46f, -6.96f, -41.92f), new(107.21f, -6.95f, -68.76f), new(116.04f, -6.89f, -96.33f), join],
                (false, 2) => [new(-15.43f, -6.95f, -55.87f), new(5f, -6.764f, -136.10f), new(42.10f, -6.914f, -144.2f), join],
                _ => null
            };
        }

        internal static int ReserveTransit(string map, string name, Vector3 target) => map != "RezervBase" ? 0 : name switch
        {
            "REZ_TRANSIT_18" when Arrived(target, new(-195.851f, -5.325f, -115.657f), 0.5f) => 18,
            "REZ_TRANSIT_19" when Arrived(target, new(215.985f, -6.789f, -202.36f), 0.5f) => 19,
            "REZ_TRANSIT_20" when Arrived(target, new(238.746f, -7.064f, -124.282f), 0.5f) => 20,
            _ => 0
        };

        internal static bool StationWire(Vector3 center) => Arrived(center, new(181.40f, -5.93f, -63.74f), 0.5f)
            || Arrived(center, new(125.51f, -5.93f, -57.79f), 0.5f);

        internal static bool LandingWire(int rail, Vector3 center) => rail switch
        {
            19 => WoodsLandingWire(center) || Arrived(center, new(209.37f, -6.19f, -221.04f), 0.5f),
            20 => Arrived(center, new(234.86f, -5.93f, -124.53f), 0.5f) || Arrived(center, new(230.26f, -6.20f, -141.80f), 0.5f)
                || Arrived(center, new(230.84f, -5.93f, -139.63f), 0.5f),
            _ => false
        };

        internal static bool WoodsLandingWire(Vector3 center) => Arrived(center, new(214.77f, -5.93f, -200.46f), 0.5f)
            || Arrived(center, new(210.87f, -5.95f, -215.52f), 0.5f);

        internal static Vector3[] NorthPowerRoad(bool alternate) => alternate
            ? [new(-20.61f, -6.87f, 22.70f), new(-28.93f, -6.89f, 41.54f), new(-54.49f, -6.94f, 63.58f)]
            : [new(-28.93f, -6.89f, 41.54f), new(-54.49f, -6.94f, 63.58f)];

        internal static int ReserveWire(Vector3 center, int transit = 0)
        {
            if (transit == 19)
            {
                if (Arrived(center, new(21.18f, -5.71f, 91.70f), 0.5f))
                {
                    return 1;
                }

                if (Arrived(center, new(53.25f, -5.90f, -58.41f), 0.5f) || Arrived(center, new(54.06f, -5.90f, -55.59f), 0.5f))
                {
                    return 2;
                }
            }
            if (Arrived(center, new(42.87f, -5.75f, 85.83f), 0.5f))
            {
                return 1;
            }

            if (Arrived(center, new(27.28f, -5.90f, -48.41f), 0.5f) || CentralFence(center))
            {
                return 2;
            }

            return Arrived(center, new(74.12f, -5.90f, -60.97f), 0.5f) ? 3 : 0;
        }

        private static Vector3[] WestRoad() => [new(-25.76f,-6.89f,2.54f), new(-34.77f,-6.88f,-5.28f),
            new(-29.45f,-6.88f,-17.04f), new(-29.95f,-6.89f,-44.14f), new(-33.28f,-6.89f,-67.64f),
            new(-34.32f,-6.60f,-77.79f), new(-24.30f,-5.34f,-89.11f)];

        private static Vector3[] LowRail() => [new(-18.70f,-5.05f,-105.58f), new(-6.78f,-5.06f,-125.77f),
            new(13.20f,-6.87f,-138.96f), new(62.50f,-6.88f,-149.80f), new(107.44f,-7f,-153.43f),
            new(161.1f,-5.21f,-167.76f), new(203.37f,-6.86f,-197.09f)];

        internal static Vector3[] ReserveApproach(int rail, Vector3 at, Vector3 wire)
        {
            bool Hit(float x, float y, float z) => Arrived(wire, new(x, y, z), 0.5f);
            if (rail == 18 && Hit(-6.23f, -6.02f, -204.94f))
            {
                return [new(117.93f,-7f,-157.37f), new(81.07f,-6.84f,-152.19f),
                new(5.74f,-6.88f,-136.22f), new(-43.15f,-6.95f,-124.33f), new(-106.12f,-7f,-115.19f)];
            }

            if (rail is not (19 or 20))
            {
                return null;
            }

            if (Hit(-42f, -5.98f, -52.82f) && at.x is >= -135f and <= -85f && at.y is >= -10f and <= -5f && at.z is >= -45f and <= 5f)
            {
                Vector3[] road = [new(-104.35f,-6.51f,-64.18f), new(-110.29f,-6.88f,-86.20f), new(-112.99f,-6.93f,-116.57f),
                    new(-56.42f,-6.95f,-121.55f), new(-3.94f,-6.95f,-133.73f), new(49.12f,-6.88f,-146.10f)];
                return rail == 19 ? [.. road, .. LowRail()[3..]] : [.. road, new(88.58f,-6.67f,-130.73f), new(139.98f,-6.73f,-105.35f),
                    new(192.14f,-7.02f,-119.10f), new(216.22f,-6.90f,-129.95f)];
            }
            var gap = Hit(94.19f, -5.90f, -66.35f);
            if (rail == 19 && (gap && at.x is >= 0f and <= 30f && at.y is >= -7.3f and <= -6.2f && at.z is >= -25f and <= 0f
                || Hit(53.25f, -5.90f, -58.41f) && at.x is >= 0f and <= 25f && at.y is >= -1.6f and <= -0.3f && at.z is >= -30f and <= 0f))
            {
                return [.. RailRoad(19, 2)[1..3], .. LowRail()[3..]];
            }

            if (rail == 19 && gap)
            {
                return [new(98.46f,-6.96f,-41.92f), new(97.84f,-6.93f,-50.65f), new(98.28f,-6.93f,-54.85f),
                new(100.58f,-6.93f,-58.55f), new(105.35f,-7f,-65.91f), new(109.67f,-6.95f,-67.50f), new(109.67f,-6.95f,-75.80f),
                new(110.70f,-6.95f,-80.02f), new(116.04f,-6.89f,-96.33f), .. LowRail()[5..]];
            }

            var hill = (Hit(42.87f, -5.75f, 85.83f) || Hit(21.18f, -5.71f, 91.70f)) && at.z is >= 155f and <= 205f
                && (rail == 19 ? at.y is >= 12f and <= 20f : at.y is >= 12f and <= 23f && at.x is >= -80f and <= -10f);
            var east = ReserveWire(wire) == 3;
            var stairs = rail == 19 && east && at.x is >= -95f and <= -84f && at.y is >= -9.5f and <= -3.2f && at.z is >= 77f and <= 90f;
            var west = rail == 19 ? CentralFence(wire) && at.x is >= -65f and <= -31f && at.y is >= -7.3f and <= -6.2f && at.z is >= -8f and <= 25f
                || at.x is >= -60f and <= -45f && at.z is >= 0f and <= 18f && (east && at.y is >= -4.7f and <= -3.6f
                    || CentralFence(wire) && at.y is >= -4.2f and <= -3.4f)
                : (east || Hit(99.72f, -5.93f, -53.39f)) && at.x is >= -65f and <= -25f && at.y is >= -8f and <= -5f && at.z is >= -2f and <= 30f
                    || Hit(-32.01f, -5.71f, 65.95f) && at.x is >= -130f and <= -95f && at.y is >= -7.5f and <= -6.4f && at.z is >= 70f and <= 100f
                    || (Hit(111.55f, -6.19f, -17.55f) || CentralFence(wire)) && at.x is >= -170f and <= -135f && at.y is >= -7.5f and <= -3f && at.z is >= 35f and <= 85f;
            if (rail == 20 && !west && Hit(99.72f, -5.93f, -53.39f))
            {
                return [new(61.10f,-6.94f,-79.22f), new(88.8f,-6.93f,-85.94f),
                new(116.04f,-6.89f,-96.33f), new(186.15f,-6.9f,-117.65f), new(216.22f,-6.90f,-129.95f), new(232.38f,-7f,-139.74f)];
            }

            if (!hill && !stairs && !west)
            {
                return null;
            }

            var lane = WestRoad();
            var offset = 0;
            while (offset < lane.Length && lane[offset].z >= at.z - 1f)
            {
                offset++;
            }

            Vector3[] descent = hill ? [new(-60.68f, 0.88f, 136.14f), new(-76.4f, -2.314f, 133.7f), new(-78.4f, -6.614f, 116.9f)]
                : stairs ? [new(-89.56f, -6.96f, 79.14f), new(-84.56f, -7.02f, 78.39f)] : [];
            Vector3[] entry = hill || stairs ? [.. descent, new(-76.19f, -6.83f, 76.88f), new(-37.77f, -7.02f, 50.25f), new(-21.34f, -6.92f, 32.07f)] : [];
            if (rail == 20 && west && at.x <= -95f)
            {
                Vector3[] yard = [new(-143.64f,-6.87f,69.79f), new(-132.54f,-6.91f,63.24f), new(-105.46f,-6.91f,60.35f),
                    new(-78.83f,-6.90f,54.86f), new(-36.61f,-7.01f,49.34f), new(-19.79f,-6.89f,30.14f)];
                entry = at.x <= -135f ? yard : yard[2..];
            }
            return rail == 19 ? [.. entry, .. lane[offset..], .. LowRail()] : [.. entry, .. lane[offset..4], new(-30.88f,-6.88f,-50.73f),
                new(-24.50f,-6.95f,-54.85f), new(-6.44f,-6.95f,-56.84f), new(18.80f,-6.95f,-65.72f), new(61.1f,-6.94f,-79.22f), .. RailRoad(20, 2)[3..]];
        }

        internal static Vector3[] RailRoad(int transit, int region, bool east = false)
        {
            if (transit is not (19 or 20) || region is < 1 or > 3)
            {
                return null;
            }

            Vector3[] approach = region switch
            {
                1 => [new(-78.4f, -6.614f, 116.9f), new(-16.62f, -6.89f, 49.62f)],
                2 => [new(-43.78f, -7f, -47.69f), new(-15.43f, -6.95f, -55.87f), new(19.21f, -6.95f, -65.87f)],
                _ => [east ? new(62.36f, -6.95f, -79.52f) : new(53.55f, -6.87f, -77.38f)]
            };
            return transit == 19
                ? [.. approach, new(61.82f, -6.88f, -149.65f), new(161.1f, -5.21f, -167.76f), new(203.37f, -6.86f, -197.09f)]
                : [.. approach, new(88.8f, -6.93f, -85.94f), new(186.15f, -6.9f, -117.65f), new(232.38f, -7f, -139.74f)];
        }

        internal static bool StreetTurn(string map, string site, Vector3 at, Vector3[] route)
        {
            if (map is not ("Sandbox" or "Sandbox_high") || site is not ("SAN_TRANSIT_1" or "Scav_coop_exit")
                || at.x is < 108f or > 125f || at.y is < 22.8f or > 24.8f || at.z is < 162f or > 185f)
            {
                return false;
            }

            for (var i = 1; i < route.Length; i++)
            {
                if (Arrived(route[i], new(124.91f, 24.391f, 163.513f), 0.5f))
                {
                    return true;
                }
            }

            return false;
        }

        internal static Vector3[] StreetRoad() => [new(111.24f, 23.3f, 193.04f), new(106.45f, 22.85f, 184.1f),
            new(97.75f, 22.79f, 181.48f), new(93.51f, 22.84f, 166.91f), new(99.5f, 24.41f, 152.75f)];

        internal static Vector3[] ShoreRoad(bool ridge) => ridge
            ? [new(-558f, -29.62f, -157.48f), new(-592.56f, -29.86f, -160.61f), new(-630.27f, -29.84f, -168.98f), new(-666.56f, -27.48f, -139.85f)]
            : [new(-582.78f, -35.31f, -71.32f), new(-589.70f, -36.81f, -55.25f), new(-597f, -37.54f, -43.82f), new(-622.54f, -37.97f, -29.52f)];

        internal static Vector3[] MallRoad(bool alternate) => alternate
            ? [new(-122.31f, 27.11f, 80.21f), new(-23f, 27.12f, 88.09f), new(25.47f, 27.12f, 68.89f), new(91.05f, 27.14f, 39.83f),
                new(82.42f, 27.14f, -5.26f), new(81.56f, 27.14f, -43.54f), new(102.92f, 21.49f, -52.96f)]
            : [new(71.86f, 27.14f, 52.80f), new(81.56f, 27.14f, -43.54f), new(102.92f, 21.49f, -52.96f)];

        internal static Vector3[] BasementRoad(Vector3 start)
        {
            var first = (start.x, start.z) switch
            {
                ( < -700f, > 90f) => 0,
                ( < -580f, > 70f) => 1,
                ( < -450f, _) => 2,
                ( < -380f, _) => 3,
                ( < -315f, _) => 4,
                _ => -1
            };
            return first < 0 ? null : new Vector3[] { new(-692.41f, -32.16f, 83.71f), new(-555.47f, -39.28f, 140.85f),
                new(-430.56f, -15.53f, -103.3f), new(-360.91f, -5.08f, -71.01f), new(-290.3f, -5.08f, -63.85f) }[first..];
        }

        internal static int RoadblockStart(float x) => x > 220f ? 0 : x > 100f ? 1 : x > -60f ? 2 : x > -200f ? 3 : -1;

        internal static Vector3[] CoastalRoad(Vector3 at)
        {
            var index = at.z < -710f ? 0 : at.z < -530f ? 1 : at.z < -240f ? 2 : SouthRoadStart(at) is var i && i >= 0 ? i + 3 : -1;
            return index < 0 ? null : new Vector3[] { new(36.22f,4.68f,-670.36f), new(33.81f,4.70f,-460.42f), new(111.74f,0.23f,-161.50f),
                new(36.75f,5.4f,62.41f), new(12.47f,5.52f,254.68f), new(-0.32f,5.93f,413.75f), new(-137.64f,5.95f,480.88f) }[index..];
        }

        internal static int SouthRoadStart(Vector3 start) => start.z < 0f ? 0 : start.z < 180f ? 1
            : start.z < 370f ? 2 : start.x > -80f ? 3 : -1;

        internal static Vector3[] Road(string map, Vector3 start, Vector3 end, bool wire, bool alternate = false)
        {
            bool Near(Vector3 p, float radius = 5f) => Mathf.Abs(end.y - p.y) <= 1.8f && (p - end).sqrMagnitude <= radius * radius;
            if (wire)
            {
                return map switch
                {
                    "RezervBase" when Near(new(238.746f, -7.064f, -124.282f)) => alternate
                        ? [new(186.15f, -6.9f, -117.65f), new(232.38f, -7f, -139.74f)]
                        : [new(224.5f, -6.69f, -166.2f), new(215f, -6.815f, -150f), new(233.5f, -7.06f, -138f)],
                    "RezervBase" when Near(new(215.985f, -6.789f, -202.36f)) => alternate
                        ? [new(203.37f, -6.86f, -197.09f), new(211.1f, -6.95f, -219.52f), new(213.51f, -6.89f, -211.13f)]
                        : [new(161.1f, -5.21f, -167.76f), new(203.37f, -6.86f, -197.09f)],
                    "RezervBase" when Near(ReserveRoutes.PowerEntrance, 0.5f) || Near(PowerSwitch, 0.5f) =>
                        [new(65.43f, -4.99f, -100.92f), new(3f, -5.11f, -81.07f), new(-16.63f, -6.92f, -55.97f),
                        new(-25.61f, -6.81f, -24.52f), new(-22.81f, -6.83f, 2.73f), new(-54.49f, -6.94f, 63.58f)],
                    "RezervBase" when Near(new(62.1f, -6.914f, -189.6f), 0.5f) =>
                        [new(-22.81f, -6.83f, 2.73f), new(-25.61f, -6.81f, -24.52f), new(-16.63f, -6.92f, -55.97f),
                        new(3f, -5.11f, -81.07f), new(65.43f, -4.99f, -100.92f), new(82.28f, -6.81f, -153.25f)],
                    "RezervBase" when Near(new(40.18f, -6.664f, 76.45f)) => [new(65.55f, -6.86f, 17.75f), new(49.6f, -6.82f, 45.91f)],
                    "bigmap" when Near(new(650.645f, 0.488f, 124.937f)) => [new(587.86f, 8.82f, 141.96f), new(627.59f, 2.68f, 123.66f)],
                    "Interchange" when Near(new(-201.52f, 21.358f, -357.829f)) => [new(122.89f, 21.37f, -298.37f), new(-66.64f, 21.42f, -322.68f)],
                    "Sandbox" or "Sandbox_high" when Near(new(-16.011f, 14.48f, 335.182f)) => alternate && start.z < 205f
                        ? [new(98.51f, 24.41f, 132.56f), new(98.49f, 24.46f, 155.2f), new(90.09f, 22.76f, 173.67f), new(83.32f, 22.73f, 199.12f),
                        new(72.02f, 22.77f, 246.59f), new(29.71f, 22.79f, 310.17f), new(14.3f, 22.83f, 328.2f), new(6.07f, 22.78f, 329.44f)]
                        : [new(18.58f, 22.79f, 323.17f), new(14.3f, 22.83f, 328.2f), new(6.07f, 22.78f, 329.44f)],
                    _ => null
                };
            }

            return map switch
            {
                "Lighthouse" when Near(new(-282.1f, 6.02f, 422.2f), 0.75f) && SouthRoadStart(start) is var index && index >= 0 =>
                    new Vector3[] { new(36.75f, 5.4f, 62.41f), new(12.47f, 5.52f, 254.68f), new(-0.32f, 5.93f, 413.75f),
                        new(-137.64f, 5.95f, 480.88f) }[index..],
                "Labyrinth" when (start - new Vector3(-9.8f, 3.78f, -34.7f)).sqrMagnitude < 6.25f && end.x > -6f && end.y < 1.5f =>
                    [new(-7.15f, 1.28f, -35.42f), new(-6f, 1.1f, -35.45f), new(-1.5f, 0.7f, -33.96f), new(-0.25f, 0.5f, -34.23f)],
                "Labyrinth" when start.z > 59f && start.x is > -40f and < -31f && Near(new(-38.5f, 0.4f, 48f), 6f) =>
                    [new(-37.52f, 0.5f, 59.6f), new(-36.9f, -0.75f, 55.6f), new(-36.8f, -0.75f, 53.48f), new(-36.9f, 0f, 49.8f), new(-38.2f, 0.2f, 49.5f)],
                "Labyrinth" when start.y is > 0.9f and < 1.6f && Near(new(-49.34f, 0.53f, -12.65f)) =>
                    [new(-48.15f, 1.19f, -17.65f), new(-49f, 0.83f, -17.3f), new(-49.12f, 0.6f, -16.04f)],
                "Labyrinth" when start.z > 28f && Near(new(44.6f, -0.88f, 13.3f)) =>
                    [new(37.73f, -0.11f, 36.24f), new(35.6f, -0.1f, 32.8f), new(39.25f, -0.53f, 20.98f)],
                "Sandbox" or "Sandbox_high" when start.x is >= 106f and <= 125f && start.y is >= 32.4f and <= 33.3f
                    && start.z is >= 257f and <= 282f && Near(new(218.225f, 17.992f, -38.507f)) =>
                    [new(124.79f, 31.4f, 259.35f), new(135.49f, 28.21f, 258.59f), new(126.08f, 23.63f, 265.17f)],
                "Sandbox" or "Sandbox_high" when Near(new(124.91f, 24.391f, 163.513f)) => StreetRoad(),
                "bigmap" when start.x < 0f && Near(new(309.5f, -2.18f, -174.32f)) =>
                    [new(-89.9f, -9.85f, -135.02f), new(133.61f, 1.24f, -146.77f), new(283.78f, 4.20f, -138.92f),
                        new(313.79f, 2.16f, -135.02f), new(346.43f, -0.09f, -128.46f), new(348.04f, 1.10f, -154.29f),
                        new(334.32f, 1.16f, -173.99f), new(314.32f, 1.15f, -158.25f), new(306.66f, 1.39f, -177.4f)],
                "Woods" when Near(new(-536.124f, -1.276f, 286.770f)) && RoadblockStart(start.x) is var skip && skip >= 0 =>
                    new Vector3[] { new(158.86f, -3.08f, 92.63f), new(0.67f, -16.38f, 98.99f), new(-111.87f, -8.66f, 187.94f),
                        new(-178.79f, -1.79f, 261.16f), new(-408.76f, -1.50f, 306.26f), new(-479.4f, -0.33f, 257.47f) }[skip..],
                "bigmap" when start.z > -100f && Near(new(140.63226f, 3.75f, -322.8279f)) => [new(14.54f, 1.17f, -98.13f), new(45.49f, 1.18f, -172.9f)],
                "bigmap" when Near(new(20.944f, -0.578f, 139.606f), 7f) => CustomsRoad(start, alternate),
                "TarkovStreets" when start.x > 50f && Near(new(-267.04f, -1.535f, 219.48f)) =>
                    [new(74.46f, 2.68f, 246.25f), new(-109.1f, 2.32f, 217.83f), new(-200.73f, 2.29f, 218.66f)],
                "TarkovStreets" when start.x > -230f && Near(new(-263.41f, 2.9f, 43.19f)) => [new(-243.97f, 2.25f, 124.54f), new(-258.17f, 2.27f, 104.61f)],
                "Woods" when start.x < 300f && Near(new(573.986f, -1.749f, -85.26f)) => [new(418.45f, -6.15f, 9.01f)],
                "RezervBase" when Near(new(62.1f, -6.914f, -189.6f), 0.5f) && (start - ReserveRoutes.PowerEntrance).sqrMagnitude <= 144f =>
                    [new(-22.81f, -6.83f, 2.73f), new(-25.61f, -6.81f, -24.52f), new(-16.63f, -6.92f, -55.97f),
                        new(3f, -5.11f, -81.07f), new(65.43f, -4.99f, -100.92f), new(82.28f, -6.81f, -153.25f)],
                "RezervBase" when Near(PowerSwitch, 1.5f) || Near(ReserveRoutes.PowerEntrance, 0.5f) => [new(3f, -5.11f, -81.07f), new(-22.81f, -6.83f, 2.73f), new(-54.49f, -6.94f, 63.58f)],
                _ => null
            };
        }

        internal static Vector3[] CustomsRoad(Vector3 start, bool alternate)
        {
            if (!alternate)
            {
                return start.x > 150f
                ? [new(132.68f, -0.81f, 51.24f), new(60.26f, -2.28f, 80.88f), new(34.19f, -1.44f, 87.22f), new(18.45f, -1.06f, 119.14f)]
                : [new(-2.98f, -4.87f, 117.32f), new(18.45f, -1.06f, 119.14f)];
            }

            if (start.x is >= 275f and <= 340f && start.z is >= -220f and <= -150f)
            {
                return [new(310.95f, 1.14f, -170.88f), new(330.30f, 1.15f, -167f), new(346.43f, -0.09f, -128.46f),
                    new(329.30f, -0.80f, 7.30f), new(231.30f, -0.80f, 31.80f), new(132.68f, -0.81f, 51.24f),
                    new(60.26f, -2.28f, 80.88f), new(18.45f, -1.06f, 119.14f)];
            }

            if (start.x < -120f && start.z < 0f)
            {
                return [new(-106.33f, 0.39f, 9.14f), new(-38.03f, 0.39f, 4.13f), new(16.38f, -1.14f, 26.55f), new(18.45f, -1.06f, 119.14f)];
            }

            return start.x > 365f && start.z > 75f
                ? [new(319.61f, -1.33f, 16.4f), new(191.69f, -0.69f, 35.96f), new(132.68f, -0.81f, 51.24f),
                    new(60.26f, -2.28f, 80.88f), new(18.45f, -1.06f, 119.14f)] : null;
        }

        internal static bool RejoinBudget(float remaining, float length, float error) => remaining >= 30f && !float.IsInfinity(remaining)
            && length > 0f && length <= remaining + 8f && error is >= 0f and <= 0.1f;

        // 护送按 15 米分段下发，只在上一段附近寻找尚未走过的拐点。
        internal static int NextRoadCorner(Vector3[] road, Vector3 at)
        {
            var best = 16f;
            var index = -1;
            var walked = 0f;
            for (var i = 1; i < road.Length && walked < 35f; i++)
            {
                var delta = road[i] - road[i - 1];
                if (delta.sqrMagnitude < 0.0001f)
                {
                    continue;
                }

                var t = Mathf.Clamp01(Vector3.Dot(at - road[i - 1], delta) / delta.sqrMagnitude);
                var offset = at - (road[i - 1] + delta * t);
                if (Mathf.Abs(offset.y) <= 0.65f && offset.sqrMagnitude < best)
                {
                    best = offset.sqrMagnitude;
                    index = t >= 1f ? i + 1 : i;
                }
                walked += delta.magnitude;
            }
            return index;
        }

        private bool TryRejoin(BotOwner owner, Vector3 start, Vector3 target, McsBotPlayerData state, out Vector3[] corners, bool sidestep = false, bool entry = false)
        {
            corners = null;
            var road = entry ? _groundEntry : _escortRoad;
            if (road == null || state?.EscortZone is not (ExfilData or TransitData) || state.IntentVersion != (entry ? _groundIntent : _roadIntent)
                || (!sidestep && state.EscortStop != null) || !Arrived(road[^1], target, entry ? 0.35f : 0.1f)
                || !entry && (state.ClearanceStop != null || state.TargetPos != target || !state.EscortZone.Inside(road[^1]))
                || state.EscortZone.IsDisabled() || TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            var next = NextRoadCorner(road, start);
            if (next < 1 || next >= road.Length - 1)
            {
                return false;
            }

            var remaining = Vector3.Distance(start, road[next]);
            for (var j = next + 1; j < road.Length; j++)
            {
                remaining += Vector3.Distance(road[j - 1], road[j]);
            }

            if (remaining < 30f)
            {
                return false;
            }

            var budget = 3;
            for (var i = next; i < road.Length - 1 && budget > 0; i++)
            {
                if ((start - road[i]).sqrMagnitude < 1f)
                {
                    continue;
                }

                budget--;
                _recoveryQueries++;
                if (!NavMesh.CalculatePath(start, road[i], -1, _detourPath) || _detourPath.status != NavMeshPathStatus.PathComplete)
                {
                    continue;
                }

                Vector3[] leg = _detourPath.corners;
                if (!Connected(leg, start, road[i]) || !Arrived(leg[^1], road[i], 0.1f))
                {
                    continue;
                }

                var candidate = new Vector3[leg.Length + road.Length - i - 1];
                System.Array.Copy(leg, candidate, leg.Length);
                System.Array.Copy(road, i + 1, candidate, leg.Length, road.Length - i - 1);
                if (!RejoinBudget(remaining, NavGapDetector.PathLength(candidate), Vector3.Distance(candidate[^1], entry ? road[^1] : target))
                    || entry && state.EscortZone.Crosses(candidate) || traps.FirstBarrier(owner, start, candidate, out _)
                    || !traps.ClearDetour(owner, candidate, entry ? string.Empty : state.EscortExit ?? string.Empty))
                {
                    continue;
                }

                var valid = true;
                for (var j = leg.Length; j < candidate.Length; j++)
                {
                    if (NavMesh.Raycast(candidate[j - 1], candidate[j], out _, -1))
                    {
                        valid = false;
                        break;
                    }
                }

                if (!valid)
                {
                    continue;
                }

                corners = candidate;
                if (!sidestep)
                {
                    Trace(owner, $"roadRejoin corner={i}/{road.Length}", start, target);
                }

                return true;
            }
            return false;
        }

        internal bool TryEscortStep(BotOwner owner, McsBotPlayerData state, out Vector3 step)
        {
            step = default;
            if (_escortRoad == null || _roadIntent != state.IntentVersion || state.TargetPos is not Vector3 target
                || state.EscortZone == null || state.EscortZone.IsDisabled() || state.ClearanceStop != null || IsCrossing || HasDetour
                || Time.time < _nextDetourTime || !Arrived(_escortRoad[^1], target, 0.1f) || TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            var at = owner.Position;
            var next = NextRoadCorner(_escortRoad, at);
            if (next < 1 || next >= _escortRoad.Length - 1)
            {
                return false;
            }

            _nextDetourTime = Time.time + 3f;
            var direction = Vector3.ProjectOnPlane(_escortRoad[next] - at, Vector3.up).normalized;
            var right = Vector3.Cross(Vector3.up, direction);
            var queries = _recoveryQueries;
            for (var i = 0; i < 4; i++)
            {
                var probe = at + right * (i % 2 == 0 ? 1f : -1f) * (i < 2 ? 1.5f : 3f) + direction * 0.5f;
                if (!NavMesh.SamplePosition(probe, out var mesh, 0.4f, -1) || Mathf.Abs(mesh.position.y - at.y) > 0.5f
                    || !NavGapDetector.CanStand(mesh.position) || !NavGapDetector.CanWalkToPoint(at, mesh.position)
                    || NavMesh.Raycast(at, mesh.position, out _, -1) || !state.EscortZone.Outside(mesh.position, 2f)
                    || state.EscortZone.Crosses([at, mesh.position]) || TrapAvoidanceMgr.Blocked(at, mesh.position, owner)
                    || !traps.ClearDetour(owner, [at, mesh.position], string.Empty)
                    || !TryRejoin(owner, mesh.position, target, state, out var tail, true) || ReturnsToBlockedPoint(at, tail))
                {
                    continue;
                }

                step = mesh.position;
                Trace(owner, $"escortSidestep queries={_recoveryQueries - queries}", at, step, true);
                return true;
            }
            Trace(owner, $"noClearSide corner={next} next={_escortRoad[next]:F2} queries={_recoveryQueries - queries}", at, target);
            return false;
        }

        internal static bool BypassBudget(float length, float original, float endpoint, float origin) => original > 0f
            && length > 0f && length <= original + 60f && endpoint is >= 0f and <= 0.1f && origin is >= 0f and <= 0.4f;

        private bool TryExitBypass(BotOwner owner, TriggerData zone, Vector3 start, Vector3 target, Vector3[] path,
            BoxCollider blocker, int segment, out Vector3[] corners)
        {
            corners = null;
            var bounds = blocker.bounds;
            if (segment < 1 || segment >= path.Length || bounds.size.x > 60f || bounds.size.z > 60f
                || Time.time < _nextBypass || IsCrossing || TriggerData.BodyContact(owner.GetPlayer, blocker, start)
                || !Connected(path, start, target) || TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            _nextBypass = Time.time + 0.75f;
            var y = path[segment - 1].y;
            var min = bounds.min;
            var max = bounds.max;
            Vector3[] outer = [new(min.x - 2f, y, min.z - 2f), new(min.x - 2f, y, max.z + 2f),
                new(max.x + 2f, y, max.z + 2f), new(max.x + 2f, y, min.z - 2f)];
            var original = NavGapDetector.PathLength(path);
            var best = float.PositiveInfinity;
            for (var i = 0; i < 8; i++)
            {
                var a = outer[i % 4];
                var b = outer[(i + 1) % 4];
                if (i >= 4 && (b - start).sqrMagnitude < (a - start).sqrMagnitude)
                {
                    (a, b) = (b, a);
                }

                if (!TryVia(start, target, i < 4 ? [a] : [a, b], out var via))
                {
                    continue;
                }

                var length = NavGapDetector.PathLength(via);
                if (length >= best || !BypassBudget(length, original, Vector3.Distance(target, via[^1]), Vector3.Distance(start, via[0]))
                    || !zone.Inside(via[^1]) || traps.FirstBarrier(owner, start, via, out _) || !traps.ClearDetour(owner, via))
                {
                    continue;
                }

                best = length;
                corners = via;
            }
            if (corners == null)
            {
                _routeFailure = $"otherExit segment={segment} center={bounds.center:F2} noClearBypass";
            }

            return corners != null;
        }

        internal static bool ForwardLeg(float span, float length, float first, float last, float spent, float direct, float left) =>
            span > 0f && length >= span * 0.5f && length <= span * 2f + 20f && first is >= 0f and <= 0.1f
            && last is >= 0f and <= 0.1f && direct >= 30f && spent >= 0f && left >= 0f && spent + length + left <= direct * 2f + 60f;

        // 反向连通只提供拆分位置，不能把反向下落直接当作正向通路。
        // 反向网格只能提供切分点，不能直接逆放；每段必须从实际起点向前重新求路。
        private bool TryForwardSplit(Vector3 start, Vector3 target, Vector3[] reverse, out Vector3[] corners)
        {
            corners = null;
            var direct = Vector3.Distance(start, target);
            if (direct < 30f || reverse.Length < 4 || !Connected(reverse, target, start))
            {
                return false;
            }

            var points = new List<Vector3> { start };
            var spent = 0f;
            var budget = 9;
            bool Forward(int from, int to)
            {
                if (budget-- <= 0)
                {
                    return false;
                }

                var at = points[^1];
                var goal = to == 0 ? target : reverse[to];
                _recoveryQueries++;
                if (NavMesh.CalculatePath(at, goal, -1, _detourPath) && _detourPath.status == NavMeshPathStatus.PathComplete)
                {
                    Vector3[] leg = _detourPath.corners;
                    var length = NavGapDetector.PathLength(leg);
                    if (leg.Length > 1 && ForwardLeg(Vector3.Distance(at, goal), length, Vector3.Distance(at, leg[0]),
                        Vector3.Distance(leg[^1], goal), spent, direct, Vector3.Distance(leg[^1], target)))
                    {
                        for (var i = 1; i < leg.Length; i++)
                        {
                            if (points[^1] != leg[i])
                            {
                                points.Add(leg[i]);
                            }
                        }

                        spent += length;
                        return true;
                    }
                }
                if (from - to <= 1)
                {
                    return false;
                }

                var mid = (from + to) / 2;
                return Forward(from, mid) && Forward(mid, to);
            }
            var split = reverse.Length / 2;
            if (!Forward(reverse.Length - 1, split) || !Forward(split, 0))
            {
                return false;
            }

            corners = points.ToArray();
            return Connected(corners, start, target) && Arrived(corners[^1], target, 0.1f);
        }

        internal static readonly Vector3 DrainFoot = new(-136.797f, -4.153f, -256.051f);
        private static readonly Vector3[] _drainCorridor = [new(-136.248f,-4.985f,-259.659f), new(-134.193f,-4.985f,-263.844f),
            new(-132.503f,-4.966f,-271.900f), new(-136.566f,-4.884f,-285.058f), new(-145.502f,-4.712f,-287.379f),
            new(-159.706f,-5.080f,-287.777f), new(-164.411f,-5.143f,-287.922f), new(-168.908f,-4.013f,-293.141f),
            new(-169.034f,-4.013f,-302.639f), new(-169.101f,-4.013f,-312.249f), new(-169.083f,-4.013f,-317.102f)];

        // 断路接续有独立的网格采样预算，不与完整路径上的避障重试混用。
        private bool TryReconnect(BotOwner owner, Vector3 start, Vector3 target, Vector3[] partial, out Vector3[] corners)
        {
            corners = null;
            var distance = Vector3.Distance(start, target);
            if (distance < 3f)
            {
                return false;
            }

            if (!NavMesh.SamplePosition(start, out var origin, 0.4f, -1) || !NavMesh.SamplePosition(target, out var end, 0.4f, -1))
            {
                return RejectLeg("noMesh", 0, 1, start, target, null);
            }

            var state = owner.GetMcsBotPlayerData();
            if (owner.GetPlayer.Location == "laboratory" && state?.ProxyTargetId == SwitchData.Drain && state.LabDeadline == 0f
                && state.LabDevice != null && state.LabDevice.LabReady(state.LeadPlayer, false, out _) && Arrived(target, DrainFoot, 1.5f)
                && TrapAvoidanceMgr.Current is { } guard)
            {
                foreach (var anchor in _drainCorridor)
                {
                    if (TryVia(start, target, [anchor], out var leg) && Arrived(leg[^1], target, 0.1f) && NavGapDetector.PathLength(leg) <= 300f
                        && !guard.FirstBarrier(owner, start, leg, out _) && guard.ClearDetour(owner, leg, string.Empty))
                    {
                        corners = leg;
                        Trace(owner, "drainCorridor", start, target);
                        return true;
                    }
                }
            }
            var basement = owner.GetPlayer.Location == "Shoreline" && state?.LeadPlayer?.Side == EPlayerSide.Savage
                && state.EscortExit == "Adm Basement" && state.EscortStop == null && state.TargetPos == target
                && state.EscortZone is ExfilData admin && admin.MatchesGoal(state.EscortExit, new(-256.87f, -7.708f, -149.782f), target);
            if (distance >= 30f && (basement || owner.GetPlayer.Location == "RezervBase" && state?.D2Switch != null
                && state.ProxyTargetId == SwitchData.D2Button && Arrived(target, D2ButtonFloor, 0.5f)))
            {
                _recoveryQueries++;
                if (NavMesh.CalculatePath(target, start, -1, _detourPath) && _detourPath.status == NavMeshPathStatus.PathComplete
                    && TryForwardSplit(start, target, _detourPath.corners, out corners))
                {
                    Trace(owner, "forwardSplit", start, target);
                    return true;
                }
            }
            var road = basement ? BasementRoad(start) : Road(owner.GetPlayer.Location, start, target, false);
            if (owner.GetPlayer.Location == "Lighthouse" && state?.LeadPlayer?.Side == EPlayerSide.Savage && state.EscortExit == "Scav_Coastal_South"
                && state.TargetPos == target && state.EscortStop == null && state.EscortZone is ExfilData coast
                && coast.MatchesGoal(state.EscortExit, new(-281.30f, 11.86f, 420.80f), target))
            {
                road = CoastalRoad(start);
            }

            if (road != null && (owner.GetPlayer.Location == "Woods" && target.x < -500f && state?.EscortExit != "UN Roadblock"
                || owner.GetPlayer.Location == "bigmap" && (target.x > 300f
                    ? state?.EscortZone is not ExfilData gas || !gas.MatchesGoal("ex_customs_pmc_gasstation", new(309.5f, -2.18f, -174.32f), target)
                    : target.z < -300f ? state?.EscortZone is not ExfilData flare || !flare.MatchesGoal("ex_customs_pmc_flare", new(140.63226f, 3.75f, -322.8279f), target)
                    : state?.EscortZone is not TransitData bus || bus.BusTrigger("bigmap") == null)))
            {
                road = null;
            }

            if (road != null && TryVia(start, target, road, out corners) && (!basement || state.EscortZone.Inside(corners[^1])))
            {
                return true;
            }

            if (road != null && owner.GetPlayer.Location == "bigmap" && (target - new Vector3(20.944f, -0.578f, 139.606f)).sqrMagnitude <= 49f
                && CustomsRoad(start, true) is { } alternative && TryVia(start, target, alternative, out corners))
            {
                return true;
            }

            var at = origin.position;
            var joined = new List<Vector3>();
            var remaining = distance;
            for (var i = 0; i < 6 && partial.Length > 1; i++)
            {
                var frontier = partial[^1];
                var nextDistance = Vector3.Distance(frontier, end.position);
                if (remaining - nextDistance < 1.5f)
                {
                    RejectLeg("noProgress", i, 6, at, target, frontier);
                    break;
                }
                _recoveryQueries++;
                if (!TryLeg(at, frontier, out var leg))
                {
                    RejectLeg("frontier", i, 6, at, frontier, null);
                    break;
                }
                joined.AddRange(leg);
                at = leg[^1];
                remaining = nextDistance;
                _recoveryQueries++;
                if (!NavMesh.CalculatePath(at, end.position, -1, _detourPath))
                {
                    RejectLeg("splitInvalid", i, 6, at, target, null);
                    break;
                }
                partial = _detourPath.corners;
                if (_detourPath.status != NavMeshPathStatus.PathComplete || !Connected(partial, at, end.position))
                {
                    if (i == 5)
                    {
                        RejectLeg("splitBudget", i, 6, at, target, at);
                    }

                    continue;
                }
                joined.AddRange(partial);
                corners = joined.ToArray();
                if (ValidJoinedPath(start, target, ref corners))
                {
                    return true;
                }

                RejectLeg("joinedEndpointMismatch", i, 6, at, target, partial[^1]);
                break;
            }
            var covers = Singleton<IBotGame>.Instance?.BotsController?.CoversData;
            var cores = covers?.AICorePointsHolder?.CorePoints;
            if (cores is { Count: > 0 } && owner.StartCorePoint != null)
            {
                try
                {
                    _recoveryQueries++;
                    if (BotPathFinderCorePoints.CalculatePathFull(owner.StartCorePoint.ConnectionGroupId, start, target, covers, out var full)
                        == EPathCalcResult.PathComplete && full != null)
                    {
                        corners = full;
                        if (ValidJoinedPath(start, target, ref corners))
                        {
                            return true;
                        }
                    }
                }
                catch (System.Exception e)
                {
                    McsLogger.LogDebug(e.Message);
                }
            }
            if (distance < 30f)
            {
                return false;
            }
            // 反向查询只提供候选位置，所有实际路段仍按前进方向验证。
            _recoveryQueries++;
            if (NavMesh.CalculatePath(end.position, origin.position, -1, _detourPath))
            {
                var reverse = _detourPath.corners;
                if (reverse.Length > 1 && (TryVia(start, target, [reverse[^1]], out corners)
                    || TryVia(start, target, [reverse[reverse.Length / 2]], out corners)))
                {
                    return true;
                }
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
                        if (core == null || (core.Position - probe).sqrMagnitude >= best)
                        {
                            continue;
                        }

                        best = (core.Position - probe).sqrMagnitude;
                        anchor = core.Position;
                    }
                }
                if (NavMesh.SamplePosition(anchor, out var hit, 2f, -1) && TryVia(start, target, [hit.position], out corners))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ValidJoinedPath(Vector3 start, Vector3 end, ref Vector3[] corners)
        {
            if (!Connected(corners, start, end))
            {
                return false;
            }

            var compact = new List<Vector3> { corners[0] };
            for (var i = 1; i < corners.Length; i++)
            {
                if ((corners[i] - compact[^1]).sqrMagnitude > 0.000001f)
                {
                    compact.Add(corners[i]);
                }
            }

            corners = compact.ToArray();
            return corners.Length > 1 && NavGapDetector.PathLength(corners) >= Vector3.Distance(start, end) * 0.5f;
        }

        internal static void ApplyRoute(BotOwner owner, Vector3[] corners, Vector3 point, float reach = 0.22f)
        {
            if (corners == null || corners.Length == 0 || (owner.Position - corners[0]).sqrMagnitude > 0.25f)
            {
                return;
            }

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
                if (delta.sqrMagnitude < 0.000001f)
                {
                    continue;
                }

                var t = Mathf.Clamp01(Vector3.Dot(point - corners[i - 1], delta) / delta.sqrMagnitude);
                if ((corners[i - 1] + delta * t - point).sqrMagnitude < 0.0001f)
                {
                    if ((leg[^1] - point).sqrMagnitude > 0.000001f)
                    {
                        leg.Add(point);
                    }

                    if (leg.Count > 1)
                    {
                        owner.GoToByWay(leg.ToArray(), reach);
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
            if (valid)
            {
                _reuseDetourUntil = Time.time + 5f;
            }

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

        private static readonly int[] _slopeAngles = [60, -60, 50, -50, 70, -70, 40, -40];
        private int _gradeIntent = -1, _gradeProbe, _gradeFrame = -1;
        private Vector3 _gradeOrigin, _gradeTarget, _gradeEnd;
        internal bool CheckingSlope => _gradeProbe > 0 && Time.time <= _gradeUntil && _gradeFrame == Time.frameCount;
        private float _nextGrade, _gradeUntil, _gradeLength;

        internal static bool OnSegment(Vector3 from, Vector3 to, Vector3 point, float tolerance)
        {
            var delta = to - from;
            if (delta.sqrMagnitude < 0.000001f)
            {
                return false;
            }

            var fraction = Mathf.Clamp01(Vector3.Dot(point - from, delta) / delta.sqrMagnitude);
            return Arrived(point, from + delta * fraction, tolerance);
        }

        internal static bool OnRoute(Vector3[] road, Vector3 point)
        {
            for (var i = 1; i < road.Length; i++)
            {
                if (OnSegment(road[i - 1], road[i], point, 0.1f))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool GradeBudget(float remaining, float length, float error, float gain, float side) =>
            remaining >= 30f && !float.IsInfinity(remaining) && length >= 12f && length <= remaining + 40f
            && error is >= 0f and <= 0.1f && gain >= 2f && side >= 4f;

        // 每帧只查一个坡肩。仍然下发当前移动段，保留原来的指令、远端目标和区外等候逻辑。
        internal bool TrySlope(BotOwner owner, McsBotPlayerData state, Vector3 target, Vector3[] original, out Vector3[] result)
        {
            result = null;
            var now = Time.time;
            var at = owner.Position;
            if (original is not { Length: > 1 } || HasDetour || IsCrossing || state.TrainExit != null || state.EscortStop != null
                || state.ClearanceStop != null || state.IsTaskRunning || state.DoorDeadline > 0f || state.D2Deadline > 0f || state.LabDeadline > 0f
                || state.FastOpenDoor != null || owner.DoorOpener.Interacting || owner.GetPlayer.ExfiltrationPoint != null
                || !owner.GetPlayer.MovementContext.IsGrounded || TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            if (_gradeIntent != state.IntentVersion || !Arrived(_gradeOrigin, at, 0.45f) || !Arrived(_gradeTarget, target, 0.4f)
                || !Arrived(_gradeEnd, original[^1], 0.4f) || now > _gradeUntil)
            {
                _gradeProbe = 0;
            }

            if (_gradeProbe == 0 && now < _nextGrade)
            {
                return false;
            }

            var path = owner.Mover.ActualPathController?.CurPath;
            if (now - owner.Mover._lastTimePosChanged < 1f || path == null || path.CurIndex < 0
                || path.CurIndex >= path.Length || !Arrived(path.LastCorner(), target, 0.5f))
            {
                _gradeProbe = 0;
                return false;
            }
            if (_gradeProbe == 0)
            {
                _nextGrade = now + 0.5f;
                if (!OnRoute(original, target))
                {
                    return false;
                }

                var bends = new Vector3[1 + Mathf.Min(8, path.Length - path.CurIndex)];
                bends[0] = at;
                for (var j = 1; j < bends.Length; j++)
                {
                    bends[j] = path.GetPoint(path.CurIndex + j - 1);
                }

                if (!NavGapDetector.RisingBends(at, bends) || NavGapDetector.GroundEntry(owner, bends, 4f))
                {
                    return false;
                }

                _gradeLength = GetRemainingDistance(owner, original[^1]);
                if (_gradeLength < 30f || float.IsInfinity(_gradeLength))
                {
                    return false;
                }

                _gradeOrigin = at;
                _gradeTarget = target;
                _gradeEnd = original[^1];
                _gradeIntent = state.IntentVersion;
                _gradeUntil = now + 2f;
                _nextGrade = now + 8f;
            }
            if (_gradeFrame == Time.frameCount)
            {
                return false;
            }

            _gradeFrame = Time.frameCount;
            var probe = _gradeProbe++;
            if (_gradeProbe >= _slopeAngles.Length * 2)
            {
                _gradeProbe = 0;
            }

            var end = original[^1];
            var direction = Vector3.ProjectOnPlane(end - at, Vector3.up).normalized;
            var side = Vector3.Cross(Vector3.up, direction);
            var span = probe < _slopeAngles.Length ? 18f : 12f;
            var guess = at + (Quaternion.Euler(0f, _slopeAngles[probe % _slopeAngles.Length], 0f) * direction + Vector3.up * 0.22f) * span;
            if (!NavMesh.SamplePosition(guess, out var hit, 3f, -1) || !NavGapDetector.Supported(hit.position, out var floor)
                || !Arrived(hit.position, floor, 0.25f) || !NavGapDetector.CanStand(floor))
            {
                return false;
            }

            var anchor = hit.position;
            var separation = Mathf.Abs(Vector3.Dot(anchor - at, side));
            var gain = Vector3.Distance(at, end) - Vector3.Distance(anchor, end);
            if (gain < 2f || separation < 4f)
            {
                return false;
            }

            for (var pass = 0; pass < 2; pass++)
            {
                Vector3[] via = [anchor];
                if (pass == 1)
                {
                    var shoulder = at + side * (probe % 2 == 0 ? 1.5f : -1.5f);
                    if (!NavMesh.SamplePosition(shoulder, out var mesh, 0.45f, -1) || Mathf.Abs(mesh.position.y - at.y) > 0.32f
                        || !NavGapDetector.Corridor(at, mesh.position, 1.75f, owner))
                    {
                        continue;
                    }

                    via = [mesh.position, anchor];
                }
                if (!TryVia(at, end, via, out var route) || route.Length < 3 || NavGapDetector.RisingBends(at, route)
                    || !GradeBudget(_gradeLength, NavGapDetector.PathLength(route), Vector3.Distance(route[^1], end), gain, separation)
                    || !NavGapDetector.GroundEntry(owner, route, 3f) || traps.FirstBarrier(owner, at, route, out _)
                    || !traps.ClearDetour(owner, route, state.EscortExit ?? string.Empty))
                {
                    continue;
                }

                var join = System.Array.FindIndex(route, p => Arrived(p, anchor, 0.1f));
                if (join < 1 || ReturnsToBlockedPoint(at, route[join..]))
                {
                    continue;
                }

                var leg = TrimApproach(route, 15f);
                if (state.EscortZone?.Crosses(leg) == true || !traps.ClearDetour(owner, leg, string.Empty))
                {
                    continue;
                }

                result = leg;
                _gradeProbe = 0;
                state.WalkUntil = Mathf.Max(state.WalkUntil, now + 2f);
                Trace(owner, "gradeBypass", at, end, true);
                return true;
            }
            return false;
        }

        internal static bool LeafBudget(float length, float original, float error) => original > 0f && length > 0f
            && length <= original + 6f && error is >= 0f and <= 0.1f;

        internal bool TryOpenLeaf(BotOwner owner, McsBotPlayerData state, Vector3 target)
        {
            var now = Time.time;
            if (now < _nextLeafCheck || HasDetour || IsCrossing || state.TrainExit != null || state.DoorDeadline > 0f || state.LabDeadline > 0f
                || state.ClearanceStop != null || state.IsTaskRunning || state.FastOpenDoor != null || owner.DoorOpener.Interacting
                || TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            _nextLeafCheck = now + 0.15f;
            var at = owner.Position;
            if (_leafIntent != state.IntentVersion || (at - _leafOrigin).sqrMagnitude > 0.0225f || now - _leafSince > 2f)
            {
                _leafIntent = state.IntentVersion;
                _leafSince = now;
                _leafOrigin = at;
                return false;
            }
            var path = owner.Mover.ActualPathController?.CurPath;
            if (now - _leafSince < 0.35f || path == null || path.CurIndex < 0 || path.CurIndex >= path.Length
                || !Arrived(path.LastCorner(), target, 0.45f) || !owner.GetPlayer.MovementContext.IsGrounded
                || !NavGapDetector.OpenLeaf(at, path.CurrentCorner(), out var hit))
            {
                return false;
            }

            _nextLeafCheck = now + 1.5f;
            var normal = Vector3.ProjectOnPlane(hit.normal, Vector3.up).normalized;
            var tangent = Vector3.Cross(normal, Vector3.up);
            var center = hit.collider.bounds.center;
            center.y = at.y;
            var original = GetRemainingDistance(owner, target);
            if (float.IsInfinity(original))
            {
                return false;
            }

            var extent = hit.collider.bounds.extents;
            var span = Mathf.Abs(tangent.x) * extent.x + Mathf.Abs(tangent.z) * extent.z;
            for (var i = 0; i < 6; i++)
            {
                var edge = center + tangent * ((i < 2 ? 0.95f : i < 4 ? 1.25f : span + 0.6f) * (i % 2 == 0 ? 1f : -1f));
                var rejoin = edge - normal * 0.55f;
                if (i >= 4)
                {
                    var found = false;
                    for (var k = path.CurIndex; k < path.Length && k < path.CurIndex + 5; k++)
                    {
                        var next = Vector3.MoveTowards(center, path.GetPoint(k), 2.4f);
                        if (Vector3.Dot(center - next, normal) < 0.55f || Mathf.Abs(next.y - at.y) > 0.4f || (next - at).sqrMagnitude < 1.44f)
                        {
                            continue;
                        }

                        rejoin = next;
                        found = true;
                        break;
                    }
                    if (!found)
                    {
                        continue;
                    }
                }
                if (!TryVia(at, target, [edge + normal * 0.55f, edge - normal * 0.55f, rejoin], out var route)
                    || !LeafBudget(NavGapDetector.PathLength(route), original, Vector3.Distance(route[^1], target))
                    || traps.FirstBarrier(owner, at, route, out _) || !traps.ClearDetour(owner, route, string.Empty)
                    || state.EscortZone?.Crosses(route) == true)
                {
                    continue;
                }

                var clear = true;
                for (var j = 1; j < route.Length; j++)
                {
                    var from = route[j - 1];
                    var to = route[j];
                    if (j > 1 && Arrived(to, at, 0.4f) || hit.collider.Raycast(new Ray(from + Vector3.up, to - from), out _, Vector3.Distance(from, to))
                        || (from - center).sqrMagnitude < 6.25f && !NavGapDetector.Corridor(from, Vector3.MoveTowards(from, to, 3f), 1.75f, owner))
                    {
                        clear = false;
                        break;
                    }
                }
                if (!clear)
                {
                    continue;
                }

                state.WalkUntil = Mathf.Max(state.WalkUntil, now + 1.5f);
                ApplyRoute(owner, route, route[^1]);
                Trace(owner, "openLeaf", at, target, true);
                return true;
            }
            return false;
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
                    || TrapAvoidanceMgr.Blocked(start, hit.position, botOwner)
                    || !NavGapDetector.CanWalkToPoint(start, hit.position)
                    || !NavMesh.CalculatePath(hit.position, end.position, NavMesh.AllAreas, _detourPath)
                    || _detourPath.status != NavMeshPathStatus.PathComplete)
                {
                    continue;
                }
                var corners = _detourPath.corners;
                if (corners.Length < 2 || ReturnsToBlockedPoint(start, corners) || TrapAvoidanceMgr.Current?.ClearDetour(botOwner, [start, .. corners]) == false)
                {
                    continue;
                }
                var length = Vector3.Distance(start, hit.position) + NavGapDetector.PathLength(corners);
                if (length < minLength)
                {
                    point = hit.position;
                    minLength = length;
                    if (i < 0)
                    {
                        break;
                    }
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

        internal static readonly Vector3 D2LeverFloor = new(-117.476f, -14.514f, 22.376f);
        internal static readonly Vector3 D2ButtonFloor = new(-117.24f, -18.36f, 168.81f);

        private static readonly Vector3[] _d2Stairs = [new(-24.15f,-6.82f,1.67f), new(-26.11f,-6.88f,-6.13f),
            new(-35.24f,-6.86f,-16.24f), new(-55.47f,-6.95f,-30.44f), new(-59.84f,-9.83f,-35.22f)];
        private static readonly Vector3[] _d2Aisle = [new(-51.48f, -6.68f, 6.10f), new(-36.22f, -6.66f, 7.13f), .. _d2Stairs];
        private static readonly Vector3[] _d2Track = [new(13.2f,-6.87f,-138.96f), new(-12.52f,-5.05f,-117.01f),
            new(-24.87f,-5.36f,-93.09f), new(-33.63f,-6.67f,-73.1f), new(-30.62f,-6.95f,-52.17f),
            new(-27.64f,-6.95f,-31.04f), new(-26.62f,-6.92f,-23.73f), .. _d2Stairs];

        internal static Vector3[] D2Local(Vector3 at)
        {
            if (at.x is >= -55f and <= -47f && at.y is >= -7f and <= -6f && at.z is >= 3f and <= 16f)
            {
                return at.x > _d2Aisle[0].x ? _d2Aisle[1..] : _d2Aisle;
            }

            return Vector3.Distance(at, new(-28.53f, -6.94f, -20.43f)) < 1.4f ? [new(-26.83f, -6.92f, -22.61f), .. _d2Stairs] : null;
        }

        internal static Vector3[][] D2Rail(Vector3 at)
        {
            if (at.y is >= -8f and <= -4f && at.z is >= -200f and <= -90f)
            {
                List<Vector3[]> roads = [_d2Track, _d2Track[1..], _d2Track[2..], _d2Track[3..],
                    [new(62.5f,-6.88f,-149.8f), .. _d2Track], [new(69.87f,-6.7f,-151.73f), .. _d2Track]];
                roads.RemoveAll(r => (at - r[0]).sqrMagnitude >= 130f * 130f);
                roads.Sort((a, b) => (at - a[0]).sqrMagnitude.CompareTo((at - b[0]).sqrMagnitude));
                return roads.ToArray();
            }
            if (at.y is < -8f or > -2f || Vector3.Distance(at, new(45.53f, -4.53f, -214.25f)) >= 24f)
            {
                return [];
            }

            return [[new(52.65f,-1.81f,-208.43f),new(68.37f,-3.03f,-195.62f),new(87.85f,-6.85f,-164.59f),new(62.5f,-6.88f,-149.8f),.. _d2Track],
                [new(28.25f,-0.62f,-189.6f),new(24.1f,-2.9f,-155.42f),new(23.9f,-6.27f,-149.37f),.. _d2Track]];
        }


        internal static bool D2Corner(Vector3 start, Vector3[] path)
        {
            if (start.x is < -98.65f or > -92f || start.y is < -15.6f or > -14.8f || start.z is < 2f or > 7.6f)
            {
                return false;
            }

            for (var i = 1; i < path.Length; i++)
            {
                if (Arrived(path[i], new(-98.9f, -15.264f, 7.30f), 0.5f))
                {
                    return true;
                }
            }

            return false;
        }

        internal static Vector3[] D2Road(bool turn, bool alternate)
        {
            if (turn)
            {
                return alternate
                ? [new(-98.88f, -15.24f, 6.26f), new(-100.94f, -15.20f, 6.67f), new(-99.19f, -15.19f, 8.53f)]
                : [new(-100.94f, -15.20f, 6.67f), new(-99.19f, -15.19f, 8.53f), new(-102.34f, -14.53f, 13.73f)];
            }

            var rail = RailRoad(19, 2);
            Vector3[] via = [rail[2], rail[1], rail[0], new(-59.84f, -9.83f, -35.22f)];
            return alternate ? [new(61.10f, -6.94f, -79.22f), .. via] : via;
        }

        internal const string PowerSwitchId = "autoId_00632_EXFIL";
        internal static readonly Vector3 PowerSwitch = new(-60.883f, -6.822f, 77.927f);
        internal static bool InPowerRoom(Vector3 p) => p.x is >= -63.6f and <= -60f && p.y is >= -7.3f and <= -6.4f
            && p.z is >= 75.85f and <= 78.8f;

        private static ExfiltrationPoint CabinTarget(McsBotPlayerData state, Vector3 target)
        {
            if (state == null || state.Player.Location != "laboratory" || state.EscortStop != null || state.ClearanceStop != null)
            {
                return null;
            }

            if (state.TargetPos == target)
            {
                if (ExfilData.LiftName(state.EscortExit) && state.EscortZone is ExfilData escort)
                {
                    return escort.ExfiltrationPoint;
                }

                if (SwitchData.FloorButton(state.ProxyTargetId) && state.HasIntent(Intents.ShouldInteractionProxyAction))
                {
                    return MgrAccessor.Get<SwitchDataMgr>()?.FindSwitch(state.ProxyTargetId)?.Switch?.ExfiltrationPoint;
                }
            }
            var lift = state.LeadPlayer?.ExfiltrationPoint;
            return lift != null && ExfilData.LiftName(lift.Settings?.Name) && lift.GetData().Inside(target) && ExfilData.FollowCabin(state, lift) ? lift : null;
        }

        private static bool TryCabin(BotOwner owner, Vector3 start, Vector3 target, out NavGapInfo plan)
        {
            plan = null;
            var state = owner.GetMcsBotPlayerData();
            if (state == null || TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            var current = owner.GetPlayer.ExfiltrationPoint;
            var leaving = current != null && ExfilData.LiftName(current.Settings?.Name) && !current.GetData().Inside(target);
            var exit = leaving ? current : CabinTarget(state, target);
            if (exit == null || !SwitchData.Called(exit) || exit.GetComponent<BoxCollider>() is not { enabled: true, isTrigger: true } box
                || !box.gameObject.activeInHierarchy || !ExfilData.CabinSill(exit.Settings.Name, box.bounds.center, out var outside, out var inside)
                || !ExfilData.FloorInBox(box, inside, out var cabin) || !Arrived(cabin, inside, 0.3f)
                || !NavMesh.SamplePosition(outside, out var mesh, 0.25f, -1) || !NavGapDetector.Supported(mesh.position, out var landing)
                || !Arrived(landing, outside, 0.3f) || exit.GetData().Inside(landing) || !NavGapDetector.CanStand(landing))
            {
                return false;
            }

            if (leaving)
            {
                if (!ExfilData.InCabin(owner.GetPlayer, exit, box) || !TriggerData.ClearLeg(owner, landing, target, state.EscortExit ?? string.Empty, float.PositiveInfinity))
                {
                    return false;
                }
            }
            else if (!Arrived(cabin, target, 0.35f) || exit.GetData().Inside(start) || !ExfilData.MayBoard(state, exit))
            {
                return false;
            }

            var near = leaving ? cabin : landing;
            var far = leaving ? landing : cabin;
            Vector3[] approach = [start];
            if (!Arrived(start, near, 0.28f) && (!TryLeg(start, near, out approach) || !Arrived(approach[^1], near, 0.15f)
                || NavGapDetector.PathLength(approach) > 4.8f || !leaving && exit.GetData().Crosses(approach)))
            {
                return false;
            }

            Vector3[] way = [.. approach, far];
            if (NavGapDetector.PathLength(way) > 6f || !NavGapDetector.BridgeSpan(near, far) || Mathf.Abs(near.y - far.y) > 0.35f
                || traps.FirstBarrier(owner, start, way, out _) || !traps.ClearDetour(owner, way, exit.Settings.Name))
            {
                return false;
            }

            var standing = NavGapDetector.Corridor(near, far, 1.75f, owner);
            if (!standing && !NavGapDetector.Corridor(near, far, 1.25f, owner))
            {
                return false;
            }

            plan = new NavGapInfo
            {
                Cabin = exit,
                LeavingCabin = leaving,
                IntentVersion = state.IntentVersion,
                Trigger = box,
                NearPoint = near,
                FarPoint = far,
                Way = way,
                Type = standing ? ENavGapType.Bridge : ENavGapType.Crouch
            };
            return true;
        }

        // 末路的上下入口有独立绕行约束，必须在普通路线和历史路线汇合后复核最终路径。
        private bool ForestRoute(BotOwner owner, TransitData data, Vector3 start, Vector3 target, ref Vector3[] path)
        {
            if (data.SurveyBox(owner.GetPlayer.Location) is not { } box || !data.Inside(target)
                || TrapAvoidanceMgr.Current is not { } guard)
            {
                return false;
            }

            var lower = data.IsLowerEntrance;
            var obstacle = lower ? new Vector3(-265.52f, 26.58f, -408.47f) : new Vector3(-497.07f, 7.7f, 125.44f);
            bool Near(Vector3 p) => (p - obstacle).sqrMagnitude < 4f;
            if (!Near(start) && !System.Array.Exists(path, Near))
            {
                return true;
            }
            // T458：上层岩石和下层入口相隔约 19 米。只接受连续网格绕行，禁止向下直投。
            var limit = NavGapDetector.PathLength(path) + (lower ? 65f : 80f);
            foreach (var offset in lower ? new[] { -259f, -256f, -252f, -248f, -244f } : new[] { 1f, -1f, 2f, -2f })
            {
                Vector3 approach = lower ? new(-261.94f, 26.83f, -406.18f) : obstacle + new Vector3(6f * offset, -1f, 5f);
                Vector3 departure = lower ? new(offset, 28f, -414f) : obstacle + new Vector3(7f * offset, 0f, -6f);
                if (!NavMesh.SamplePosition(approach, out var first, lower ? 0.4f : 3f, -1) || !NavMesh.SamplePosition(departure, out var second, lower ? 6f : 4f, -1)
                    || !TryVia(start, target, [first.position, second.position], out var via) || NavGapDetector.PathLength(via) > limit
                    || !data.Inside(via[^1]) || !TriggerData.BodyContact(owner.GetPlayer, box, via[^1])
                    || guard.FirstBarrier(owner, start, via, out _) || !guard.ClearDetour(owner, via, string.Empty))
                {
                    continue;
                }

                var left = System.Array.FindIndex(via, p => !Near(p));
                if (left < 0 || System.Array.FindIndex(via, left, Near) >= 0)
                {
                    continue;
                }

                path = via;
                _detours++;
                return true;
            }
            return false;
        }

        internal static bool BasementReturn(string map, Vector3 start, Vector3 target) => map == "Shoreline"
            && Arrived(start, new(-264.52f, -8.29f, -150.08f), 3f) && start.x > -266.1f
            && Vector3.Distance(target, start) > 6f && (target.y > -7.5f || target.x < -267f);

        internal static BoxCollider OutskirtsBox(BotOwner owner)
        {
            var state = owner.GetMcsBotPlayerData();
            return owner.GetPlayer.Location == "Woods" && state?.EscortZone is ExfilData exit && state.EscortExit == "Outskirts"
                && state.HasIntent(Intents.ShouldEscort) && state.EscortStop == null && state.TargetPos is Vector3 target
                && exit.MatchesGoal("Outskirts", new(349.036f, -9.149f, 358.58f), target)
                ? exit.ExfiltrationPoint.GetComponent<BoxCollider>() : null;
        }

        private bool TryThreshold(BotOwner owner, string map, Vector3 start, Vector3 target, out NavGapInfo gap)
        {
            gap = null;
            var woods = map == "Woods" && Arrived(start, new(447.86f, -14.18f, 61.45f), 2f)
                && owner.GetMcsBotPlayerData()?.TargetPos == target;
            if ((woods || BasementReturn(map, start, target)) && owner.GetPlayer.ExfiltrationPoint == null
                && owner.GetPlayer.MovementContext.IsGrounded && owner.GetMcsBotPlayerData() is { } state
                && state.EscortExit != "Adm Basement" && state.TrainExit == null && state.ProxyDoor == null && !state.IsTaskRunning
                && TrapAvoidanceMgr.Current is { } guard && (woods ? OutskirtsBox(owner) : guard.BasementBox()) is { } referenceBox)
            {
                // 森林仅按 T458 反向退回已打开的门口；不依赖 ZB-014 开放，也不申请开锁。
                Vector3[] landings = woods ? [new(447.55f, -14.18f, 66.90f), new(447.42f, -14.05f, 66.79f), new(447.4f, -14.18f, 67.6f)]
                    : [new(-266.19f, -8.23f, -150.93f), new(-265.88f, -7.82f, -151.98f), new(-265.87f, -7.35f, -152.78f)];
                foreach (var foot in landings)
                {
                    if (!NavMesh.SamplePosition(foot, out var mesh, 0.38f, -1) || !Arrived(mesh.position, foot, 0.38f))
                    {
                        continue;
                    }

                    var landing = mesh.position;
                    if ((landing - start).sqrMagnitude < 0.49f || Vector3.Distance(landing, referenceBox.ClosestPoint(landing)) <= 1f
                        || woods && (guard.FirstBarrier(owner, start, [start, landing], out _) || !TryLeg(landing, target, out var tailRoad)
                            || !state.EscortZone.Inside(tailRoad[^1]) || guard.FirstBarrier(owner, landing, tailRoad, out _))
                        || !NavGapDetector.CanStand(landing) || !NavGapDetector.Corridor(start, landing, 1.75f, owner)
                        || !NavGapDetector.Corridor(landing, start, 1.75f, owner) || !guard.ClearDetour(owner, [start, landing], string.Empty)
                        || !TriggerData.ClearLeg(owner, landing, target, state.EscortExit ?? string.Empty, Vector3.Distance(landing, target) * 2f + 120f))
                    {
                        continue;
                    }

                    gap = new NavGapInfo
                    {
                        NearPoint = start,
                        FarPoint = landing,
                        Way = [start, landing],
                        Type = ENavGapType.Bridge,
                        ReturnReference = referenceBox,
                        IntentVersion = state.IntentVersion
                    };
                    return true;
                }
                return false;
            }
            if (map == "Labyrinth" && Mathf.Abs(start.z - 67.5f) < 6f && Mathf.Abs(start.y - 0.08f) < 0.55f)
            {
                var a = new Vector3(23.5f, 0.08f, 67.5f);
                var b = new Vector3(27.32f, 0.08f, 67.5f);
                if (start.x > 26f && target.x < 24.5f)
                {
                    (a, b) = (b, a);
                }

                if ((start - a).sqrMagnitude > 49f || (target - b).sqrMagnitude > 36f || Vector3.Dot(target - a, b - a) < 10f
                    || !NavGapDetector.Corridor(a, b, 0.7f, owner) || !NavGapDetector.CanStand(b)
                    || !Arrived(start, a, 0.32f) && !TryLeg(start, a, out _)
                    || !Arrived(b, target, 0.45f) && !TryLeg(b, target, out _))
                {
                    return false;
                }

                gap = new NavGapInfo { NearPoint = a, FarPoint = b, Way = [start, b], Type = ENavGapType.Crawl };
                return true;
            }
            if (map != "RezervBase")
            {
                return false;
            }

            var inside = new Vector3(-63.30f, -6.864f, 75.90f);
            var leaving = InPowerRoom(start);
            if (leaving == InPowerRoom(target) || (start - inside).sqrMagnitude > 144f)
            {
                return false;
            }

            var near = leaving ? inside : ReserveRoutes.PowerEntrance;
            var far = leaving ? new Vector3(-62.445f, -7.048f, 74.332f) : inside;
            if (!NavMesh.SamplePosition(near, out var aMesh, 0.35f, -1) || !NavMesh.SamplePosition(far, out var bMesh, 0.35f, -1)
                || !NavGapDetector.Supported(aMesh.position, out near) || !NavGapDetector.Supported(bMesh.position, out far)
                || !NavGapDetector.BridgeSpan(near, far) || NavGapExecutor.IsVaultBlacklisted(near)
                || !NavGapDetector.CanStand(far) || !NavGapDetector.Corridor(near, far, 1.25f, owner))
            {
                return false;
            }

            Vector3[] first = [start];
            if (!Arrived(start, near, 0.28f) && (!TryLeg(start, near, out first)
                || !TriggerData.ClearLeg(owner, start, near, string.Empty, 18f)))
            {
                return false;
            }

            if (!leaving && !TriggerData.ClearLeg(owner, far, target, string.Empty, 8f))
            {
                return false;
            }

            if (leaving && !Arrived(far, target, 0.4f))
            {
                if (TrapAvoidanceMgr.Current is not { } traps)
                {
                    return false;
                }

                var allowed = owner.GetMcsBotPlayerData()?.EscortExit ?? string.Empty;
                bool Clear(Vector3[] route) => !traps.FirstBarrier(owner, far, route, out _) && traps.ClearDetour(owner, route, allowed);
                if ((!TryLeg(far, target, out var tail) || !Clear(tail))
                    && (allowed != "EXFIL_Bunker" || Road(map, far, target, false) is not { } via
                        || !TryVia(far, target, via, out tail) || !Clear(tail)))
                {
                    return false;
                }
            }
            gap = new NavGapInfo { NearPoint = near, FarPoint = far, Way = [.. first, far], Type = ENavGapType.Crouch };
            return true;
        }

        internal static bool SewerReturn(string map, Vector3 start, Vector3 target) => map == "factory4_day"
            && start.x is >= -28.5f and <= -25.5f && start.y is >= -5.25f and <= -4.1f && start.z is >= -46f and < -24.55f
            && (target.x > -24f || target.z > -23f);

        private static bool TryTransit(BotOwner owner, string map, Vector3 start, Vector3 target, out NavGapInfo gap)
        {
            gap = null;
            var descent = map == "Shoreline" && start.y > -8.95f && (target - new Vector3(-195.13f, -9.83f, -82.93f)).sqrMagnitude < 36f;
            var sewer = map == "factory4_day" && (target - new Vector3(-27.01f, -3.085f, -42.75f)).sqrMagnitude < 25f;
            var returning = SewerReturn(map, start, target);
            if (!descent && !sewer && !returning)
            {
                return false;
            }

            var state = owner.GetMcsBotPlayerData();
            if (state == null)
            {
                return false;
            }

            var door = MgrAccessor.Get<DoorDataMgr>()?.FindDoor(descent ? "door_Shoreline_Sanatorium_indoor_00289" : "door_Factory_Rework_Basement_00000")?.Door;
            if (door == null || !door.isActiveAndEnabled || door.TryCast<KeycardDoor>() != null || door.DoorState != EDoorState.Open
                || descent && door.KeyId != "679b9716597ba2ed120c3d3f")
            {
                return false;
            }

            foreach (var data in GameLoop.Instance.GetDatas<TransitData, TransitDataMgr>())
            {
                if (data.SurveyName != (descent ? "SHO_TRANSIT_43" : "FAC_TRANSIT_14")
                    || data.SurveyBox(map, returning) is not { } box)
                {
                    continue;
                }

                if (!returning && (state.EscortZone != null && state.EscortZone != data || sewer && !data.Touching(state.LeadPlayer)))
                {
                    return false;
                }

                var expected = descent ? new Vector3(-195.13f, -9.83f, -82.93f) : new Vector3(-27.01f, -3.085f, -42.75f);
                if ((box.bounds.center - expected).sqrMagnitude > 0.25f)
                {
                    return false;
                }

                if (returning)
                {
                    var bend = new Vector3(-26.6f, -4.7f, -24.2f);
                    var ramp = new Vector3(-21.91f, -3.56f, -24.14f);
                    if (!NavGapDetector.Supported(ramp, out _) || !NavGapDetector.CanStand(ramp) || TrapAvoidanceMgr.Current == null
                        || TrapAvoidanceMgr.Blocked(start, bend, owner) || TrapAvoidanceMgr.Blocked(bend, ramp, owner)
                        || !TriggerData.ClearLeg(owner, ramp, target, owner.GetMcsBotPlayerData()?.EscortExit ?? string.Empty, float.PositiveInfinity))
                    {
                        return false;
                    }

                    gap = new NavGapInfo
                    {
                        Passage = ENavPassage.SewerReturn,
                        IntentVersion = state.IntentVersion,
                        Type = ENavGapType.Bridge,
                        NearPoint = start,
                        FarPoint = ramp,
                        Steps = [bend, ramp],
                        Transit = data,
                        Door = door,
                        Trigger = box,
                        Way = [start, bend, ramp]
                    };
                    return true;
                }
                Vector3[] steps = descent ? [new(-194.75f, -6.99f, -78.71f), new(-194.9f, -7.01f, -77.58f), new(-194.5f, -7.03f, -76.33f),
                    new(-195.37f, -7.69f, -76.85f), new(-195.98f, -9.29f, -76.34f)] : [new(-26.1f, -4.63f, -24.14f), box.bounds.center];
                var near = descent ? new Vector3(-196.3f, -6.93f, -79.14f) : new Vector3(-21.91f, -3.56f, -24.14f);
                var resume = descent && (start - steps[3]).sqrMagnitude < 0.6f && start.y < -7.5f;
                if (resume || sewer && !descent && start.x is >= -28.5f and <= -25.6f && start.y is >= -5.25f and <= -4.1f
                    && start.z is >= -46f and <= -24.1f)
                {
                    near = start;
                }

                Vector3[] first = [start];
                if (!NavGapDetector.Supported(near, out _) || !Arrived(start, near, 0.32f) && !TryLeg(start, near, out first)
                    || TrapAvoidanceMgr.Current != null && !TrapAvoidanceMgr.Current.TryRoute(owner, start, ref first))
                {
                    return false;
                }

                if (descent && (!NavGapDetector.Supported(steps[^1], out _) || !TryLeg(steps[^1], target, out _)))
                {
                    return false;
                }

                gap = new NavGapInfo
                {
                    Passage = descent ? ENavPassage.Descent : ENavPassage.Sewer,
                    IntentVersion = state.IntentVersion,
                    Type = descent ? ENavGapType.StepDown : ENavGapType.Bridge,
                    NearPoint = near,
                    FarPoint = steps[^1],
                    Steps = steps,
                    Transit = data,
                    Door = door,
                    Trigger = box,
                    Way = [.. first, steps[^1]]
                };
                return true;
            }
            return false;
        }

        internal static bool NearWindow(Vector3 start) => start.z < 44f && start.y is > 0.65f and < 1.9f
            && (start - new Vector3(14.5f, 1.25f, 42.5f)).sqrMagnitude < 144f;

        internal static bool OfficeTarget(string map, Vector3 start, Vector3 target) => map == "factory4_day"
            && !NavGapDetector.Inside(ENavPassage.Office, start) && !NavGapDetector.Beyond(ENavPassage.OfficeEntry, start)
            && (NavGapDetector.Inside(ENavPassage.Office, target) || (target - new Vector3(23.764f, 1.362f, 68.938f)).sqrMagnitude < 4f);

        internal static bool LeaveOffice(string map, Vector3 start, Vector3 target) => map == "factory4_day"
            && NavGapDetector.Inside(ENavPassage.Office, start) && start.y < 2f && !NavGapDetector.Inside(ENavPassage.Office, target)
            && (target - new Vector3(23.764f, 1.362f, 68.938f)).sqrMagnitude >= 9f;

        private bool TrySpawnExit(BotOwner owner, Vector3 target, out NavGapInfo gap)
        {
            gap = null;
            var start = owner.Position;
            var map = owner.GetPlayer.Location;
            var state = owner.GetMcsBotPlayerData();
            var activation = state?.ActivationPosition ?? start;
            if (!_spawn.HasValue || _activation != activation)
            {
                _activation = activation;
                _spawnAttempts = 0;
                _spawn = NavGapDetector.SpawnAt(map, activation);
                var lead = state?.McsAILeadPlayer;
                if (_spawn == ENavPassage.None && lead != null && (lead.SpawnPosition - activation).sqrMagnitude <= 36f)
                {
                    _spawn = NavGapDetector.SpawnAt(map, lead.SpawnPosition);
                }

                if (!NavGapDetector.Inside(_spawn.Value, activation))
                {
                    _spawn = ENavPassage.None;
                }
            }
            if (_spawn != ENavPassage.None && !NavGapDetector.Inside(_spawn.Value, start))
            {
                _spawn = ENavPassage.None;
            }

            if (_spawn != ENavPassage.None && _spawnAttempts < 4 && !NavGapDetector.Inside(_spawn.Value, target)
                && (_spawn != ENavPassage.Office || map != "factory4_day" || start.y >= 2f
                    || state?.EscortExit != "Gate_o" && LeaveOffice(map, start, target)))
            {
                var site = _spawn.Value;
                if (site == ENavPassage.Office && _executor.FailedOffice)
                {
                    site = ENavPassage.Crate;
                }

                if (NavGapDetector.TryExit(owner, site, start, target, out gap)
                    || site == ENavPassage.Office && NavGapDetector.TryExit(owner, ENavPassage.Crate, start, target, out gap))
                {
                    _spawnAttempts++;
                    return true;
                }
            }
            if (_spawn == ENavPassage.None && LeaveOffice(map, start, target) && state?.EscortExit != "Gate_o"
                && state?.EscortZone is not TransitData { TransitPoint.parameters.name: "FAC_TRANSIT_12" } && TrapAvoidanceMgr.Current is { } traps
                && NavGapDetector.TryExit(owner, ENavPassage.Office, start, target, out var window)
                && !traps.FirstBarrier(owner, start, window.Way, out _) && traps.ClearDetour(owner, window.Way, string.Empty)
                && TriggerData.ClearLeg(owner, window.FarPoint, target, state?.EscortExit ?? string.Empty, float.PositiveInfinity))
            {
                gap = window;
                return true;
            }
            return NearWindow(start) && OfficeTarget(map, start, target)
                && NavGapDetector.TryExit(owner, ENavPassage.OfficeEntry, start, target, out gap);
        }

        internal static Vector3[] TrimApproach(Vector3[] route, float limit)
        {
            var result = new List<Vector3> { route[0] };
            for (var i = 1; i < route.Length && limit > 0f; i++)
            {
                var delta = route[i] - route[i - 1];
                var length = delta.magnitude;
                if (length < 0.001f)
                {
                    continue;
                }

                result.Add(length > limit ? route[i - 1] + delta * (limit / length) : route[i]);
                limit -= length;
            }
            return result.ToArray();
        }

        private float _nextBusProbe;

        private bool TryBus(BotOwner owner, McsBotPlayerData state, TransitData bus, BoxCollider box, out Vector3[] corners)
        {
            corners = null;
            if (Time.time < _nextBusProbe || CoolingDown || IsCrossing)
            {
                return false;
            }

            var start = owner.Position;
            _routeFailure = null;
            _recoveryQueries = 0;
            var openings = 0;
            var edges = 0;
            string first = null;
            var shoulders = 0;
            for (var probe = 0; probe < TransitData.ShoulderCount + 68 && openings < 3; probe++)
            {
                if (shoulders >= 4 && probe < TransitData.ShoulderCount)
                {
                    probe = TransitData.ShoulderCount;
                }

                var shoulder = probe < TransitData.ShoulderCount;
                RaycastHit face = default;
                Vector3 edge, floor;
                if (shoulder)
                {
                    if (!TransitData.Shoulder(owner, box, probe, out edge, out floor))
                    {
                        continue;
                    }

                    shoulders++;
                }
                else if (!bus.BusEntrance(owner, box, probe - TransitData.ShoulderCount, out edge, out floor, out face, out var issue))
                {
                    if (issue is not ("floor" or "edge"))
                    {
                        edges++;
                        first ??= issue;
                    }
                    continue;
                }
                if (!shoulder)
                {
                    openings++;
                }

                Vector3[] approach = [start];
                if (!Arrived(start, edge, 0.3f) && !TryLeg(start, edge, out approach)
                    && (!TryVia(start, edge, CustomsRoad(start, false), out approach)
                        && (CustomsRoad(start, true) is not { } alternate || !TryVia(start, edge, alternate, out approach))))
                {
                    continue;
                }

                if (shoulder && !TransitData.ShoulderWalk(owner, box, approach[^1], floor))
                {
                    continue;
                }

                if (shoulder)
                {
                    edge = approach[^1];
                }

                if (bus.Crosses(approach) || TrapAvoidanceMgr.Current is not { } traps
                    || approach.Length > 1 && (!traps.ClearDetour(owner, approach, string.Empty) || traps.FirstBarrier(owner, start, approach, out _))
                    || !traps.ClearDetour(owner, [edge, floor], string.Empty))
                {
                    continue;
                }

                var remaining = NavGapDetector.PathLength(approach);
                if (remaining > 8f)
                {
                    if (!bus.ReadyToFollow(state))
                    {
                        var prefix = TrimApproach(approach, Mathf.Min(15f, remaining - 3f));
                        var stop = prefix[^1];
                        if (!bus.Outside(stop, 2f))
                        {
                            continue;
                        }

                        state.EscortStop = stop;
                        state.RetryEscortStop = false;
                        state.NextEscortReview = Time.time + 1f;
                        corners = prefix;
                        return true;
                    }
                    corners = approach;
                    return true;
                }
                if (!bus.ReadyToFollow(state))
                {
                    if (!bus.Outside(start, 2f) || TrapAvoidanceMgr.Blocked(start, start, owner))
                    {
                        continue;
                    }

                    state.EscortStop = start;
                    state.RetryEscortStop = true;
                    state.NextEscortReview = Time.time + 2f;
                    corners = [start];
                    return true;
                }
                _gapTarget = floor;
                state.TargetPos = floor;
                _gap = new NavGapInfo
                {
                    Trigger = box,
                    Shoulder = shoulder,
                    NearPoint = edge,
                    FarPoint = floor,
                    Way = [.. approach, floor],
                    Type = face.collider == null ? ENavGapType.Bridge : ENavGapType.StepUp,
                    Obstacle = face.collider,
                    ObstacleFace = face.collider == null ? null : face.point
                };
                corners = _gap.Way;
                _executor.Begin(_gap, owner);
                CrossingSince = Time.time;
                return true;
            }
            _nextBusProbe = Time.time + 0.75f;
            _routeFailure = $"bus shoulders={shoulders} edges={edges} openings={openings} first={first} {_routeFailure}";
            Trace(owner, "busRejected", start, box.bounds.center, true);
            return false;
        }

        internal bool BeginTrain(BotOwner owner, McsBotPlayerData state, NavGapInfo plan)
        {
            if (IsCrossing || HasDetour || state.BoardingTrain || state.TrainExit != plan.Train || !ExfilData.TrainValid(plan))
            {
                return false;
            }

            state.TrainPlan = _gap = plan;
            state.TargetPos = _gapTarget = plan.FarPoint;
            state.TrainWaitUntil = Time.time + 60f;
            _executor.Begin(plan, owner);
            CrossingSince = Time.time;
            return true;
        }

        internal bool TryPanelGap(BotOwner owner, Vector3 target, NavMeshPath path)
        {
            if (CoolingDown || IsCrossing || HasDetour || owner.GetPlayer.Location != "RezervBase" || !Arrived(target, D2ButtonFloor, 0.5f)
                || path.status != NavMeshPathStatus.PathPartial || path.corners is not { Length: > 0 } partial
                || partial[^1].y >= -9f || (partial[^1] - owner.Position).sqrMagnitude > 144f
                || !NavMesh.CalculatePath(target, owner.Position, -1, _detourPath) || _detourPath.status != NavMeshPathStatus.PathPartial
                || _detourPath.corners is not { Length: > 0 } reverse || reverse[^1].y >= -9f
                || !NavGapDetector.TryPassage(owner, owner.Position, partial[^1], reverse[^1], target, out var gap)
                || TrapAvoidanceMgr.Current is not { } traps || traps.FirstBarrier(owner, owner.Position, gap.Way, out _)
                || !traps.ClearDetour(owner, gap.Way, string.Empty) || !TriggerData.ClearLeg(owner, gap.FarPoint, target, string.Empty, float.PositiveInfinity))
            {
                return false;
            }

            _gapTarget = target;
            _gap = gap;
            _executor.Begin(gap, owner);
            CrossingSince = Time.time;
            return true;
        }

        internal static int SignalJoin(Vector3[] road, Vector3 at, out Vector3 join)
        {
            var nearest = 1.6f;
            var index = -1;
            join = default;
            for (var i = 1; i < road.Length; i++)
            {
                var leg = road[i] - road[i - 1];
                if (leg.sqrMagnitude < 0.01f)
                {
                    continue;
                }

                var p = Vector3.Lerp(road[i - 1], road[i], Vector3.Dot(at - road[i - 1], leg) / leg.sqrMagnitude);
                var distance = Vector3.Distance(at, p);
                if (distance >= nearest || Mathf.Abs(at.y - p.y) > 0.45f)
                {
                    continue;
                }

                nearest = distance;
                join = p;
                index = i;
            }
            return index;
        }

        internal bool GroundEntry(BotOwner owner, ExfilData exit, Vector3 start, out Vector3[] route)
        {
            route = null;
            var map = owner.GetPlayer.Location;
            var name = exit.ExfiltrationPoint?.Settings?.Name;
            var state = owner.GetMcsBotPlayerData();
            if (GroundRoad(map, name) is not { } road || TrapAvoidanceMgr.Current is not { } trapAvoidanceMgr
                || state?.EscortZone != exit || state.EscortExit != name || !state.HasIntent(Intents.ShouldEscort)
                || state.IsTaskRunning || IsCrossing || HasDetour || CoolingDown || !owner.GetPlayer.MovementContext.IsGrounded
                || !exit.TryGroundFloor(owner, out _) || SignalJoin(road, start, out _) >= 0)
            {
                return false;
            }

            if (!TryRejoin(owner, start, road[0], state, out route, entry: true))
            {
                if (!TryLeg(start, road[0], out route))
                {
                    return false;
                }

                if (!Arrived(route[^1], road[0], 0.35f) || exit.Crosses(route) || trapAvoidanceMgr.FirstBarrier(owner, start, route, out _)
                    || !trapAvoidanceMgr.ClearDetour(owner, route, string.Empty))
                {
                    return false;
                }
            }
            _groundEntry = route;
            _groundIntent = state.IntentVersion;
            return true;
        }

        // 网格断开时才切到实走地面段；它有自己的角色放行和逐段执行生命周期。
        private bool TryGroundExit(BotOwner owner, Vector3 start, Vector3 target, out Vector3[] route)
        {
            route = null;
            var state = owner.GetMcsBotPlayerData();
            var map = owner.GetPlayer.Location;
            if (state?.TargetPos != target || state.EscortZone is not ExfilData exit || state.EscortStop != null || state.ClearanceStop != null
                || IsCrossing || CoolingDown || HasDetour || GroundRoad(map, state.EscortExit) is not { } road
                || !exit.TryGroundFloor(owner, out var floor) || !Arrived(floor, target, 0.36f) || !state.HasIntent(Intents.ShouldEscort)
                || !owner.GetPlayer.MovementContext.IsGrounded || TrapAvoidanceMgr.Current is not { } trapAvoidanceMgr
                || TrapAvoidanceMgr.FlareExit(map, state.EscortExit) && !trapAvoidanceMgr.HasClearance(owner, state.EscortExit))
            {
                return false;
            }

            var at = owner.Position;
            var next = SignalJoin(road, at, out var join);
            if (next < 0)
            {
                return GroundEntry(owner, exit, start, out route);
            }

            var box = exit.ExfiltrationPoint.GetComponent<BoxCollider>();
            if (!exit.GroundExitReady(state, box, target))
            {
                if (!exit.Outside(at, 2f) || TrapAvoidanceMgr.Blocked(at, at, owner) || !NavGapDetector.CanStand(at))
                {
                    return false;
                }

                state.EscortStop = at;
                state.RetryEscortStop = true;
                state.NextEscortReview = Time.time + 1f;
                route = [at];
                return true;
            }
            if (Arrived(at, target, 0.35f) && TriggerData.LiveContact(owner.GetPlayer, box) && exit.Inside(at))
            {
                route = [at];
                return true;
            }
            var points = new List<Vector3> { at };
            if (!Arrived(at, join, 0.35f))
            {
                points.Add(join);
            }

            for (var i = next; i < road.Length - 1; i++)
            {
                if (!Arrived(points[^1], road[i], 0.35f))
                {
                    points.Add(road[i]);
                }
            }

            if (points.Count > 1 && Arrived(points[^1], target, 0.35f))
            {
                points.RemoveAt(points.Count - 1);
            }

            points.Add(target);
            // 折点间隔超过探地预算时分段，插值点仍须逐段通过双向扫掠。
            for (var i = points.Count - 1; i > 0; i--)
            {
                var a = points[i - 1];
                var b = points[i];
                var count = Mathf.CeilToInt(Vector3.Distance(a, b) / 6f);
                for (var j = count - 1; j > 0; j--)
                {
                    points.Insert(i, Vector3.Lerp(a, b, (float)j / count));
                }
            }
            route = points.ToArray();
            if (trapAvoidanceMgr.FirstBarrier(owner, at, route, out _) || !trapAvoidanceMgr.ClearDetour(owner, route, state.EscortExit)
                || !NavGapDetector.Corridor(at, route[1], 1.8f, owner, true))
            {
                return false;
            }

            _gapTarget = target;
            _gap = new NavGapInfo
            {
                GroundExit = exit,
                Trigger = box,
                IntentVersion = state.IntentVersion,
                NearPoint = at,
                FarPoint = target,
                Way = route,
                Type = ENavGapType.Bridge
            };
            _executor.Begin(_gap, owner);
            CrossingSince = Time.time;
            return true;
        }

        public bool TryPlanStepDown(BotOwner botOwner, Vector3 targetPos, NavMeshPath path)
        {
            if (IsCrossing || HasDetour)
            {
                return false;
            }

            if (CoolingDown)
            {
                return false;
            }

            var start = botOwner.Position;
            var escort = botOwner.GetMcsBotPlayerData();
            if (escort?.TargetPos == targetPos && escort.EscortZone is TransitData transit && (transit.IsWoodsEnd || transit.IsPort))
            {
                return false;
            }

            if (escort?.TargetPos == targetPos && (TrapAvoidanceMgr.FlareExit(botOwner.GetPlayer.Location, escort.EscortExit)
                || GroundRoad(botOwner.GetPlayer.Location, escort.EscortExit) != null))
            {
                return false;
            }

            if (path.corners.Length > 0 && (path.corners[0] - start).sqrMagnitude > 0.25f)
            {
                // Compare both options from the same real starting point, not a velocity projection.
                path = new NavMeshPath();
                NavMesh.CalculatePath(start, targetPos, -1, path);
            }
            var disconnected = path.status != NavMeshPathStatus.PathComplete || !Connected(path.corners, start, targetPos);
            NavGapInfo gap = null;
            if (botOwner.GetPlayer.Location == "laboratory")
            {
                var current = botOwner.GetPlayer.ExfiltrationPoint;
                var cabin = ExfilData.LiftName(current?.Settings?.Name) && !current.GetData().Inside(targetPos)
                    || CabinTarget(botOwner.GetMcsBotPlayerData(), targetPos) is { } lift && !lift.GetData().Inside(start);
                if (cabin && !TryCabin(botOwner, start, targetPos, out gap))
                {
                    return false;
                }
            }
            if (gap == null && disconnected && !TryTransit(botOwner, botOwner.GetPlayer.Location, start, targetPos, out gap))
            {
                if (SewerReturn(botOwner.GetPlayer.Location, start, targetPos))
                {
                    return false;
                }

                if (!TrySpawnExit(botOwner, targetPos, out gap))
                {
                    TryThreshold(botOwner, botOwner.GetPlayer.Location, start, targetPos, out gap);
                }
            }
            if ((gap == null && !NavGapDetector.TryDetectGap(start, targetPos, path, out gap, botOwner))
                || gap.Steps == null && TrapAvoidanceMgr.Blocked(gap.NearPoint, gap.FarPoint, botOwner))
            {
                return false;
            }

            _gapTarget = targetPos;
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
            _gradeProbe = 0;
            ClearHints();
            _nextReconnectTime = 0f;
            _executor.Cancel();
            _groundEntry = null;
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
