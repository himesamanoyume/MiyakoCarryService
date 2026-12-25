
using System;
using EFT;
using Il2CppInterop.Runtime.Injection;
using MiyakoCarryService.Client.Extensions;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class HoldPositionOverrideLogic : HoldPosition
    {
        public HoldPositionOverrideLogic(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        public HoldPositionOverrideLogic(BotOwner bot) : base(ClassInjector.DerivedConstructorPointer<HoldPositionOverrideLogic>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<HoldPosition>(this, bot);
        }

        public override void Look()
        {
            var mcsBotPlayerData = _owner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null && Time.time < mcsBotPlayerData.ClearAreaLookAroundUntil)
            {
                return;
            }

            var leadPlayer = mcsBotPlayerData?.LeadPlayer;
            if (leadPlayer != null && leadPlayer.HealthController != null && leadPlayer.HealthController.IsAlive)
            {
                _owner.Steering.LookToPoint(leadPlayer.Position + Vector3.up * 1.5f);
                return;
            }

            var direction = _owner.LookDirection;
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.01f)
            {
                direction = Vector3.forward;
            }
            _owner.Steering.LookToDirection(direction.normalized, 90f);
        }

        public override void UpdateNodeByBrain(ShootHoldResultParams data)
        {
            _owner.Sprint(false, false);
            _owner.StopMove();
            if (data != null && data.FinishTime < Time.time)
            {
                _owner.Memory.Spotted(false, new Il2CppSystem.Nullable<Vector3>(), new Il2CppSystem.Nullable<float>());
                return;
            }
            CheckWantReload();
            if (_owner.Memory.GoalEnemy != null && _owner.Memory.GoalEnemy.IsVisible)
            {
                if (_owner.Settings.FileSettings.Cover.CAN_LAY_TO_COVER && _owner.BotLay.IsLay)
                {
                    if (_owner.Memory.GoalEnemy.Distance > _owner.Settings.FileSettings.Cover.CAN_LAY_TO_COVER_DIST_LOOK_TO_ENEMY)
                    {
                        _owner.Steering.LookToPoint(_owner.Memory.GoalEnemy.CurrPosition);
                    }
                }
                else
                {
                    _owner.Steering.LookToPoint(_owner.Memory.GoalEnemy.CurrPosition);
                }
            }
            else if ((_owner.Memory.GoalEnemy == null || _owner.Memory.GoalEnemy.IsVisible || !_owner.Settings.FileSettings.Cover.CAN_LAY_TO_COVER || !_owner.BotLay.IsLay || _owner.Memory.GoalEnemy.Distance >= _owner.Settings.FileSettings.Cover.CAN_LAY_TO_COVER_DIST_LOOK_TO_ENEMY) && _owner.Settings.FileSettings.Cover.CAN_LAY_TO_COVER_DIST_LOOK_TO_ENEMY < 0f)
            {
                Look();
            }
            else if (_owner.Memory.GoalEnemy == null || !_owner.Memory.GoalEnemy.IsVisible)
            {
                Look();
            }
            if (_owner.Tactic.IsCurTactic(BotsGroup.BotCurrentTactic.Ambush) && CovPoint != null)
            {
                _owner.BotLight.TurnOff(true, false);
            }
            if (_owner.Memory.IsInCover)
            {
                if (_owner.Settings.FileSettings.Cover.CAN_LAY_TO_COVER)
                {
                    if (!_owner.BotLay.TryLay())
                    {
                        _owner.SetPose(0.1f);
                        return;
                    }
                }
                else if (_owner.Settings.FileSettings.Cover.SIT_DOWN_WHEN_HOLDING)
                {
                    _owner.SetPose(0.1f);
                    return;
                }
            }
            else if (_owner.Settings.FileSettings.Cover.SIT_DOWN_WHEN_HOLDING)
            {
                _owner.SetPose(0.1f);
            }
        }
    }
}