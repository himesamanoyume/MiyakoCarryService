#if DEBUG
using System;
using System.Collections.Generic;
using System.Reflection;
using MiyakoCarryService.Client.Test.Harness.Patches;
using SPT.Reflection.Patching;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 脚本引擎重载的**自清**。
    ///
    /// 为什么需要（2026-10-07 实机定位）：ScriptEngine 重载插件时，会把它按"插件声明式注册"路径收集到的
    /// 补丁逐个 `Disable()` 再 `Enable()`（日志里那一长串 `Disabled patch X` / `Enabled patch X`）。
    /// 但基准的补丁**不是**那条路径注册的 —— 它们是在 <see cref="McsBenchmarkBootstrap.Install"/> 里
    /// 手工 `new X().Enable()` 启用的。实测取证（`LogOutput.log` 两次 `Reloaded all plugins!`）：
    /// 整份日志里 **`Disabled patch Mcs*` 0 命中**，而 `Enabled patch McsBenchmark*` 每一轮都在出现
    ///（`:430-451` 与重载后的 `:1028-1045`）⇒ 重载只加不减。
    ///
    /// 而 `ModulePatch` 的 Harmony Id 就是**类名**（`ModulePatch.cs:56`：`new Harmony(name ?? GetType().Name)`），
    /// 新旧程序集的同名补丁**共用同一个 Id** ⇒ 直接重启用会把旧的那份一起顶掉；但**只对"同一个目标方法"成立**。
    /// 挂在**游戏程序集**上的那些（`BotOwner.*` / `BotMover.*` / `MovementContext.*` / `AICoreController.Update` …）
    /// 目标方法跨重载是同一个 `MethodBase`，确实会被顶掉；可挂在**我们自己类型**上的那些不同
    ///（新旧 `McsBrainLayer`、`NavBridge`、`McsBotBaseLogic` 是两份类型），旧补丁就永远留在旧方法上 ——
    /// 而旧层/旧管理器**依然被 BigBrain 与游戏 tick 着**，于是旧补丁照跑、往旧程序集的静态表里写，
    /// 那些表又**再也清不掉**（清理它们的入口在旧程序集里，已订阅不上任何事件）。
    ///
    /// 所以这里在每次 Install **之前**做三件事，把上一份程序集的残留清干净：
    ///   ① 借 SPT 自己的补丁名录 `ModPatchCache.GetActivePatches()`（它在 `spt-reflection.dll` 里，
    ///      不参与脚本重载 ⇒ 跨重载共享）找出**上一个程序集**里仍登记着的基准补丁，逐个 `Disable()`；
    ///   ② 把上一个程序集里的全局观察器摘掉（`McsBenchmarkFirstChanceObserver.Detach()`）并停掉它的采集窗口
    ///      （`McsBenchmarkDiagnostics.EndCapture()`）—— 否则一个"永久订阅 + 闸门卡在 true"的
    ///      `AppDomain.FirstChanceException` 处理函数，会让之后进程里**每一次异常**都白付一次
    ///      `exception.TargetSite` 反射（重载本身就会抛很多异常）；
    ///   ③ 把挂在 `GameLoop` 上的旧 `McsBenchmarkMgr` 组件销毁 —— 泛型 `GetComponent` 看不见它
    ///      （重载后是**另一个类型**），不销毁就每次重载多跑一份 `Update` / `LateUpdate`。
    ///
    /// 只清**基准命名空间**里的东西；生产补丁、别人的 mod 一律不碰。
    /// 整个清理都包在 try/catch 里：清不掉也只是"跟以前一样叠着"，绝不能让重载本身失败。
    /// </summary>
    internal static class McsBenchmarkReloadCleaner
    {
        /// <summary>基准测试全部类型所在的命名空间前缀（只认这一类）。</summary>
        private const string BenchmarkNamespace = "MiyakoCarryService.Client.Test";

        /// <summary>挂在 `GameLoop` 上的调度器组件名 —— 按**字符串**比对，跨程序集才认得出来。</summary>
        private const string ManagerTypeName = "McsBenchmarkMgr";

        private const string FirstChanceObserverTypeName =
            BenchmarkNamespace + ".Harness.Patches.McsBenchmarkFirstChanceObserver";

        private const string DiagnosticsTypeName =
            BenchmarkNamespace + ".Harness.McsBenchmarkDiagnostics";

        /// <summary>
        /// 清掉上一份程序集留下的基准残留。**必须在启用本次补丁之前**调用。
        /// 没有任何可清的东西时返回 null（不打扰日志）。
        /// </summary>
        public static string CleanBeforeInstall()
        {
            var disabledPatches = DisableStalePatches();
            var cleanedStatics = CleanStaleStatics();
            var destroyedManagers = DestroyStaleManagers();

            // ④ 分支覆盖探针（L1b）用的是**裸 Harmony**、不进 `ModPatchCache`，所以第 ① 步看不见它们；
            //    这里按 Harmony Id 把"不是本程序集装的"那一份摘掉（旧类型仍被 tick，不摘就会一直往旧静态表里写）
            var staleBranchPatches = McsBenchmarkBranchAnchorPatch.UnpatchStaleFromOtherAssemblies();

            if (disabledPatches == 0 && cleanedStatics == 0 && destroyedManagers == 0 && staleBranchPatches == 0)
            {
                return null;
            }

            return "脚本重载自清："
                 + $"摘掉上一份程序集残留的基准补丁 {disabledPatches} 个、"
                 + $"清理旧程序集静态 {cleanedStatics} 处、"
                 + $"销毁重复的基准调度器组件 {destroyedManagers} 个、"
                 + $"摘掉旧程序集的分支探针 {staleBranchPatches} 处方法"
                 + "（不做的话每次重载都会叠一整套补丁 + 多一份全局异常订阅 + 多一个 Update）";
        }

        /// <summary>
        /// ① 找出"上一个程序集"里仍登记在 `ModPatchCache` 的基准补丁，逐个 `Disable()`。
        /// 跳过**本程序集**的 —— 那批正是本次 Install 要重新启用的。
        /// </summary>
        private static int DisableStalePatches()
        {
            var currentAssembly = typeof(McsBenchmarkReloadCleaner).Assembly;

            List<ModulePatch> activePatches;
            try
            {
                activePatches = new List<ModulePatch>(ModPatchCache.GetActivePatches());
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"重载自清：读 `ModPatchCache` 失败（{exception.Message}）—— 跳过补丁清理");
                return 0;
            }

            var disabled = 0;
            foreach (var patch in activePatches)
            {
                if (patch == null)
                {
                    continue;
                }

                var patchType = patch.GetType();
                if (patchType.Assembly == currentAssembly)
                {
                    continue;
                }

                var fullName = patchType.FullName;
                if (fullName == null || !fullName.StartsWith(BenchmarkNamespace, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    patch.Disable();
                    disabled++;
                }
                catch (Exception exception)
                {
                    McsBenchmarkLog.Warning($"重载自清：摘掉旧补丁「{patchType.Name}」失败（{exception.Message}）");
                }
            }

            return disabled;
        }

        /// <summary>
        /// ② 清上一个程序集里的基准静态：先停采集窗口（`EndCapture`），再摘全局异常订阅（`Detach`）。
        ///
        /// 为什么用反射：这两样都活在**旧程序集**里，本程序集拿不到它们的 `Type` ——
        /// 只能按"程序集名相同、但 Assembly 实例不同"把它们找出来，再调它们的静态方法。
        /// 顺序不能反：`Detach` 在前的话，采集窗口还开着也没关系，但先 `EndCapture` 能立刻让
        /// 那个（可能卡在 true 的）闸门失效，省掉之后每一次异常的开销。
        /// </summary>
        private static int CleanStaleStatics()
        {
            var currentAssembly = typeof(McsBenchmarkReloadCleaner).Assembly;
            var cleaned = 0;

            Assembly[] loadedAssemblies;
            try
            {
                loadedAssemblies = AppDomain.CurrentDomain.GetAssemblies();
            }
            catch (Exception)
            {
                return 0;
            }

            foreach (var assembly in loadedAssemblies)
            {
                if (assembly == null || ReferenceEquals(assembly, currentAssembly))
                {
                    continue;
                }

                // 判据用"这个程序集里**有没有**我们的类型"，而不是比对装配件名 ——
                // 实测（2026-10-07 首版按名字比对）它对旧副本一个都没命中（日志里报 0 处），
                // 而"按类型找"不依赖 Mono 给旧副本起了什么名字。
                if (assembly.GetType(DiagnosticsTypeName, false) == null
                    && assembly.GetType(FirstChanceObserverTypeName, false) == null)
                {
                    continue;
                }

                if (InvokeStatic(assembly, DiagnosticsTypeName, "EndCapture"))
                {
                    cleaned++;
                }

                if (InvokeStatic(assembly, FirstChanceObserverTypeName, "Detach"))
                {
                    cleaned++;
                }
            }

            return cleaned;
        }

        /// <summary>③ 销毁挂在 `GameLoop` 上的旧 `McsBenchmarkMgr`（按类型名比对，跨程序集可识别）。</summary>
        private static int DestroyStaleManagers()
        {
            var gameLoop = GameLoop.Instance;
            if (gameLoop == null)
            {
                return 0;
            }

            MonoBehaviour[] behaviours;
            try
            {
                behaviours = gameLoop.gameObject.GetComponents<MonoBehaviour>();
            }
            catch (Exception)
            {
                return 0;
            }

            var destroyed = 0;
            foreach (var behaviour in behaviours)
            {
                if (behaviour == null)
                {
                    continue;
                }

                if (behaviour is McsBenchmarkMgr)
                {
                    // 本程序集的：留给 `McsBenchmarkMgr.Enable()` 的幂等判据去复用
                    continue;
                }

                if (!string.Equals(behaviour.GetType().Name, ManagerTypeName, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    UnityEngine.Object.Destroy(behaviour);
                    destroyed++;
                }
                catch (Exception exception)
                {
                    McsBenchmarkLog.Warning($"重载自清：销毁旧基准调度器失败（{exception.Message}）");
                }
            }

            return destroyed;
        }

        /// <summary>在指定程序集里找一个静态无参方法并调用；找不到/调用失败都返回 false（只记 Warning）。</summary>
        private static bool InvokeStatic(Assembly assembly, string typeFullName, string methodName)
        {
            try
            {
                var type = assembly.GetType(typeFullName, false);
                if (type == null)
                {
                    return false;
                }

                var method = type.GetMethod(
                    methodName,
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

                if (method == null || method.GetParameters().Length != 0)
                {
                    return false;
                }

                method.Invoke(null, null);
                return true;
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"重载自清：调用旧程序集的 {typeFullName}.{methodName}() 失败"
                                      + $"（{exception.Message}）—— 该项残留未清");
                return false;
            }
        }
    }
}
#endif
