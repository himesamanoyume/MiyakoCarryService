using System;
using System.Reflection;
using EFT;
using SPTushonka.Reflection.Patching;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;

namespace MiyakoCarryService.Client.Patches.SAIN
{
    // SAIN 直接调用 Speaker.Play，绕过 Player.Say。只在插件已加载时补丁其托管入口。
    [IgnoreAutoPatch]
    public sealed class SainPlayVoiceLinePatch : ModulePatch
    {
        private static SainPlayVoiceLinePatch _installed;
        private static PropertyInfo _player;
        private static bool _warned;
        private readonly MethodInfo _target;

        private SainPlayVoiceLinePatch(MethodInfo target) => _target = target;

        protected override MethodBase GetTargetMethod() => _target;

        internal static void Install(PatchManager manager, Assembly assembly)
        {
            if (_installed != null)
            {
                return;
            }

            SAINUtils.Bind(assembly);
            try
            {
                var component = assembly.GetType("SAIN.Components.PlayerComponentSpace.PlayerComponent", true);
                var method = component.GetMethod("PlayVoiceLine", BindingFlags.Public | BindingFlags.Instance,
                    null, [typeof(EPhraseTrigger), typeof(ETagStatus), typeof(bool)], null);
                _player = component.GetProperty("Player", BindingFlags.Public | BindingFlags.Instance);
                if (method?.ReturnType != typeof(bool) || _player?.PropertyType != typeof(Player) || !_player.CanRead)
                {
                    throw new MissingMemberException(component.FullName, "PlayVoiceLine / Player");
                }

                var patch = new SainPlayVoiceLinePatch(method);
                manager.EnablePatch(patch);
                _installed = patch;
                McsLogger.LogInfo("[SAIN] 护航语音静音已接入");
            }
            catch (Exception e)
            {
                _player = null;
                McsLogger.LogWarning($"[SAIN] 无法接入 PlayVoiceLine：{e.GetBaseException().Message}");
            }
        }

        [PatchPrefix]
        public static bool Prefix(object __instance, ref bool __result)
        {
            try
            {
                var player = (Player)_player?.GetValue(__instance);
                if (player == null || !MgrAccessor.Get<SubtitlesMgr>().ShouldSilenceBot(player))
                {
                    return true;
                }

                __result = false;
                return false;
            }
            catch (Exception e)
            {
                if (!_warned)
                {
                    McsLogger.LogWarning($"[SAIN] 无法判断发言者，保留原语音：{e.GetBaseException().Message}");
                }

                _warned = true;
                return true;
            }
        }

        internal static void Uninstall(PatchManager manager)
        {
            // EnablePatch 单独启用的实例不会进入 DisablePatches 的自动清单。
            try
            {
                if (_installed != null)
                {
                    manager.DisablePatch(_installed);
                }
            }
            catch (Exception e) { McsLogger.LogWarning($"[SAIN] 解除语音补丁失败：{e.GetBaseException().Message}"); }
            _installed = null;
            _player = null;
            _warned = false;
            SAINUtils.Clear();
        }
    }
}
