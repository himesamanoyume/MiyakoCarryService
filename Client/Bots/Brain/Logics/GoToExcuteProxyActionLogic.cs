
using System;
using System.Threading.Tasks;
using Comfort.Common;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Extensions.ToIl2Cpp;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using MiyakoCarryService.Client.Events;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class GoToExcuteProxyActionLogic : McsBotBaseLogic
    {
        private GoToSomePoint _baseLogic;
        private int _currentLootingRetries = 0;
        private float _lastTimeCheckDistance = 0f;
        public GoToExcuteProxyActionLogic(BotOwner botOwner) : base(botOwner)
        {
            _baseLogic = new(botOwner);
        }

        public override void Update(CustomLayer.ActionData data)
        {
            if (Navigation.NavGapExecutor.ControlsMovement(BotOwner)) return;
            var mcsBotPlayerData = BotOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData == null)
            {
                BotOwner.Sprint(true, false);
                _baseLogic.UpdateNodeByMain(null);
                return;
            }

            if (mcsBotPlayerData.ProxyDoor is { } proxy && mcsBotPlayerData.HasIntent(Intents.ShouldInteractionProxyAction))
            {
                UpdateDoor(mcsBotPlayerData, proxy);
                return;
            }
            if (mcsBotPlayerData.D2Switch is { } d2 && mcsBotPlayerData.HasIntent(Intents.ShouldInteractionProxyAction)
                && UpdateD2(mcsBotPlayerData, d2)) return;
            if (mcsBotPlayerData.BrakeUntil > UnityEngine.Time.time)
            {
                BotOwner.Mover.Sprint(false);
                BotOwner.Steering.LookToMovingDirection();
                _baseLogic.ChecksWhileMoving(out _);
                BotOwner.GoToSomePointData.UpdateToGo(false, 0.45f);
                return;
            }
            var leadPlayer = mcsBotPlayerData.LeadPlayer;
            var botToLeaderSqrDistance = BotOwner.Position.McsSqrDistance(leadPlayer.Position);
            BotOwner.Steering.LookToMovingDirection();

            var leaderMovementContext = leadPlayer.MovementContext;
            var botWithin50 = botToLeaderSqrDistance < 50f * 50f;
            var leaderRelativeSpeed = leaderMovementContext.MaxSpeed > 0f ? leaderMovementContext.CharacterMovementSpeed / leaderMovementContext.MaxSpeed : 0f;

            if (!BotOwner.Memory.HaveEnemy && botWithin50 && leaderMovementContext.IsInPronePose)
            {
                _baseLogic.ChecksWhileMoving(out _);;
                BotOwner.BotLight?.TurnOff(false, true);
                BotOwner.GoToSomePointData.UpdateToGo(false, 0.4f, leaderMovementContext.PoseLevel);
            }
            else if (!BotOwner.Memory.HaveEnemy && botWithin50 && (leaderMovementContext.PoseLevel < 1f || leaderMovementContext.PoseLevel == 1f && leaderRelativeSpeed < 1f))
            {
                _baseLogic.ChecksWhileMoving(out _);;
                BotOwner.BotLight?.TurnOff(false, true);
                BotOwner.GoToSomePointData.UpdateToGo(false, Mathf.Max(0.4f, leaderMovementContext.CharacterMovementSpeed), leaderMovementContext.PoseLevel);
            }
            else
            {
                BotOwner.Sprint(true, false);
                _baseLogic.UpdateNodeByMain(null);
            }

            if (mcsBotPlayerData.IsTaskRunning || mcsBotPlayerData.D2Switch != null)
            {
                return;
            }

            if (_lastTimeCheckDistance < Time.time)
            {
                _currentLootingRetries++;
                if (_currentLootingRetries > 15)
                {
                    _currentLootingRetries = 0;
                    return;
                }

                _lastTimeCheckDistance = Time.time + 2f;

                var targetPos = mcsBotPlayerData.TargetPos;
                if (!targetPos.HasValue)
                {
                    _currentLootingRetries = 0;
                    _lastTimeCheckDistance = 0f;
                    return;
                }

                var offset = BotOwner.Position - targetPos.Value;
                var sqrDistance = BotOwner.Position.McsSqrDistance(targetPos.Value);

                if (mcsBotPlayerData.Player.Location == "RezervBase" && mcsBotPlayerData.ProxyTargetId == Navigation.NavBridge.PowerSwitchId
                    && mcsBotPlayerData.HasIntent(Intents.ShouldInteractionProxyAction))
                {
                    if (!Navigation.NavBridge.InPowerRoom(BotOwner.Position) || !Navigation.NavBridge.Arrived(BotOwner.Position, targetPos.Value, 0.65f)) return;
                    if (Singleton<GameWorld>.Instance.FindInteractableObjectData(mcsBotPlayerData.ProxyTargetId) is not SwitchData power
                        || !power.PowerStance(mcsBotPlayerData.Player.Location, out var stance) || power.Switch.DoorState != EDoorState.Shut
                        || !Navigation.NavBridge.Arrived(BotOwner.Position, stance, 0.65f) || !mcsBotPlayerData.Player.MovementContext.IsGrounded
                        || TrapAvoidanceMgr.Blocked(BotOwner.Position, BotOwner.Position, BotOwner))
                    {
                        InteractionCallback(mcsBotPlayerData);
                        mcsBotPlayerData.MoveResetRequested = true;
                        return;
                    }
                }
                if (mcsBotPlayerData.Player.Location == "laboratory" && mcsBotPlayerData.HasIntent(Intents.ShouldInteractionProxyAction)
                    && Singleton<GameWorld>.Instance.FindInteractableObjectData(mcsBotPlayerData.ProxyTargetId) is SwitchData { CabinButton: true } cabin
                    && !cabin.CabinFloor(BotOwner.Position, out _, true))
                {
                    if (!cabin.CabinFloor(BotOwner.Position, out _))
                    {
                        BotOwner.StopMove();
                        InteractionCallback(mcsBotPlayerData);
                        mcsBotPlayerData.MoveResetRequested = true;
                    }
                    return;
                }
                if (sqrDistance <= 9f && Math.Abs(offset.y) < 3f
                    && (mcsBotPlayerData.QuestZone == null || mcsBotPlayerData.QuestZone.Inside(BotOwner.Position)))
                {
                    BotOwner.SetTargetMoveSpeed(0f);
                    BotOwner.Steering.LookToPoint(targetPos.Value);
                    StartExcuteProxyAction().McsHandleExceptions();
                    return;
                }

                if (sqrDistance <= 25f)
                {
                    BotOwner.SetTargetMoveSpeed(1f);
                    BotOwner.Steering.LookToMovingDirection();
                    BotOwner.Mover.Sprint(false);
                }
            }
        }

        private bool UpdateD2(McsBotPlayerData state, SwitchData data)
        {
            var device = data.Switch;
            var now = Time.time;
            var player = state.Player;
            var map = player.Location;
            var at = BotOwner.Position;
            if (device == null || device.Id != state.ProxyTargetId || !device.isActiveAndEnabled || !state.TargetPos.HasValue
                || map != "RezervBase" || state.D2Deadline > 0f && now >= state.D2Deadline)
            {
                FinishDoor(state, false);
                return true;
            }
            if (state.D2Deadline > 0f)
            {
                BotOwner.StopMove();
                if (now < state.D2Review || player.MovementContext.CanInteract != null || device.DoorState != EDoorState.Open) return true;
                state.D2Review = now + 0.5f;
                if (state.D2Next != null)
                {
                    if (!SwitchData.LinkedD2(map, device, out var next) || next != state.D2Next)
                    {
                        FinishDoor(state, false);
                        return true;
                    }
                    var button = next.GetData();
                    if (button == null || !button.D2Ready(map, false, out _) || !button.D2Stance(out var stance)
                        || TrapAvoidanceMgr.Blocked(stance, stance, BotOwner)) return true;
                    state.DoorAttempts = 0;
                    BotOwner.Mover._lastTimePosChanged = now;
                    state.D2Switch = button;
                    state.ProxyTargetId = next.Id;
                    state.TargetPos = stance;
                    state.D2Next = null;
                    state.D2Review = state.D2Deadline = 0f;
                    state.MoveResetRequested = true;
                    return true;
                }
                if (device.Id == SwitchData.D2Button)
                {
                    state.D2Review = now + 1.5f;
                    if (state.D2Submitted == null || state.D2Submitted != device.ExfiltrationPoint
                        || player.ExfiltrationPoint != null && player.ExfiltrationPoint != state.D2Submitted)
                    {
                        FinishDoor(state, false);
                        return true;
                    }
                    if (!state.D2Submitted.isActiveAndEnabled || state.D2Submitted.ExtendedCollider != null && state.D2Submitted.ExtendedCollider.enabled
                        || !Navigation.NavBridge.Arrived(at, state.TargetPos.Value, 0.8f)
                        || !SwitchData.LinkedD2(map, device.PreviousSwitch, out var current) || current != device
                        || device.ExfiltrationPoint.Status != EExfiltrationStatus.RegularMode
                        || !device.ExfiltrationPoint.GetData().TryFloor(BotOwner, null, out var floor)
                        || !TriggerData.ClearLeg(BotOwner, at, floor, SwitchData.D2Exit, 25f)) return true;
                }
                FinishDoor(state, true);
                return true;
            }
            if (!Navigation.NavBridge.Arrived(at, state.TargetPos.Value, 0.6f))
            {
                if (BotOwner.Mover._lastTimePosChanged + 8f >= now) return false;
                state.MoveResetRequested = true;
                BotOwner.Mover._lastTimePosChanged = now;
                if (++state.DoorAttempts >= 3) FinishDoor(state, false);
                return true;
            }
            BotOwner.StopMove();
            var handle = device.GetViewDirection(at);
            BotOwner.Steering.LookToPoint(handle);
            if (!data.D2Ready(map, state.D2Next != null, out var linked) || linked != state.D2Next
                || !data.D2Stance(out var actual) || !Navigation.NavBridge.Arrived(at, actual, 0.6f)
                    && (device.Id != SwitchData.D2Button || !SwitchData.PanelFloor(at, device.GetInteractionPosition(device.transform.position), actual))
                || !player.MovementContext.IsGrounded || !data.AtPanel(player) || !NavGapDetector.CanStand(at)
                || TrapAvoidanceMgr.Blocked(at, at, BotOwner) || (handle - at).sqrMagnitude > 6.25f
                || Physics.Linecast(at + Vector3.up, handle, out var wall, LayersMaskController.PlayerStaticCollisionsMask,
                    QueryTriggerInteraction.Ignore) && wall.collider.GetComponentInParent<Switch>() != device)
            {
                FinishDoor(state, false);
                return true;
            }
            if (player.MovementContext.CanInteract != null || Vector3.Angle(Vector3.ProjectOnPlane(handle - at, Vector3.up), player.MovementContext.PlayerRealForward) > 35f)
            {
                if (state.D2Review == 0f) state.D2Review = now + 5f;
                if (now >= state.D2Review) FinishDoor(state, false);
                return true;
            }
            state.D2Submitted = device.Id == SwitchData.D2Button ? device.ExfiltrationPoint : null;
            state.D2Deadline = now + (device.Id == SwitchData.D2Button ? 75f : linked != null ? 45f : 10f);
            state.D2Review = now + 0.25f;
            try { player.ExecuteInteraction(device, new InteractionResult(EInteractionType.Open)); }
            catch (Exception e)
            {
                McsLogger.LogError(e);
                FinishDoor(state, false);
            }
            return true;
        }

        private void UpdateDoor(McsBotPlayerData state, DoorData data)
        {
            var door = data.Door;
            var now = Time.time;
            if (door == null || !door.isActiveAndEnabled || !door.Operatable || !state.TargetPos.HasValue || door.DoorState == EDoorState.Open)
            {
                FinishDoor(state, door != null && door.DoorState == EDoorState.Open);
                return;
            }
            if (state.DoorDeadline > 0f)
            {
                if (now < state.DoorDeadline) return;
                data.Release(BotOwner);
                if (state.ClearingGate || ++state.DoorAttempts >= 3 || !data.TryApproach(BotOwner, out var next, state.TargetPos))
                {
                    FinishDoor(state, false);
                    return;
                }
                state.TargetPos = next;
                state.DoorDeadline = 0f;
                state.MoveResetRequested = true;
                return;
            }
            var at = BotOwner.Position;
            state.ClearingGate = DoorData.WoodsGate(state.Player.Location, door.Id, door.GetViewDirection(at));
            var overrun = state.ClearingGate && DoorData.GateOverrun(at, state.TargetPos.Value);
            if (!overrun && !Navigation.NavBridge.Arrived(at, state.TargetPos.Value, state.ClearingGate ? 0.25f : 0.4f))
            {
                BotOwner.GoToSomePointData.UpdateToGo(false, 0.9f);
                BotOwner.Steering.LookToMovingDirection();
                if (BotOwner.Mover._lastTimePosChanged + 8f < now) state.DoorDeadline = now;
                return;
            }
            BotOwner.StopMove();
            if (state.ClearingGate && (!state.Player.MovementContext.IsGrounded || state.Player.CurrentManagedState?.TryCast<IdlePlayerState>() == null))
            {
                if (BotOwner.Mover._lastTimePosChanged + 5f < now) FinishDoor(state, false);
                return;
            }
            if (state.ClearingGate && (at.z < 66.45f || state.Player.ExfiltrationPoint != null
                || overrun && !NavGapDetector.Corridor(state.TargetPos.Value, at, 1.75f, BotOwner)
                || !NavGapDetector.CanStand(at) || TrapAvoidanceMgr.Blocked(at, at, BotOwner)))
            {
                FinishDoor(state, false);
                return;
            }
            var handle = door.GetViewDirection(at);
            BotOwner.Steering.LookToPoint(handle);
            if (door.DoorState is not (EDoorState.Locked or EDoorState.Shut) || state.Player.MovementContext.CanInteract != null
                || !data.CanReachHandle(at, state.ClearingGate) || Vector3.Angle(Vector3.ProjectOnPlane(handle - at, Vector3.up), state.Player.MovementContext.PlayerRealForward) > 35f
                || !data.Reserve(BotOwner))
            {
                if (BotOwner.Mover._lastTimePosChanged + 5f < now) state.DoorDeadline = now;
                return;
            }
            // 仅显式代理命令沿用 MCS 的免钥匙开门；后续按真实门状态确认，旧回调不改新命令。
            state.DoorDeadline = now + 5f;
            try
            {
                data.Open(BotOwner);
            }
            catch (Exception e)
            {
                McsLogger.LogError(e);
                FinishDoor(state, false);
            }
        }

        private void FinishDoor(McsBotPlayerData state, bool success)
        {
            BotOwner.StopMove();
            state.RemoveIntent(Intents.ShouldInteractionProxyAction);
            state.TargetPos = null;
            state.ProxyTargetId = null;
            state.MoveResetRequested = true;
            BotOwner.TalkMsg(new McsMsg { PhraseTrigger = success ? EPhraseTrigger.OnPosition : EPhraseTrigger.Negative });
        }

        private async Task StartExcuteProxyAction()
        {
            var mcsBotPlayerData = BotOwner.GetMcsBotPlayerData();
            try
            {
                if (mcsBotPlayerData == null)
                {
                    return;
                }

                BotOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.OnPosition
                });

                mcsBotPlayerData.IsTaskRunning = true;
                if (mcsBotPlayerData.HasIntent(Intents.ShouldQuestProxyAction))
                {
                    BotOwner.SetPose(0f);
                    mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldHoldPosition);
                    await QuestProxyActionReadyToStart();
                }
                else if (mcsBotPlayerData.HasIntent(Intents.ShouldInteractionProxyAction))
                {
                    BotOwner.SetPose(1f);
                    mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldHoldPosition);
                    var interactableObjectData = Singleton<GameWorld>.Instance.FindInteractableObjectData(mcsBotPlayerData.ProxyTargetId);
                    if (interactableObjectData == null)
                    {
                        InteractionCallback(mcsBotPlayerData);
                        return;
                    }

                    var interactionResult = new InteractionResult(EInteractionType.Open);
                    if (interactableObjectData is SwitchData switchData)
                    {
                        var version = mcsBotPlayerData.IntentVersion;
                        mcsBotPlayerData.Player.ExecuteInteraction(switchData.Switch, interactionResult);
                        await Task.Delay(1000);
                        if (mcsBotPlayerData.IntentVersion == version) InteractionCallback(mcsBotPlayerData);
                    }
                }
                else if (mcsBotPlayerData.HasIntent(Intents.ShouldStationaryWeaponProxyAction))
                {
                    var stationaryWeaponData = Singleton<GameWorld>.Instance.FindInteractableObjectData(mcsBotPlayerData.ProxyTargetId) as StationaryWeaponData;
                    if (stationaryWeaponData == null || stationaryWeaponData.StationaryWeapon == null)
                    {
                        InteractionCallback(mcsBotPlayerData);
                        return;
                    }

                    var stationary = BotOwner.WeaponManager.Stationary;
                    var stationaryWeaponLink = stationaryWeaponData.StationaryWeaponLink;
                    if (stationaryWeaponLink == null)
                    {
                        InteractionCallback(mcsBotPlayerData);
                        return;
                    }
                    else
                    {
                        stationary.SetTargetStationary(stationaryWeaponLink);
                    }
                    
                    mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldUseStationaryWeapon, Intents.ShouldHoldPosition);
                    mcsBotPlayerData.TargetPos = null;
                }
            }
            catch (Exception e)
            {
                McsLogger.LogError(e);
            }
            finally
            {
                if (mcsBotPlayerData != null)
                {
                    mcsBotPlayerData.IsTaskRunning = false;
                }
            }
        }

        private void InteractionCallback(McsBotPlayerData mcsBotPlayerData)
        {
            mcsBotPlayerData.RemoveIntent([Intents.ShouldInteractionProxyAction, Intents.ShouldQuestProxyAction, Intents.ShouldLootProxyAction, Intents.ShouldHoldPosition, Intents.ShouldUseStationaryWeapon, Intents.ShouldStationaryWeaponProxyAction]);
            mcsBotPlayerData.TargetPos = null;
            mcsBotPlayerData.ProxyTargetId = null;
        }

        private async Task QuestProxyActionReadyToStart()
        {
            var mcsBotPlayerData = BotOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData == null)
            {
                return;
            }

            var isMySquadMember = McsMgr.IsMcsMemberPlayer(mcsBotPlayerData.Player.ProfileId, out var mcsLeadPlayer);
            var mcsBotPlayer = mcsBotPlayerData.Player;
            if (mcsBotPlayer == null)
            {
                return;
            }

            if (MiyakoCarryServicePlugin.FikaInstalled && !isMySquadMember)
            {
                EventMgr.Notify(new QuestProxyCommandCallbackHandleFikaEvent
                {
                    McsLeadPlayerId = mcsBotPlayerData.LeadPlayer.ProfileId,
                    McsBotPlayerId = mcsBotPlayer.ProfileId,
                    TargetId = mcsBotPlayerData.ProxyTargetId
                });
            }
            else
            {
                var questData = QuestDataMgr.FindQuestData(mcsBotPlayerData.ProxyTargetId);
                if (questData != null)
                {
                    await questData.ForceCompleteQuest(mcsBotPlayer);
                }
            }
        }
    }
}
