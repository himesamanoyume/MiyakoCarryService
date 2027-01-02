using System;
using EFT;
using EFT.Interactive;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;
using MiyakoCarryService.Client.Bots.Navigation;

namespace MiyakoCarryService.Client.Datas
{
    public class SwitchData : InteractableObjectData
    {
        private WeakReference<Switch> _switchRef;
        public Switch Switch => _switchRef.TryGetTarget(out var @switch) ? @switch : null;

        public SwitchData(Switch @switch) : base()
        {
            _switchRef = new WeakReference<Switch>(@switch);
        }

        public override string GetActionName() => Switch.ContextMenuTip is "EXFIL_button_call" or "EXFIL_button_floor"
            ? $"{Switch.ContextMenuTip.McsLocalized()} ({Switch.Id})" : Classification.ImportantSwitchIdsInfo.TryGetValue(Switch.Id, out var info) ? info.McsLocalized() : Locales.SWITCH.McsLocalized();

        public override string GetActionTargetName(Vector3 myPlayerPos) => string.Format(Locales.GETACTIONTARGETNAME_TARGETNAME.McsLocalized(), Mathf.RoundToInt(Vector3.Distance(myPlayerPos, Switch.transform.position)));

        public override bool IsDisabled() => false;

        public override void Dispose()
        {
            base.Dispose();
            _switchRef = null;
        }

        internal const string LiftCommand = "LabsPowerCall";
        internal const string Drain = "00415";
        internal const string DrainExit = "lab_Under_Storage_Collector";

        internal static bool LabRelay(string map, string id) => map == "laboratory" && id is "00414" or "00401" or "00406" or "00411";
        internal static bool FloorButton(string id) => id is "00403" or "00408" or "00412";

        internal static string LabExit(string map, string id) => map != "laboratory" ? null : id switch
        {
            "autoId_00632_EXFIL" => "lab_Hangar_Gate",
            "autoId_00014_EXFIL" => "lab_Parking_Gate",
            Drain => DrainExit,
            "00409" or "00410" => "lab_Elevator_Med",
            "00404" or "00405" => "lab_Elevator_Main",
            "autoId_00007_EXFIL" or "00402" => "lab_Elevator_Cargo",
            _ => null
        };

        internal static bool LiftChain(string name, string power, string call, string relay, string floor) =>
            (name, power, call, relay, floor) is ("lab_Elevator_Med", "00409", "00410", "00411", "00412")
                or ("lab_Elevator_Main", "00404", "00405", "00406", "00408")
                or ("lab_Elevator_Cargo", "autoId_00007_EXFIL", "00402", "00401", "00403");

        private static Switch Next(Switch device, EInteractionType operation)
        {
            if (device == null || device.NextSwitches is not { Length: 1 } links || links[0]?.Operation != operation)
            {
                return null;
            }

            var next = links[0].Switch;
            return next != null && next.PreviousSwitch == device ? next : null;
        }

        internal static bool Lift(ExfiltrationPoint exit, out Switch call)
        {
            call = null;
            if (exit == null || !exit.isActiveAndEnabled || exit.Settings?.ExfiltrationType != EExfiltrationType.Manual
                || exit.Switch is not { ContextMenuTip: "EXFIL_button_floor", TargetStatus: EExfiltrationStatus.Countdown } floor
                || floor.ExfiltrationPoint != exit || floor.PreviousSwitch is not { TargetStatus: EExfiltrationStatus.AwaitsManualActivation } relay
                || relay.ExfiltrationPoint != exit || relay.PreviousSwitch is not { ContextMenuTip: "EXFIL_button_call" } outside
                || outside.PreviousSwitch is not { ContextMenuTip: "EXFIL_button_elevator" } power
                || !LiftChain(exit.Settings.Name, power.Id, outside.Id, relay.Id, floor.Id)
                || Next(power, EInteractionType.Unlock) != outside || Next(outside, EInteractionType.Open) != relay
                || Next(relay, EInteractionType.Unlock) != floor)
            {
                return false;
            }

            call = outside;
            return true;
        }

        internal static bool Called(ExfiltrationPoint exit) => Lift(exit, out var call) && call.DoorState == EDoorState.Open
            && exit.Status == EExfiltrationStatus.AwaitsManualActivation && exit.ExtendedCollider?.enabled != true
            && exit.Switch.PreviousSwitch.DoorState == EDoorState.Open && exit.Switch.DoorState == EDoorState.Shut
            && (exit.Switch.Door == null || exit.Switch.Door.DoorState == EDoorState.Open);

