using DrakiaXYZ.BigBrain.Brains;
using EFT;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    /// <summary>
    /// 重点参考了SAIN
    /// </summary>
    public class CoverPeakLogic : McsBotBaseLogic
    {
        private float _peakRetractUntil = 0f;
        private int _peakDirection = 1;
        private float _peakDirectionFlipUntil = 0f;
        private SuppressFireData _suppressFireData;

        public CoverPeakLogic(BotOwner botOwner) : base(botOwner)
        {

        }

        public override void Start()
        {
            base.Start();
            _peakRetractUntil = 0f;
            _peakDirection = MyExtensions.RandomSing();
            _peakDirectionFlipUntil = 0f;
            _suppressFireData = default;
        }

        public override void Stop()
        {
            BotOwner.ShootData.EndShoot();
            TiltToSide(0);
            SetBlindFire(0);
            base.Stop();
        }

        public override void Update(CustomLayer.ActionData data)
        {
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy?.Person?.HealthController?.IsAlive != true)
            {
                BotOwner.ShootData.EndShoot();
                return;
            }

            BotOwner.Sprint(false, false);
            if (goalEnemy.IsVisible && goalEnemy.CanShoot)
            {
                _suppressFireData = default;
                _peakRetractUntil = 0f;
                SetBlindFire(0);
                TiltToSide(_peakDirection);
                AimAndShootAtPoint(goalEnemy.GetPartToShoot());
                return;
            }

            var time = Time.time;
            if (_suppressFireData.BurstEndTime > 0f && time > _suppressFireData.BurstEndTime)
            {
                _peakRetractUntil = _suppressFireData.PeekEndTime;
                _suppressFireData = default;
                BotOwner.ShootData.EndShoot();
                SetBlindFire(0);
                TiltToSide(0);
            }
            if (time < _peakRetractUntil)
            {
                return;
            }
            if (_peakRetractUntil > 0f && time >= _peakDirectionFlipUntil)
            {
                _peakDirection = -_peakDirection;
                _peakDirectionFlipUntil = time + 2f;
            }
            _peakRetractUntil = 0f;
            TiltToSide(_peakDirection);
            SetBlindFire(_peakDirection);
            UpdateSuppressFire(goalEnemy, ref _suppressFireData, true);
        }

        private void SetBlindFire(int blind)
        {
            var movementContext = BotOwner.GetPlayer?.MovementContext;
            if (movementContext != null)
            {
                movementContext.SetBlindFire(blind);
            }
        }
    }
}