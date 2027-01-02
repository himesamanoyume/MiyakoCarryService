using System.Linq;
using System.Collections.Generic;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Models;
using TrainState = EFT.MovingPlatforms.Locomotive.ETravelState;
using EFT;
using EFT.Interactive;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;
using MiyakoCarryService.Client.Mgrs;
using Comfort.Common;

namespace MiyakoCarryService.Client.Datas
{
    public class ExfilData : TriggerData
    {
        private ExfiltrationPoint _exfilRef;
        private AIExfiltrationPoint _aiExfiltrationPoint;
        public ExfiltrationPoint ExfiltrationPoint => _exfilRef;

        public ExfilData(ExfiltrationPoint exfiltrationPoint) : base()
        {
            _exfilRef = exfiltrationPoint;
            var map = Singleton<GameWorld>.Instance?.MainPlayer?.Location;
            var name = exfiltrationPoint.Settings?.Name;
            if (name == SwitchData.D2Exit || LiftName(name) || TrapAvoidanceMgr.FlareExit(map, name) || NavBridge.GroundRoad(map, name) != null)
            {
                _colliders = [exfiltrationPoint.GetComponent<BoxCollider>()];
            }
            else
            {
                _colliders = exfiltrationPoint.transform.GetComponentsInChildren<Collider>().ToList();
            }
        }

        public override string GetActionName() => ExfiltrationPoint.Settings.Name.McsLocalized();

        public override string GetActionTargetName(Vector3 myPlayerPos) => string.Format(Locales.GETACTIONTARGETNAME_TARGETNAME.McsLocalized(), Mathf.RoundToInt(Vector3.Distance(myPlayerPos, ExfiltrationPoint.gameObject.transform.position)));

        public override bool IsDisabled() => ExfiltrationPoint.Status switch
        {
            EExfiltrationStatus.NotPresent => true,
            _ => false
        };

        internal static bool LiftName(string name) => name is "lab_Elevator_Main" or "lab_Elevator_Med" or "lab_Elevator_Cargo";

        internal static bool CabinSill(string name, Vector3 center, out Vector3 outside, out Vector3 inside)
        {
            (outside, inside) = (default, default);
            switch (name)
            {
                case "lab_Elevator_Cargo" when NavBridge.Arrived(center, new(-111.787f, 5.376f, -408.548f), 0.5f):
                    outside = new(-114.2f, 4.133f, -407.895f);
                    inside = new(-113.487f, 4.133f, -408.753f);
                    return true;
                case "lab_Elevator_Med" when NavBridge.Arrived(center, new(-112.300f, -3.11f, -344.036f), 0.5f):
                    outside = new(-114.3f, -4.017f, -343.832f);
                    inside = new(-112.381f, -4.042f, -343.832f);
                    return true;
                case "lab_Elevator_Main" when NavBridge.Arrived(center, new(-282.692f, -2.809f, -334.730f), 0.5f):
                    outside = new(-279.454f, -4.017f, -334.2f);
                    inside = new(-281.6f, -4.017f, -334.857f);
                    return true;
                default:
                    return false;
            }
        }

        internal static bool FollowCabin(McsBotPlayerData state, ExfiltrationPoint exit) => state != null && exit != null
            && state.EscortZone == null && !state.IsTaskRunning && !state.HasAnyIntent(Classification.TravelTaskIntents)
            && !state.HasAnyIntent(Intents.ShouldHoldPosition, Intents.ShouldClearArea, Intents.ShouldExfil)
            && state.LeadPlayer != null && state.LeadPlayer.Location == "laboratory" && state.LeadPlayer.ExfiltrationPoint == exit
            && SwitchData.Called(exit) && exit.InfiltrationMatch(state.LeadPlayer) && InCabin(state.LeadPlayer, exit, exit.GetComponent<BoxCollider>());

