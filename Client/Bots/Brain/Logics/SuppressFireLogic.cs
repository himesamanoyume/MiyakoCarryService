using DrakiaXYZ.BigBrain.Brains;
using EFT;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    /// <summary>
    /// 重点参考了SAIN
    /// </summary>
    public class SuppressFireLogic : McsBotBaseLogic
    {
        private SuppressFireData _suppressFireData;
        private int _tiltDirection = 1;

        public SuppressFireLogic(BotOwner botOwner) : base(botOwner)
        {

        }

        public override void Start()
        {
            base.Start();
            _suppressFireData = default;
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy?.Person != null)
            {
                _tiltDirection = CalcAvoidTiltDirection(goalEnemy.PersonalLastPos);
            }
            else
            {
                _tiltDirection = MyExtensions.RandomSing();
            }
            SetLeftStanceShoulder(_tiltDirection == -1, _tiltDirection);
        }

        public override void Stop()
        {
            base.Stop();
            BotOwner.ShootData.EndShoot();
            SetLeftStanceShoulder(false, 0);
        }

        public override void Update(CustomLayer.ActionData data)
        {
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy == null || goalEnemy.IsVisible)
            {
                BotOwner.ShootData.EndShoot();
                return;
            }

            BotOwner.Sprint(false, false);
            BotOwner.SetPose(1f);
            SetLeftStanceShoulder(_tiltDirection == -1, _tiltDirection);

            UpdateSuppressFire(goalEnemy, ref _suppressFireData, false);
        }
    }
}
