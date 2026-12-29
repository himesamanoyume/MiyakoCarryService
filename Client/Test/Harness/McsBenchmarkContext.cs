#if DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Test.Bots;
using MiyakoCarryService.Client.Test.Model;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>一次"等到条件成立"的结果。协程没法直接返回值，所以由调用方建一个实例传进来。</summary>
    internal sealed class McsBenchmarkPending
    {
        /// <summary>条件在超时前成立了。</summary>
        public bool Completed;

        /// <summary>等到了超时仍然没成立。</summary>
        public bool TimedOut;

        /// <summary>实际等待的秒数。</summary>
        public float ElapsedSeconds;
    }

    /// <summary>
    /// 测试项的执行上下文：把"当前环境里有什么"、"怎么下断言"、"怎么让单位动起来"收在一处。
    /// 测试项只读它、往里写 Check，不直接碰 McsMgr / 生成器 / 放置原语。
    /// </summary>
    internal sealed class McsBenchmarkContext
    {
        private readonly List<McsBenchmarkCheck> _checks = new();

        public McsBenchmarkContext(EMcsBenchmarkPhase phase)
        {
            Phase = phase;
        }

        /// <summary>本次执行所处的相位（首轮 / 转移后）。</summary>
        public EMcsBenchmarkPhase Phase { get; }

        public IReadOnlyList<McsBenchmarkCheck> Checks => _checks;

        public Player MainPlayer => Singleton<GameWorld>.Instance?.MainPlayer;

        /// <summary>本局护航跟随的老板（假老板或真玩家）。取不到返回 null。</summary>
        public Player LeadPlayer
        {
            get
            {
                var leadId = McsBenchmarkEnvironment.LeadPlayerId;
                if (string.IsNullOrEmpty(leadId))
                {
                    return null;
                }

                return Singleton<GameWorld>.Instance?.GetEverExistedPlayerByID(leadId);
            }
        }

        /// <summary>本局由基准测试生成的护航。</summary>
        public IReadOnlyList<Player> BotPlayers
        {
            get
            {
                var result = new List<Player>();
                var gameWorld = Singleton<GameWorld>.Instance;
                if (gameWorld == null)
                {
                    return result;
                }

                foreach (var botPlayerId in McsBenchmarkEnvironment.SpawnedBotPlayerIds)
                {
                    var player = gameWorld.GetEverExistedPlayerByID(botPlayerId);
                    if (player != null)
                    {
                        result.Add(player);
                    }
                }

                return result;
            }
        }

        /// <summary>下一条断言。<paramref name="evidence"/> 记录观测值，不通过时靠它定位。</summary>
        /// <param name="branchExpected">
        /// 分支覆盖类断言专用：本条的期望分支集（写进报告的结构化字段，见 `coverage.branches` 同一套 label）。
        /// 非分支断言传 null。
        /// </param>
        /// <param name="branchMissing">分支覆盖类断言专用：本条里未点亮的那些分支。</param>
        public void Check(
            string id,
            string description,
            bool passed,
            string evidence = null,
            string[] branchExpected = null,
            string[] branchMissing = null)
        {
            _checks.Add(new McsBenchmarkCheck
            {
                Id = id,
                Description = description,
                Passed = passed,
                Evidence = evidence,
                ElapsedSeconds = McsBenchmarkLog.ElapsedSeconds,
                BranchExpected = branchExpected,
                BranchMissing = branchMissing,
            });

            var mark = passed ? "✔" : "✘";
            var evidenceText = string.IsNullOrEmpty(evidence) ? string.Empty : $"｜{evidence}";
            McsBenchmarkLog.Info($"  {mark} {id} — {description}{evidenceText}");
        }

        /// <summary>等待若干秒（战局内时间）。</summary>
        public IEnumerator Wait(float seconds)
        {
            yield return new WaitForSeconds(seconds);
        }

        /// <summary>
        /// 轮询等待条件成立。<paramref name="pending"/> 会带上"完成还是超时"以及实际耗时。
        /// 用它代替"死等固定秒数再断言"：早成立就早结束，测试既快又稳。
        /// </summary>
        public IEnumerator WaitUntil(
            Func<bool> condition, float timeoutSeconds, McsBenchmarkPending pending, float pollInterval = 0.25f)
        {
            pending.Completed = false;
            pending.TimedOut = false;
            pending.ElapsedSeconds = 0f;

            var startTime = Time.time;
            var waitInterval = new WaitForSeconds(pollInterval);

            while (Time.time - startTime < timeoutSeconds)
            {
                if (condition())
                {
                    pending.Completed = true;
                    pending.ElapsedSeconds = Time.time - startTime;
                    yield break;
                }

                yield return waitInterval;
            }

            pending.ElapsedSeconds = Time.time - startTime;
            pending.Completed = condition();
            pending.TimedOut = !pending.Completed;
        }

        /// <summary>把一名单位直接传送到坐标（仅 AI 单位可用）。</summary>
        public bool Teleport(Player player, Vector3 position)
        {
            return McsBenchmarkPlacement.TryTeleport(player, position);
        }

        /// <summary>
        /// 把一名单位放到锚点附近（<see cref="EMcsBenchmarkPlacement.TeleportThenApproach"/> 专用）。
        /// 传送之后要让单位自己走完最后一段，所以调用方应紧接着等它到位。
        /// </summary>
        public bool PlaceNear(
            Player player, McsBenchmarkAnchor anchor, out float distanceToTarget,
            Vector3? awayFromTarget = null, bool exact = false)
        {
            return McsBenchmarkPlacement.TryPlaceNear(
                player, anchor, out _, out distanceToTarget, awayFromTarget, exact);
        }

        /// <summary>
        /// 把一名单位**确定性地**放到锚点外的 [min, max] 米处、且与锚点**同层**（B 方案，不掷随机数）。
        /// 专给"到达后的状态/动作"类用（固定武器）：随机环带会把单位掷到下层，它爬不上来 ⇒ 整项超时。
        /// 见 <see cref="McsBenchmarkPlacement.TryPlaceDeterministicSameFloor"/>。
        /// </summary>
        public bool PlaceDeterministicSameFloor(
            Player player, McsBenchmarkAnchor anchor, float minDistance, float maxDistance, out float distanceToTarget)
        {
            return McsBenchmarkPlacement.TryPlaceDeterministicSameFloor(
                player, anchor, minDistance, maxDistance, out _, out distanceToTarget);
        }

        /// <summary>通过生产指令层让一名护航前往坐标（对应菜单里的"前往地点"）。</summary>
        public void CommandGoToPoint(Player botPlayer, Vector3 position)
        {
            McsBenchmarkCommand.GoToPoint(LeadPlayer, botPlayer, position);
        }

        /// <summary>通过生产指令层让一名护航原地待命。</summary>
        public void CommandHoldPosition(Player botPlayer)
        {
            McsBenchmarkCommand.HoldPosition(LeadPlayer, botPlayer);
        }

        /// <summary>让假老板真实走到一个点（本局没有假老板时返回 false）。</summary>
        public bool LeadWalkTo(Vector3 position)
        {
            if (string.IsNullOrEmpty(McsBenchmarkLeadLayer.CurrentLeadProfileId))
            {
                return false;
            }

            McsBenchmarkLeadLayer.WalkTarget = position;
            return true;
        }

        /// <summary>清掉假老板的行走目标（回到静止待命）。</summary>
        public void ClearLeadWalkTarget()
        {
            McsBenchmarkLeadLayer.WalkTarget = null;
        }

        /// <summary>老板是否已经走到当前行走目标附近。</summary>
        public bool IsLeadArrived()
        {
            var leadPlayer = LeadPlayer;
            var walkTarget = McsBenchmarkLeadLayer.WalkTarget;
            if (leadPlayer == null || !walkTarget.HasValue)
            {
                return false;
            }

            return Vector3.Distance(leadPlayer.Position, walkTarget.Value) <= McsBenchmarkLeadLayer.ArriveRadius;
        }

        /// <summary>单位到老板的距离（米）。</summary>
        public float DistanceToLead(Player player)
        {
            var leadPlayer = LeadPlayer;
            if (player == null || leadPlayer == null)
            {
                return float.MaxValue;
            }

            return Vector3.Distance(player.Position, leadPlayer.Position);
        }

        /// <summary>本局全部测试 AI 的 `BotOwner`（假老板 + 护航）。</summary>
        public IReadOnlyList<BotOwner> TestBotOwners
        {
            get
            {
                var result = new List<BotOwner>();

                var leadBotOwner = LeadPlayer?.AIData?.BotOwner;
                if (leadBotOwner != null)
                {
                    result.Add(leadBotOwner);
                }

                foreach (var botPlayer in BotPlayers)
                {
                    var botOwner = botPlayer?.AIData?.BotOwner;
                    if (botOwner != null)
                    {
                        result.Add(botOwner);
                    }
                }

                return result;
            }
        }

        /// <summary>取一名护航的 Mcs 数据（不是 Mcs 就返回 null）。拾取 / 代理 / 固定武器的状态都在它身上。</summary>
        public static McsBotPlayerData GetMcsBotPlayerData(Player botPlayer)
        {
            return botPlayer?.AIData?.BotOwner?.GetMcsBotPlayerData();
        }

        /// <summary>
        /// 取一名护航的 Mcs 配置（拾取总开关 / 价格阈值 / 屏蔽位掩码都在它身上）。
        /// 测试项要临时改配置时，**先备份原值、跑完还原** —— 它是与生产共享的实例。
        /// </summary>
        public static McsBotPlayerConfig GetMcsBotPlayerConfig(Player botPlayer)
        {
            return GetMcsBotPlayerData(botPlayer)?.McsAILeadPlayer?.McsBotPlayerConfig;
        }

        /// <summary>用生产指令层让一名护航去操作某个固定武器（对应菜单里的"使用固定武器"）。</summary>
        public bool CommandStationaryWeapon(Player botPlayer, string targetId)
        {
            return McsBenchmarkCommand.StationaryWeaponProxy(LeadPlayer, botPlayer, targetId);
        }
    }
}
#endif
