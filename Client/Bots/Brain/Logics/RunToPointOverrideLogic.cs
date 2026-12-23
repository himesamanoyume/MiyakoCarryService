using System;
using EFT;
using Il2CppInterop.Runtime.Injection;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class RunToPointOverrideLogic : GoToSomePoint
    {
        public RunToPointOverrideLogic(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        public RunToPointOverrideLogic(BotOwner bot) : base(ClassInjector.DerivedConstructorPointer<RunToPointOverrideLogic>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<GoToSomePoint>(this, bot);
        }

        public override void UpdateNodeByBrain(CoreActionResultGoToPoint data)
        {
            _owner.SetPose(1f);
            _owner.SetTargetMoveSpeed(1f);
            _owner.Sprint(true, false);
            _owner.Steering.LookToMovingDirection();
            ChecksWhileMoving(out _);
            if (data != null && !data.Used)
            {
                data.Used = true;
                _owner.GoToSomePointData.SetPoint(data.Point);
            }
            _owner.GoToSomePointData.UpdateToGo(_owner.Settings.FileSettings.Move.CAN_SPRINT_GO_TO_SOME_POINT);
        }
    }
}