        internal bool LabLink(string map, out ExfiltrationPoint exit, out Switch call)
        {
            exit = null;
            call = null;
            var device = Switch;
            if (device == null || !device.isActiveAndEnabled || LabExit(map, device.Id) is not { } name)
            {
                return false;
            }

            if (device.ContextMenuTip is "EXFIL_button_call" or "EXFIL_button_elevator")
            {
                var outside = device.ContextMenuTip == "EXFIL_button_call" ? device : Next(device, EInteractionType.Unlock);
                exit = Next(outside, EInteractionType.Open)?.ExfiltrationPoint;
                return Lift(exit, out call) && exit.Settings.Name == name && outside == call && (device == call || device == call.PreviousSwitch);
            }
            var trigger = device;
            if (device.Id == Drain)
            {
                trigger = Next(device, EInteractionType.Open);
                if (device.ContextMenuTip != "EXFIL_button_pump" || trigger == null || trigger.Id != "00414")
                {
                    return false;
                }
            }
            else if (device.ContextMenuTip != "EXFIL_button_gates")
            {
                return false;
            }

            exit = trigger.ExfiltrationPoint;
            return exit != null && exit.isActiveAndEnabled && exit.Settings?.Name == name && exit.Switch == trigger
                && trigger.TargetStatus == EExfiltrationStatus.RegularMode;
        }

        internal bool LabReady(Player lead, bool linked, out Switch call)
        {
            call = null;
            if (lead == null || !LabLink(lead.Location, out var exit, out call) || !Switch.HasAuthority || !Switch.Operatable
                || Switch.DoorState != EDoorState.Shut || exit.Status != EExfiltrationStatus.UncompleteRequirements
                || !exit.InfiltrationMatch(lead))
            {
                return false;
            }

            if (call == null)
            {
                return !linked && (Switch.Id != Drain || exit.Switch.DoorState == EDoorState.Shut);
            }

            if (exit.Switch.DoorState != EDoorState.Locked || exit.Switch.PreviousSwitch.DoorState != EDoorState.Shut)
            {
                return false;
            }

            return Switch == call ? !linked && call.PreviousSwitch.DoorState == EDoorState.Open : call.DoorState == EDoorState.Locked;
        }

        internal bool LabStance(BotOwner owner, out Vector3 stance)
        {
            stance = default;
            var device = Switch;
            if (device == null)
            {
                return false;
            }

            var handle = device.GetViewDirection(owner.Position);
            var anchor = device.GetInteractionPosition(owner.Position);
            for (var i = 0; i < 10; i++)
            {
                var candidate = i == 0 && device.Id == Drain ? NavBridge.DrainFoot : i <= 1 ? anchor
                    : handle + Quaternion.Euler(0f, (i - 2) * 45f, 0f) * Vector3.forward * 0.9f;
                if (!Physics.Raycast(candidate + Vector3.up * 0.5f, Vector3.down, out var hit, 2.7f,
                    LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore) || hit.normal.y < 0.75f
                    || !NavMesh.SamplePosition(hit.point, out var mesh, 0.3f, -1) || !NavGapDetector.CanStand(mesh.position)
                    || !NavGapDetector.Supported(mesh.position, out var foot) || !NavBridge.Arrived(foot, mesh.position, 0.25f)
                    || TrapAvoidanceMgr.Blocked(mesh.position, mesh.position, owner) || !AtLabHandle(mesh.position))
                {
                    continue;
                }

                stance = mesh.position;
                return true;
            }
            return false;
        }

        internal bool AtLabHandle(Vector3 at)
        {
            var handle = Switch.GetViewDirection(at);
            return (handle - at).sqrMagnitude <= 6.25f && Mathf.Abs(handle.y - at.y) <= 2.1f
                && (!Physics.Linecast(at + Vector3.up, handle, out var wall, LayersMaskController.PlayerStaticCollisionsMask,
                    QueryTriggerInteraction.Ignore) || wall.collider.GetComponentInParent<Switch>() == Switch);
        }

        internal const string D2Lever = "autoId_00000_D2_LEVER";
        internal const string D2Button = "00453";
        internal const string D2Exit = "EXFIL_Bunker_D2";
        internal const string D2Command = "D2Linked";

        internal static bool D2Pair(string map, string lever, string button, string exit) =>
            map == "RezervBase" && lever == D2Lever && button == D2Button && exit == D2Exit;

