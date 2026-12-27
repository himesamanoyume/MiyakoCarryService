using System.Linq;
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
            if (exfiltrationPoint.Settings?.Name == SwitchData.D2Exit)
                _colliders = [exfiltrationPoint.GetComponent<BoxCollider>()];
            else _colliders = exfiltrationPoint.transform.GetComponentsInChildren<Collider>().ToList();
        }

        public override string GetActionName() => ExfiltrationPoint.Settings.Name.McsLocalized();

        public override string GetActionTargetName(Vector3 myPlayerPos) => string.Format(Locales.GETACTIONTARGETNAME_TARGETNAME.McsLocalized(), Mathf.RoundToInt(Vector3.Distance(myPlayerPos, ExfiltrationPoint.gameObject.transform.position)));
        
        public override bool IsDisabled() => ExfiltrationPoint.Status switch
        {
            EExfiltrationStatus.NotPresent => true,
            _ => false
        };

        internal static bool CooperationExit(string map, string name) => (map, name) is
            ("bigmap", "Custom_scav_pmc") or ("Interchange", "Interchange Cooperation") or ("Lighthouse", "tunnel_shared")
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
                ("Woods", "un-sec") when At(new(-557.324f, 9.321f, -67.050f)) => new(-557.324f, 9.414f, -67.050f),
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
                || TrapAvoidanceMgr.Blocked(sample.position, sample.position)) return false;
            result = sample.position;
            var body = result + Vector3.up * 0.75f;
            return (box.ClosestPoint(body) - body).sqrMagnitude < 0.0001f;
        }

        internal static bool PlatformClear(bool current, bool same, bool feet, bool body) => (!current || same) && !feet && !body;

        internal static bool WaitingOutside(Player player, ExfiltrationPoint point, BoxCollider box) =>
            point != null && point.isActiveAndEnabled && box != null && box.enabled && box.gameObject.activeInHierarchy
            && PlatformClear(player.ExfiltrationPoint != null, player.ExfiltrationPoint == point, TrapAvoidanceMgr.Contains(box, player.Position),
                BodyContact(player, box, player.Position) || LiveContact(player, box));

        internal static bool OnTrain(Player player, ExfiltrationPoint point) => Boarding(point) && player.ExfiltrationPoint == point
            && point.Entered.Contains(player) && player.MovementContext.IsGrounded && point.GetComponent<BoxCollider>() is { enabled: true } car
            && LiveContact(player, car) && FloorInBox(car, player.Position, out _);

        internal static bool Boarding(ExfiltrationPoint point) => point != null && point.Settings.Name == "EXFIL_Train"
            && point.Status == EExfiltrationStatus.AwaitsManualActivation && point.Settings.ExfiltrationType == EExfiltrationType.SharedTimer
            && point.Requirements is [var requirement] && requirement?.TryCast<TrainRequirement>() is { } train && train.Locomotive != null
            && train.Locomotive.TravelState.Value == EFT.MovingPlatforms.Locomotive.ETravelState.Arrived;

        internal static bool Platform(string map, Vector3 center, out Vector3 platform)
        {
            platform = default;
            if (map == "RezervBase" && (center - new Vector3(140.83f, -3.92f, -146.247f)).sqrMagnitude < 0.25f)
                platform = new(140.21f, -5.16f, -163.14f);
            else if (map == "Lighthouse" && (center - new Vector3(6.27f, 13.344f, -869.48f)).sqrMagnitude < 0.25f)
                platform = new(19.28f, 12.05f, -858.49f);
            else return false;
            return true;
        }

        internal static bool TrainFloor(ExfiltrationPoint point, BoxCollider box, Vector3 at, out Vector3 result)
        {
            result = default;
            if (!Boarding(point) || box == null || !box.enabled) return false;
            var bounds = box.bounds;
            var axis = bounds.size.x > bounds.size.z ? Vector3.right : Vector3.forward;
            var across = Vector3.Cross(Vector3.up, axis);
            var half = Mathf.Max(bounds.extents.x, bounds.extents.z);
            var side = Mathf.Sign(Vector3.Dot(at - bounds.center, across)) * Mathf.Max(0f, Mathf.Min(bounds.extents.x, bounds.extents.z) - 0.7f);
            for (var i = 0; i < 11; i++)
            for (var j = 0; j < 3; j++)
            {
                var probe = bounds.center + axis * ((i + 1) / 2 * (i % 2 == 0 ? 1 : -1) * half * 0.18f) + across * (side * (1 - j));
                if (Physics.Raycast(probe, Vector3.down, out var hit, bounds.extents.y + 0.4f, LayersMaskController.PlayerStaticCollisionsMask,
                    QueryTriggerInteraction.Ignore) && hit.normal.y >= 0.75f && FloorInBox(box, hit.point, out result)
                    && (Bots.Navigation.NavBridge.Arrived(at, result, 0.4f) || Bots.Navigation.NavBridge.TryLeg(at, result, out _))) return true;
            }
            return false;
        }

        public override Vector3 GetPos()
        {
            var point = ExfiltrationPoint;
            var map = Singleton<EFT.GameWorld>.Instance?.MainPlayer?.Location;
            if (point != null && point.GetComponent<BoxCollider>() is { } box
                && ExitFloor(map, point.Settings.Name, box.bounds.center) is Vector3 floor && FloorInBox(box, floor, out var result)) return result;
            if (point != null && point.Settings.Name == "EXFIL_Train" && point.GetComponent<BoxCollider>() is { } train
                && Platform(map, train.bounds.center, out var platform) && NavGapDetector.Supported(platform, out var ground)
                && NavMesh.SamplePosition(ground, out var sample, 0.35f, -1) && NavGapDetector.CanStand(sample.position)
                && !TrapAvoidanceMgr.Blocked(sample.position, sample.position)) return sample.position;
            var aiExfiltrationPoint = FindAiExfiltrationPoint();
            if (aiExfiltrationPoint != null)
            {
                if (TryFloor(null, aiExfiltrationPoint.Position, out var floorPoint)) return floorPoint;
            }
            if (point != null && TrapAvoidanceMgr.FlareExit(map, point.Settings.Name) && point.GetComponent<BoxCollider>() is { } signal)
                return signal.bounds.center;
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
