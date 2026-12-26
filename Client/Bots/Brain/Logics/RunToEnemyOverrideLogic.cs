using EFT;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class RunToEnemyOverrideLogic : RunToEnemy
    {
        public RunToEnemyOverrideLogic(BotOwner bot) : base(bot)
        {

        }

        public override void UpdateNodeByBrain(CoreActionResultParams data)
        {
            var goalEnemy = _owner.Memory.GoalEnemy;
            if (goalEnemy == null || goalEnemy.Person?.HealthController?.IsAlive != true)
            {
                return;
            }
            var canRun = DoorOpen() == DoorInteractionStatus.CanRun;
            _owner.SetTargetMoveSpeed(1f);
            NotMovingCheck();
            _owner.SetPose(1f);
            if (canRun && _owner.Mover.HasPathAndNoComplete)
            {
                _owner.Steering.LookToMovingDirection();
            }
            else
            {
                _owner.LookData.SetLookPointByHearing(null);
            }
            _owner.Sprint(canRun && _owner.Mover.HasPathAndNoComplete, false);
            if (_owner.Mover.IsComeTo(_owner.Settings.FileSettings.Move.REACH_DIST, false, null))
            {
                _owner.StopMove();
            }
        }

        public override void NotMovingCheck()
        {
            var goalEnemy = _owner.Memory.GoalEnemy;
            if (goalEnemy.IsVisible)
            {
                base.NotMovingCheck();
                return;
            }
            if (_updatePointTimer <= Time.time && goalEnemy.HaveSeenPersonal)
            {
                _updatePointTimer = Time.time + 3f;
                _owner.MoveToEnemyData.TryMoveToEnemy(goalEnemy.PersonalLastPos);
            }
        }
    }
}
