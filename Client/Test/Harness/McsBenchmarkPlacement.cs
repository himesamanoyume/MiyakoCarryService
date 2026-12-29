#if DEBUG
using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Test.Config;
using MiyakoCarryService.Client.Test.Model;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 测试单位的位置变更原语。两类操作：
    ///   · <see cref="Teleport"/> —— 把一个单位挪到某个点（必须先 AllowTeleport，这是 Mcs 自己的做法，
    ///     见 `McsBaseLayer.cs:543-544`：`BotOwner.Mover.AllowTeleport(); BotOwner.GetPlayer.Teleport(pos, true);`）；
    ///   · <see cref="TryPlaceNear"/> —— 把单位放到锚点附近的一段环带里，带三级降级。
    ///
    /// 可达性判定用 EFT 同一套 NavMesh（`UnityEngine.AI.NavMesh`；`BotGoToPointData.SetPoint` 内部也在用它）：
    /// 先 `SamplePosition` 贴到网格上，再 `CalculatePath` 从锚点出发算一条路径、要求 `PathComplete`。
    /// 这样"传到墙后 / 传到地图外"会在**放置阶段**就被挡掉，而不是变成一次莫名其妙的测试假红。
    ///
    /// 三级降级（对应需求）：
    ///   ① 人工标定的接近点（如果设了）—— 苛刻地点的后路；
    ///   ② 按 [Min, Max] 环带随机 + 多次重试 —— AI 空间里绝大多数位置都不在网格上，靠重试筛出可用的；
    ///   ③ 距离区间退让 —— 从 15~20m 缩到 9~15m、5~9m…，越近越容易找到落点。
    /// </summary>
    internal static class McsBenchmarkPlacement
    {
        /// <summary>贴网格的容差（米）。候选点离网格超过这个距离就直接判为不可用。</summary>
        private const float SnapTolerance = 3f;

        /// <summary>传送后允许的位置误差（米）。超过就说明"这次传送没生效"，调用方据此判失败。</summary>
        private const float TeleportVerifyDistance = 3f;

        /// <summary>每个距离区间里尝试多少个随机方向。</summary>
        private const int AttemptsPerRange = 16;

        /// <summary>随机没中时，按固定角度扫一圈的方向数。室内地图可用落点常集中在少数走廊上，均匀扫描的覆盖率比纯随机稳。</summary>
        private const int SweepDirections = 24;

        /// <summary>退让到多少米就停（再近就失去"走完最后一段"的意义了）。</summary>
        private const float MinRetreatDistance = 4f;

        /// <summary>精确模式的贴网格半径（米）。锚点必须在这点距离内就落在导航网格上。</summary>
        private const float ExactSnapRadius = 0.5f;

        /// <summary>精确模式允许的最大落点偏差（米）：只允许"贴网格"的微调，不允许 1~3m 的随机偏移。</summary>
        private const float ExactMaxOffset = 1f;

        /// <summary>
        /// 把一名单位放到锚点附近。成功时输出实际落点与落点到目标的距离。
        ///
        /// **老板一律跟着走**：只要放的是被测单位，就把老板也送到落点旁边 2~3m 的同层点。
        /// 这一步专治"只传被测单位"的副作用 —— 护航落地后会立刻把自己的目标点改回"老板周围"、
        /// 进 `Mcs:TooFar` 往老板那边跑，本项用时与观测全被污染
        ///（实测：跨缺口项出现 61.7m 的无谓位移、最终超时不到位；代理 / 固定武器项因为老板没跟去，
        /// 老板被独自留在上一个测试点，护航只能镜像一个静止的老板）。
        ///
        /// 只要配置「是否与测试目标一同传送」是开着的，**真玩家**也会被送到落点附近 4~8m，
        /// 方便站在旁边看测试。两个陪测单位都是"能放就放"，失败只记 Warning、不影响被测单位。
        ///
        /// <paramref name="awayFromTarget"/> 不为空时，落点必须落在**锚点背离该点的那一侧** ——
        /// 用于跨缺口类测试：落点若掉到目标同一侧，"走过去"这件事就不存在了
        ///（实测翻窗那项落点距目标只剩 2.3m，整项 1.0s 就退出）。
        /// </summary>
        public static bool TryPlaceNear(
            Player player, McsBenchmarkAnchor anchor, out Vector3 placement, out float distanceToTarget,
            Vector3? awayFromTarget = null, bool exact = false)
        {
            placement = default;
            distanceToTarget = 0f;

            if (player == null || anchor == null)
            {
                McsBenchmarkLog.Error("放置失败：player 或 anchor 为空");
                return false;
            }

            // 一次"放置"内的传送失败只详细打一条（否则一个失败项会在日志里刷出几十条同样的行）
            BeginPlacementDiagnostics();

            // ⓪ 精确模式：直接落在锚点坐标上，不做任何随机偏移
            if (exact)
            {
                return TryPlaceExact(player, anchor, out placement, out distanceToTarget);
            }

            // ① 人工标定的接近点优先 —— 苛刻地点靠它变成可通行
            if (anchor.Approach.HasValue)
            {
                if (TryResolveOnNavMesh(anchor.Approach.Value, anchor.Target, out var forced, out var forcedReason)
                    && TryTeleport(player, forced))
                {
                    placement = forced;
                    distanceToTarget = Vector3.Distance(forced, anchor.Target);
                    McsBenchmarkLog.Info($"「{anchor.Id}」使用人工标定接近点，距目标 {distanceToTarget:F1}m，"
                                          + $"护航实测距锚点 {Vector3.Distance(GetWorldPosition(player), anchor.Target):F1}m");
                    TeleportCompanions(GetWorldPosition(player), anchor.Id);
                    return true;
                }

                McsBenchmarkLog.Warning($"「{anchor.Id}」的人工标定接近点不可用（{forcedReason}），退回随机放置");
            }

            // ② + ③ 随机 → 重试 → 范围退让
            foreach (var range in BuildRanges(anchor))
            {
                var accepted = 0;

                // ① 先随机试
                for (var attempt = 0; attempt < AttemptsPerRange; attempt++)
                {
                    var candidate = anchor.Target + RandomDirection() * UnityEngine.Random.Range(range.Min, range.Max);
                    if (!TryAcceptPlacement(
                            player, anchor, candidate, range, awayFromTarget,
                            ref accepted, out placement, out distanceToTarget))
                    {
                        continue;
                    }

                    McsBenchmarkLog.Info($"「{anchor.Id}」随机落点成功：距目标 {distanceToTarget:F1}m"
                                          + $"（第 {attempt + 1} 次尝试，环带 {range.Min:F0}~{range.Max:F0}m，"
                                          + $"护航实测距锚点 {Vector3.Distance(GetWorldPosition(player), anchor.Target):F1}m）");
                    TeleportCompanions(GetWorldPosition(player), anchor.Id);
                    return true;
                }

                // ② 随机没中就打一圈均匀角度 —— 室内地图可用落点常集中在少数走廊/门口，
                //    纯随机会反复错过（实测出现过 0/10），均匀扫描稳定得多。
                for (var step = 0; step < SweepDirections; step++)
                {
                    var angle = Mathf.PI * 2f * step / SweepDirections;
                    var direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                    var candidate = anchor.Target + direction * UnityEngine.Random.Range(range.Min, range.Max);
                    if (!TryAcceptPlacement(
                            player, anchor, candidate, range, awayFromTarget,
                            ref accepted, out placement, out distanceToTarget))
                    {
                        continue;
                    }

                    McsBenchmarkLog.Info($"「{anchor.Id}」扫描落点成功：距目标 {distanceToTarget:F1}m"
                                          + $"（角度 {step * 360 / SweepDirections}°，环带 {range.Min:F0}~{range.Max:F0}m，"
                                          + $"护航实测距锚点 {Vector3.Distance(GetWorldPosition(player), anchor.Target):F1}m）");
                    TeleportCompanions(GetWorldPosition(player), anchor.Id);
                    return true;
                }

                McsBenchmarkLog.Warning($"「{anchor.Id}」在 {range.Min:F0}~{range.Max:F0}m 环带内没有可用落点"
                                        + $"（{accepted}/{AttemptsPerRange} 次贴网格成功，但传送失败 / 超环带 / 落在目标同侧），"
                                        + "缩短距离重试");
            }

            McsBenchmarkLog.Error($"「{anchor.Id}」放置失败：重试与范围退让都用完，仍找不到可达的接近点"
                                  + "（可以给该锚点设一个人工标定的接近点）");
            return false;
        }

        /// <summary>确定性放置的半径步长（米）。</summary>
        private const float DeterministicRadiusStep = 2f;

        /// <summary>
        /// 把单位**确定性地**放到锚点外的 [<paramref name="minDistance"/>, <paramref name="maxDistance"/>] 米处，
        /// 且**与锚点同层**（垂直差 ≤ <see cref="SpawnMaxVerticalDelta"/>）。
        ///
        /// 为什么另开一条路（B 方案）：<see cref="TryPlaceNear"/> 走的是"环带内**随机**采样 + 贴网格"，
        /// 储备站是多层结构，随机点完全可能落到下层 —— 护航自己爬不上来，本项就一直是超时假红
        ///（实测固定武器项：落点 9.6m，它最近只走到 5.5m，81.4s 收场）。
        /// 这里把随机换成**固定角度 × 固定半径步进**，并额外要求"同层 + 从锚点算得出完整路径"，
        /// 于是"被掷到下层"这件事在放置阶段就被挡掉，落点也不再是随机的（换谁跑都一样）。
        ///
        /// 三级降级：
        ///   ① 同层 + 不绕远；② 只要求同层；③ **精确落在锚点上**（<see cref="TryPlaceExact"/>）——
        /// 宁可"起点就贴着目标"（少测一段走位），也不要一次下层落点把整项拖成假红。
        /// </summary>
        public static bool TryPlaceDeterministicSameFloor(
            Player player, McsBenchmarkAnchor anchor, float minDistance, float maxDistance,
            out Vector3 placement, out float distanceToTarget)
        {
            placement = default;
            distanceToTarget = 0f;

            if (player == null || anchor == null)
            {
                McsBenchmarkLog.Error("确定性放置失败：player 或 anchor 为空");
                return false;
            }

            BeginPlacementDiagnostics();

            // ① 同层 + 不绕远 → ② 只要求同层。两轮都用同一条固定扫描序列，所以结果可复现。
            for (var requireDirectRoute = true; ; requireDirectRoute = false)
            {
                foreach (var distance in BuildDeterministicDistances(minDistance, maxDistance))
                {
                    for (var step = 0; step < SweepDirections; step++)
                    {
                        var angle = Mathf.PI * 2f * step / SweepDirections;
                        var direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                        var candidate = anchor.Target + direction * distance;

                        if (!TryResolveSameFloor(candidate, anchor.Target, requireDirectRoute, out var resolved))
                        {
                            continue;
                        }

                        if (!TryTeleport(player, resolved))
                        {
                            continue;
                        }

                        placement = resolved;
                        distanceToTarget = Vector3.Distance(GetWorldPosition(player), anchor.Target);
                        McsBenchmarkLog.Info($"「{anchor.Id}」确定性同层放置成功：距目标 {distanceToTarget:F1}m"
                                           + $"（角度 {step * 360 / SweepDirections}°，半径 {distance:F0}m，"
                                           + (requireDirectRoute ? "同层且不绕远" : "仅要求同层")
                                           + $"），落点 {McsBenchmarkLog.FormatVector(resolved)}");
                        TeleportCompanions(GetWorldPosition(player), anchor.Id);
                        return true;
                    }
                }

                if (!requireDirectRoute)
                {
                    break;
                }
            }

            // ③ 兜底：精确落在锚点上（同层是确定的）。只记 Warning —— 它少了"自己走最后一段"，
            //    但比"掷到下层然后必然超时"要好得多。
            if (TryPlaceExact(player, anchor, out placement, out distanceToTarget))
            {
                McsBenchmarkLog.Warning($"「{anchor.Id}」{minDistance:F0}~{maxDistance:F0}m 内找不到同层可达落点，"
                                      + "已退让为**精确落在锚点上**（本项少测一段走位）");
                return true;
            }

            McsBenchmarkLog.Error($"「{anchor.Id}」确定性同层放置失败：同层落点与精确落点都不可用");
            return false;
        }

        /// <summary>确定性放置用的半径序列（由近到远、固定步长，含上界；不掷随机数）。</summary>
        private static IEnumerable<float> BuildDeterministicDistances(float minDistance, float maxDistance)
        {
            var min = Mathf.Max(MinRetreatDistance, minDistance);
            var max = Mathf.Max(min, maxDistance);

            for (var distance = min; distance < max - 0.01f; distance += DeterministicRadiusStep)
            {
                yield return distance;
            }

            yield return max;
        }

        /// <summary>
        /// 把单位**精确**放到锚点坐标上：只做一次小半径贴网格，**不加任何随机偏移**。
        ///
        /// 用于"起点本身就是被测条件"的场景（跨缺口的两侧、直接行走的起跑线）——
        /// 随机偏移会让"它当时到底站在哪"不可知，判据（有没有翻越 / 有没有走下沿）就失去意义。
        /// 贴不上网格、或贴完偏出 <see cref="ExactMaxOffset"/>，一律**报错并失败**，
        /// 绝不降级成随机 —— 那会把"锚点标定有问题"伪装成一次正常测试。
        /// </summary>
        private static bool TryPlaceExact(
            Player player, McsBenchmarkAnchor anchor, out Vector3 placement, out float distanceToTarget)
        {
            placement = default;
            distanceToTarget = 0f;

            BeginPlacementDiagnostics();

            if (!TryResolveOnNavMesh(anchor.Target, anchor.Target, ExactSnapRadius, out var resolved, out var reason))
            {
                McsBenchmarkLog.Error($"「{anchor.Id}」精确放置失败：{McsBenchmarkLog.FormatVector(anchor.Target)} "
                                    + $"在 {ExactSnapRadius:F1}m 内贴不到导航网格（{reason}）—— 请重新标定该锚点");
                return false;
            }

            var offset = Vector3.Distance(resolved, anchor.Target);
            if (offset > ExactMaxOffset)
            {
                McsBenchmarkLog.Error($"「{anchor.Id}」精确放置失败：贴网格把落点挪了 {offset:F2}m（"
                                    + $"{McsBenchmarkLog.FormatVector(anchor.Target)} → {McsBenchmarkLog.FormatVector(resolved)}），"
                                    + $"超过 {ExactMaxOffset:F1}m —— 请把锚点标到明确的可行走面上");
                return false;
            }

            if (!TryTeleport(player, resolved))
            {
                return false;
            }

            placement = resolved;
            distanceToTarget = Vector3.Distance(GetWorldPosition(player), anchor.Target);
            McsBenchmarkLog.Info($"「{anchor.Id}」精确放置成功：锚点 {McsBenchmarkLog.FormatVector(anchor.Target)}，"
                               + $"贴网格偏移 {offset:F2}m，护航实测距锚点 {distanceToTarget:F2}m");
            TeleportCompanions(GetWorldPosition(player), anchor.Id);
            return true;
        }

        /// <summary>老板陪测点的距离档（从被测单位落点算起，米）。</summary>
        private const int LeadCompanionUnitIndex = 0;

        /// <summary>真玩家陪测点的距离档（从被测单位落点算起，米）。取大一点，免得挡住视线/挤在一起。</summary>
        private const int MainPlayerCompanionUnitIndex = 2;

        /// <summary>
        /// 把陪测单位送到被测单位的**实际落点**附近（不是"打算放的那个点" —— 传送可能被引擎改过位置）。
        ///
        /// **老板一律跟着走**：只传被测单位时，护航会立刻把目标点改回"老板周围"、进 `Mcs:TooFar` 往回跑
        ///（实测 61.7m 无谓位移 + 超时不到位）；反过来，老板被留在上一个测试点时，
        /// 护航又只能镜像一个静止的老板。两种情况都会把本项结果污染掉。
        ///
        /// 真玩家由配置「是否与测试目标一同传送」控制。两者都走"同层 + 可达"落点搜索
        ///（<see cref="TryFindSameFloorSpawnPoint"/>），失败只记 Warning、不影响被测单位。
        /// </summary>
        private static void TeleportCompanions(Vector3 around, string anchorId)
        {
            var mainPlayer = Singleton<GameWorld>.Instance?.MainPlayer;
            var leadPlayer = McsBenchmarkEnvironment.ResolveLeadPlayer();

            // 老板：2~3m。先传它，被测单位落地时"老板周围"就已经在脚下了
            if (leadPlayer != null && leadPlayer != mainPlayer)
            {
                if (TryFindSameFloorSpawnPoint(around, LeadCompanionUnitIndex, out var leadSpot)
                    && TryTeleport(leadPlayer, leadSpot))
                {
                    McsBenchmarkLog.Info($"「{anchorId}」老板已随传：距落点 {Vector3.Distance(leadSpot, around):F1}m"
                                       + "（护航不会再因「离老板太远」往回跑）");
                }
                else
                {
                    McsBenchmarkLog.Warning($"「{anchorId}」老板未能随传（找不到同层落点或传送失败）——"
                                          + " 本项仍会执行，但护航可能因「离老板太远」往回跑");
                }
            }

            if (!McsBenchmarkConfig.TeleportMainPlayerWithTestUnit || mainPlayer == null)
            {
                return;
            }

            if (TryFindSameFloorSpawnPoint(around, MainPlayerCompanionUnitIndex, out var mainSpot)
                && TryTeleportAny(mainPlayer, mainSpot))
            {
                McsBenchmarkLog.Info($"「{anchorId}」真玩家已随传：距落点 {Vector3.Distance(mainSpot, around):F1}m");
                return;
            }

            McsBenchmarkLog.Warning($"「{anchorId}」真玩家未能随传（找不到同层落点或传送失败），你需要在远处观察本项");
        }

        /// <summary>校验一个候选落点，通过则直接传送过去。抽出来给"随机"与"角度扫描"两轮共用。</summary>
        private static bool TryAcceptPlacement(
            Player player, McsBenchmarkAnchor anchor, Vector3 candidate,
            (float Min, float Max) range, Vector3? awayFromTarget,
            ref int accepted, out Vector3 placement, out float distanceToTarget)
        {
            placement = default;
            distanceToTarget = 0f;

            if (!TryResolveOnNavMesh(candidate, anchor.Target, SnapTolerance, out var resolved, out _))
            {
                return false;
            }

            var distance = Vector3.Distance(resolved, anchor.Target);
            if (distance < range.Min - SnapTolerance || distance > range.Max + SnapTolerance)
            {
                // 贴网格之后跑出环带了，不算数
                return false;
            }

            if (!IsOnApproachSide(anchor.Target, awayFromTarget, resolved))
            {
                // 落到了目标的同一侧 —— "从起点走过去"这件事就不存在了，换个方向
                return false;
            }

            accepted++;
            if (!TryTeleport(player, resolved))
            {
                return false;
            }

            placement = resolved;
            distanceToTarget = distance;
            return true;
        }

        /// <summary>
        /// 候选点是否落在"**锚点背离 <paramref name="awayFromTarget"/>**"的那一侧。
        /// <paramref name="awayFromTarget"/> 为空时不做限制。
        ///
        /// 用途：跨缺口类测试要求"从起点走到目标"，若落点掉到目标同一侧，
        /// 起点距目标只剩几米，本项会在轮询第一帧就判定"到位"（实测翻窗那项整项 1.0s 就结束）。
        /// 只比较水平方向 —— 楼层差由 <see cref="TryResolveSameFloor"/> 那一套管。
        /// </summary>
        private static bool IsOnApproachSide(Vector3 anchorTarget, Vector3? awayFromTarget, Vector3 candidate)
        {
            if (!awayFromTarget.HasValue)
            {
                return true;
            }

            var toTarget = awayFromTarget.Value - anchorTarget;
            toTarget.y = 0f;
            var toCandidate = candidate - anchorTarget;
            toCandidate.y = 0f;

            if (toTarget.sqrMagnitude < 0.01f || toCandidate.sqrMagnitude < 0.01f)
            {
                // 锚点与目标几乎重合（或候选就是锚点本身）时不做判定
                return true;
            }

            return Vector3.Dot(toCandidate, toTarget) <= 0f;
        }

        /// <summary>
        /// 传送一个 **AI 单位**，并**校验它真的到了**。真玩家不能用（见 <see cref="TryTeleportAny"/>）。
        ///
        /// 为什么必须校验：`Player.Teleport` 只改坐标，不改 bot 的导航记账；引擎下一帧可能把它拉回去
        ///（详见 <see cref="TeleportBot"/>）。实测"报成功却仍在 60m 外"就是这么来的。
        /// </summary>
        /// <summary>
        /// 读一个单位的**真实世界坐标**（根 transform）。
        ///
        /// ⚠️ **绝不能用 `Player.Position` 做传送的读写**：
        ///   · `Player.Teleport` 写的是 `MovementContext.TransformPosition`（= 根 transform），
        ///     见 `Player.cs:8769-8779`；
        ///   · 而 `Player.Position` 读的是 **`PlayerBones.BodyTransform.position`**（`Player.cs:511-519`）——
        ///     骨骼节点，与根 transform **不是同一根**。
        /// 传送后立刻读 `Player.Position` 会拿到**旧值**，于是「传送成功」被判成「未生效」
        ///（实测日志 `Teleport 位移动了 0.00m`），更糟的是把这次读到的旧值拿去重锚
        /// `_prevSuccessLinkedFrom` / `SetPlayerToNavMesh` / `GoToSomePointData.SetPoint`
        /// ⇒ **等于把 bot 立刻挪回传送前的位置**，传送彻底白做。
        /// </summary>
        public static Vector3 GetWorldPosition(Player player)
        {
            if (player == null)
            {
                return Vector3.zero;
            }

            var movementContext = player.MovementContext;
            if (movementContext != null)
            {
                return movementContext.TransformPosition;
            }

            return player.Position;
        }

        internal static bool IsPlacing { get; private set; }

        public static bool TryTeleport(Player player, Vector3 position)
        {
            var botOwner = player?.AIData?.BotOwner;
            if (botOwner == null)
            {
                var who = player == null ? "<null>" : player.ProfileId.ToString();
                McsBenchmarkLog.Error($"传送失败：{who} 没有 BotOwner（基准测试只能驱动 AI 单位）");
                return false;
            }

            try
            {
                IsPlacing = true;
                var before = GetWorldPosition(player);

                TeleportBot(botOwner, player, position);
                var landed = GetWorldPosition(player);

                // 一次没成就在同一次调用里补一次：实测首次 `Teleport` 偶尔会被移动记账同帧顶回，
                // 补一次就生效了。这里**先看"Teleport 到底有没有改变位置"**（before → landed），
                // 才能区分"Teleport 本身是空操作"与"传了又被引擎拉回" —— 两者的修法完全不同。
                if (Vector3.Distance(landed, position) > TeleportVerifyDistance)
                {
                    LogTeleportFailureOnce(
                        $"传送 {player.ProfileId} 首次未生效：期望 {McsBenchmarkLog.FormatVector(position)}，"
                        + $"实际 {McsBenchmarkLog.FormatVector(landed)}，传送前 {McsBenchmarkLog.FormatVector(before)}"
                        + $"（Teleport 位移动了 {Vector3.Distance(before, landed):F2}m）；"
                        + DescribeMoverState(botOwner));

                    TeleportBot(botOwner, player, position);
                    landed = GetWorldPosition(player);
                }

                var offset = Vector3.Distance(landed, position);
                if (offset > TeleportVerifyDistance)
                {
                    LogTeleportFailureOnce(
                        $"传送 {player.ProfileId} 未生效：期望 {McsBenchmarkLog.FormatVector(position)}，"
                        + $"实际 {McsBenchmarkLog.FormatVector(landed)}（差 {offset:F1}m）；"
                        + DescribeMoverState(botOwner));
                    return false;
                }

                return true;
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"传送 {player.ProfileId} 失败：{exception}");
                return false;
            }
            finally { IsPlacing = false; }
        }

        // ============================================================================================
        // 传送失败的诊断（每个"放置"动作只详细打一条，避免刷屏）
        // ============================================================================================

        private static int _teleportDetailLoggedThisPlacement;

        /// <summary>开始一次"放置"：把"本放置内已详细打印过的传送失败条数"清零。</summary>
        private static void BeginPlacementDiagnostics()
        {
            _teleportDetailLoggedThisPlacement = 0;
        }

        /// <summary>同一次放置里只把第一条传送失败打成 Error（后续同类失败静默，避免几十条重复行）。</summary>
        private static void LogTeleportFailureOnce(string message)
        {
            if (_teleportDetailLoggedThisPlacement++ == 0)
            {
                McsBenchmarkLog.Error(message + "（本次放置的后续同类失败不再逐条打印）");
            }
        }

        /// <summary>
        /// 把 bot 移动器的关键状态打成人话。传送失败时靠它区分：
        ///   · `HasPath=True` + `Allow=False` ⇒ 引擎按 `method_12` 把它拉回旧位置（记账问题）；
        ///   · `Pause=True` ⇒ mover 被暂停，`Teleport` 可能根本没被应用；
        ///   · `LinkedInit=False` ⇒ bot 初始化时就没挂在导航网格上，传送行为本就不可预期。
        /// 全部走反射，读不到就标 `<读不到>`，绝不因为诊断本身抛异常影响测试。
        /// </summary>
        private static string DescribeMoverState(BotOwner botOwner)
        {
            try
            {
                var mover = botOwner?.Mover;
                if (mover == null)
                {
                    return "Mover=<null>";
                }

                var traverse = Traverse.Create(mover);
                var characterController = botOwner.GetPlayer?.CharacterController;

                return "Mover[Pause=" + mover.Pause
                     + " " + ReadMoverField(traverse, "_allowTeleport", "Allow")
                     + " " + ReadMoverField(traverse, "HasPathAndNoComplete", "HasPath")
                     + " " + ReadMoverField(traverse, "_linkedToNavmeshInitially", "LinkedInit")
                     + " PrevLinked=" + McsBenchmarkLog.FormatVector(mover._prevSuccessLinkedFrom)
                     + " CC=" + (characterController == null ? "<null>" : characterController.isEnabled.ToString())
                     + " Hop=" + MiyakoCarryService.Client.Bots.Navigation.NavGapExecutor.IsHopping(botOwner)
                     + " RecentHop=" + MiyakoCarryService.Client.Bots.Navigation.NavGapExecutor.EndedHopRecently(botOwner)
                     + "]";
            }
            catch (Exception exception)
            {
                return "Mover状态读取失败(" + exception.Message + ")";
            }
        }

        private static string ReadMoverField(Traverse traverse, string fieldName, string label)
        {
            try
            {
                var value = traverse.Field(fieldName).GetValue();
                return label + "=" + (value ?? "<null>");
            }
            catch (Exception)
            {
                return label + "=<读不到>";
            }
        }

        /// <summary>
        /// 真正把一名 **bot** 挪过去，并把它的导航记账一起搬过去。
        ///
        /// ⚠️ 只调 <c>Mover.AllowTeleport()</c> + <c>Player.Teleport()</c> 是**不够**的：
        /// <c>BotMover.method_12()</c> 每帧拿"当前位置"和 <c>_prevSuccessLinkedFrom</c>（上一次成功贴网格的点）比，
        /// 差值超过 0.3m 就 <c>SetPosition(_prevSuccessLinkedFrom)</c> —— **把 bot 原样拉回传送前的位置**
        ///（`BotMover.cs:990-1000`）。远程传送时这个字段还指着老位置，于是"传了等于没传"。
        /// 实测：护航报"传送成功"却仍在 63.4m 外；而静止的假老板（mover 空闲、没有在走的路径）能站住 ——
        /// 因为它走不到 <c>HasPathAndNoComplete</c> 那个分支。
        ///
        /// 这里的记账与 Mcs 自己的救援传送同款（`McsBaseLayer.cs:542-551`）。
        ///
        /// ⚠️ **两处刻意的偏离**（都是实测踩出来的）：
        ///   ① 记账一律用 <see cref="GetWorldPosition"/>（根 transform），**不用 `player.Position`** ——
        ///      后者读的是骨骼节点、传送后仍是旧值，拿它记账等于把 bot 立刻挪回原处；
        ///   ② **不设 `Mover.Pause = true`**。生产那一步是为"救援后原地停住"服务的，
        ///      而基准里传送完马上就要靠指令让它走；更关键的是"清 Pause"原先只在下达指令时做，
        ///      于是上一轮遗留的 `Pause=true` 会让**下一次** `PlaceNear` 的传送失效
        ///      （实测"只有整场第一次传送成功、之后全废"）。改成传送前主动清、传送后不设。
        /// </summary>
        private static void TeleportBot(BotOwner botOwner, Player player, Vector3 position)
        {
            botOwner.StopMove();

            // Mcs 侧：把"我原来的目标点"丢掉 —— 否则传送后它仍抱着旧目标往回跑。
            // 与 `CommandMgr` 每个改目标的 action 逐条同款（`ForceTeleportCommandAction`，CommandMgr.cs:934-963）。
            // `MoveResetRequested` 由 `McsBrainLayer.GetNextAction()` 开头消费（McsBrainLayer.cs:24-34）：
            // 收到就 `NavBridge.Cancel()` 并把 `_currentMoveTarget` / `_lastTargetPos` / `_lastCalcCorners` 全清掉。
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.TargetPos = null;
                mcsBotPlayerData.ProxyTargetId = null;
            }

            var mover = botOwner.Mover;

            // 先把"暂停"清掉：Pause 期间 `Teleport` 的位移不会被应用（实测 `Teleport 位移动了 0.00m` + `Pause=True`）
            mover.Pause = false;

            ClearMoveIntent(mover);

            mover.AllowTeleport();
            player.Teleport(position, true);

            // 以传送后的**真实落点**为准重建记账。
            // 必须走根 transform：`player.Position` 是骨骼节点、此刻还是旧值（见 GetWorldPosition 的说明）
            var landed = GetWorldPosition(player);
            if (mcsBotPlayerData != null) mcsBotPlayerData.ActivationPosition = landed;
            mover._lastGoodCastPoint = landed;
            mover._prevSuccessLinkedFrom = landed;
            mover._prevLinkPos = landed;
            mover.PositionOnWayInner = landed;
            mover._lastPos = landed;
            mover._lastGoodCastPointTime = Time.time;
            mover._prevPosLinkedTime = 0f;
            mover._lastTimePosChanged = Time.time;
            mover.SetPlayerToNavMesh(landed);
            mover.RecalcWay();

            // EFT 侧：`GoToSomePointData` 还指着旧点，一样会把它拖回去 —— 一并改口到传送后的位置。
            // 设成"脚下"⇒ 它自认已到位、没有活动路径 ⇒ `method_12` 的拉回分支不会进（这替代了生产那句 Pause）
            botOwner.GoToSomePointData.SetPoint(landed);

            // 最后再清一次：上面 `RecalcWay()` 之后速度意图可能又被引擎那一帧写回来（实测 `DestMoveSpeed=1.00`）
            ClearMoveIntent(mover);
        }

        /// <summary>
        /// 把单位的"**速度意图**"归零。
        ///
        /// 为什么非清不可：传送原语只处理"目标点"（`TargetPos` / `GoToSomePointData` / BotMover 记账），
        /// 而引擎侧那两个字段会**原样留下来**：
        ///   · `Mover.DestMoveSpeed` —— 生产每 tick 按 `DestMoveSpeed - Player.Speed` 调整角色速度
        ///（`BotMover.cs:1174-1179`）⇒ 只要它还等于 1，护航落地后就会自己加速跑开；
        ///   · `Mover.Sprinting` —— 冲刺状态，速度上限直接翻倍。
        /// 实测（2026-10-06 翻窗）：传送前 `DestSpeed=1.00 Sprint=True`，落地后 1 秒内又漂 1.0m（转移轮 2.3m），
        /// 把"护航距翻越标记起点"从 2.1m 顶到 2.7~3.0m —— 正好卡在 `PlayerVaultHints.TryFind` 的 3m 半径上，
        /// 于是一个本该 9/9 的项以"绕路 20.9m"的形式假红。
        ///
        /// **不设 `Pause = true`**（遗留 Pause 会让下一次放置整段失效，历史踩过）。
        /// `DestMoveSpeed` 归零是安全的：生产每次算出新路径都会重写它（`McsBaseLayer.cs:1125` 附近），
        /// 基准自己的护航待命层也长期就是 0（见 `McsBenchmarkLeadLayer.cs:84` 的实测注释）。
        /// </summary>
        private static void ClearMoveIntent(BotMover mover)
        {
            if (mover == null)
            {
                return;
            }

            mover.Sprint(false);
            mover.SetTargetMoveSpeed(0f);
        }

        /// <summary>
        /// 把**任何**单位送到一个**已经校验过**的坐标 —— 真玩家也能用。
        ///
        /// 与 <see cref="TryTeleport"/> 的区别：那条要求 `player.AIData.BotOwner`（靠 `Mover.AllowTeleport()`
        /// 让引擎别把位置顶回去），真玩家没有 BotOwner。真玩家直接 `Player.Teleport`
        /// （`Player.cs:8769` → `MovementContext.TransformPosition = …` + `ResetHeightInterpolation()` +
        /// `ResetFlying()` + `EnvironmentManager.UpdateEnvironmentForPlayer()`），
        /// 但要手动把 `CharacterController` 关一下再开，否则它会把位置顶回去。
        ///
        /// **本方法不做可达性校验** —— 调用方先用 <see cref="TryResolveOnNavMesh"/> 把点定下来。
        /// </summary>
        public static bool TryTeleportAny(Player player, Vector3 position)
        {
            if (player == null)
            {
                McsBenchmarkLog.Error("传送失败：player 为空");
                return false;
            }

            if (player.AIData?.BotOwner != null)
            {
                return TryTeleport(player, position);
            }

            try
            {
                var characterController = player.CharacterController;
                var wasEnabled = characterController != null && characterController.isEnabled;
                if (wasEnabled)
                {
                    characterController.isEnabled = false;
                }

                try
                {
                    player.Teleport(position, true);
                }
                finally
                {
                    if (wasEnabled)
                    {
                        characterController.isEnabled = true;
                    }
                }

                return true;
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"传送真玩家失败：{exception}");
                return false;
            }
        }

        /// <summary>
        /// 把候选点贴到导航网格上，并要求"从 <paramref name="target"/> 出发能算出完整路径"。
        /// 这是"传到墙后 / 传到地图外"的统一闸门。
        /// </summary>
        public static bool TryResolveOnNavMesh(Vector3 candidate, Vector3 target, out Vector3 resolved, out string reason)
        {
            return TryResolveOnNavMesh(candidate, target, SnapTolerance, out resolved, out reason);
        }

        /// <summary>同上，但可指定"贴网格"的搜索半径（候选点不在网格上时允许往周围找多远）。</summary>
        public static bool TryResolveOnNavMesh(
            Vector3 candidate, Vector3 target, float sampleRadius, out Vector3 resolved, out string reason)
        {
            resolved = candidate;
            reason = null;

            if (!NavMesh.SamplePosition(candidate, out var hit, sampleRadius, NavMesh.AllAreas))
            {
                reason = "不在导航网格上";
                return false;
            }

            var path = new NavMeshPath();
            var hasPath = NavMesh.CalculatePath(target, hit.position, NavMesh.AllAreas, path);
            if (!hasPath || path.status != NavMeshPathStatus.PathComplete)
            {
                reason = "从锚点出发算不出完整路径";
                return false;
            }

            resolved = hit.position;
            return true;
        }

        /// <summary>生成护航时的落点判定：与老板的最大垂直差（米）。超过就认为"不是同一层"。</summary>
        private const float SpawnMaxVerticalDelta = 1.5f;

        /// <summary>
        /// 绕路比上限：路径长度不得超过直线距离的这个倍数（另加 <see cref="SpawnDetourSlack"/> 米余量）。
        /// 超过就说明"要绕很远才能到"，而多层结构里"绕很远"几乎总是"在另一层、得走楼梯"。
        /// </summary>
        private const float SpawnDetourRatio = 2f;
        private const float SpawnDetourSlack = 5f;

        /// <summary>
        /// 给第 <paramref name="unitIndex"/> 名测试单位找一个**与老板同层**的生成点。
        ///
        /// 为什么需要它：护航原先只是 `老板位置 + (index+1)*2m` 沿 X 偏移，既不查导航网格、也不看楼层。
        /// 储备站是多层结构，横移几米完全可能落到上一层 / 下一层 —— 护航于是只能绕楼梯过来，
        /// 表现成"被丢出去后 30 秒跑不回老板身边"（跟随测试的 `follow.regroup` / `follow.settled`
        /// 就是这么红掉的，实测踩过）。
        ///
        /// 三级降级（与放置同一套思路）：
        ///   ① **同层 + 路径不过分绕远** —— `SamplePosition` + 垂直差 + `PathComplete` + 路径长度检查；
        ///   ② **只要求同层** —— 放弃绕路检查（宁可站得近一点，也不能站到另一层）；
        ///   ③ **退回老板脚下** —— 同层是确定的，剩下的交给 Mcs 自己散开。
        /// </summary>
        public static bool TryFindSameFloorSpawnPoint(Vector3 origin, int unitIndex, out Vector3 resolved)
        {
            resolved = origin;

            // ① 首选距离按单位序号散开（2m / 4m / …），再逐档缩小
            var distances = new[] { 2f * (unitIndex + 1), 3f, 5f, 8f, 2f };
            foreach (var distance in distances)
            {
                if (TrySweepSameFloorSpawnPoint(origin, unitIndex, distance, true, out resolved))
                {
                    return true;
                }
            }

            // ② 放弃绕路检查，只要求同层
            foreach (var distance in distances)
            {
                if (TrySweepSameFloorSpawnPoint(origin, unitIndex, distance, false, out resolved))
                {
                    McsBenchmarkLog.Warning($"与老板同层且路径不绕远的落点没找到，退让到只要求同层（距老板 {distance:F0}m）");
                    return true;
                }
            }

            // ③ 退回老板脚下：同层是确定的
            if (NavMesh.SamplePosition(origin, out var originHit, 1f, NavMesh.AllAreas))
            {
                resolved = originHit.position;
                McsBenchmarkLog.Warning($"与老板同层的落点一个都没找到，第 {unitIndex + 1} 名护航退让到老板脚下生成");
                return true;
            }

            McsBenchmarkLog.Error($"连老板脚下的导航网格都取不到，第 {unitIndex + 1} 名护航无法生成");
            return false;
        }

        /// <summary>按固定角度扫一圈，找第一个满足"同层（+ 可选：不绕远）"的落点。</summary>
        private static bool TrySweepSameFloorSpawnPoint(
            Vector3 origin, int unitIndex, float distance, bool requireDirectRoute, out Vector3 resolved)
        {
            resolved = origin;

            for (var step = 0; step < SweepDirections; step++)
            {
                // 每个单位的起始角度错开，避免多名护航挤在同一条射线上
                var angle = Mathf.PI * 2f * (step + unitIndex * 5) / SweepDirections;
                var direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                var candidate = origin + direction * distance;

                if (!TryResolveSameFloor(candidate, origin, requireDirectRoute, out var hit))
                {
                    continue;
                }

                resolved = hit;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 候选点是否"与参考点同层且可达"。判定三件套：贴到网格上 → 垂直差够小 → 从参考点算得出完整路径
        ///（可选：路径长度不能超过直线距离太多，否则视为"要绕楼梯"）。
        /// </summary>
        private static bool TryResolveSameFloor(
            Vector3 candidate, Vector3 origin, bool requireDirectRoute, out Vector3 resolved)
        {
            resolved = candidate;

            if (!NavMesh.SamplePosition(candidate, out var hit, 1.5f, NavMesh.AllAreas))
            {
                return false;
            }

            if (Mathf.Abs(hit.position.y - origin.y) > SpawnMaxVerticalDelta)
            {
                return false;
            }

            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(origin, hit.position, NavMesh.AllAreas, path)
                || path.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }

            if (requireDirectRoute && PathLength(path) > Vector3.Distance(origin, hit.position) * SpawnDetourRatio + SpawnDetourSlack)
            {
                return false;
            }

            resolved = hit.position;
            return true;
        }

        private static float PathLength(NavMeshPath path)
        {
            var corners = path.corners;
            var length = 0f;
            for (var index = 1; index < corners.Length; index++)
            {
                length += Vector3.Distance(corners[index - 1], corners[index]);
            }

            return length;
        }

        /// <summary>生成"由远到近"的距离区间序列，用于范围退让。</summary>
        private static IEnumerable<(float Min, float Max)> BuildRanges(McsBenchmarkAnchor anchor)
        {
            var min = Mathf.Max(MinRetreatDistance, anchor.MinApproachDistance);
            var max = Mathf.Max(min, anchor.MaxApproachDistance);

            while (true)
            {
                yield return (min, max);

                if (min <= MinRetreatDistance)
                {
                    yield break;
                }

                max = min;
                min = Mathf.Max(MinRetreatDistance, min * 0.6f);
                if (max - min < 1f)
                {
                    yield break;
                }
            }
        }

        private static Vector3 RandomDirection()
        {
            var angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            return new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
        }
    }
}
#endif