        internal static bool LinkedD2(string map, Switch lever, out Switch button)
        {
            button = null;
            if (lever == null || !lever.isActiveAndEnabled || lever.ContextMenuTip != "TIP_POWER_D2"
                || lever.NextSwitches is not { Length: 1 } links || links[0]?.Operation != EInteractionType.Unlock)
            {
                return false;
            }

            button = links[0].Switch;
            if (button == null || !button.isActiveAndEnabled || button.PreviousSwitch != lever || button.ContextMenuTip != "TIP_PRESS_D2")
            {
                return false;
            }

            var exit = button.ExfiltrationPoint;
            return exit != null && D2Pair(map, lever.Id, button.Id, exit.Settings?.Name) && exit.Switch == button
                && exit.Settings.ExfiltrationType == EExfiltrationType.Individual && button.TargetStatus == EExfiltrationStatus.RegularMode;
        }

        internal bool D2Ready(string map, bool linked, out Switch next)
        {
            next = null;
            var device = Switch;
            if (map != "RezervBase" || device == null || !device.isActiveAndEnabled || !device.HasAuthority || !device.Operatable
                || device.DoorState != EDoorState.Shut)
            {
                return false;
            }

            if (device.Id == D2Lever)
            {
                if (!linked)
                {
                    return device.ContextMenuTip == "TIP_POWER_D2";
                }

                return LinkedD2(map, device, out next) && next.DoorState == EDoorState.Locked
                    && next.ExfiltrationPoint.Status == EExfiltrationStatus.UncompleteRequirements;
            }
            return !linked && device.Id == D2Button && LinkedD2(map, device.PreviousSwitch, out var button) && button == device
                && device.PreviousSwitch.DoorState == EDoorState.Open && device.ExfiltrationPoint.Status == EExfiltrationStatus.UncompleteRequirements;
        }

        internal bool AtPanel(Player player)
        {
            var point = player.ExfiltrationPoint;
            var device = Switch;
            if (device == null)
            {
                return false;
            }

            if (point == null)
            {
                return device.Id != D2Button || device.ExfiltrationPoint != null
                && device.ExfiltrationPoint.GetComponent<BoxCollider>() is { enabled: true } box && box.gameObject.activeInHierarchy
                && !TriggerData.LiveContact(player, box) && !TriggerData.BodyContact(player, box, player.Position);
            }

            if (device.Id != D2Button || device.ExfiltrationPoint != point || !point.isActiveAndEnabled
                || player.Side is not (EPlayerSide.Usec or EPlayerSide.Bear) || point.Status != EExfiltrationStatus.UncompleteRequirements
                || point.GetComponent<BoxCollider>() is not { enabled: true } main || !main.gameObject.activeInHierarchy
                || point.ExtendedCollider is not { } outer || outer == main || !point.Entered.Contains(player)
                || !point.InfiltrationMatch(player) || point.HasMetRequirements(player.ProfileId)
                || point.Requirements is not { Length: 1 } || point.Requirements[0] is not WorldEventRequirement)
            {
                return false;
            }

            return TriggerData.LiveContact(player, outer) && !TriggerData.LiveContact(player, main)
                && !TriggerData.BodyContact(player, main, player.Position);
        }

        internal static bool PanelFloor(Vector3 at, Vector3 handle, Vector3 original)
        {
            var offset = at - handle;
            return offset.x * offset.x + offset.z * offset.z <= 0.64f && offset.y is >= -2.05f and <= 0f
                && Mathf.Abs(at.y - original.y) <= 0.3f && (at - original).sqrMagnitude >= 0.04f;
        }

        internal bool TryPanelFloor(BotOwner owner, Vector3 original, out Vector3[] route)
        {
            route = null;
            if (!D2Ready(owner.GetPlayer.Location, false, out _) || Switch.Id != D2Button
                || !NavBridge.Arrived(original, NavBridge.D2ButtonFloor, 0.5f) || Mgrs.TrapAvoidanceMgr.Current is not { } traps)
            {
                return false;
            }

            var handle = Switch.GetInteractionPosition(Switch.transform.position);
            var tested = new System.Collections.Generic.List<Vector3>(3);
            for (var i = 0; i < 8 && tested.Count < 3; i++)
            {
                var probe = new Vector3(handle.x, original.y, handle.z) + Quaternion.Euler(0f, 45f * i, 0f) * Vector3.forward * 0.55f;
                if (!NavMesh.SamplePosition(probe, out var mesh, 0.32f, -1) || !PanelFloor(mesh.position, handle, original)
                    || tested.Exists(p => (p - mesh.position).sqrMagnitude < 0.04f) || !NavGapDetector.CanStand(mesh.position)
                    || !NavGapDetector.Supported(mesh.position, out _) || Switch.ExfiltrationPoint.GetData().Inside(mesh.position))
                {
                    continue;
                }

                tested.Add(mesh.position);
                if (!NavBridge.TryLeg(owner.Position, mesh.position, out var leg) || !NavBridge.Arrived(leg[^1], mesh.position, 0.1f)
                    || !PanelFloor(leg[^1], handle, original) || !NavGapDetector.CanStand(leg[^1]) || !NavGapDetector.Supported(leg[^1], out _)
                    || traps.FirstBarrier(owner, owner.Position, leg, out _) || !traps.ClearDetour(owner, leg, string.Empty))
                {
                    continue;
                }

                route = leg;
                return true;
            }
            return false;
        }

