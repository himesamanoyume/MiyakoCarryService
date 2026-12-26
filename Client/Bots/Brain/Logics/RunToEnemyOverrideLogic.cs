using System;
using EFT;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class RunToEnemyOverrideLogic : RunToEnemy
    {
        public RunToEnemyOverrideLogic(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        public RunToEnemyOverrideLogic(BotOwner bot) : base(ClassInjector.DerivedConstructorPointer<RunToEnemyOverrideLogic>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<RunToEnemy>(this, bot);
        }

        public override void UpdateNodeByBrain(CoreActionResultParams data)
        {
            var goalEnemy = _owner.Memory.GoalEnemy;
            if (goalEnemy == null || goalEnemy.Person?.HealthController?.IsAlive != true)
            {
                return;
            }
            ChecksWhileMoving(out var doorInteractionStatus);
            var canRun = doorInteractionStatus == DoorInteractionStatus.CanRun;
            _owner.SetTargetMoveSpeed(1f);
            if (goalEnemy.IsVisible)
            {
                NotMovingCheck();
            }
            else if (_updatePointTimer <= Time.time && goalEnemy.HaveSeenPersonal
                && Time.time - goalEnemy.PersonalLastSeenTime <= 5f && goalEnemy.PersonalLastPos != Vector3.zero)
            {
                _updatePointTimer = Time.time + 3f;
                _owner.MoveToEnemyData.TryMoveToEnemy(goalEnemy.PersonalLastPos);
            }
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
    }
}
