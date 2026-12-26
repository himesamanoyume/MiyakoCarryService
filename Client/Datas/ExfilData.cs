using System;
using System.Linq;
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
        private WeakReference<ExfiltrationPoint> _exfilRef;
        private AIExfiltrationPoint _aiExfiltrationPoint;
        public ExfiltrationPoint ExfiltrationPoint => _exfilRef.TryGetTarget(out var exfil) ? exfil : null;

        public ExfilData(ExfiltrationPoint exfiltrationPoint) : base()
        {
            _exfilRef = new WeakReference<ExfiltrationPoint>(exfiltrationPoint);
            _colliders = exfiltrationPoint.transform.GetComponentsInChildren<Collider>().ToList();
        }

        public override string GetActionName() => ExfiltrationPoint.Settings.Name.McsLocalized();

        public override string GetActionTargetName(Vector3 myPlayerPos) => string.Format(Locales.GETACTIONTARGETNAME_TARGETNAME.McsLocalized(), Mathf.RoundToInt(Vector3.Distance(myPlayerPos, ExfiltrationPoint.gameObject.transform.position)));
        
        public override bool IsDisabled() => ExfiltrationPoint.Status switch
        {
            EExfiltrationStatus.NotPresent => true,
            _ => false
        };

        internal static Vector3? ExitFloor(string map, string name, Vector3 center)
        {
            bool At(Vector3 point) => (point - center).sqrMagnitude <= 0.25f;
            return (map, name) switch
            {
                ("Lighthouse", "Coastal_South_Road") when At(new(-295.8f, 11.86f, 420.6f)) => new(-282.1f, 6.02f, 422.2f),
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
            if (!box.enabled || !box.gameObject.activeInHierarchy || !NavGapDetector.Supported(point, out var floor)
                || !NavMesh.SamplePosition(floor, out var sample, 0.35f, -1) || !NavGapDetector.CanStand(sample.position)
                || TrapAvoidanceMgr.Blocked(sample.position, sample.position)) return false;
            result = sample.position;
            var body = result + Vector3.up * 0.75f;
            return (box.ClosestPoint(body) - body).sqrMagnitude < 0.0001f;
        }

        public override Vector3 GetPos()
        {
            var point = ExfiltrationPoint;
            var map = Singleton<EFT.GameWorld>.Instance?.MainPlayer?.Location;
            if (point != null && point.GetComponent<BoxCollider>() is { } box
                && ExitFloor(map, point.Settings.Name, box.bounds.center) is Vector3 floor && FloorInBox(box, floor, out var result)) return result;
            var aiExfiltrationPoint = FindAiExfiltrationPoint();
            if (aiExfiltrationPoint != null)
            {
                return aiExfiltrationPoint.Position;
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