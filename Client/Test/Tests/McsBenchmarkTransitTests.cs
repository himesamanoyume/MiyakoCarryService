#if DEBUG
using System.Collections;
using System.Linq;
using EFT;
using MiyakoCarryService.Client.Test.Harness;
using MiyakoCarryService.Client.Test.Harness.Patches;
using MiyakoCarryService.Client.Test.Model;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Test.Tests
{
    /// <summary>
    /// 阶段 7：过境的**前提** —— 目的地确实被改写回了基准地图（储备站）。
    ///
    /// 为什么要有它：过境能不能"原地转一圈继续测"，全看 `McsBenchmarkTransitPatch` 有没有把
    /// `TransitPoint.parameters.location` 改写成储备站。这一步失败了，后面"过境"就会把基准送到别的地图，
    /// 锚点 / 测试起点 / 场景物**全部失效**，而现场只会表现为"下一局跑不了测试项"——
    /// 把前提单独断言出来，故障定位就从"猜"变成"看一眼报告"。
    ///
    /// 纯逻辑、零世界副作用：不挪单位、不撒物件、不发起过境。
    /// 首轮 / 转移相位都可勾（每一局开局 `TransitController.InitTransitPoints` 都会重跑一次补丁）。
    ///
    /// ⚠️ 一旦被勾选运行，就**不软化**：`RewrittenCount == 0` 一律判红 —— 那正是"前提不成立"。
    ///（真的端到端验证要发起一次过境，那是 <see cref="McsBenchmarkTransitFollowBotPlayersTest"/> 的事。）
    /// </summary>
    internal sealed class McsBenchmarkTransitDestinationPatchedTest : McsBenchmarkTestBase
    {
        public override string Id => "Transit.DestinationPatched";

        public override string Title => "过境目的地已改写";

        public override string Description =>
            "断言过境点目的地确实被改写成基准地图（储备站）、且过境点可用（active / 倒计时已缩短）——"
            + "纯逻辑，不发起过境";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            if (!McsBenchmarkBootstrap.IsActiveBenchmarkRaid)
            {
                context.Check("transit.destination.armed", "本项必须在基准战局内运行", false,
                    "当前不是基准战局 —— 过境目的地改写补丁只在基准战局生效，本项无从判定");
                yield break;
            }

            var expectedLocation = McsBenchmarkRaidDriver.ResolveBenchmarkLocationString();
            var rewrittenCount = McsBenchmarkTransitPatch.RewrittenCount;
            var appliedLocation = McsBenchmarkTransitPatch.LastAppliedLocation;

            context.Check("transit.destination.rewritten",
                "过境目的地改写补丁真的跑到过（`InitTransitPoints` 被改写）",
                rewrittenCount > 0 && !string.IsNullOrEmpty(appliedLocation),
                $"改写条目数={rewrittenCount}，写入的目的地='{appliedLocation}'；"
                + "为 0 说明补丁没生效或 `InitTransitPoints` 没跑（本图没有过境点？）");

            context.Check("transit.destination.location",
                "写入的目的地与基准地图一致",
                appliedLocation == expectedLocation,
                $"写入='{appliedLocation}'，期望='{expectedLocation}'");

            var points = McsBenchmarkTransitDriver.CollectUsableTransitPoints();
            context.Check("transit.destination.points",
                "本局存在可用的过境点",
                points.Count > 0,
                points.Count == 0
                    ? "pointsById 为空 —— 没有 `parameters` 的过境点，本图过境不可测"
                    : "过境点：" + string.Join("；", points.Select(point =>
                        $"{point.parameters.id}/{point.parameters.name}"
                        + $"(目的地={point.parameters.location}, active={point.parameters.active}, "
                        + $"activateAfterSec={point.parameters.activateAfterSec}, time={point.parameters.time})")));

            // 逐点核对：目的地全部是我们改写的那一个，且都处于"立刻可过境"的状态
            //（原版默认 `activateAfterSec=999` + 30s 倒计时，不改就永远等不到）
            var badPoints = points
                .Where(point => point.parameters.location != expectedLocation
                                || !point.parameters.active
                                || point.parameters.activateAfterSec > 0
                                || point.parameters.time <= 0)
                .Select(point => $"{point.parameters.id}/{point.parameters.name}"
                               + $"(目的地={point.parameters.location}, active={point.parameters.active}, "
                               + $"activateAfterSec={point.parameters.activateAfterSec}, time={point.parameters.time})")
                .ToList();

            context.Check("transit.destination.perPoint",
                "每个过境点都指向基准地图、且已激活",
                points.Count > 0 && badPoints.Count == 0,
                badPoints.Count == 0
                    ? $"全部 {points.Count} 个过境点合规（期望目的地='{expectedLocation}'、active=True、"
                      + "activateAfterSec<=0、time>0）"
                    : $"有 {badPoints.Count} 个过境点不合规：{string.Join("；", badPoints)}");

            // 解析得到"可读名"这件事本身也要留证：`ResolveBenchmarkLocationString` 内部就是
            // SPT `locations` 字典里按 `Id` 匹配（`TryGetLocationById` 的同一套判据），
            // 它返回空就说明目的地根本解析不到 —— 那会直接 `MainMenu(null)` 回主界面。
            context.Check("transit.destination.resolvable",
                "目的地是可解析的 `Location.Id`（否则过境后会被送回主界面）",
                !string.IsNullOrEmpty(expectedLocation),
                $"解析结果='{expectedLocation}'");

            yield break;
        }
    }

    /// <summary>
    /// 阶段 7：过境**端到端** —— 过境真的发起、真的结束本局、下一局还是基准地图、护航重新跟随老板。
    ///
    /// ⚠️ **本项绝不自己发起过境**：发起与收尾是 harness 的职责
    ///（`McsBenchmarkMgr.TransitCoroutine` → `McsBenchmarkTransitDriver.TransitNowAndWait`）。
    /// 测试项若也去发一次，就会与管理器的转移循环重复发起。
    /// 所以它只**读探针**：`McsBenchmarkRunState.LastTransitInitiated` / `LastRaidEndedByTransit`
    /// / `ArrivedByBenchmarkTransit` 都是跨战局静态字段（由 `McsBenchmarkTransitDriver` 在旧局写入）。
    ///
    /// ⇒ 只应勾「**转移测试**」。被误勾成首轮时记一条信息性通过后直接结束，不判红。
    /// </summary>
    internal sealed class McsBenchmarkTransitFollowBotPlayersTest : McsBenchmarkTestBase
    {
        public override string Id => "Transit.FollowBotPlayers";

        public override string Title => "过境后护航重新跟随";

        public override string Description =>
            "过境端到端：发起过境 → 真的结束本局 → 下一局仍是基准地图 → 护航在新局重新生成并跟随老板。"
            + "**只勾「转移测试」**（过境由基准的转移循环发起，测试项不自己发）";

        /// <summary>老板要走多远（米）。同时也是找落点时的首选距离 —— 用它才值得声明为常量。</summary>
        private const float WalkDistance = 20f;

        /// <summary>老板行走全程，护航离老板允许的最大距离（米）。</summary>
        private const float MaxDistanceWhileMoving = 25f;

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            if (context.Phase != EMcsBenchmarkPhase.Transfer)
            {
                context.Check("transit.phase", "本项只在转移相位有意义", true,
                    "当前相位不是「转移」—— 过境由基准的转移循环发起，首轮没有过境可断言，本项跳过（不判红）");
                yield break;
            }

            var round = McsBenchmarkRunState.CompletedTransfers;
            context.Check("transit.initiated", "过境真的发起了（`method_7` 写进了 `alreadyTransits`）",
                McsBenchmarkRunState.LastTransitInitiated,
                $"LastTransitInitiated={McsBenchmarkRunState.LastTransitInitiated}，"
                + $"过境点={McsBenchmarkRunState.LastTransitPointId}，目的地={McsBenchmarkRunState.LastTransitDestination}");

            context.Check("transit.raidEnded", "过境真的把本局战局结束掉了（`method_7` 自己不会结束战局）",
                McsBenchmarkRunState.LastRaidEndedByTransit,
                $"LastRaidEndedByTransit={McsBenchmarkRunState.LastRaidEndedByTransit}"
                + "（为 False 说明 `method_7` 只改了 `transitionStatus`、F8 同款收尾没生效）");

            context.Check("transit.arrived", "本局是「由基准过境接续进来」的那一局",
                McsBenchmarkRunState.ArrivedByBenchmarkTransit && round > 0,
                $"ArrivedByBenchmarkTransit={McsBenchmarkRunState.ArrivedByBenchmarkTransit}，第 {round} 次转移");

            // R1 的判点：改写 `TransitPoint.parameters.location` 之后，SPT 服务端真的把这一局加载成了基准地图
            var currentLocation = Comfort.Common.Singleton<GameWorld>.Instance?.LocationId;
            context.Check("transit.sameMap", "下一局仍然是基准地图（R1：目的地被服务端接受）",
                !string.IsNullOrEmpty(currentLocation)
                && string.Equals(currentLocation, McsBenchmarkRaidDriver.BenchmarkLocationId,
                    System.StringComparison.OrdinalIgnoreCase),
                $"当前地图='{currentLocation}'，期望='{McsBenchmarkRaidDriver.BenchmarkLocationId}'"
                + "（不一致就说明目的地没生效 —— 按 SKILL §7 的 R1 回退方案处理）");

            // —— 死亡过滤（用户 2026-10-07 要求）——
            // 转移前基准会做两件事：① 把护航**临时登记到真玩家名下**（产线 `TransitPointPatch1` 只认
            // Mcs 老板，不登记它一个都不加 ⇒ 队列空着、过境界面左侧列表也空着）；② **打死其中一名**
            //（存活 ≥2 名时）。这里断的就是"过滤真的生效了"：活的进队列、死的不进、死的记进死亡名单、
            // 下一局不再生成。任一前提不成立（护航 < 2 名）时如实记录、**不判红**。
            var killedBotPlayerId = McsBenchmarkRunState.TransitKilledBotPlayerId;
            var queueIds = McsBenchmarkRunState.TransitQueueIds;
            var aliveBefore = McsBenchmarkRunState.TransitBotPlayerAlive;
            var filterExercised = aliveBefore >= 2 && !string.IsNullOrEmpty(killedBotPlayerId);

            context.Check("transit.botPlayerQueue", "转移队列里**只有活着的护航**（死的那名被产线过滤掉了）",
                filterExercised
                && queueIds.Count == aliveBefore - 1
                && !queueIds.Contains(killedBotPlayerId),
                filterExercised
                    ? $"转移前存活 {aliveBefore} 名、打死 {killedBotPlayerId}；队列实测 {queueIds.Count} 名"
                      + $"（应为 {aliveBefore - 1} 名）：{string.Join(", ", queueIds)}"
                    : $"本次没构成过滤条件（转移前存活 {aliveBefore} 名、打死='{killedBotPlayerId}'）——"
                      + " 需要 ≥2 名存活才杀得成，本次不做死亡过滤验证（不计为失败）");

            context.Check("transit.deadMarked", "被打死的那名被产线记进了死亡名单（`McsMgr.McsBotPlayerDead`）",
                filterExercised && McsBenchmarkRunState.TransitDeadMarked,
                filterExercised
                    ? $"`IsMcsBotPlayerDead({killedBotPlayerId})` = {McsBenchmarkRunState.TransitDeadMarked}"
                      + "（产线 `TransitPointPatch1` 的 else 分支；它也是下一局不重生的依据）"
                    : "本次没杀护航，无需断言（不计为失败）");

            var botPlayers = context.BotPlayers;
            var expectedCount = McsBenchmarkEnvironment.ExpectedBotPlayerCount;
            context.Check("transit.botPlayers", "护航在新局里重新生成了（被死亡过滤淘汰的那名不再回来）",
                botPlayers.Count == expectedCount,
                $"实际 {botPlayers.Count} 名 / 期望 {expectedCount} 名"
                + (expectedCount == McsBenchmarkSession.LocalBotPlayerCount
                    ? string.Empty
                    : $"（本机配置 {McsBenchmarkSession.LocalBotPlayerCount} 名，"
                      + $"{McsBenchmarkSession.LocalBotPlayerCount - expectedCount} 名被死亡过滤淘汰）"));

            context.Check("transit.deadNotRespawned", "死掉的那名**没有**回到新局",
                !filterExercised
                || botPlayers.All(botPlayer => botPlayer.ProfileId.ToString() != killedBotPlayerId),
                filterExercised
                    ? $"打死的那名 {killedBotPlayerId} 本局是否还在："
                      + $"{botPlayers.Any(botPlayer => botPlayer.ProfileId.ToString() == killedBotPlayerId)}；"
                      + $"本局生成 {botPlayers.Count} 名（配置 {McsBenchmarkSession.LocalBotPlayerCount} 名 − "
                      + $"死亡过滤 {McsBenchmarkRunState.FilteredBotPlayerCount} 名）"
                    : "本次没杀护航，无需断言（不计为失败）");

            if (botPlayers.Count == 0)
            {
                yield break;
            }

            var leadPlayer = context.LeadPlayer;
            if (leadPlayer == null)
            {
                context.Check("transit.follows", "取得到假老板", false, "LeadPlayer 为 null，无法测跟随");
                yield break;
            }

            yield return new WaitForSeconds(2f);

            // —— 让老板自己走一段，看护航是不是真的跟着（判据与 Setup.FollowsLeadPlayer 同类，本项自带一份）——
            var walkTarget = PickLeadWalkTarget(leadPlayer);
            context.Check("transit.follows.walktarget", "能为老板找一个可走到的目标点", walkTarget.HasValue,
                walkTarget.HasValue
                    ? McsBenchmarkLog.FormatVector(walkTarget.Value)
                    : "几个距离档都贴不到导航网格（换一处开阔地即可）");

            if (!walkTarget.HasValue)
            {
                yield break;
            }

            var startPositions = botPlayers.ToDictionary(botPlayer => botPlayer, botPlayer => botPlayer.Position);
            var leadStartPosition = leadPlayer.Position;
            if (!context.LeadWalkTo(walkTarget.Value))
            {
                context.Check("transit.follows.walktarget", "老板能被指令走到目标点", false,
                    "LeadWalkTo 返回 false（生产指令层拒绝）");
                yield break;
            }

            var maxDistanceWhileMoving = 0f;
            var arrivedPending = new McsBenchmarkPending();
            yield return context.WaitUntil(
                () =>
                {
                    foreach (var botPlayer in botPlayers)
                    {
                        var distance = context.DistanceToLead(botPlayer);
                        if (distance > maxDistanceWhileMoving)
                        {
                            maxDistanceWhileMoving = distance;
                        }
                    }

                    return context.IsLeadArrived();
                },
                30f,
                arrivedPending,
                0.5f);

            var leadMovedDistance = Vector3.Distance(leadPlayer.Position, leadStartPosition);
            context.Check("transit.follows.leadMoved", "老板确实走了（否则测不到「跟随」）",
                leadMovedDistance >= WalkDistance * 0.5f,
                $"老板位移 {leadMovedDistance:F1}m（目标 {WalkDistance:F0}m 外），"
                + $"用时 {arrivedPending.ElapsedSeconds:F1}s");

            context.Check("transit.follows.distance", "老板移动全程，护航都待在合理距离内",
                maxDistanceWhileMoving <= MaxDistanceWhileMoving,
                $"观测到的最大距离 {maxDistanceWhileMoving:F1}m（上限 {MaxDistanceWhileMoving:F0}m）");

            var movedCount = botPlayers.Count(botPlayer =>
                Vector3.Distance(botPlayer.Position, startPositions[botPlayer]) >= 5f);
            context.Check("transit.follows.moved", "每名护航都自己走过一段（不是被拖过去的）",
                movedCount == botPlayers.Count,
                string.Join("，", botPlayers.Select(botPlayer =>
                    $"{botPlayer.ProfileId} 走了 {Vector3.Distance(botPlayer.Position, startPositions[botPlayer]):F1}m")));

            context.ClearLeadWalkTarget();
        }

        /// <summary>
        /// 给老板找一个"同层、贴得上导航网格"的行走目标点。
        /// 与 `Setup.FollowsLeadPlayer` 里的同名逻辑同源，但那份是 private ⇒ 本项自带一份最小实现。
        /// </summary>
        private static Vector3? PickLeadWalkTarget(Player leadPlayer)
        {
            var origin = leadPlayer.Position;
            var distances = new[] { WalkDistance, 15f, 12f };

            for (var index = 0; index < distances.Length; index++)
            {
                var angle = Random.Range(0f, Mathf.PI * 2f);
                var candidate = origin + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * distances[index];
                if (!NavMesh.SamplePosition(candidate, out var hit, 2f, NavMesh.AllAreas))
                {
                    continue;
                }

                if (Mathf.Abs(hit.position.y - origin.y) > 2f)
                {
                    continue;
                }

                return hit.position;
            }

            return null;
        }
    }
}
#endif
