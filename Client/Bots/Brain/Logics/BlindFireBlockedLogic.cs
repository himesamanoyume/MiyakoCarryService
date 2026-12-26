
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class BlindFireBlockedLogic : McsBotBaseLogic
    {
        private SuppressFireData _suppressFireData;
        private int _tiltDirection = 1;

        public BlindFireBlockedLogic(BotOwner botOwner) : base(botOwner)
        {
        }

        public override void Start()
        {
            base.Start();
            _suppressFireData = default;
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            _tiltDirection = goalEnemy == null ? MyExtensions.RandomSing() : CalcAvoidTiltDirection(goalEnemy.PersonalLastPos);
            SetLeftStanceShoulder(_tiltDirection == -1, _tiltDirection);
        }

        public override void Stop()
        {
            BotOwner.ShootData.EndShoot();
            base.Stop();
            SetLeftStanceShoulder(false, 0);
        }

        public override void Update(CustomLayer.ActionData data)
        {
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy == null)
            {
                return;
            }

            BotOwner.Sprint(false, false);
            BotOwner.SetPose(1f);
            SetLeftStanceShoulder(_tiltDirection == -1, _tiltDirection);

            UpdateSuppressFire(goalEnemy, ref _suppressFireData, false);
        }
    }
}
