
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using MiyakoCarryService.Client.Extensions;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class RunToPointLogic : McsBotBaseLogic
    {
        private RunToPointOverrideLogic _baseLogic;

        public RunToPointLogic(BotOwner botOwner) : base(botOwner)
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

            if (WalkTerrain(BotOwner.GetMcsBotPlayerData(), _baseLogic))
            {
                return;
            }

            _baseLogic.UpdateNodeByMain(null);
        }
    }
}
