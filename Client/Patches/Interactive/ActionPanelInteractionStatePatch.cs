using System.Reflection;
using EFT.UI;
using HarmonyLib;
using MiyakoCarryService.Client.Utils;
using SPTushonka.Reflection.Patching;

namespace MiyakoCarryService.Client.Patches.Interactive
{
    /// <summary>
    /// 指令菜单闪烁修复（4.1 语义的 UI 侧等价实现）。
    /// </summary>
    /// <remarks>
    /// 4.1 是在 <c>BindableState&lt;AvailableInteractionState&gt;.set_Value</c> 上打前缀，
    /// 在 <c>UpdateState</c> 触发事件之前就把游戏值换回我们的菜单，因此 UI 只会看到我们的菜单。
    /// 5.0 无法 patch 该 IL2CPP 泛型共享方法（调用原方法会走 il2cpp_runtime_invoke 缺泛型上下文 ⇒ AV），
    /// 改用 <c>InteractionsChangedHandler</c> 的 **postfix** 纠正：游戏值先进 bindable，
    /// <c>ActionPanel.AvailableInteractionStateChangedHandler</c> 先把交互按钮面板隐藏/清空，
    /// 随后 postfix 再挂回我们的菜单并重建 ⇒ 每次交互变化都「隐藏 → 显示」，表现为闪烁。
    /// 这里在 UI 的唯一订阅点上做前缀过滤：菜单打开期间，非本菜单的中间态一律不呈现，
    /// 即等价于 4.1 的 setter 拦截，同时保留 postfix 对世界物件动作的合并。
    /// </remarks>
    public sealed class ActionPanelInteractionStatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
            => AccessTools.Method(typeof(ActionPanel), "AvailableInteractionStateChangedHandler");

        [PatchPrefix]
        public static bool Prefix(ActionPanel __instance, AvailableInteractionState interactionState)
            => InteractionMenu.Visible(__instance._owner, interactionState);
    }
}