        internal static bool MayBoard(McsBotPlayerData state, ExfiltrationPoint exit)
        {
            if (state.EscortZone != null)
            {
                return state.EscortZone is ExfilData escort && escort.ExfiltrationPoint == exit
                && state.HasIntent(Intents.ShouldEscort) && escort.ReadyToFollow(state);
            }

            if (state.HasIntent(Intents.ShouldInteractionProxyAction))
            {
                return state.ProxyTargetId == exit.Switch.Id
                && SwitchData.FloorButton(state.ProxyTargetId) && exit.Switch.HasAuthority && exit.Switch.Operatable;
            }

            return FollowCabin(state, exit);
        }

        internal bool CabinArrived(McsBotPlayerData state) => ReadyToFollow(state)
            && InCabin(state.BotOwner.GetPlayer, ExfiltrationPoint, ExfiltrationPoint.GetComponent<BoxCollider>());

        internal static bool InCabin(Player player, ExfiltrationPoint exit, BoxCollider box) => player != null && exit != null
            && box != null && box.enabled && box.isTrigger && box.gameObject.activeInHierarchy && player.ExfiltrationPoint == exit
            && exit.Entered?.Contains(player) == true && player.MovementContext.IsGrounded && LiveContact(player, box)
            && TrapAvoidanceMgr.Contains(box, player.Position) && BodyContact(player, box, player.Position);

        internal static bool CooperationExit(string map, string name) => (map, name) is
            ("bigmap", "ex_customs_coop_boiler") or ("Interchange", "ex_interchange_coop_basement") or ("Lighthouse", "tunnel_shared")
            or ("RezervBase", "EXFIL_ScavCooperation") or ("Sandbox" or "Sandbox_high", "Scav_coop_exit")
            or ("Shoreline", "Smugglers_Trail_coop") or ("TarkovStreets", "Exit_E10_coop") or ("Woods", "Factory Gate");

        internal bool MatchesGoal(string name, Vector3 center, Vector3 target)
        {
            var exit = ExfiltrationPoint;
            return exit != null && exit.isActiveAndEnabled && exit.Settings?.Name == name && !IsDisabled()
                && exit.GetComponent<BoxCollider>() is { enabled: true, isTrigger: true } box && box.gameObject.activeInHierarchy
                && Bots.Navigation.NavBridge.Arrived(box.bounds.center, center, 0.5f) && Inside(target)
                && (TrapAvoidanceMgr.Contains(box, target + Vector3.up * 0.1f) || TrapAvoidanceMgr.Contains(box, target + Vector3.up * 0.75f));
        }

        internal bool TryGroundFloor(BotOwner owner, out Vector3 floor)
        {
            floor = default;
            var point = ExfiltrationPoint;
            var road = NavBridge.GroundRoad(owner.GetPlayer.Location, point?.Settings?.Name);
            if (road == null || point == null || !point.isActiveAndEnabled || IsDisabled()
                || point.GetComponent<BoxCollider>() is not { enabled: true, isTrigger: true } box || !box.gameObject.activeInHierarchy
                || Vector3.Distance(box.ClosestPoint(road[^1]), road[^1]) > 1.1f)
            {
                return false;
            }

            var normal = NavGapDetector.SignalNormal(owner.GetPlayer.MovementContext.CharacterController.slopeLimit);
            var end = road[^1];
            if (point.Settings.Name == "ex_interchange_pmc_sniper" && !NavBridge.Arrived(box.bounds.center, new(613.9f, 27.9f, 71.3f), 0.5f))
            {
                return false;
            }

            if (point.Settings.Name == "ex_interchange_scav_railway" && (owner.GetMcsBotPlayerData()?.LeadPlayer?.Side != EPlayerSide.Savage
                || !NavBridge.Arrived(box.bounds.center, new(474.57f, 19.92f, -433.74f), 0.5f)))
            {
                return false;
            }

            if (point.Settings.Name == "Coastal_South_Road" && !NavBridge.Arrived(box.bounds.center, new(-295.8f, 11.86f, 420.6f), 0.5f))
            {
                return false;
            }

            return NavGapDetector.Supported(end, out floor, normal) && NavBridge.Arrived(floor, end, 0.36f)
                && NavGapDetector.CanStand(floor) && BodyContact(owner.GetPlayer, box, floor) && Inside(floor);
        }

