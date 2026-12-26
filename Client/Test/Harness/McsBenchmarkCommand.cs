using System;
using EFT;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 让测试项通过**生产指令层**驱动护航，而不是自己抄一遍 intent 字段。
    ///
    /// `McsCommandContext` 是字段全 public 的普通类，可以自由构造，所以测试项能直接调 `CommandMgr` 里的
    /// action —— 跑的是用户按菜单时跑的同一段代码，保真度最高，也不会因为手写 `SetIntent`
    /// 而与生产逻辑漂移。
    ///
    /// 注意 `GoToPointCommandAction` 内部会走 `Tools.GetPosNearTarget(...)`，也就是它自己会把目标点
    /// 贴到导航网格附近，落点不需要我们操心。
    /// </summary>
    internal static class McsBenchmarkCommand
    {
        /// <summary>命令某名护航前往一个坐标（对应菜单里的"前往地点"）。</summary>
        public static void GoToPoint(Player leadPlayer, Player botPlayer, Vector3 position)
        {
            Execute("前往地点", leadPlayer, botPlayer, commandMgr => commandMgr.GoToPointCommandAction(Build(leadPlayer, botPlayer, position)));
        }

        /// <summary>命令某名护航原地待命。</summary>
        public static void HoldPosition(Player leadPlayer, Player botPlayer)
        {
            Execute("原地待命", leadPlayer, botPlayer, commandMgr => commandMgr.HoldPositionCommandAction(Build(leadPlayer, botPlayer, null)));
        }

        /// <summary>命令某名护航回到老板身边（护航侧原生的"跟着我"归位行为）。</summary>
        public static void Regroup(Player leadPlayer, Player botPlayer)
        {
            Execute("回到老板身边", leadPlayer, botPlayer, commandMgr => commandMgr.RegroupCommandAction(Build(leadPlayer, botPlayer, null)));
        }

        /// <summary>
        /// 命令某名护航去操作一个固定武器（对应菜单里的固定武器代理项）。
        /// 命令内部会自己 `FindInteractableObjectData(targetId)` 取坐标，所以这里只要 Id。
        /// </summary>
        public static bool StationaryWeaponProxy(Player leadPlayer, Player botPlayer, string targetId)
        {
            return Execute(
                "使用固定武器",
                leadPlayer,
                botPlayer,
                commandMgr => commandMgr.StationaryWeaponProxyActionCommandAction(Build(leadPlayer, botPlayer, null, targetId)));
        }

        /// <summary>
        /// 命令某名护航去执行一个**代理任务**（对应菜单里的任务代理项）。
        /// `targetId` 用 `QuestData.Id()`，`position` 用任务区位置。
        /// </summary>
        public static bool QuestProxy(Player leadPlayer, Player botPlayer, string targetId, Vector3 position)
        {
            return Execute(
                "执行任务代理",
                leadPlayer,
                botPlayer,
                commandMgr => commandMgr.QuestProxyActionCommandAction(Build(leadPlayer, botPlayer, position, targetId)));
        }

        private static McsCommandContext Build(Player leadPlayer, Player botPlayer, Vector3? position, string targetId = null)
        {
            return new McsCommandContext
            {
                McsLeadPlayer = leadPlayer,
                McsBotPlayer = botPlayer,
                Position = position,
                TargetId = targetId,
            };
        }

        private static bool Execute(string commandName, Player leadPlayer, Player botPlayer, Action<CommandMgr> action)
        {
            if (botPlayer == null || botPlayer.AIData?.BotOwner == null)
            {
                McsBenchmarkLog.Error($"下发「{commandName}」失败：目标不是可驱动的 AI 单位");
                return false;
            }

            try
            {
                // 传送会按生产做法把 mover 暂停（`Mover.Pause = true`，用来掐掉 `method_12` 的拉回路径）。
                // 而"指令"的含义就是"动起来" ⇒ 下发前显式解除暂停，
                // 否则护航会带着 Pause 站在落点上一动不动（表现为"传送成功但零位移"）。
                ResumeMover(botPlayer.AIData.BotOwner);

                action(MgrAccessor.Get<CommandMgr>());
                return true;
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"下发「{commandName}」给 {botPlayer.ProfileId} 失败：{exception}");
                return false;
            }
        }

        /// <summary>解除传送留下的 `Mover.Pause`（配对的是 <see cref="McsBenchmarkPlacement"/> 的传送实现）。</summary>
        private static void ResumeMover(BotOwner botOwner)
        {
            try
            {
                if (botOwner?.Mover != null && botOwner.Mover.Pause)
                {
                    botOwner.Mover.Pause = false;
                }
            }
            catch (Exception)
            {
                // 个别情况下 Pause 写不进去也不影响：后面 `GoToSomePointData.SetPoint` 同样会把它带起来
            }
        }
    }
}
