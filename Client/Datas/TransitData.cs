using System.Linq;
using System.Collections.Generic;
using EFT.Interactive;
using EFT.InventoryLogic;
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
        private TransitPoint _transitRef;
        public TransitPoint TransitPoint => _transitRef;

        public TransitData(TransitPoint transitPoint) : base()
        {
            _transitRef = transitPoint;
            _colliders = transitPoint.transform.GetComponentsInChildren<Collider>().ToList();
            var name = transitPoint.parameters.name;
            if (name is "FAC_TRANSIT_14" or "STR_TRANSIT_5" or "LAB_TRANSIT_8" or "SHO_TRANSIT_43"
                or WoodsLower or WoodsUpper or TerminalPort or "SHO_TRANSIT_51" or "tr_lighthouse_icebreaker")
            {
                SurveyName = name;
                _surveyBox = transitPoint.GetComponent<BoxCollider>();
                _colliders = [_surveyBox];
            }
        }

        private const string TerminalPort = "SHO_TRANSIT_25";
        private const string WoodsLower = "tr_woods_eol_01";
        private const string WoodsUpper = "tr_woods_eol_02";
        internal bool IsPort => SurveyName == TerminalPort;
        internal bool IsWoodsEnd => SurveyName is WoodsLower or WoodsUpper;
        internal bool IsLowerEntrance => SurveyName == WoodsLower;

        internal static bool SurveyPoint(string map, string name, int id, string destination) => (map, name, id, destination) is
            ("factory4_day", "FAC_TRANSIT_14", 14, "laboratory") or ("TarkovStreets", "STR_TRANSIT_5", 5, "laboratory")
            or ("laboratory", "LAB_TRANSIT_8", 8, "TarkovStreets") or ("Shoreline", "SHO_TRANSIT_43", 43, "Labyrinth")
            or ("Woods", WoodsLower, 101, "End_of_line") or ("Woods", WoodsUpper, 102, "End_of_line")
            or ("Shoreline", TerminalPort, 25, "Terminal") or ("Shoreline", "SHO_TRANSIT_51", 51, "Icebreaker")
            or ("Lighthouse", "tr_lighthouse_icebreaker", 51, "Icebreaker");

        internal readonly string SurveyName;
        private readonly BoxCollider _surveyBox;

        internal static bool PortNight(int hour) => hour is >= 21 and < 24 or >= 0 and < 6;
        internal bool PortAccess(Player lead) => IsPort && SurveyBox(lead?.Location) != null
            && MgrAccessor.Get<TransitDataMgr>()?.PortAccess(lead) == true;

        // T430 护栏陆侧路口，指令只允许本局可走、区外的等待点。刷卡和剧情提交留给玩家。
        internal bool PortWait(BotOwner owner, out Vector3 stop)
        {
            stop = default;
            if (!IsPort || SurveyBox(owner.GetPlayer.Location) == null || TrapAvoidanceMgr.Current is not { } guard)
            {
                return false;
            }

            foreach (var p in new Vector3[] { new(-922.15f, -57.68f, 392.24f), new(-917.03f, -56.2f, 367.28f), new(-913.32f, -52.35f, 339.67f) })
            {
                if (!NavMesh.SamplePosition(p, out var hit, 1.5f, -1) || Mathf.Abs(hit.position.y - p.y) > 0.55f
                    || !Outside(hit.position, 2f) || !NavGapDetector.CanStand(hit.position) || !NavGapDetector.Supported(hit.position, out _)
                    || !NavBridge.TryLeg(owner.Position, hit.position, out var leg) || Crosses(leg)
                    || guard.FirstBarrier(owner, owner.Position, leg, out _) || !guard.ClearDetour(owner, leg, string.Empty))
                {
                    continue;
                }

                stop = hit.position;
                return true;
            }
            return false;
        }

        internal BoxCollider SurveyBox(string map, bool leaving = false)
        {
            var point = TransitPoint;
            if (SurveyName == null || point == null || !point.isActiveAndEnabled || !leaving && !point.IsActive
                || IsPort && IsDisabled()
                || point.parameters.name != SurveyName || !SurveyPoint(map, SurveyName, point.parameters.id, point.parameters.location)
                || _surveyBox == null || !_surveyBox.enabled || !_surveyBox.isTrigger || !_surveyBox.gameObject.activeInHierarchy
                || point.GetComponent<BoxCollider>() != _surveyBox)
            {
                return null;
            }

            return _surveyBox;
        }

        // 转移区只确认到达。触碰边缘时脚底、身体中心和交互提示都可能仍在盒外。
        internal bool Touching(Player player) => player != null && player.MovementContext.IsGrounded
            && SurveyBox(player.Location) is { } box && box.bounds.SqrDistance(player.CharacterController.bounds.center) <= player.CharacterController.bounds.extents.sqrMagnitude
            && LiveContact(player, box);

        internal bool SurveyArrived(McsBotPlayerData state) => state.EscortZone == this && state.EscortStop == null
            && state.Player != state.LeadPlayer && Touching(state.Player) && ReadyToFollow(state);

        internal bool MatchesRail(int rail) => TransitPoint is { IsActive: true } point && point.parameters.id == rail
            && (rail, point.parameters.location, point.parameters.name) is (18, "bigmap", "REZ_TRANSIT_18")
                or (19, "Woods", "REZ_TRANSIT_19") or (20, "Lighthouse", "REZ_TRANSIT_20");

        // 只替换被最后一道围栏挡住的尾段，保留已验证的楼梯和铁路，不改变转移目标的身份。
        internal bool TryRailLanding(BotOwner owner, int rail, Vector3[] original, int index, float limit, out Vector3[] route)
        {
            route = null;
            var point = TransitPoint;
            var target = original[^1];
            var start = owner.Position;
            if (rail is not (19 or 20) || !MatchesRail(rail) || index < 1 || index >= original.Length
                || NavBridge.ReserveTransit(owner.GetPlayer.Location, point.parameters.name, target) != rail
                || point.GetComponent<BoxCollider>() is not { enabled: true, isTrigger: true } box || !box.gameObject.activeInHierarchy
                || !TrapAvoidanceMgr.Contains(box, target + Vector3.up * 0.75f) || TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            var prefix = original[..index];
            prefix[0] = start;
            var lastSafe = prefix[^1];
            if (prefix.Length > 1 && (traps.FirstBarrier(owner, start, prefix, out _) || !traps.ClearDetour(owner, prefix, string.Empty)))
            {
                return false;
            }

            var choices = new List<(Vector3 Floor, bool Blocked, float Distance)>();
            for (var i = 0; i < 18; i++)
            {
                if (i % 9 == 4)
                {
                    continue;
                }

                var probe = Probe(box, i);
                probe.y = box.bounds.max.y;
                if (!Physics.Raycast(probe, Vector3.down, out var hit, box.bounds.size.y, LayersMaskController.PlayerStaticCollisionsMask,
                        QueryTriggerInteraction.Ignore) || hit.normal.y < 0.75f || hit.collider.GetComponentInParent<Door>() != null
                    || !NavMesh.SamplePosition(hit.point, out var mesh, 0.4f, -1) || !NavGapDetector.Supported(mesh.position, out var floor)
                    || !NavBridge.Arrived(mesh.position, floor, 0.25f) || !NavGapDetector.CanStand(floor)
                    || (floor - target).sqrMagnitude <= 1f || !TrapAvoidanceMgr.Contains(box, floor + Vector3.up * 0.75f)
                    || TrapAvoidanceMgr.Blocked(floor, floor, owner) || choices.Exists(c => (c.Floor - floor).sqrMagnitude < 0.25f))
                {
                    continue;
                }

                choices.Add((mesh.position, TrapAvoidanceMgr.Blocked(lastSafe, floor, owner), (lastSafe - floor).sqrMagnitude));
            }
            choices.Sort((a, b) => a.Blocked == b.Blocked ? a.Distance.CompareTo(b.Distance) : a.Blocked.CompareTo(b.Blocked));
            var turns = 0;
            for (var i = 0; i < choices.Count && i < 8; i++)
            {
                var foot = choices[i].Floor;
                if (!NavBridge.TryLeg(lastSafe, foot, out var tail) || !NavBridge.Arrived(tail[0], lastSafe, 0.25f))
                {
                    continue;
                }

                Vector3[] leg = [.. prefix, .. tail[1..]];
                if (NavGapDetector.PathLength(leg) > limit)
                {
                    continue;
                }

                if (traps.FirstBarrier(owner, start, leg, out var barrier)
                    && (!barrier.Wire || !NavBridge.LandingWire(rail, barrier.Center) || turns++ >= 2 || !traps.TryTransitTurn(owner, rail, ref leg, limit)))
                {
                    continue;
                }

                if (!Inside(leg[^1]) || !TrapAvoidanceMgr.Contains(box, leg[^1] + Vector3.up * 0.75f) || !NavBridge.Arrived(leg[^1], foot, 0.25f)
                    || !NavGapDetector.CanStand(leg[^1]) || !traps.ClearDetour(owner, leg, string.Empty))
                {
                    continue;
                }

                route = leg;
                return true;
            }
            return false;
        }

        internal static bool PassSite(string map, int id, string destination, string point, string exit, Vector3 center) =>
            (map, id, destination, point, exit) switch
            {
                ("Lighthouse", 21, "Shoreline", "LIG_TRANSIT_21", "Alpinist_light") => NavBridge.Arrived(center, new(-172.35f, 41.89f, -6.39f), 0.5f),
                ("Interchange", 7, "TarkovStreets", "tr_interchange_streets", "ex_interchange_coop_basement") => NavBridge.Arrived(center, new(-97.48f, 18.12f, -73.09f), 0.5f),
                _ => false
            };

        // 只允许步行经过当前护航无法使用的出口，不改变原生资格或装备。
        internal bool CanPass(Player player, ExfiltrationPoint exit, BoxCollider box)
        {
            var point = TransitPoint;
            if (point == null || !point.IsActive || exit == null || !exit.isActiveAndEnabled || box == null || !box.enabled
                || exit.Requirements == null || exit.Entered == null || exit.QueuedPlayers == null
                || !box.gameObject.activeInHierarchy || !box.isTrigger || exit.GetComponent<BoxCollider>() != box
                || !PassSite(player.Location, point.parameters.id, point.parameters.location, point.parameters.name, exit.Settings.Name, box.bounds.center)
                || player.ExfiltrationPoint != null && (player.ExfiltrationPoint != exit || !exit.Entered.Contains(player) || !LiveContact(player, box))
                || exit.QueuedPlayers.Contains(player.RaidId)
                || exit.HasMetRequirements(player.ProfileId) || exit.Status == EExfiltrationStatus.Countdown || Inside(player.Position))
            {
                return false;
            }

            if (exit.Settings.Name == "Alpinist_light")
            {
                if (exit.Settings.ExfiltrationType != EExfiltrationType.Individual || exit.Status != EExfiltrationStatus.RegularMode
                    || player.InventoryController?.Inventory?.Equipment?.GetSlot(EquipmentSlot.ArmorVest)?.ContainedItem == null)
                {
                    return false;
                }

                foreach (var requirement in exit.Requirements)
                {
                    if (requirement?.TryCast<EmptySlotRequirement>() is { } empty && empty.RequiredSlot == EquipmentSlot.ArmorVest && !empty.Met(player, exit))
                    {
                        return true;
                    }
                }

                return false;
            }
            return player.Side is EPlayerSide.Bear or EPlayerSide.Usec && exit.InfiltrationMatch(player)
                && exit.TryCast<SharedExfiltrationPoint>() != null && exit.Status == EExfiltrationStatus.UncompleteRequirements
                && exit.Settings.ExfiltrationType == EExfiltrationType.SharedTimer && exit.Requirements is [var condition]
                && condition?.TryCast<ScavCooperationRequirement>() is { } coop
                && !coop.Met(player, exit) && (exit.Entered.Count == 0 || exit.Entered.Count == 1 && exit.Entered.Contains(player));
        }

        internal bool PassingTrain(EFT.Player player, ExfiltrationPoint exit, Collider shape)
        {
            var point = TransitPoint;
            if (player.Location != "RezervBase" || point == null || point.parameters.id != 19 || point.parameters.name != "REZ_TRANSIT_19"
                || point.parameters.location != "Woods" || exit.Settings.Name != "EXFIL_Train" || exit.ExtendedCollider != shape
                || exit.Status != EExfiltrationStatus.UncompleteRequirements || exit.Settings.ExfiltrationType != EExfiltrationType.SharedTimer
                || exit.Requirements is not [var requirement] || requirement?.TryCast<TrainRequirement>() is not { } train || train.Locomotive == null
                || train.Locomotive.TravelState.Value != EFT.MovingPlatforms.Locomotive.ETravelState.NotStarted
                || exit.HasMetRequirements(player.ProfileId) || exit.QueuedPlayers.Contains(player.RaidId))
            {
                return false;
            }

            var car = exit.GetComponent<BoxCollider>();
            return car != null && car != shape && car.enabled && car.gameObject.activeInHierarchy && !BodyContact(player, car, player.Position);
        }

        internal static bool CustomsBus(string map, string name, int id, string destination, Vector3 center) =>
            map == "bigmap" && name == "tr_customs_shoreline" && id == 42 && destination == "Shoreline"
            && NavBridge.Arrived(center, new(20.944f, -0.578f, 139.606f), 0.5f);

        internal bool IsCustomsBus(string map) => map == "bigmap" && TransitPoint?.parameters.name == "tr_customs_shoreline";

        internal BoxCollider BusTrigger(string map)
        {
            var point = TransitPoint;
            if (map != "bigmap" || point == null || !point.IsActive || point.parameters.name != "tr_customs_shoreline")
            {
                return null;
            }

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
                || !NavGapDetector.CanStand(hit.point) || TrapAvoidanceMgr.Blocked(hit.point, hit.point, owner))
            {
                return false;
            }

            floor = hit.point;
            return true;
        }

        internal bool BusArrived(McsBotPlayerData state, BoxCollider box, Vector3 position, Vector3 target) =>
            box != null && ReadyToFollow(state) && state.BotOwner.GetPlayer.MovementContext.IsGrounded
            && (OnBusFloor(state.BotOwner, box, position) || OnShoulder(state.BotOwner, box, target));

        internal bool OnBusFloor(BotOwner owner, BoxCollider box, Vector3 at) => Inside(at)
            && BusFloor(owner, box, at, out var floor) && NavBridge.Arrived(at, floor, 0.3f);

        internal const int ShoulderCount = 1 + 40 * 5;

        internal static (float Across, float Along) BusPerimeter(int index, float width, float length)
        {
            var side = index % 2 == 0 ? 1f : -1f;
            var slot = index / 2;
            return slot < 15 ? (side * (width - 0.25f), (slot - 7) * (length - 0.25f) / 7f)
                : ((slot - 17) * (width - 0.25f) / 3f, side * (length - 0.25f));
        }

        internal static float ShoulderOffset(int row, float radius) => row switch
        {
            0 => 0f,
            1 => 0.15f,
            2 => 0.24f,
            3 when radius is > 0.08f and <= 0.5f => 0.25f + radius * 0.5f,
            4 when radius is > 0.08f and <= 0.5f => 0.25f + radius - 0.04f,
            _ => -1f
        };

        internal static bool RoadSpan(float distance, float rise) => distance is >= 0.2f and <= 2f && Mathf.Abs(rise) <= 0.5f;

        internal static bool ShoulderWalk(BotOwner owner, BoxCollider box, Vector3 edge, Vector3 floor) =>
            RoadSpan(Vector3.ProjectOnPlane(edge - floor, Vector3.up).magnitude, edge.y - floor.y)
            && !BodyContact(owner.GetPlayer, box, edge) && BodyContact(owner.GetPlayer, box, floor)
            && NavGapDetector.CanStand(edge) && NavGapDetector.CanStand(floor) && NavGapDetector.Corridor(edge, floor, 1.75f, owner);

        internal static bool OnShoulder(BotOwner owner, BoxCollider box, Vector3 target)
        {
            var at = owner.Position;
            return Mathf.Abs(target.y + 1.3f) <= 0.6f && NavBridge.Arrived(at, target, 0.35f)
                && owner.GetPlayer.MovementContext.IsGrounded && LiveContact(owner.GetPlayer, box)
                && NavGapDetector.Supported(at, out var floor) && NavBridge.Arrived(at, floor, 0.2f)
                && NavGapDetector.CanStand(at) && !TrapAvoidanceMgr.Blocked(at, at, owner);
        }

        internal static bool Shoulder(BotOwner owner, BoxCollider box, int index, out Vector3 edge, out Vector3 floor)
        {
            edge = floor = default;
            Vector3 probe, outward;
            if (index == 0)
            {
                // T218 的实走落脚点；仍需按护航体型和本局路面重新检查。
                probe = new(19.549f, -1.231f, 132.958f);
                outward = new(-0.072f, 0f, -0.997f);
            }
            else
            {
                var transform = box.transform;
                var size = Vector3.Scale(box.size, transform.lossyScale) * 0.5f;
                var x = Mathf.Abs(size.x);
                var z = Mathf.Abs(size.z);
                if (Mathf.Min(x, z) <= 0.25f)
                {
                    return false;
                }

                var axis = Vector3.ProjectOnPlane(x > z ? transform.right : transform.forward, Vector3.up).normalized;
                var across = Vector3.Cross(Vector3.up, axis);
                var slot = (index - 1) / 5;
                var offset = ShoulderOffset((index - 1) % 5, owner.GetPlayer.MovementContext.CharacterController.radius);
                if (offset < 0f)
                {
                    return false;
                }

                var (a, b) = BusPerimeter(slot, Mathf.Min(x, z), Mathf.Max(x, z));
                outward = (slot < 30 ? across : axis) * (slot % 2 == 0 ? 1f : -1f);
                probe = box.bounds.center + across * a + axis * b + outward * offset;
                probe.y = -1.3f;
            }
            if (!NavGapDetector.Supported(probe, out floor) || Mathf.Abs(floor.y + 1.3f) > 0.6f
                || !BodyContact(owner.GetPlayer, box, floor) || !NavGapDetector.CanStand(floor)
                || !NavMesh.SamplePosition(floor + outward, out var mesh, 0.75f, -1)
                || !NavGapDetector.Supported(mesh.position, out edge) || !NavBridge.Arrived(edge, mesh.position, 0.2f)
                || NavGapExecutor.IsVaultBlacklisted(edge))
            {
                return false;
            }

            return ShoulderWalk(owner, box, edge, floor);
        }

        internal bool TryBusFloor(BotOwner owner, out Vector3 floor)
        {
            floor = default;
            var box = BusTrigger(owner.GetPlayer.Location);
            if (box == null)
            {
                return false;
            }

            for (var i = 0; i < ShoulderCount; i++)
            {
                if (Shoulder(owner, box, i, out _, out floor))
                {
                    return true;
                }
            }

            for (var i = 0; i < 10; i++)
            {
                if (BusFloor(owner, box, LandingProbe(i), out floor))
                {
                    return true;
                }
            }

            if (BusFloor(owner, box, box.bounds.center, out floor))
            {
                return true;
            }

            for (var i = 10; i < 68; i++)
            {
                if (BusEntrance(owner, box, i, out _, out floor, out _, out _))
                {
                    return true;
                }
            }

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
            if (!BusFloor(owner, box, inner, out floor))
            {
                return false;
            }

            if (!sideDoor && (!Inside(floor + Vector3.right * 0.4f) || !Inside(floor - Vector3.right * 0.4f)
                || !Inside(floor + Vector3.forward * 0.4f) || !Inside(floor - Vector3.forward * 0.4f)))
            {
                return false;
            }

            issue = "edge";
            if (!NavMesh.SamplePosition(outer, out var mesh, sideDoor ? 0.65f : 0.4f, -1)
                || !NavGapDetector.Supported(mesh.position, out edge) || Mathf.Abs(edge.y - outer.y) > 0.6f
                || Inside(edge) || !NavGapDetector.CanStand(edge) || NavGapExecutor.IsVaultBlacklisted(edge))
            {
                return false;
            }

            return NavGapDetector.BusClear(owner, edge, floor, sideDoor, out face, out issue);
        }

        public override string GetActionName() => TransitPoint.parameters.description.McsLocalized();

        public override string GetActionTargetName(Vector3 myPlayerPos) => string.Format(Locales.GETACTIONTARGETNAME_TARGETNAME.McsLocalized(), Mathf.RoundToInt(Vector3.Distance(myPlayerPos, TransitPoint.gameObject.transform.position)));

        public override bool IsDisabled() => TransitPoint == null || !TransitPoint.IsActive || IsPort
            && (Comfort.Common.Singleton<GameWorld>.Instance?.GameDateTime is not { } clock || !PortNight(clock.Calculate().Hour));

        public override void Dispose()
        {
            base.Dispose();
            _transitRef = null;
        }
    }
}