        internal bool GroundExitReady(McsBotPlayerData state, BoxCollider box, Vector3 target)
        {
            var point = ExfiltrationPoint;
            var player = state.BotOwner?.GetPlayer;
            return point != null && point.isActiveAndEnabled && !IsDisabled() && point.Settings?.Name == state.EscortExit
                && box != null && box.enabled && box.isTrigger && box.gameObject.activeInHierarchy && point.GetComponent<BoxCollider>() == box
                && state.EscortZone == this && state.TargetPos == target && state.HasIntent(Intents.ShouldEscort)
                && state.EscortStop == null && state.ClearanceStop == null && !state.MoveResetRequested && !state.IsTaskRunning
                && player?.HealthController?.IsAlive == true && (player.ExfiltrationPoint == null || player.ExfiltrationPoint == point)
                && state.LeadPlayer?.HealthController?.IsAlive == true && point.InfiltrationMatch(state.LeadPlayer)
                && LiveContact(state.LeadPlayer, box) && ReadyToFollow(state) && BodyContact(player, box, target);
        }

        internal bool CooperationGoal(Player lead, Vector3 target)
        {
            var point = ExfiltrationPoint;
            return lead != null && point != null && point.isActiveAndEnabled && !IsDisabled() && point.TryCast<SharedExfiltrationPoint>() != null
                && CooperationExit(lead.Location, point.Settings.Name) && point.InfiltrationMatch(lead)
                && point.Requirements is [var requirement] && requirement?.TryCast<ScavCooperationRequirement>() != null && point.GetComponent<BoxCollider>() is { enabled: true } box
                && TrapAvoidanceMgr.Contains(box, target + Vector3.up * 0.75f);
        }

        internal bool CooperationEntered(Player lead)
        {
            var point = ExfiltrationPoint;
            return lead != null && lead.Side is EPlayerSide.Usec or EPlayerSide.Bear && lead.BtrState != EPlayerBtrState.Inside
                && point != null && point.TryCast<SharedExfiltrationPoint>() != null && point.isActiveAndEnabled && lead.ExfiltrationPoint == point
                && CooperationExit(lead.Location, point.Settings.Name) && point.InfiltrationMatch(lead) && point.Entered.Contains(lead)
                && point.Status is EExfiltrationStatus.UncompleteRequirements or EExfiltrationStatus.RegularMode or EExfiltrationStatus.Countdown
                && point.Requirements is [var requirement] && requirement?.TryCast<ScavCooperationRequirement>() != null && point.GetComponent<BoxCollider>() is { enabled: true } box
                && Singleton<GameWorld>.Instance?.ExfiltrationController?.BannedPlayers.Contains(lead.Id) == false && LiveContact(lead, box);
        }

        internal static string MissingExit(int registered, bool matches, float chance) => registered switch
        {
            0 => "notRegistered",
            > 1 => "ambiguous",
            _ when !matches => "otherEntryPoint",
            _ when !(chance > 0f) => "disabledChance",
            _ => "notEligible"
        };

