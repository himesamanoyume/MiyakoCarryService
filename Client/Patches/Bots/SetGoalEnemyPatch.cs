using System;
using System.Reflection;
using Comfort.Common;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using SPT.Reflection.Patching;
using UnityEngine;

namespace MiyakoCarryService.Client.Patches.Bots
{
    /// <summary>
    /// 尝试健壮原版的GoalEnemy属性，以避免发生锁尸体的问题
    /// </summary>
    public sealed class SetGoalEnemyPatch : ModulePatch
    {
        private static McsMgr McsMgr => field ??= MgrAccessor.Get<McsMgr>();

        protected override MethodBase GetTargetMethod() => AccessTools.PropertySetter(typeof(BotMemory), nameof(BotMemory.GoalEnemy));

        [PatchPrefix]
        public static bool Prefix(BotMemory __instance, Action<BotOwner> ____onGoalEnemyChanged, ref EnemyInfo value)
        {
            try
            {
                if (value != null && value.Person != null && McsMgr.IsMcsBotPlayer(__instance._owner.ProfileId)
                    && Tools.IsForbiddenEnemy(value.Person))
                {
                    value = null;
                }

                if (value != null && (value.Person == null || value.Person.HealthController == null || !value.Person.HealthController.IsAlive))
                {
                    value = null;
                }

                if (__instance._goalEnemy == value)
                {
                    return false;
                }

                if (value == null || (__instance._goalEnemy != value && __instance._owner.HealthController.IsAlive == true))
                {
                    __instance._owner.AimingManager.CurrentAiming.LoseTarget();
                }

                if (__instance._goalEnemy != null)
                {
                    if (McsMgr.IsMcsBotPlayer(__instance._owner.ProfileId))
                    {
                        __instance._owner.ShootData?.EndShoot();
#if DEBUG
                        Extensibility.McsSubsystemBootstrap.OnRetarget?.Invoke(__instance._owner, __instance._goalEnemy, value);
#endif
                    }
                    var oldPerson = __instance._goalEnemy.Person;
                    var oldPlayer = oldPerson == null ? null : Singleton<GameWorld>.Instance.GetEverExistedPlayerByID(oldPerson.ProfileId);
                    if (oldPlayer != null)
                    {
                        oldPlayer.BeingHitAction -= __instance.GoalTargetBeingHitAction;
                    }
                    __instance.LastEnemy = oldPerson?.AIData == null ? null : __instance._goalEnemy;
                }

                var flag = __instance._goalEnemy != value;
                __instance._goalEnemy = value;

                if (__instance._goalEnemy != null)
                {
                    var newPlayer = Singleton<GameWorld>.Instance.GetAlivePlayerByProfileID(__instance._goalEnemy.Person.ProfileId);
                    if (newPlayer != null)
                    {
                        newPlayer.BeingHitAction += __instance.GoalTargetBeingHitAction;
                    }
                    __instance.ReportAboutEnemyToAll();
                }

                if (____onGoalEnemyChanged != null && flag)
                {
                    ____onGoalEnemyChanged(__instance._owner);
                }

                if (__instance._goalEnemy != null)
                {
                    __instance.EnemySetTime = Time.time;
                    if (!__instance._goalEnemy.IsVisible)
                    {
                        __instance._owner.AimingManager.CurrentAiming.LoseTarget();
                    }
                }

                if (value != null)
                {
                    __instance.DangerData.TargetNull();
                }
                else
                {
                    __instance.method_6();
                }
                return false;
            }
            finally
            {
                
            }
        }
    }
}
