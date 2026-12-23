using System.Reflection;
using EFT;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using JsonType;
using MiyakoCarryService.Client.Events;
using MiyakoCarryService.Client.Mgrs;
using SPTushonka.Reflection.Patching;

namespace MiyakoCarryService.Client.Patches.Events
{
    /// <summary>
    /// 处理GameWorld结束时事件，只在非转移的情况下才执行
    /// </summary>
    public sealed class RaidEndedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EftClientBackendSession), nameof(EftClientBackendSession.LocalRaidEnded));

        [PatchPrefix]
        public static void Prefix(LocalRaidSettings settings, SessionResult results, Il2CppReferenceArray<FlatItem> lostInsuredItems, Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppReferenceArray<FlatItem>> transferItems)
        {
            if (results.result != ExitStatus.Transit)
            {
                GameLoop.Instance.IsVaildGameWorld = false;
                GameLoop.Instance.IsGameStarted = false;
            }

            EventMgr.Notify(new GameWorldEndedEvent
            {
                ExitStatus = results.result
            });
        }
    }
}