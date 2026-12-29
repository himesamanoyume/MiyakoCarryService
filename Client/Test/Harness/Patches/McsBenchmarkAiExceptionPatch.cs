#if DEBUG
using System;
using System.Runtime.ExceptionServices;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Test.Harness;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 「被谁吞掉的异常」观察器。
    ///
    /// Harmony 的 <c>Finalizer</c> 只能看见"从被补方法抛出"的异常；而 4.1 里最要命的几处 catch 都在
    /// 方法**内部**（<c>BotsList.UpdateByUnity</c> / <c>AICoreController.Update</c> / <c>BotOwner.method_10</c> /
    /// <c>BotStandBy.Update</c>），异常在这些 catch 里被静默吃干，Finalizer 是挂不上的。
    /// <c>AppDomain.FirstChanceException</c> 在任何异常**抛出的一瞬间**触发（早于任何 catch），
    /// 因此它是唯一能看清"AI 更新里到底炸了什么"的手段。
    ///
    /// 降噪三道闸：① 只在基准采集窗口内订阅；② 只保留 <c>Assembly-CSharp</c> / <c>DrakiaXYZ-BigBrain</c>
    /// 的异常（游戏与 BigBrain 自身），砍掉其它 mod 与运行时的良性异常；③ 交给
    /// <see cref="McsBenchmarkDiagnostics.OnException"/> 做 key 去重与每 key 上限。
    /// </summary>
    internal static class McsBenchmarkFirstChanceObserver
    {
        private static readonly string[] AllowedAssemblyNames = { "Assembly-CSharp", "DrakiaXYZ-BigBrain" };

        private static bool _isAttached;

        public static void Attach()
        {
            if (_isAttached)
            {
                return;
            }

            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
            _isAttached = true;
        }

        public static void Detach()
        {
            if (!_isAttached)
            {
                return;
            }

            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
            _isAttached = false;
        }

        private static void OnFirstChanceException(object sender, FirstChanceExceptionEventArgs exceptionEventArgs)
        {
            if (!McsBenchmarkDiagnostics.IsCapturing)
            {
                return;
            }

            try
            {
                var exception = exceptionEventArgs?.Exception;
                if (exception == null)
                {
                    return;
                }

                var targetSite = exception.TargetSite;
                var assemblyName = targetSite?.DeclaringType?.Assembly?.GetName().Name;
                if (!IsAllowedAssembly(assemblyName))
                {
                    return;
                }

                McsBenchmarkDiagnostics.OnException(
                    McsBenchmarkDiagnostics.CurrentUnit,
                    "FirstChance:" + (targetSite?.Name ?? "<无>"),
                    exception);
            }
            catch (Exception)
            {
                // 观察器自身绝不能因为读不到元数据而影响游戏
            }
        }

        private static bool IsAllowedAssembly(string assemblyName)
        {
            if (string.IsNullOrEmpty(assemblyName))
            {
                return false;
            }

            foreach (var allowed in AllowedAssemblyNames)
            {
                if (allowed == assemblyName)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
#endif
