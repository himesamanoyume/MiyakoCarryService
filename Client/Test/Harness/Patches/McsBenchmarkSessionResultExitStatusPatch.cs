#if DEBUG
using System;
using System.Reflection;
using EFT;
using EFT.UI;
using EFT.UI.SessionEnd;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 基准战局收尾：**跳过结算界面、自动回主菜单**。
    ///
    /// 为什么要有它：基准跑完会自己撤离（或过境），然后游戏停在结算界面等玩家点「返回主菜单」——
    /// 而基准根本不看结算内容，这一步纯属卡人。
    ///
    /// 做法复刻 Fika 的 `SessionResultExitStatus_Show_Patch`（它在队列观战时点的是同一个按钮）：
    /// Postfix 注入实例字段 `_mainMenuButton`（HarmonyX 里写作 `____mainMenuButton`），直接 `OnClick.Invoke()`。
    /// 按钮走的是 `ExitStatusScreenController.GoToMainMenu()`（`SessionResultExitStatus.cs:333`）
    /// → `SessionResultShowOperation.TryGoToMainMenu()`（`:401`）→ `ConcludeOperation()`（`:503`）
    /// → `TarkovApplication.ComebackToMainMenu()`（`:2185`）→ `MainMenu()` —— 也就是和玩家手点完全同一条路。
    /// 挂在 7 参重载上即可全覆盖：控制器重载内部会调它。
    ///
    /// ⚠️ 判据是 `McsBenchmarkRunState.AutoReturnToMainMenuArmed`，**不是**"会话是否活跃"——
    /// 结算界面出现得比 `FinishRun()` 里的 `EndSession()` 更晚，那时会话标记已经清了（见该字段注释）。
    /// 触发即一次性消费，避免误伤之后的普通战局。
    ///
    /// 过境不需要走这里：`TarkovApplication.OnGameEnd` 的 `ExitStatus.Transit` 分支直接回主菜单、不显示结算界面。
    /// </summary>
    internal sealed class McsBenchmarkSessionResultExitStatusPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(
                typeof(SessionResultExitStatus),
                nameof(SessionResultExitStatus.Show),
                new[]
                {
                    typeof(Profile), typeof(PlayerVisualRepresentation), typeof(ESideType),
                    typeof(ExitStatus), typeof(TimeSpan), typeof(IEftSession), typeof(bool),
                });
        }

        [PatchPostfix]
        private static void Postfix(DefaultUIButton ____mainMenuButton)
        {
            if (!McsBenchmarkRunState.TryConsumeAutoReturnToMainMenu())
            {
                return;
            }

            McsBenchmarkLog.Info("基准战局收尾：跳过结算界面，自动回主菜单"
                               + "（模拟点击「返回主菜单」，与 Fika 的观战者同款写法）");

            if (____mainMenuButton == null)
            {
                McsBenchmarkLog.Warning("结算界面的「返回主菜单」按钮为 null，无法自动返回 —— 请手动点它");
                return;
            }

            ____mainMenuButton.OnClick.Invoke();
        }
    }
}
#endif
