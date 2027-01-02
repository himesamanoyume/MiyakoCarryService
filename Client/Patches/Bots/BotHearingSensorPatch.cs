using System;
using System.Reflection;
using Comfort.Common;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace MiyakoCarryService.Client.Patches.Bots
{
    /// <summary>
    /// 借鉴friendlyPmc
    /// </summary>
    public sealed class BotHearingSensorPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotHearingSensor), nameof(BotHearingSensor.OnSoundPlayed));

        private static McsMgr McsMgr => field ??= MgrAccessor.Get<McsMgr>();

        [PatchPrefix]
        public static void Prefix(BotHearingSensor __instance, IPlayer player, Vector3 position, float power, AISoundType type)
        {
            try
            {
                if (!Tools.IsHost)
                {
                    return;
                }

                var thisBotOwner = __instance._botOwner;
                if (thisBotOwner == null)
                {
                    return;
                }

                if (McsMgr.IsMcsBotPlayer(thisBotOwner.ProfileId) && player != null && !McsMgr.IsMcsLeadPlayer(player.ProfileId))
                {
                    if (player.IsAI && McsMgr.IsMcsBotPlayer(player.ProfileId))
                    {
                        return;
                    }

                    // 中立角色（俄军/平民）：听到声音不等于敌对，禁止由此主动开战。
                    if (player.IsAI && player.Profile?.Info?.Settings != null && Tools.IsNeutralBot(player.Profile.Info.Settings.Role))
                    {
                        return;
                    }

                    // 声音只请求复核已有目标；原生听觉照常工作，不借听声扩充全队敌人表。
                    if (thisBotOwner.IsDead || thisBotOwner.BotsGroup?.IsEnemy(player) != true || Tools.IsForbiddenEnemy(player)
                        || !__instance.IsSoundHeard(position, power, type, out _))
                    {
                        return;
                    }

                    var lead = McsMgr.GetMcsLeadPlayerByMcsBotPlayerId(thisBotOwner.ProfileId);
                    if (lead == null)
                    {
                        return;
                    }

                    var squad = McsMgr.GetMcsAILeadPlayerByMcsLeadPlayerId(lead.ProfileId);
                    var enemy = Singleton<GameWorld>.Instance?.GetEverExistedPlayerByProfileId(player.ProfileId);
                    if (enemy?.HealthController?.IsAlive == true && squad?.Heard.Accept(enemy.ProfileId, Time.time,
                        Vector3.Distance(thisBotOwner.Position, position), type == AISoundType.step) == true)
                    {
                        squad.CalcGoalEnemy(enemy, true);
                    }
                }
            }
            catch (Exception e)
            {
                McsLogger.LogError($"BotHearingSensorPatch 报错: {e}");
            }
        }
    }
}
