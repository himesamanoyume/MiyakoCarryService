#if DEBUG
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using EFT;
using MiyakoCarryService.Client.Test.Harness;
using MiyakoCarryService.Client.Test.Model;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Tests
{
    /// <summary>
    /// 环境类测试：本机这一侧的测试护航是否按配置真的生成了。
    /// 它同时是"阶段 3 地基是否还活着"的哨兵 —— 以后任何改动把护航生成弄坏，这里立刻红。
    /// </summary>
    internal sealed class McsBenchmarkSpawnedBotPlayersTest : McsBenchmarkTestBase
    {
        /// <summary>先给护航一点时间把装备/层注入跑完，避免「直接测试」时测到半初始化的状态。</summary>
        private const float SettleSeconds = 1f;

        public override string Id => "Setup.SpawnedBotPlayers";

        public override string Title => "护航生成";

        public override string Description => "按「本机护航数量」配置生成护航，断言数量一致且全部存活";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            yield return context.Wait(SettleSeconds);

            var expectedCount = McsBenchmarkEnvironment.ExpectedBotPlayerCount;
            var botPlayers = context.BotPlayers;

            context.Check(
                "spawn.count",
                $"应生成 {expectedCount} 名护航",
                botPlayers.Count == expectedCount,
                $"实际 {botPlayers.Count} 名"
                + (expectedCount == McsBenchmarkSession.LocalBotPlayerCount
                    ? string.Empty
                    : $"（本机配置 {McsBenchmarkSession.LocalBotPlayerCount} 名，"
                      + $"{McsBenchmarkSession.LocalBotPlayerCount - expectedCount} 名已在转移里被"
                      + "「死亡过滤」淘汰 —— 这正是产线「死亡的护航不重生」的行为）"));

            var aliveCount = 0;
            foreach (var botPlayer in botPlayers)
            {
                if (botPlayer.HealthController != null && botPlayer.HealthController.IsAlive)
                {
                    aliveCount++;
                }
            }

            context.Check(
                "spawn.alive",
                "生成的护航全部存活",
                botPlayers.Count > 0 && aliveCount == botPlayers.Count,
                $"存活 {aliveCount}/{botPlayers.Count}");

            var leadPlayer = context.LeadPlayer;
            context.Check(
                "spawn.lead",
                "护航有老板（假老板或真玩家）",
                leadPlayer != null,
                leadPlayer == null ? "取不到老板" : $"老板={leadPlayer.ProfileId}");

            // 同队判定：EFT 只看 Profile.Info.GroupId（Player.cs:4842）
            var mainPlayer = context.MainPlayer;
            if (mainPlayer != null && leadPlayer != null)
            {
                var sameGroup = mainPlayer.Profile.Info.GroupId == leadPlayer.Profile.Info.GroupId
                                && !string.IsNullOrEmpty(mainPlayer.Profile.Info.GroupId);
                context.Check(
                    "spawn.sameGroup",
                    "真玩家与老板同队（否则 HUD 会把老板标成黄色）",
                    sameGroup,
                    $"玩家 GroupId='{mainPlayer.Profile.Info.GroupId}'，老板 GroupId='{leadPlayer.Profile.Info.GroupId}'");
            }
        }
    }

    /// <summary>
    /// 环境类测试：护航是否真的跟随老板。
    ///
    /// ⚠️ 这个测试**必须让双方真的动起来**，否则等于没测：
    ///   · 护航生成时就落在老板身边 2~4m，如果只量一次距离，断言永远通过、什么都测不到
    ///     （这正是第一版的毛病 —— 日志里"距离 2.1m"其实就是出生距离）；
    ///   · 老板如果不动，"跟随"这个动作根本不存在。
    ///
    /// ⚠️ **不再"把护航丢到远处再让它们跑回来"**（第二版的做法，已废弃）：
    /// Mcs 里护航的速度与姿势是**镜像老板**的（`GoToPointLogic.cs:44`
    /// `UpdateToGo(false, leaderMovementContext.CharacterMovementSpeed, leaderMovementContext.PoseLevel)`），
    /// 老板站住不动时它的 `CharacterMovementSpeed` 是 0，被丢出去的护航只能慢走到不了位 ——
    /// 实测两轮都是"30 秒从 44m 只跑到 23m"，红的是驱动方式而不是 AI。
    /// 现在改成符合真实使用场景的形态：**护航就待在老板身边，老板真实走一段，护航一路跟住**。
    ///
    /// 三步：
    ///   ① 开测时断言护航都还在老板身边（等待期不该有任何东西把它们挪走）；
    ///   ② 让老板真实位移 20m（走 `BotOwner.GoToSomePointData`，不是传送），
    ///      全程轮询最大距离，并断言每名护航自己真的走了一段（不然"跟随"没被验证）；
    ///   ③ 老板停下后看它们是否重新聚拢。
    /// </summary>
    internal sealed class McsBenchmarkFollowsLeadPlayerTest : McsBenchmarkTestBase
    {
        /// <summary>开测时护航应还在老板这么近（米）。用来验证"等待期没有把它挪走"。</summary>
        private const float NearbyDistance = 15f;

        /// <summary>"聚拢到位"的判定距离（米）。</summary>
        private const float RegroupDistance = 8f;

        /// <summary>老板要走出的距离（米），以及移动期间护航允许的最大距离（米）。</summary>
        private const float LeadWalkDistance = 20f;
        private const float MaxDistanceWhileMoving = 25f;

        /// <summary>老板走到位的超时（秒）。</summary>
        private const float LeadArriveTimeoutSeconds = 30f;

        /// <summary>停下后重新聚拢的超时（秒）。</summary>
        private const float SettleTimeoutSeconds = 20f;

        /// <summary>每名护航在老板行走期间至少要自己走出这么远（米）—— 否则"跟随"其实没被测到。</summary>
        private const float MinBotPlayerMove = 8f;

        public override string Id => "Setup.FollowsLeadPlayer";

        public override string Title => "护航跟随老板";

        public override string Description =>
            "让老板真实位移 20m，断言护航全程跟得住、自己也在走，且老板停下后重新聚拢";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var leadPlayer = context.LeadPlayer;
            var botPlayers = context.BotPlayers;

            if (leadPlayer == null || botPlayers.Count == 0)
            {
                context.Check(
                    "follow.setup",
                    "存在老板与可检查的护航",
                    false,
                    $"老板={(leadPlayer == null ? "无" : leadPlayer.ProfileId)}，护航 {botPlayers.Count} 名");
                yield break;
            }

            // —— ① 开测时护航应还在老板身边（等待期不该把它们挪走） ——
            var startDistances = botPlayers.ToDictionary(
                botPlayer => botPlayer, botPlayer => Vector3.Distance(botPlayer.Position, leadPlayer.Position));

            context.Check(
                "follow.nearby",
                $"开测时护航都还在老板 {NearbyDistance:F0}m 内（等待期不该把任何单位挪走）",
                startDistances.Values.All(distance => distance <= NearbyDistance),
                string.Join("，", startDistances.Select(pair => $"{pair.Key.ProfileId}={pair.Value:F1}m")));

            // —— ② 老板真实位移，验证"持续跟随" ——
            var walkTarget = PickLeadWalkTarget(leadPlayer);
            if (!walkTarget.HasValue)
            {
                context.Check("follow.walktarget", "能为老板找一个可走到的目标点", false,
                    "随机 + 均匀扫描 + 距离退让都没找到可达点");
                yield break;
            }

            var leadStartPosition = leadPlayer.Position;
            var escortStartPositions = botPlayers.ToDictionary(botPlayer => botPlayer, botPlayer => botPlayer.Position);

            if (!context.LeadWalkTo(walkTarget.Value))
            {
                context.Check(
                    "follow.walk",
                    "能让假老板真实位移",
                    false,
                    "本局没有假老板（「生成静止假老板」关掉时无法测持续跟随）");
                yield break;
            }

            var maxDistanceWhileMoving = 0f;
            var arrivedPending = new McsBenchmarkPending();
            var walkStartTime = Time.time;
            while (Time.time - walkStartTime < LeadArriveTimeoutSeconds)
            {
                foreach (var botPlayer in botPlayers)
                {
                    var distance = context.DistanceToLead(botPlayer);
                    if (distance > maxDistanceWhileMoving)
                    {
                        maxDistanceWhileMoving = distance;
                    }
                }

                if (context.IsLeadArrived())
                {
                    arrivedPending.Completed = true;
                    break;
                }

                yield return new WaitForSeconds(0.25f);
            }

            arrivedPending.ElapsedSeconds = Time.time - walkStartTime;
            arrivedPending.TimedOut = !arrivedPending.Completed;

            var leadMovedDistance = Vector3.Distance(leadPlayer.Position, leadStartPosition);
            context.Check(
                "follow.leadmoved",
                "老板真的位移了（老板不动就无从谈跟随）",
                leadMovedDistance >= LeadWalkDistance * 0.5f,
                $"老板位移 {leadMovedDistance:F1}m（目标 {LeadWalkDistance:F0}m 外），用时 {arrivedPending.ElapsedSeconds:F1}s"
                + (arrivedPending.TimedOut ? "，未走到目标（超时）" : string.Empty));

            context.Check(
                "follow.maxdistance",
                $"护航在老板移动全程都待在 {MaxDistanceWhileMoving:F0}m 内",
                maxDistanceWhileMoving <= MaxDistanceWhileMoving,
                $"观测到的最大距离 {maxDistanceWhileMoving:F1}m");

            // 每名护航自己也得走一段：只查"离老板多远"可能被"老板走得也不远"蒙过去
            foreach (var botPlayer in botPlayers)
            {
                var moved = Vector3.Distance(botPlayer.Position, escortStartPositions[botPlayer]);
                context.Check(
                    $"follow.moved.{botPlayer.ProfileId}",
                    $"护航跟着老板真的走了一段（≥ {MinBotPlayerMove:F0}m）",
                    moved >= MinBotPlayerMove,
                    $"自己走了 {moved:F1}m，同时距老板 {context.DistanceToLead(botPlayer):F1}m");
            }

            context.ClearLeadWalkTarget();

            // 老板停下后应该重新聚拢
            var settlePending = new McsBenchmarkPending();
            yield return context.WaitUntil(
                () => botPlayers.All(botPlayer => context.DistanceToLead(botPlayer) <= RegroupDistance),
                SettleTimeoutSeconds,
                settlePending);

            foreach (var botPlayer in botPlayers)
            {
                var distance = context.DistanceToLead(botPlayer);
                context.Check(
                    $"follow.settled.{botPlayer.ProfileId}",
                    $"老板停下后应重新聚到 {RegroupDistance:F0}m 内",
                    distance <= RegroupDistance,
                    $"距离 {distance:F1}m，用时 {settlePending.ElapsedSeconds:F1}s");
            }

            // —— 本项账本（L2 / Wave 2）：跟随是靠**通用层兜底**驱动的（没有专门的"跟随"出口），
            // 所以真正该点亮的是 `Mcs:Default`；`Mcs:TooFar3` / `Mcs:Partoling3` 出现也合理
            //（离老板太远 / 到点后巡逻一下）。**只记录、不判红**。
            McsBenchmarkBranchAssert.ReportObserved(
                context,
                "branch.follow.observed",
                "通用层 + 兜底的出口点亮情况（只记录、不判红）",
                McsBenchmarkBranchAssert.Merge(
                    McsBenchmarkBranchManifest.CommonReasons,
                    McsBenchmarkBranchManifest.GuardAndFallbackReasons));
        }

        /// <summary>
        /// 给老板挑一个"真实走得通"的目标点：随机方向 20m，逐个用 NavMesh 校验可达性。
        /// 挑不到就返回 null，由调用方判红 —— 不能退化成"随便设个点让老板撞墙"。
        /// </summary>
        private static Vector3? PickLeadWalkTarget(Player leadPlayer)
        {
            // 三级降级（与放置同一套思路）：20m → 15m → 12m → 8m，每个距离档先随机 8 次、再按 24 个固定角度扫一圈。
            // 上一版是"20m + 纯随机 20 次"，在储备站这种室内图实测 20/20 全失败（点大多落在墙后算不出完整路径），
            // 直接把整个跟随测试堵死在 follow.walktarget 上。
            var distances = new[] { LeadWalkDistance, 15f, 12f, 8f };
            foreach (var distance in distances)
            {
                for (var attempt = 0; attempt < 8 + 24; attempt++)
                {
                    Vector3 direction;
                    if (attempt < 8)
                    {
                        direction = UnityEngine.Random.insideUnitSphere;
                        direction.y = 0f;
                        if (direction.sqrMagnitude < 0.01f)
                        {
                            continue;
                        }

                        direction.Normalize();
                    }
                    else
                    {
                        var angle = Mathf.PI * 2f * (attempt - 8) / 24f;
                        direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                    }

                    var candidate = leadPlayer.Position + direction * distance;
                    if (!McsBenchmarkPlacement.TryResolveOnNavMesh(candidate, leadPlayer.Position, out var resolved, out _))
                    {
                        continue;
                    }

                    McsBenchmarkLog.Info($"老板行走目标点：距老板 {Vector3.Distance(resolved, leadPlayer.Position):F1}m"
                                       + $"（距离档 {distance:F0}m，第 {attempt + 1} 次尝试）");
                    return resolved;
                }
            }

            return null;
        }
    }
}
#endif