        internal bool D2Stance(out Vector3 stance)
        {
            stance = default;
            var device = Switch;
            if (device == null || device.Id is not (D2Lever or D2Button))
            {
                return false;
            }

            var point = device.Id == D2Lever ? NavBridge.D2LeverFloor : NavBridge.D2ButtonFloor;
            if (!NavMesh.SamplePosition(point, out var mesh, 0.4f, -1) || !NavBridge.Arrived(point, mesh.position, 0.4f)
                || !NavGapDetector.Supported(mesh.position, out var floor) || !NavBridge.Arrived(mesh.position, floor, 0.3f)
                || !NavGapDetector.CanStand(mesh.position) || !NavBridge.Arrived(mesh.position, device.GetInteractionPosition(mesh.position), 0.9f))
            {
                return false;
            }

            stance = mesh.position;
            return true;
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
                || !NavGapDetector.Supported(mesh.position, out _) || !NavGapDetector.CanStand(mesh.position))
            {
                return false;
            }

            stance = mesh.position;
            return true;
        }

        internal bool CabinButton => Switch != null && Switch.ExfiltrationPoint is { } exit && exit.Switch == Switch
            && exit.Settings.ExfiltrationType == EExfiltrationType.Manual && Switch.TargetStatus == EExfiltrationStatus.Countdown;

        internal bool CabinFloor(Vector3 at, out Vector3 floor, bool requireInside = false)
        {
            floor = default;
            var button = Switch;
            if (!CabinButton || !FloorButton(button.Id) || !button.HasAuthority || !button.Operatable || !Called(button.ExfiltrationPoint) || button.ExfiltrationPoint is not { Status: EExfiltrationStatus.AwaitsManualActivation } exit
                || button.PreviousSwitch is not { DoorState: EDoorState.Open } relay || relay.ExfiltrationPoint != exit
                || button.Door != null && button.Door.DoorState != EDoorState.Open || exit.ExtendedCollider != null && exit.ExtendedCollider.enabled
                || exit.GetComponent<BoxCollider>() is not { enabled: true } box)
            {
                return false;
            }

            var panel = button.transform.position;
            if (requireInside)
            {
                return (box.ClosestPoint(at + Vector3.up * 0.75f) - at - Vector3.up * 0.75f).sqrMagnitude < 0.0001f
                && Vector3.ProjectOnPlane(panel - at, Vector3.up).sqrMagnitude <= 1.96f && ExfilData.FloorInBox(box, at, out floor);
            }

            if (ExfilData.CabinSill(exit.Settings.Name, box.bounds.center, out var outside, out var inside)
                && !exit.GetData().Inside(at) && ExfilData.FloorInBox(box, inside, out floor)
                && NavBridge.Arrived(inside, floor, 0.3f) && NavGapDetector.Corridor(outside, floor, 1.25f))
            {
                return true;
            }

            var dir = Vector3.ProjectOnPlane(box.bounds.center - panel, Vector3.up).normalized;
            foreach (var distance in new[] { 0.75f, 0.95f, 0.6f, 1.15f })
            {
                var probe = panel + dir * distance;
                probe.y = at.y;
                if (ExfilData.FloorInBox(box, probe, out floor) && Mathf.Abs(floor.y - at.y) <= 0.35f
                    && (Bots.Navigation.NavBridge.Arrived(at, floor, 0.4f) || Bots.Navigation.NavBridge.TryLeg(at, floor, out var leg)
                        && NavGapDetector.PathLength(leg) <= 6f))
                {
                    return true;
                }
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

                if (NavMesh.SamplePosition(samplePos, out var hit, 1f, -1))
                {
                    return hit.position;
                }
            }
            return center;
        }

        public override string Id() => Switch.Id;

        public override bool IsProxyActionDisabled() => Switch == null || !Switch.Operatable || Switch.DoorState != EDoorState.Shut
            || Switch.Id == D2Button && Switch.ContextMenuTip == "TIP_PRESS_D2" && !D2Ready("RezervBase", false, out _);

        public override InteractableObject GetInteractiveObject() => Switch;
    }
}