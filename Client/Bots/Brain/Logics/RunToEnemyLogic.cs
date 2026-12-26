
using DrakiaXYZ.BigBrain.Brains;
using EFT;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class RunToEnemyLogic : McsBotBaseLogic
    {
        private RunToEnemyOverrideLogic _baseLogic;

        public RunToEnemyLogic(BotOwner botOwner) : base(botOwner)
        {
            _baseLogic = new(botOwner);
        }

        public override void Start()
        {
            base.Start();
            _baseLogic._updatePointTimer = 0f;
        }

        public override void Stop()
        {
            BotOwner.Sprint(false, false);
            BotOwner.StopMove();
            base.Stop();
        }

        public override void Update(CustomLayer.ActionData data)
        {
            _baseLogic.UpdateNodeByMain(null);
        }
    }
}