        internal static Vector3? ExitFloor(string map, string name, Vector3 center)
        {
            bool At(Vector3 point) => (point - center).sqrMagnitude <= 0.25f;
            return (map, name) switch
            {
                ("Lighthouse", "Coastal_South_Road") when At(new(-295.8f, 11.86f, 420.6f)) => new(-282.1f, 6.02f, 422.2f),
                ("Shoreline", "Adm Basement") when At(new(-256.87f, -7.708f, -149.782f)) => new(-256.87f, -8.26f, -149.78f),
                ("Woods", "UN Roadblock") when At(new(-536.124f, 1.681f, 286.770f)) => new(-536.124f, -1.276f, 286.770f),
                ("Woods", "un-sec") when At(new(-557.324f, 9.321f, -67.050f)) => new(-541.8884f, 10.3683f, -75.361f),
                ("Woods", "ZB-014") when At(new(447.24f, -13.463f, 57.46f)) => new(446.61f, -14.17f, 62.25f),
                ("TarkovStreets", "E7") when At(new(213.12f, 0.09f, -104.96f)) => new(213.12f, -1.477f, -104.96f),
                ("TarkovStreets", "E2") when At(new(-267.04f, -1.535f, 219.48f)) => new(-267.04f, -2.543f, 219.48f),
                ("RezervBase", SwitchData.D2Exit) when At(new(-121.479f, -17.001f, 172.249f)) => new(-121.21f, -18.25f, 170.30f),
                ("Woods", "Outskirts") when At(new(349.036f, -9.149f, 358.58f)) => new(334.73f, -10.24f, 337.78f),
                ("factory4_day", "Gate_o") when At(new(23.764f, 1.362f, 68.938f)) => new(21.26f, 1.135f, 64.985f),
                ("factory4_day", "Cellars") when At(new(73.894f, -3.288f, -29.082f)) => new(73.904f, -4.415f, -28.832f),
                ("RezervBase", "EXFIL_vent") when At(new(40.18f, -5.12f, 76.45f)) => new(40.18f, -6.664f, 76.45f),
                ("RezervBase", "EXFIL_Bunker") when At(new(61.92f, -5.257f, -190.542f)) => new(62.1f, -6.914f, -189.6f),
                _ => null
            };
        }

        internal static bool FloorInBox(BoxCollider box, Vector3 point, out Vector3 result)
        {
            result = default;
            if (box == null || !box.enabled || !box.gameObject.activeInHierarchy || !NavGapDetector.Supported(point, out var floor)
                || !NavMesh.SamplePosition(floor, out var sample, 0.35f, -1) || !NavGapDetector.CanStand(sample.position)
                || TrapAvoidanceMgr.Blocked(sample.position, sample.position))
            {
                return false;
            }

            result = sample.position;
            var body = result + Vector3.up * 0.75f;
            return (box.ClosestPoint(body) - body).sqrMagnitude < 0.0001f;
        }

        internal static bool PlatformClear(bool current, bool same, bool feet, bool body) => (!current || same) && !feet && !body;

        internal static bool WaitingOutside(Player player, ExfiltrationPoint point, BoxCollider box) =>
            point != null && point.isActiveAndEnabled && box != null && box.enabled && box.gameObject.activeInHierarchy
            && PlatformClear(player.ExfiltrationPoint != null, player.ExfiltrationPoint == point, TrapAvoidanceMgr.Contains(box, player.Position),
                BodyContact(player, box, player.Position) || LiveContact(player, box));

        // 站台可以进入同一列车的外圈，但接近入口前不得穿过主盒。
        internal static bool OutsideCar(BoxCollider car, Vector3[] path) => car != null && car.enabled && car.gameObject.activeInHierarchy
            && path is { Length: > 0 } && !TrapAvoidanceMgr.Contains(car, path[0] + Vector3.up * 0.75f)
            && !TrapAvoidanceMgr.Contains(car, path[0] + Vector3.up * 0.1f) && !FirstEntry(car, path, out _);

        internal static bool OnTrain(Player player, NavGapInfo plan) => TrainValid(plan) && player.ExfiltrationPoint == plan.Train
            && plan.Train.Entered?.Contains(player) == true && player.MovementContext.IsGrounded
            && NavBridge.Arrived(player.Position, plan.FarPoint, 0.5f) && LiveContact(player, plan.Trigger)
            && SurfaceAt(plan.Trigger, player.Position, plan.TrainSurface, 0.25f);

        internal static bool TrainValid(NavGapInfo plan) => plan != null && Boarding(plan.Train) && plan.Trigger != null
            && plan.Train.GetComponent<BoxCollider>() == plan.Trigger && plan.TrainSurface != null && plan.TrainSurface.enabled
            && SurfaceAt(plan.Trigger, plan.FarPoint, plan.TrainSurface, 0.05f) && NavGapDetector.CanStand(plan.FarPoint);

