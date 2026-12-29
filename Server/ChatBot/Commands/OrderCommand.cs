
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MiyakoCarryService.Server.Controllers;
using MiyakoCarryService.Server.Interfaces;
using MiyakoCarryService.Server.Services;
using MiyakoCarryService.Server.Utils;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Dialog;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Services.Locales;

namespace MiyakoCarryService.Server.ChatBot.Commands
{
    [Injectable]
    public partial class OrderCommand(
        ServerLocalisationService serverLocalisationService,
        MailSendService mailSendService,
        QuestController orderQuestController,
        TraderService traderService,
        ConfigService configService
    ) : IMcsCommand
    {
        [GeneratedRegex(@"^mcs\s+order\s+([1-4])\s+(0|[1-9]\d*)\s+([1-5])\s+([1-9]\d*)$")]
        private static partial Regex OrderCommandRegex();

        public string Command
        {
            get
            {
                return "order";
            }
        }

        public string[] CommandHelps
        {
            get
            {
                var completionConfig = configService.GetOrderConfig().OrderQuests.First().QuestConfig.CompletionConfig.First();
                var punishmentMulti = traderService.GetGlobalPunishmentMulti();

                var typeRows = configService.GetSpawnTypes()
                    .OrderBy(kvp => kvp.Key)
                    .Select(kvp => $"{kvp.Key}: {(kvp.Value.IsBoss ? "[Boss] " : "")}{serverLocalisationService.GetText(kvp.Value.DisplayName)}")
                    .Chunk(3)
                    .Select(row => string.Join(" | ", row));

                var carryServicePriceDict = configService.GetMcsPluginConfig().ServerConfig.CarryServiceLevelPrice;
                carryServicePriceDict.TryGetValue(1, out var carryServiceLevel1Price);
                carryServicePriceDict.TryGetValue(2, out var carryServiceLevel2Price);
                carryServicePriceDict.TryGetValue(3, out var carryServiceLevel3Price);
                carryServicePriceDict.TryGetValue(4, out var carryServiceLevel4Price);
                carryServicePriceDict.TryGetValue(5, out var carryServiceLevel5Price);

                return [
                    serverLocalisationService.GetText(Locales.MIYAKOTRADERORDERCOMMANDHELP1, new { Command = Command }),
                    serverLocalisationService.GetText(Locales.MIYAKOTRADERORDERCOMMANDHELP2, new
                    {
                        Level1Price = (int)(carryServiceLevel1Price.Max * (1 + punishmentMulti)),
                        Level2Price = (int)(carryServiceLevel2Price.Max * (1 + punishmentMulti)),
                        Level3Price = (int)(carryServiceLevel3Price.Max * (1 + punishmentMulti)),
                        Level4Price = (int)(carryServiceLevel4Price.Max * (1 + punishmentMulti)),
                        Level5Price = (int)(carryServiceLevel5Price.Max * (1 + punishmentMulti))
                    }),
                    serverLocalisationService.GetText(Locales.MIYAKOTRADERORDERCOMMANDHELP3) + string.Join('\n', typeRows),
                    ];
            }
        }

        public ValueTask<string> PerformAction(UserDialogInfo commandHandler, MongoId sessionId, SendMessageRequest request)
        {
            var dialogId = request.DialogId;
            var match = OrderCommandRegex().Match(request.Text);
            if (match.Success)
            {
                var players = int.Parse(match.Groups[1].Value);
                var intBotType = int.Parse(match.Groups[2].Value);
                var spawnType = configService.TryGetSpawnType(intBotType);
                var level = int.Parse(match.Groups[3].Value);
                var duration = int.Parse(match.Groups[4].Value);

                mailSendService.SendLocalisedNpcMessageToPlayer(
                    sessionId, 
                    TraderService.MiyakoTraderId, 
                    MessageType.NpcTraderMessage, 
                    Locales.MIYAKOTRADERORDERNEWQUEST,
                    null
                );

                orderQuestController.CreateOrderQuest(sessionId, players, spawnType, level, duration);
            }
            else
            {
                mailSendService.SendLocalisedNpcMessageToPlayer(
                    sessionId, 
                    TraderService.MiyakoTraderId, 
                    MessageType.NpcTraderMessage, 
                    Locales.MIYAKOTRADERCOMMANDERROR,
                    null
                );
            }
            return new(dialogId);
        }
    }
}