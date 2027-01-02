using EFT;
using EFT.UI.Matchmaker;
using HarmonyLib;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using SPTushonka.Reflection.Patching;
using System.Reflection;

namespace MiyakoCarryService.Client.Patches.Events
{
    /// <summary>转移界面可能先显示、后绑定匹配器；两条路径共用同一份待恢复队伍。</summary>
    public sealed class MatchmakerTimeHasComePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MatchmakerTimeHasCome),
            nameof(MatchmakerTimeHasCome.Show), [typeof(MatchmakerTimeHasCome.TimeHasComeScreenController)]);

        [PatchPrefix]
        public static void Prefix(MatchmakerTimeHasCome.TimeHasComeScreenController controller) =>
            RestoreGroup(controller, controller?.Matchmaker);

        internal static void RestoreGroup(MatchmakerTimeHasCome.TimeHasComeScreenController controller, MatchmakerPlayersController matchmaker)
        {
            if (controller == null || matchmaker == null || !MiyakoCarryServiceSingleton<GameLoop>.Instantiated
                || GameLoop.Instance.Mgrs is not { } managers || !managers.TryGetValue(typeof(McsMgr), out var manager)
                || manager is not McsMgr mcs || mcs == null || mcs.McsTransitBotPlayers is not { Count: > 0 } pending)
            {
                return;
            }

            var session = controller.Session;
            if (session == null)
            {
                return;
            }

            var side = controller.RaidSettings?.Side ?? MatchmakerAcceptScreenShowPatch.CurrentType;
            var profileId = side switch
            {
                ESideType.Pmc => session.Profile?.Id,
                ESideType.Savage => session.ProfileOfPet?.Id,
                _ => null
            };
            if (string.IsNullOrEmpty(profileId) || !pending.TryGetValue(profileId, out var members)
                || members is not { Count: > 0 } || matchmaker.GroupPlayers is not { } group)
            {
                return;
            }

            // 列表可能已由游戏或联机模块部分填充。按档案 ID 去重，允许绑定时重试。
            var present = new System.Collections.Generic.HashSet<string>();
            foreach (var player in group)
            {
                if (player != null)
                {
                    present.Add(player.Id);
                }
            }

            foreach (var (id, member) in members)
            {
                if (member != null && present.Add(id))
                {
                    group.Add(member);
                }
            }

            pending.Remove(profileId);
        }
    }

    public sealed class TransitBindMatchmakerPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MatchmakerTimeHasCome.TransitTimeHasComeScreenController),
            nameof(MatchmakerTimeHasCome.TransitTimeHasComeScreenController.BindMatchmaker), [typeof(MatchmakerPlayersController)]);

        [PatchPrefix]
        public static void Prefix(MatchmakerTimeHasCome.TransitTimeHasComeScreenController __instance, MatchmakerPlayersController matchmaker) =>
            MatchmakerTimeHasComePatch.RestoreGroup(__instance, matchmaker);
    }
}
