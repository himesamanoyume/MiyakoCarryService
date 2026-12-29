#if DEBUG
using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 冻结战局计时器。
    ///
    /// Postfix 打在 GameTimer.GetPastTime() 上：一旦 Freeze()，第一次取到的 PastTime 会被记住并永远返回它。
    /// 这一条同时满足两件事：
    ///   ① 屏幕上显示的战局倒计时不再走动；
    ///   ② EndByTimerScenario（靠 PastTime >= SessionTime 结束战局）与 FikaTimeManager（靠它判 MIA）永不触发。
    /// </summary>
    internal sealed class RaidTimerFreezePatch : ModulePatch
    {
        private static TimeSpan? _frozenPastTime;

        public static bool IsFrozen { get; private set; }

        public static TimeSpan? FrozenPastTime => _frozenPastTime;

        public static void Freeze()
        {
            IsFrozen = true;
        }

        public static void Unfreeze()
        {
            IsFrozen = false;
            _frozenPastTime = null;
        }

        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(GameTimer), nameof(GameTimer.GetPastTime));
        }

        [PatchPostfix]
        public static void Postfix(ref TimeSpan __result)
        {
            if (!IsFrozen)
            {
                return;
            }

            _frozenPastTime ??= __result;
            __result = _frozenPastTime.Value;
        }
    }
}
#endif