        private static bool SurfaceAt(BoxCollider car, Vector3 at, Collider surface, float tolerance) => car.isTrigger
            && TrapAvoidanceMgr.Contains(car, at + Vector3.up * 0.75f)
            && Physics.Raycast(at + Vector3.up * 0.4f, Vector3.down, out var hit, 0.9f, LayersMaskController.PlayerStaticCollisionsMask,
                QueryTriggerInteraction.Ignore) && hit.collider == surface && hit.normal.y >= 0.75f && Mathf.Abs(hit.point.y - at.y) <= tolerance;

        internal static TrainRequirement Train(ExfiltrationPoint point) => point != null && point.isActiveAndEnabled && point.Settings?.Name == "EXFIL_Train"
            && point.Settings.ExfiltrationType == EExfiltrationType.SharedTimer && point.Requirements is [var requirement]
            && requirement?.TryCast<TrainRequirement>() is { } train
            && train.Locomotive != null ? train : null;

        internal static bool Boarding(ExfiltrationPoint point) => Train(point)?.Locomotive.TravelState.Value == TrainState.Arrived
            && point.Status == EExfiltrationStatus.AwaitsManualActivation;

        internal static bool TrainProbeDue(int attempts, int frames, float elapsed) => frames >= 2 && attempts switch
        {
            0 => elapsed >= 0.5f,
            1 => elapsed >= 2f,
            2 => elapsed >= 5f,
            _ => false
        };

        internal static float WaitSeconds(float past, float left, float start, int boarding) =>
            start > 0f && past >= 0f && boarding > 0 && past < start + 210f && left > Mathf.Max(0f, start - past) + 210f + boarding + 45f
                ? start + 210f - past : 0f;

        internal static float TrainWindow(ExfiltrationPoint point)
        {
            var train = Train(point);
            if (train == null || train.Locomotive.TravelState.Value is not (TrainState.NotStarted or TrainState.OnRouteToDestination or TrainState.Arrived))
            {
                return 0f;
            }

            var timer = Singleton<AbstractGame>.Instance?.GameTimer;
            if (timer == null)
            {
                return 0f;
            }

            return WaitSeconds(timer.PastTimeSeconds(), timer.EscapeTimeSeconds(), point.Settings.StartTime, train.Count);
        }

        internal static bool Platform(string map, Vector3 center, out Vector3 platform)
        {
            platform = default;
            if (map == "RezervBase" && (center - new Vector3(140.83f, -3.92f, -146.247f)).sqrMagnitude < 0.25f)
            {
                platform = new(140.21f, -5.16f, -163.14f);
            }
            else if (map == "Lighthouse" && (center - new Vector3(6.27f, 13.344f, -869.48f)).sqrMagnitude < 0.25f)
            {
                platform = new(19.28f, 12.05f, -858.49f);
            }
            else
            {
                return false;
            }

            return true;
        }

        internal static (float Along, float Across) TrainProbe(int sample, float half, float width)
        {
            if (sample >= 693)
            {
                return (((sample - 693) % 445 - 222) * half / 223f, (sample < 1138 ? 1 : -1) * (width - 0.45f));
            }

            if (sample >= 253)
            {
                var index2 = 33 + (sample - 253) % 220;
                return (TrainProbe(index2, half, width).Along + (sample < 473 ? 0.2f : -0.2f),
                    (index2 < 143 ? 1 : -1) * (width - 0.32f));
            }
            var direct = sample < 33;
            var row = direct ? sample : (sample - 33) % 110;
            var index = direct ? row / 3 : row / 2;
            var along = (index + 1) / 2 * (index % 2 == 0 ? 1 : -1) * half * (direct ? 0.18f : 0.036f);
            if (direct)
            {
                return (along, (1 - row % 3) * (width - 0.7f));
            }

            if (row % 2 == 1)
            {
                along += half * 0.018f;
            }

            return (along, (sample < 143 ? 1 : -1) * (width - (row % 2 == 0 ? 0.55f : 1.15f)));
        }

        internal static bool RetryTrain(int queries, bool boarding) => boarding && queries == 0;

        internal static bool TrainBudget(int sample, int sidePaths, int queries) => sample is >= 0 and < 1583 && queries < 45
            && (sample < 33 || sidePaths < 6);

