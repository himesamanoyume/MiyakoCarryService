
using DrakiaXYZ.BigBrain.Brains;
using EFT;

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
            if (Navigation.NavGapExecutor.ControlsMovement(BotOwner)) return;
            _baseLogic.UpdateNodeByMain(null);
        }
    }
}
