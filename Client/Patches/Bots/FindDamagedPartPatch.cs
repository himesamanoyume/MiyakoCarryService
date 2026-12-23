using System.Reflection;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using SPTushonka.Reflection.Patching;

namespace MiyakoCarryService.Client.Patches.Bots
{
    /// <summary>  
    /// 让护航能识别骨折并进行治疗 
    /// </summary>  
    public sealed class FindDamagedPartPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotFirstAid), nameof(BotFirstAid.FindDamagedPart));

        private static McsMgr McsMgr => field ??= MgrAccessor.Get<McsMgr>();

        [PatchPostfix]
        public static void Postfix(BotFirstAid __instance)
        {
            if (!McsMgr.IsMcsBotPlayer(__instance._owner.ProfileId))
            {
                return;
            }

            ClearUntreatableDestroyedPart(__instance);

            if (__instance.Damaged)
            {
                return;
            }

            if (__instance.CurUsingMeds == null)
            {
                return;
            }

            var healthController = __instance._owner.GetPlayer.HealthController;
            if (__instance.CanHealDamageEffectType(__instance.CurUsingMeds, EDamageEffectType.Fracture))
            {
                var fracture = healthController.FindExistingEffect<IFracture>(EBodyPart.Common);
                if (fracture != null)
                {
                    __instance._bodyPartToHeal = new Il2CppSystem.Nullable<EBodyPart>(fracture.BodyPart);
                    __instance.Damaged = true;
                    return;
                }
            }

            // 替代已失效的 min_percent 补丁：原版只治 min_percent(5%) < 血量比例 < PART_PERCENT_TO_HEAL 的部位，
            // 这里补上 5% 及以下的部位，并保持原版的上限阈值
            var mind = __instance._owner.Settings.FileSettings.Mind;
            foreach (var part in __instance.parts)
            {
                var health = healthController.GetBodyPartHealth(part, false);
                if (health.Maximum <= 0f)
                {
                    continue;
                }

                var healthFraction = health.Current / health.Maximum;
                if (healthFraction > 0.05f || healthFraction >= mind.PART_PERCENT_TO_HEAL)
                {
                    continue;
                }

                if (healthController.IsBodyPartDestroyed(part)
                    && !__instance.CanHealDamageEffectType(__instance.CurUsingMeds, EDamageEffectType.DestroyedPart))
                {
                    continue;
                }

                __instance._bodyPartToHeal = new Il2CppSystem.Nullable<EBodyPart>(part);
                __instance.Damaged = true;
                return;
            }
        }

        private static void ClearUntreatableDestroyedPart(BotFirstAid __instance)
        {
            // Il2CppSystem.Nullable<T> 是类：== null 只判断包装对象，包装存在但 HasValue==false 时取 .Value 会抛
            // “Nullable object must have a value”。这里同样要先判 HasValue。
            if (!__instance.Damaged || __instance._bodyPartToHeal == null || !__instance._bodyPartToHeal.HasValue || __instance.CurUsingMeds == null)
            {
                return;
            }

            var bodyPart = __instance._bodyPartToHeal.Value;
            var healthController = __instance._owner.GetPlayer.HealthController;
            if (!healthController.IsBodyPartDestroyed(bodyPart))
            {
                return;
            }

            if (__instance.CanHealDamageEffectType(__instance.CurUsingMeds, EDamageEffectType.DestroyedPart))
            {
                return;
            }

            __instance._bodyPartToHeal = null;
            __instance.Damaged = false;
        }
    }
}