        // 站台两侧共用一次查询预算。优先走网格和实体踏步，最后才复查攀爬面。
        internal static IEnumerator<NavGapInfo> TrainFloor(BotOwner owner, McsBotPlayerData state, ExfiltrationPoint point, BoxCollider box)
        {
            state.TrainRetry = false;
            state.TrainDetail = "trainChanged";
            if (!Boarding(point) || box == null || !box.isTrigger || point.GetComponent<BoxCollider>() != box
                || !WaitingOutside(owner.GetPlayer, point, box) || TrapAvoidanceMgr.Current is not { } traps)
            {
                yield break;
            }

            var at = owner.Position;
            var bounds = box.bounds;
            var x = box.transform.TransformVector(Vector3.right * (box.size.x * 0.5f));
            var z = box.transform.TransformVector(Vector3.forward * (box.size.z * 0.5f));
            var along = (x.sqrMagnitude > z.sqrMagnitude ? x : z).normalized;
            var across = (x.sqrMagnitude > z.sqrMagnitude ? z : x).normalized;
            if (Vector3.Dot(at - bounds.center, across) < 0f)
            {
                across = -across;
            }

            var half = Mathf.Max(x.magnitude, z.magnitude);
            var width = Mathf.Min(x.magnitude, z.magnitude);
            var lips = new List<NavGapInfo>(6);
            int rays = 0, floors = 0, edges = 0, walls = 0, uneven = 0, steps = 0, queries = 0, sidePaths = 0;

            bool Route(NavGapInfo plan)
            {
                var direct = plan.Type == ENavGapType.None;
                queries++;
                Vector3[] way = [at];
                if (!NavBridge.Arrived(at, plan.NearPoint, 0.15f) && !NavBridge.TryLeg(at, plan.NearPoint, out way))
                {
                    return false;
                }

                way[0] = at;
                if (!NavBridge.Arrived(way[^1], plan.NearPoint, 0.15f) || !TrainValid(plan))
                {
                    return false;
                }

                if (!direct)
                {
                    if (!OutsideCar(box, way) || !NavGapDetector.Supported(way[^1], out var edge)
                        || !NavBridge.Arrived(edge, plan.NearPoint, 0.3f) || !TrainEntry(owner, plan, edge))
                    {
                        return false;
                    }

                    plan.NearPoint = way[^1];
                    way = [.. way, plan.FarPoint];
                }
                else if (!SurfaceAt(box, way[^1], plan.TrainSurface, 0.3f))
                {
                    return false;
                }

                if (way.Length < 2 || traps.FirstBarrier(owner, at, way, out _) || !traps.ClearDetour(owner, way, "EXFIL_Train"))
                {
                    return false;
                }

                plan.Way = way;
                return true;
            }

            bool StillHere() => Boarding(point) && box != null && point.GetComponent<BoxCollider>() == box
                && traps == TrapAvoidanceMgr.Current && WaitingOutside(owner.GetPlayer, point, box)
                && NavBridge.Arrived(at, owner.Position, 0.3f) && NavBridge.Arrived(bounds.center, box.bounds.center, 0.05f);

            var batch = 0;
            var attempts = 0;
            var spans = 0;
            for (var i = 0; i < 1583 && queries < 45; i++)
            {
                if (batch >= 32 || queries - attempts >= 3)
                {
                    yield return null;
                    if (!StillHere())
                    {
                        yield break;
                    }

                    batch = spans = 0;
                    attempts = queries;
                }
                if (i is 33 or 143 or 253 or 363 or 473 or 583 or 693 or 1138)
                {
                    sidePaths = 0;
                }

                if (!TrainBudget(i, sidePaths, queries))
                {
                    continue;
                }

                var probe = TrainProbe(i, half, width);
                var origin = bounds.center + along * probe.Along + across * probe.Across;
                var outward = probe.Across >= 0f ? across : -across;
                var doorway = i >= 693;
                batch++;
                if (doorway && (Physics.Raycast(origin, outward, 1.65f, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore)
                    || Physics.Raycast(origin + outward * 1.65f, -outward, 1.65f, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore)))
                {
                    continue;
                }

                rays++;
                if (!Physics.Raycast(origin, Vector3.down, out var hit, bounds.extents.y + 0.75f, LayersMaskController.PlayerStaticCollisionsMask,
                    QueryTriggerInteraction.Ignore) || hit.normal.y < 0.75f || hit.collider.GetComponentInParent<Door>() != null)
                {
                    continue;
                }

                var floor = hit.point;
                if (!TrapAvoidanceMgr.Contains(box, floor + Vector3.up * 0.75f) || !NavGapDetector.CanStand(floor)
                    || Physics.CheckCapsule(floor + Vector3.up * 0.49f, floor + Vector3.up * 1.36f, 0.24f,
                        LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                floors++;
                for (var pass = doorway ? -2 : 0; pass < (i < 33 ? 1 : 4); pass++)
                {
                    var hint = pass switch
                    {
                        -2 => floor + outward * 2.05f,
                        -1 => floor + outward * 2.3f,
                        0 => floor,
                        1 => floor + outward * 1.65f,
                        _ => floor + outward * 1.65f + along * (pass == 2 ? 0.55f : -0.55f)
                    };
                    var radius = i < 33 ? 0.35f : pass switch
                    {
                        -2 => 0.36f,
                        -1 => 0.3f,
                        0 => 2.4f,
                        1 => 1.4f,
                        _ => 0.85f
                    };
                    if (!NavMesh.SamplePosition(hint, out var mesh, radius, -1))
                    {
                        continue;
                    }

                    var anchor = mesh.position;
                    var plan = new NavGapInfo
                    {
                        Train = point,
                        Trigger = box,
                        TrainSurface = hit.collider,
                        TrainOutward = outward,
                        NearPoint = anchor,
                        FarPoint = floor
                    };
                    if (i < 33)
                    {
                        if (!SurfaceAt(box, anchor, hit.collider, 0.3f))
                        {
                            continue;
                        }
                    }
                    else
                    {
                        if (!NavGapDetector.Supported(anchor, out var edge) || !NavBridge.Arrived(edge, anchor, 0.3f)
                            || !TrainSpan(edge, floor, outward) || !NavGapDetector.CanStand(edge))
                        {
                            continue;
                        }

                        if (++spans > 3)
                        {
                            yield return null;
                            if (!StillHere())
                            {
                                yield break;
                            }

                            spans = 1;
                            batch = 1;
                            attempts = queries;
                        }
                        edges++;
                        plan.Type = ENavGapType.Bridge;
                        if (NavGapDetector.BusSteps(owner, edge, floor, out var wall) || NavGapDetector.TrainSeam(owner, edge, floor, false))
                        {
                            steps++;
                        }
                        else if (doorway && NavGapDetector.TrainSeam(owner, edge, floor, true))
                        {
                            plan.Type = ENavGapType.Crouch;
                        }
                        else if (NavGapDetector.TrainJump(owner, edge, floor))
                        {
                            plan.TrainHop = true;
                        }
                        else
                        {
                            if (wall)
                            {
                                walls++;
                            }
                            else
                            {
                                uneven++;
                            }

                            if (lips.Count < 6 && !lips.Exists(p => (p.FarPoint - floor).sqrMagnitude < 0.36f)
                                && NavGapDetector.TrainLip(owner, edge, floor, outward, out var face))
                            {
                                plan.Type = ENavGapType.StepUp;
                                plan.Obstacle = face.collider;
                                plan.ObstacleFace = face.point;
                                lips.Add(plan);
                            }
                            continue;
                        }
                        sidePaths++;
                    }
                    if (Route(plan))
                    {
                        yield return plan;
                        yield break;
                    }
                    break;
                }
            }
            foreach (var lip in lips)
            {
                if (queries >= 45)
                {
                    break;
                }

                if (queries - attempts >= 3)
                {
                    yield return null;
                    if (!StillHere())
                    {
                        yield break;
                    }

                    attempts = queries;
                }
                if (Route(lip))
                {
                    yield return lip;
                    yield break;
                }
            }
            state.TrainRetry = RetryTrain(queries, Boarding(point));
            state.TrainDetail = $"trainRays={rays} floors={floors} edges={edges} walls={walls} uneven={uneven} steps={steps} lips={lips.Count} paths={queries}";
        }

        internal static bool TrainSpan(Vector3 edge, Vector3 floor, Vector3 outward) => Vector3.Dot(edge - floor, outward) > 0f
            && NavGapDetector.TrainStep(Vector3.ProjectOnPlane(edge - floor, Vector3.up).magnitude, floor.y - edge.y);

        internal static bool TrainEntry(BotOwner owner, NavGapInfo plan, Vector3 edge) => TrainSpan(edge, plan.FarPoint, plan.TrainOutward)
            && (plan.TrainHop ? NavGapDetector.TrainJump(owner, edge, plan.FarPoint)
                : plan.Type == ENavGapType.Crouch ? NavGapDetector.TrainSeam(owner, edge, plan.FarPoint, true)
                : plan.Type == ENavGapType.Bridge ? NavGapDetector.BusSteps(owner, edge, plan.FarPoint)
                    || NavGapDetector.TrainSeam(owner, edge, plan.FarPoint, false)
                : plan.Type == ENavGapType.StepUp && plan.Obstacle != null
                    && NavGapDetector.TrainLip(owner, edge, plan.FarPoint, plan.TrainOutward, out var face)
                    && face.collider == plan.Obstacle && plan.ObstacleFace.HasValue && NavBridge.Arrived(face.point, plan.ObstacleFace.Value, 0.15f));

        public override Vector3 GetPos()
        {
            var point = ExfiltrationPoint;
            var map = Singleton<EFT.GameWorld>.Instance?.MainPlayer?.Location;
            if (point != null && point.GetComponent<BoxCollider>() is { } box
                && ExitFloor(map, point.Settings.Name, box.bounds.center) is Vector3 floor && FloorInBox(box, floor, out var result))
            {
                return result;
            }

            if (point != null && point.Settings.Name == "EXFIL_Train" && point.GetComponent<BoxCollider>() is { } train
                && Platform(map, train.bounds.center, out var platform) && NavGapDetector.Supported(platform, out var ground)
                && NavMesh.SamplePosition(ground, out var sample, 0.35f, -1) && NavGapDetector.CanStand(sample.position)
                && !TrapAvoidanceMgr.Blocked(sample.position, sample.position))
            {
                return sample.position;
            }

            var aiExfiltrationPoint = FindAiExfiltrationPoint();
            if (aiExfiltrationPoint != null)
            {
                if (TryFloor(null, aiExfiltrationPoint.Position, out var floorPoint))
                {
                    return floorPoint;
                }
            }
            if (point != null && TrapAvoidanceMgr.FlareExit(map, point.Settings.Name) && point.GetComponent<BoxCollider>() is { } signal)
            {
                return signal.bounds.center;
            }

            return base.GetPos();
        }

        private AIExfiltrationPoint FindAiExfiltrationPoint()
        {
            if (_aiExfiltrationPoint != null)
            {
                return _aiExfiltrationPoint;
            }

            var exfilPoint = ExfiltrationPoint;
            if (exfilPoint == null || string.IsNullOrEmpty(exfilPoint.Settings.Name))
            {
                return null;
            }

            var aiExfiltrationPoints = Singleton<IBotGame>.Instance?.BotsController?.CoversData?.Patrols?.ExfiltrationPoints;
            if (aiExfiltrationPoints == null)
            {
                return null;
            }

            foreach (var aiExfiltrationPoint in aiExfiltrationPoints)
            {
                if (aiExfiltrationPoint != null && aiExfiltrationPoint.Name == exfilPoint.Settings.Name)
                {
                    _aiExfiltrationPoint = aiExfiltrationPoint;
                    break;
                }
            }
            return _aiExfiltrationPoint;
        }

        public override void Dispose()
        {
            base.Dispose();
            _exfilRef = null;
            _aiExfiltrationPoint = null;
        }
    }
}
