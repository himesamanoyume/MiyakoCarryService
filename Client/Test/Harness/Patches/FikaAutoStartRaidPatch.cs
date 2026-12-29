#if DEBUG
using System.Reflection;
using HarmonyLib;
using MiyakoCarryService.Client.Utils;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 自动跳过 Fika 的「开始战局」等待。
    ///
    /// Fika 的主机在战局初始化到 85% 之后会走 HostGameController.WaitForHostToStart()：
    ///     CreateStartButton() 造出「开始战局」按钮 → while (!RaidStarted) await Task.Yield();
    /// 必须玩家手点那个按钮才会把 RaidStarted 置 true，战局才真正开始 —— 基准测试要全自动，不能等人。
    ///
    /// 所以在按钮创建的那一刻（CreateStartButton 的 Prefix）就把 RaidStarted 置 true：
    /// 等待循环随即退出，Fika 自己会紧接着销毁这个按钮（HostGameController.cs:467-470）。
    /// 效果等价于"主机点了开始战局"，只是不需要任何人工操作。
    ///
    /// 目标类型用名字反射解析 —— Client 工程不引用 Fika.Core；Fika 没安装时这个补丁根本不会被启用。
    /// 只在基准战局里、且只在主机（IsServer）上生效。
    /// </summary>
    internal sealed class FikaAutoStartRaidPatch : ModulePatch
    {
        /// <summary>Fika 的 BaseGameController（CreateStartButton 定义在这里，HostGameController 继承它）。</summary>
        public const string TargetTypeName = "Fika.Core.Main.GameMode.BaseGameController";

        protected override MethodBase GetTargetMethod()
        {
            var targetType = AccessTools.TypeByName(TargetTypeName);
            return AccessTools.Method(targetType, "CreateStartButton");
        }

        [PatchPrefix]
        public static void Prefix(object __instance)
        {
            if (__instance == null)
            {
                return;
            }

            var benchmarkMgr = McsBenchmarkMgr.Instance;
            if (benchmarkMgr == null || !benchmarkMgr.IsBenchmarkRaid)
            {
                return;
            }

            // 注意：这里**没有**开关 —— "自动开始战局"是无条件行为（用户 2026-10-05 要求去掉配置项）。
            var traverse = Traverse.Create(__instance);
            if (!traverse.Property("IsServer").GetValue<bool>())
            {
                // 客户端不在这里开局，它等主机广播
                return;
            }

            // RaidStarted 是 { get; internal set; }，Traverse 能拿到非公开 setter
            traverse.Property("RaidStarted").SetValue(true);
            McsBenchmarkLog.Info("已自动跳过 Fika 的「开始战局」等待，主机直接开局");
        }
    }
}
#endif
