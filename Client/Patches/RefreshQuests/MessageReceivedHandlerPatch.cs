
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ChatShared;
using EFT;
using EFT.Communications;
using HarmonyLib;
using MiyakoCarryService.Client.Events;
using MiyakoCarryService.Client.Extensions.ToIl2Cpp;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;

namespace MiyakoCarryService.Client.Patches.RefreshQuests
{
    /// <summary>
    /// 收到宫子商人的下单/罚单成功模板消息时，主动请求刷新任务
    /// </summary>
    public sealed class MessageReceivedHandlerPatch : ModulePatch
    {
        private static CancellationTokenSource _questRefreshCts;

        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SocialNetwork), nameof(SocialNetwork.NotificationReceived));

        [PatchPostfix]
        public static void Postfix(Notification notification)
        {
            // 5.0：MessageReceivedHandler 已内联进 NotificationReceived，从通知里取对话与消息
            var chatNotification = notification.TryCast<NotificationChatMessageReceived>();
            if (chatNotification == null)
            {
                return;
            }

            if (chatNotification.DialogueId != MiyakoCarryServicePlugin.MiyakoTraderId)
            {
                return;
            }

            var templateId = chatNotification.Message?.templateId;
            if (templateId != Locales.MIYAKOTRADERORDERNEWQUEST && templateId != Locales.MIYAKOTRADERTICKETNEWQUEST)
            {
                return;
            }

            _questRefreshCts?.Cancel();
            _questRefreshCts?.Dispose();
            _questRefreshCts = new CancellationTokenSource();
            DelayedRefreshAsync(_questRefreshCts.Token).McsHandleExceptions();
        }

        private static async Task DelayedRefreshAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                // 通知可能来自非主线程（WebSocket），统一投递到 Unity 主线程后再触发事件
                MainThread.Post(() => EventMgr.Notify(new UpdateDailyQuestsEvent()));
            }
            catch (OperationCanceledException)
            {

            }
            catch (Exception ex)
            {
                McsLogger.LogError($"[MessageReceivedHandlerPatch.DelayedRefreshAsync] {ex}");
            }
        }
    }
}
