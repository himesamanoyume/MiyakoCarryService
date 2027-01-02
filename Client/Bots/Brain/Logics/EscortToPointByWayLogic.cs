using DrakiaXYZ.BigBrain.Brains;
using EFT;
using MiyakoCarryService.Client.Extensions;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class EscortToPointByWayLogic : McsBotBaseLogic
    {
        private GoToSomePoint _baseLogic;

        public EscortToPointByWayLogic(BotOwner botOwner) : base(botOwner)
        {
            _baseLogic = new(botOwner);
        }

        public override void Update(CustomLayer.ActionData data)
        {
            if (Navigation.NavGapExecutor.ControlsMovement(BotOwner))
            {
                return;
            }

            if (BotOwner.GetMcsBotPlayerData()?.YieldToDoor() == true)
            {
                return;
            }

            var mcsBotPlayerData = BotOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData == null)
            {
                BotOwner.Sprint(true, false);
                _baseLogic.UpdateNodeByMain(null);
                return;
            }

            if (mcsBotPlayerData.TrainWaitUntil > 0f && !mcsBotPlayerData.BoardingTrain && mcsBotPlayerData.TrainExit != null
                && mcsBotPlayerData.TargetPos is { } platform && Navigation.NavBridge.Arrived(BotOwner.Position, platform, 2f))
            {
                return;
            }

            if (!mcsBotPlayerData.TargetPos.HasValue)
            {
                return;
            }

            if (mcsBotPlayerData.ClearanceStop is { } stop && Navigation.NavBridge.Arrived(BotOwner.Position, stop, 0.65f))
            {
                return;
            }

            if (mcsBotPlayerData.EscortStop is { } waiting && Navigation.NavBridge.Arrived(BotOwner.Position, waiting, 0.6f))
            {
                return;
            }

            if (mcsBotPlayerData.BrakeUntil > UnityEngine.Time.time)
            {
                if (BotOwner.GetPlayer.MovementContext.IsSprintEnabled)
                {
                    BotOwner.Mover.Sprint(false);
                }

                BotOwner.Steering.LookToMovingDirection();
                _baseLogic.ChecksWhileMoving(out _);
                BotOwner.GoToSomePointData.UpdateToGo(false, 0.45f);
                return;
            }
            var leadPlayer = mcsBotPlayerData.LeadPlayer;
            var botToLeaderSqrDistance = BotOwner.Position.McsSqrDistance(leadPlayer.Position);
            var botToTargetSqrDistance = BotOwner.Position.McsSqrDistance(mcsBotPlayerData.TargetPos.Value);
            var leaderToTargetSqrDistance = leadPlayer.Position.McsSqrDistance(mcsBotPlayerData.TargetPos.Value);
            BotOwner.Steering.LookToMovingDirection();

            var leaderMovementContext = leadPlayer.MovementContext;
            var botWithin50 = botToLeaderSqrDistance < 50f * 50f;
            var leaderRelativeSpeed = leaderMovementContext.MaxSpeed > 0f ? leaderMovementContext.CharacterMovementSpeed / leaderMovementContext.MaxSpeed : 0f;

            if (mcsBotPlayerData.EscortStop.HasValue || mcsBotPlayerData.ClearanceStop.HasValue
                || mcsBotPlayerData.EscortZone is Datas.TransitData { SurveyName: not null } survey && survey.Touching(leadPlayer)
                || mcsBotPlayerData.EscortZone != null && mcsBotPlayerData.EscortZone.Inside(leadPlayer.Position))
            {
                _baseLogic.ChecksWhileMoving(out _);
                BotOwner.GoToSomePointData.UpdateToGo(false, 1f, 1f);
            }
            else if (!BotOwner.Memory.HaveEnemy && botWithin50 && leaderMovementContext.IsInPronePose)
            {
                _baseLogic.ChecksWhileMoving(out _);
                BotOwner.BotLight?.TurnOff(false, true);
                BotOwner.GoToSomePointData.UpdateToGo(false, 0f, leaderMovementContext.PoseLevel);
            }
            else if (!BotOwner.Memory.HaveEnemy && botWithin50 && (leaderMovementContext.PoseLevel < 1f || leaderMovementContext.PoseLevel == 1f && leaderRelativeSpeed < 1f))
            {
                _baseLogic.ChecksWhileMoving(out _);
                BotOwner.BotLight?.TurnOff(false, true);
                BotOwner.GoToSomePointData.UpdateToGo(false, leaderMovementContext.CharacterMovementSpeed, leaderMovementContext.PoseLevel);
            }
            else if (WalkTerrain(mcsBotPlayerData, _baseLogic))
            {
                return;
            }
            else
            {
                if (leaderToTargetSqrDistance < botToTargetSqrDistance || botToLeaderSqrDistance <= 11f * 11f || botToLeaderSqrDistance >= 18f * 18f)
                {
                    BotOwner.Sprint(true, false);
                }
                else
                {
                    BotOwner.Sprint(false, false);
                }
                _baseLogic.UpdateNodeByMain(null);
            }
        }
    }
}
