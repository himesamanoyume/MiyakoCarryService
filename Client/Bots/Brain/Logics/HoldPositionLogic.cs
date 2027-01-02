
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using MiyakoCarryService.Client.Extensions;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class HoldPositionLogic : McsBotBaseLogic
    {
        private HoldPositionOverrideLogic _baseLogic;

        public HoldPositionLogic(BotOwner botOwner) : base(botOwner)
        {
            _baseLogic = new(botOwner);
        }

        public override void Start()
        {
            BotOwner.Mover._lastPos = BotOwner.Position;
            base.Start();
        }

        public override void Update(CustomLayer.ActionData data)
        {
            if (Navigation.NavGapExecutor.ControlsMovement(BotOwner))
            {
                return;
            }

            BotOwner.Mover._lastTimePosChanged = Time.time;
            _baseLogic.UpdateNodeByMain(data);
            var state = BotOwner.GetMcsBotPlayerData();
            if (state?.LastHitShooter != null && Time.time - state.LastHitTime <= 2f
                && BotOwner.Memory.GoalEnemy?.IsVisible != true && state.LastHitDirection.sqrMagnitude > 0f)
            {
                BotOwner.Steering.LookToPoint(BotOwner.Position + Vector3.up * 1.5f + state.LastHitDirection * 10f);
            }
        }
    }
}
