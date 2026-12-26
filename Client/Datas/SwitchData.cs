using System;
using EFT.Interactive;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Datas
{
    public class SwitchData : InteractableObjectData
    {
        private WeakReference<Switch> _switchRef;
        public Switch Switch => _switchRef.TryGetTarget(out var @switch) ? @switch : null;

        public SwitchData(Switch @switch): base()
        {
            _switchRef = new WeakReference<Switch>(@switch);
        }

        public override string GetActionName() => Classification.ImportantSwitchIdsInfo.TryGetValue(Switch.Id, out var info) ? info.McsLocalized() : Locales.SWITCH.McsLocalized();

        public override string GetActionTargetName(Vector3 myPlayerPos) => string.Format(Locales.GETACTIONTARGETNAME_TARGETNAME.McsLocalized(), Mathf.RoundToInt(Vector3.Distance(myPlayerPos, Switch.transform.position)));

        public override bool IsDisabled() => false;

        public override void Dispose()
        {
            base.Dispose();
            _switchRef = null;
        }

        internal bool PowerStance(string map, out Vector3 stance)
        {
            stance = default;
            var button = Switch;
            var point = Bots.Navigation.NavBridge.PowerSwitch;
            if (map != "RezervBase" || button == null || button.Id != Bots.Navigation.NavBridge.PowerSwitchId
                || button.ExfiltrationPoint?.Settings.Name != "EXFIL_Bunker" || !button.isActiveAndEnabled || !button.Operatable
                || (button.GetInteractionPosition(point) - point).sqrMagnitude > 2.56f
                || !NavMesh.SamplePosition(point, out var mesh, 0.4f, -1) || !Bots.Navigation.NavBridge.InPowerRoom(mesh.position)
                || !NavGapDetector.Supported(mesh.position, out _) || !NavGapDetector.CanStand(mesh.position)) return false;
            stance = mesh.position;
            return true;
        }

        internal bool CabinButton => Switch != null && Switch.ExfiltrationPoint is { } exit && exit.Switch == Switch
            && exit.Settings.ExfiltrationType == EExfiltrationType.Manual && Switch.TargetStatus == EExfiltrationStatus.Countdown;

        internal bool CabinFloor(Vector3 at, out Vector3 floor, bool requireInside = false)
        {
            floor = default;
            var button = Switch;
            if (!CabinButton || button.ExfiltrationPoint is not { Status: EExfiltrationStatus.AwaitsManualActivation } exit
                || button.PreviousSwitch is not { DoorState: EDoorState.Open } relay || relay.ExfiltrationPoint != exit
                || button.Door != null && button.Door.DoorState != EDoorState.Open || exit.ExtendedCollider != null && exit.ExtendedCollider.enabled
                || exit.GetComponent<BoxCollider>() is not { enabled: true } box) return false;
            var panel = button.transform.position;
            if (requireInside) return (box.ClosestPoint(at + Vector3.up * 0.75f) - at - Vector3.up * 0.75f).sqrMagnitude < 0.0001f
                && Vector3.ProjectOnPlane(panel - at, Vector3.up).sqrMagnitude <= 1.96f && ExfilData.FloorInBox(box, at, out floor);
            var dir = Vector3.ProjectOnPlane(box.bounds.center - panel, Vector3.up).normalized;
            foreach (var distance in new[] { 0.75f, 0.95f, 0.6f, 1.15f })
            {
                var probe = panel + dir * distance;
                probe.y = at.y;
                if (ExfilData.FloorInBox(box, probe, out floor) && Mathf.Abs(floor.y - at.y) <= 0.35f
                    && (Bots.Navigation.NavBridge.Arrived(at, floor, 0.4f) || Bots.Navigation.NavBridge.TryLeg(at, floor, out var leg)
                        && NavGapDetector.PathLength(leg) <= 6f)) return true;
            }
            return false;
        }

        public override Vector3 GetPos()
        {
            var center = Switch.transform.position;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                if (NavMesh.SamplePosition(center, out var hit, 1f, -1))
                {
                    return hit.position;
                }
            }
            for (int attempt = 0; attempt < 30; attempt++)
            {
                var samplePos = new Vector3(
                    center.x + MyExtensions.Random(-1, 1),
                    center.y + MyExtensions.Random(-1, 1),
                    center.z + MyExtensions.Random(-1, 1)
                );

                if (NavMesh.SamplePosition(samplePos , out var hit, 1f, -1))
                {
                    return hit.position;
                }
            }
            return center;
        }

        public override string Id() => Switch.Id;

        public override bool IsProxyActionDisabled() => Switch.DoorState is not EDoorState.Shut;

        public override InteractableObject GetInteractiveObject() => Switch;
    }
}