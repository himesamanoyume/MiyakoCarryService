
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MiyakoCarryService.Server.ChatBot;
using MiyakoCarryService.Server.Utils;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Dialog;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Services.Locales;

namespace MiyakoCarryService.Server.Patches.Friend
{
    /// <summary>
    /// 修复获取好友列表时的一些bug，并实现护航作为好友显示
    /// </summary>
    [Injectable]
    public sealed class GetFriendListPatch : AbstractPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(DialogueController), nameof(DialogueController.GetFriendList));

        public GetFriendListPatch(MiyakoChatBot miyakoChatBot, Controllers.ProfileController profileController, Controllers.ConfigController configController, Controllers.InfoController infoController, ServerLocalisationService serverLocalisationService)
        {
            _miyakoChatBot = miyakoChatBot;
            _profileController = profileController;
            _configController = configController;
            _infoController = infoController;
            _serverLocalisationService = serverLocalisationService;
        }

        private static MiyakoChatBot _miyakoChatBot;
        private static Controllers.ProfileController _profileController;
        private static Controllers.ConfigController _configController;
        private static Controllers.InfoController _infoController;
        private static ServerLocalisationService _serverLocalisationService;

        [PatchPostfix]
        public static void Postfix(MongoId sessionId, ref GetFriendListDataResponse __result)
        {
            __result.Friends.Add(_miyakoChatBot.GetChatBot());
            var mcsBotPlayerProfiles = _profileController.GetAllMcsBotPlayerProfileByBossId(sessionId);

            if (mcsBotPlayerProfiles is not null)
            {
                foreach (var mcsBotPlayerProfile in mcsBotPlayerProfiles)
                {
                    if (mcsBotPlayerProfile is null)
                    {
                        continue;
                    }

                    var mcsPmcData = mcsBotPlayerProfile.CharacterData.PmcData;

                    var displayName = _infoController.IsOrderExpiredByBotPlayerProfileId(mcsPmcData.Id.Value) ? $"({_serverLocalisationService.GetText(Locales.MCSBOTPLAYEREXPIRED)}) {mcsPmcData.Info.Nickname}" : mcsPmcData.Info.Nickname;

                    var searchFriendResponse = new SearchFriendResponse
                    {
                        Id = mcsPmcData.Id.Value,
                        Aid = mcsPmcData.Aid,
                        Info = new UserDialogDetails
                        {
                            Nickname = displayName + $" [{_configController.GetSpawnTypeDisplayName(mcsPmcData.Info.Settings.Role)}]",
                            Side = mcsPmcData.Info.Side,
                            Level = mcsPmcData.Info.Level,
                            PrestigeLevel = mcsPmcData.Info.PrestigeLevel,
                            PrestigeGameMode = mcsPmcData.Info.PrestigeGameMode,
                            MemberCategory = mcsPmcData.Info.MemberCategory,
                            SelectedMemberCategory = mcsPmcData.Info.SelectedMemberCategory,
                        },
                    };

                    if (searchFriendResponse is not null)
                    {
                        __result.Friends.Add(
                            new UserDialogInfo
                            {
                                Id = searchFriendResponse.Id,
                                Aid = searchFriendResponse.Aid,
                                Info = searchFriendResponse.Info,
                            }
                        );
                    }

                    __result.Friends = __result.Friends
                        .GroupBy(u => u.Aid)
                        .SelectMany(g =>
                        {
                            var list = g.ToList();
                            for (int i = 1; i < list.Count; i++)
                            {
                                list[i].Aid = g.Key + i;
                            }
                            return list;
                        })
                        .ToList();
                }
            }
        }
    }
}