using System.Linq;
using System.Net.WebSockets;
using System.Reflection;
using HarmonyLib;
using Microsoft.AspNetCore.Http;
using MiyakoCarryService.Server.Controllers;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers.Ws;

namespace MiyakoCarryService.Server.Patches.Group
{
    /// <summary>
    /// 5.0 客户端通过 /ws/session/{sessionId} 大厅通道连接，断开时同样保存护航存档并清理 AID
    /// </summary>
    [Injectable]
    public sealed class SessionRequestWebSocketDisconnectPatch : AbstractPatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SessionRequestWebSocketHandler), nameof(SessionRequestWebSocketHandler.OnCloseAsync));

        public SessionRequestWebSocketDisconnectPatch(ProfileController profileController)
        {
            _profileController = profileController;
        }

        private static ProfileController _profileController;

        [PatchPrefix]
        public static void Prefix(WebSocket ws, HttpContext context, string sessionIdContext)
        {
            try
            {
                var sessionIdStr = context.Request.Path.Value?.TrimEnd('/').Split('/').Last();
                if (string.IsNullOrEmpty(sessionIdStr))
                {
                    return;
                }

                var sessionID = new MongoId(sessionIdStr);
                if (!_profileController.IsMcsBotPlayerInventoryMode(sessionID))
                {
                    return;
                }

                _profileController.SaveAllMcsBotPlayerProfile(sessionID).GetAwaiter().GetResult();
                _profileController.RemoveMcsBotPlayerAid(sessionID);
            }
            catch
            {

            }
        }
    }
}
