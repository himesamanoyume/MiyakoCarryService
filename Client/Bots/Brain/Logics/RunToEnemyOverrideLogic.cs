using System;
using EFT;
using Il2CppInterop.Runtime.Injection;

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
            ChecksWhileMoving(out var doorInteractionStatus);
            var canRun = doorInteractionStatus == DoorInteractionStatus.CanRun;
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
            _owner.Sprint(true, false);
            if (_owner.Mover.IsComeTo(_owner.Settings.FileSettings.Move.REACH_DIST, false, null))
            {
                _owner.StopMove();
            }
        }
    }
}