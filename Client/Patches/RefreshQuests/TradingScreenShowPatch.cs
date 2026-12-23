using System.Reflection;
using EFT.UI;
using HarmonyLib;
using MiyakoCarryService.Client.Events;
using MiyakoCarryService.Client.Mgrs;
using SPTushonka.Reflection.Patching;

namespace MiyakoCarryService.Client.Patches.RefreshQuests
{
    /// <summary>
    /// 5.0 新的商人总览界面（TradingScreen）打开时刷新
    /// </summary>
    public sealed class TradingScreenShowPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(TradingScreen), nameof(TradingScreen.Show), [typeof(TradingScreen.TradingScreenController)]);

        [PatchPostfix]
        public static void Postfix(TradingScreen.TradingScreenController controller)
        {
            EventMgr.Notify(new UpdateProfileEvent());
            EventMgr.Notify(new UpdateDailyQuestsEvent());
        }
    }
}
