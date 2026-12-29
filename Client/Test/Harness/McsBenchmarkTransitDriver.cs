#if DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using JsonType;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 阶段 7：**原地转移**的执行器。
    ///
    /// "原地转移" = 目的地被 <see cref="Patches.McsBenchmarkTransitPatch"/> 改写回基准地图（储备站），
    /// 所以转移一次之后，下一局依旧是储备站 —— 锚点、测试起点、场景物全部保持有效，
    /// 基准测试可以接着跑「转移测试」相位的测试项，且可以按配置「转移次数」连做多次。
    ///
    /// 执行方式（**首选直连，交互仅作兜底**）：
    ///   · **直连（默认）**：`TransitPoint.method_7(new HashSet&lt;string&gt; { profileId })` ——
    ///     这正是生产里"组倒计时走完"之后原版自己会调的那一步（`TransitPoint.method_8` → `method_7`），
    ///     内部直接 `Controller.Transit(...)` ⇒ `transitionStatus = (目的地, …)` +
    ///     `LocalGame.Stop(profileId, ExitStatus.Transit, …)`。
    ///     **不需要**玩家站在触发体里、不等倒计时、也不经过 Fika 的 `CheckForPlayers` 闸门。
    ///     ⚠️ 但它**只改状态、不会自己结束战局**（Fika 下实测 13.4s 后战局仍在跑），
    ///     所以直连之后必须再补一次 F8 同款的收尾
    ///（`McsBenchmarkRaidDriver.TryStopRaidWithFikaSemantics`）—— 那才是真正把战局结束掉的那一句。
    ///     NotCheater 的基准转移正是这么做的（`NotCheater41X/Client/Test/Mgrs/BenchmarkMgr.cs:242-274`），
    ///     所以"转移到储备站"这件事不该去麻烦玩家、更不该把他搬走。
    ///   · **兜底**：只有直连不可用时才退回"生产交互路径"
    ///     （`InteractWithTransit` → 起倒计时 → `method_7`），那时才需要把真玩家送进过境点触发体 ——
    ///     因为 Fika 的 `FikaHostTransitController.InteractWithTransit` 开头就是
    ///     `if (!CheckForPlayers(player, packet.pointId)) return;`，而 `CheckForPlayers` 要求
    ///     "真人玩家都在触发体里"（数 `_playersInTransitZone`，由 `OnHostPlayerEnter` 在**玩家真的走进触发体**时登记）。
    ///     凭空调 API 在 Fika 下会被**静默拒绝**（只弹一条 NonAllTeammates 提示），实测转移因此一直不生效。
    /// </summary>
    internal static class McsBenchmarkTransitDriver
    {
        /// <summary>过境点倒计时的最长等待（秒）：过境点自身每秒 tick 一次，倒计时结束才真正 `Transit`。</summary>
        private const float TransitApplyTimeoutSeconds = 120f;

        /// <summary>把玩家送进触发体后，等这么久让 `OnTriggerEnter` 与 Fika 的登记跑完。</summary>
        private const float TriggerRegisterWaitSeconds = 0.4f;

        /// <summary>本局全部"可用"的过境点（有 `Controller`、进了 `pointsById` 的那些）。</summary>
        public static List<TransitPoint> CollectUsableTransitPoints()
        {
            var result = new List<TransitPoint>();

            var controller = Singleton<GameWorld>.Instance?.TransitController;
            if (controller?.pointsById == null)
            {
                return result;
            }

            foreach (var point in controller.pointsById.Values)
            {
                if (point != null && point.parameters != null)
                {
                    result.Add(point);
                }
            }

            return result;
        }

        /// <summary>
        /// 发起一次转移并等它真的把战局结束掉。
        ///
        /// 三步（缺一不可，尤其第 2 步是 Fika 下的硬要求）：
        ///   ① 选出过境点（离玩家最近的）；
        ///   ② 把**真玩家送进触发体**并等物理帧 —— 让 `TransitPoint.OnTriggerEnter` 触发、
        ///      Fika 的 `OnHostPlayerEnter` 把它登记进 `_playersInTransitZone`；
        ///   ③ 调 `InteractWithTransit`（生产路径），随后等 `IsVaildGameWorld` 由 true 变 false。
        ///
        /// 判定"转移已生效"用 `GameLoop.IsVaildGameWorld` 从 true 变 false：
        /// `Transit(...)` 之后 `LocalGame.Stop(ExitStatus.Transit)` 会拆掉整个世界、再按新的
        /// `transitionStatus` 开下一局。超时（120s）说明转移没生效，必须打 Error 并给出闸门现场。
        /// </summary>
        public static IEnumerator TransitNowAndWait()
        {
            if (!ResolveTransitTarget(out var controller, out var player, out var point, out var reason))
            {
                McsBenchmarkLog.Error($"转移失败：{reason} —— 本局不会结束，请手动点「立即撤离」");
                yield break;
            }

            var pointId = point.parameters.id;
            var distanceToPoint = Vector3.Distance(McsBenchmarkPlacement.GetWorldPosition(player),
                                                  point.transform.position);

            // —— ①b 转移前的"护航侧"准备：临时改绑到真玩家名下 + 打死至少一名 ——
            // 必须在 `method_7` 之前做完：产线那条 Prefix 就是在 `method_7` 里读登记分流的。
            PrepareBotPlayerFilterBeforeTransit(player);

            // —— 首选：直连强制过境（NotCheater 的做法） ——
            if (TryStartDirectTransit(controller, point, player, out var directReason))
            {
                McsBenchmarkLog.Info("已发起原地转移（直连 `TransitPoint.method_7` —— 生产里「组倒计时走完」之后"
                                   + $"原版自己会调的那一步）：pointId={pointId}（{point.parameters.name}），"
                                   + $"目的地={point.parameters.location}，profile={player.ProfileId}。"
                                   + "不改玩家位置、不等倒计时、不经过 Fika 的过境闸门。");

                // 跨战局探针：这一局"真的发起了过境"这件事必须活到下一局，转移相位的测试项才断言得到
                McsBenchmarkRunState.LastTransitInitiated = true;
                McsBenchmarkRunState.LastTransitPointId = pointId.ToString();
                McsBenchmarkRunState.LastTransitDestination = point.parameters.location;

                // 趁战局还没结束把"护航到底有没有进队列"抓下来（那本字典在过境界面显示时会被清空）
                CaptureBotPlayerFilterResult(player);

                // ⭐ 这一步**不能省**：`method_7` 只把 `transitionStatus / ExitStatus / ExitLocation`
                //    设成"要过境"，**它自己不会结束战局**。实测发起后 13.4 秒战局仍在跑
                //（移动观测照常打印），最后是玩家手按 F8 才结束的（日志紧跟着
                // `[CoopHandler] F8 pressed, attempting to extract!` + `[Fika.Core] [ReInitAfterTransit]`）。
                //    ⇒ 过境也要补上 F8 那一步，否则整条"自动化"就断在这里。
                if (FikaBenchmarkAdapter.IsFikaInstalled)
                {
                    if (McsBenchmarkRaidDriver.TryStopRaidWithFikaSemantics(
                            player, point.parameters.location, "过境", out var stopReason))
                    {
                        McsBenchmarkLog.Info("已按 F8 同款语义结束本局战局"
                                           + "（`localGame.Stop(profileId, ExitStatus=Transit, 目的地)`）");
                    }
                    else
                    {
                        McsBenchmarkLog.Warning($"补 F8 收尾失败（{stopReason}）—— 若本局迟迟不结束，请手动按 F8");
                    }
                }

                yield return WaitForRaidToEnd(player);
                yield break;
            }

            McsBenchmarkLog.Warning($"直连强制过境不可用（{directReason}）—— 退回生产交互路径"
                                  + "（代价：要先把真玩家送进过境点触发体、并等组倒计时走完）");

            // —— 兜底：生产交互路径（先送玩家进触发体，再发交互） ——
            // 先把过境点置成"可过境" —— **必须在送玩家进触发体之前**：
            // `TransitPoint.OnTriggerEnter` 开头就 `if (!this.Enabled || this.Controller == null) return;`，
            // 没置上的话玩家走进去也不会登记（Fika 的闸门就永远不放行）。
            EnsurePointUsable(point);

            // —— ② 把真玩家送进过境点触发体（Fika 的 CheckForPlayers 要求这个） ——
            var triggerPosition = ResolveTriggerPosition(point);
            if (Vector3.Distance(McsBenchmarkPlacement.GetWorldPosition(player), triggerPosition) > 1.5f)
            {
                if (TryMovePlayerIntoTrigger(player, triggerPosition, out var moveReason))
                {
                    McsBenchmarkLog.Info($"已把真玩家送进过境点触发体：{McsBenchmarkLog.FormatVector(triggerPosition)}"
                                       + $"（原距过境点 {distanceToPoint:F1}m）—— 等物理帧让触发区与 Fika 登记跑完");
                    yield return new WaitForSeconds(TriggerRegisterWaitSeconds);
                    yield return new WaitForFixedUpdate();
                }
                else
                {
                    McsBenchmarkLog.Warning($"{moveReason} —— 继续尝试发交互；"
                                          + "若本局是 Fika（CoopGame），过境闸门很可能不放行");
                }
            }

            // —— ③ 发交互（生产路径：LocalPlayer.TransitInteraction 内部就是这一句） ——
            if (!TryIssueTransit(controller, player, point, out var issueReason))
            {
                McsBenchmarkLog.Error($"转移失败：{issueReason} —— 本局不会结束，请手动点「立即撤离」");
                yield break;
            }

            // 兜底路径同样要留探针（与直连那条保持一致）
            McsBenchmarkRunState.LastTransitInitiated = true;
            McsBenchmarkRunState.LastTransitPointId = pointId.ToString();
            McsBenchmarkRunState.LastTransitDestination = point.parameters.location;

            yield return WaitForRaidToEnd(player);
        }

        /// <summary>
        /// 直连强制过境：直接调 `TransitPoint.method_7(HashSet&lt;string&gt;)`。
        ///
        /// 这是**生产自己**在"组倒计时走完"之后会调的那一步（`TransitPoint.method_8` → `method_7`），
        /// 内部直接走 `Controller.Transit(...)`：
        /// `tarkovApplication.transitionStatus = (目的地…)` + `LocalGame.Stop(profileId, ExitStatus.Transit, …)`。
        /// ⇒ **不需要**玩家站在触发体里、不需要等倒计时、也不经过 Fika 的 `CheckForPlayers` 闸门
        ///（那道闸门只拦"交互"，不拦这一步）。NotCheater 的基准转移正是这么做的
        ///（`NotCheater41X/Client/Test/Mgrs/BenchmarkMgr.cs:242-274`）。
        /// </summary>
        private static bool TryStartDirectTransit(
            TransitController controller, TransitPoint point, Player player, out string reason)
        {
            reason = null;

            try
            {
                EnsurePointUsable(point);

                point.method_7(new HashSet<string> { player.ProfileId });

                // 铁证：`method_7` 只有在 `alreadyTransits` 里**没有**这个 profile 时才真正调 `Transit(...)`，
                // 调成了就必然留下条目。没留下说明前置条件缺了（多半 `summonedTransits` 里没有这个 profile）。
                if (!controller.alreadyTransits.ContainsKey(player.ProfileId))
                {
                    reason = "method_7 已执行，但 Transit 没有写进 alreadyTransits"
                             + $"（profileKeys 有={controller.profileKeys.ContainsKey(player.ProfileId)}，"
                             + $"summonedTransits 有={controller.summonedTransits.ContainsKey(player.ProfileId)}，"
                             + $"过境点 Enabled={point.Enabled} IsActive={point.IsActive}）";
                    return false;
                }

                return true;
            }
            catch (Exception exception)
            {
                reason = exception.GetType().Name + "：" + exception.Message;
                return false;
            }
        }

        /// <summary>
        /// 等 `GameLoop.IsVaildGameWorld` 由 true 变 false（= 战局真的被过境结束掉）。
        /// 每 10s 打一次现场，超时打 Error。
        /// </summary>
        private static IEnumerator WaitForRaidToEnd(Player player)
        {
            var waitSecond = new WaitForSeconds(1f);
            var deadline = Time.realtimeSinceStartup + TransitApplyTimeoutSeconds;
            var nextReportTime = Time.realtimeSinceStartup + 10f;

            while (Time.realtimeSinceStartup < deadline)
            {
                if (!GameLoop.Instance.IsVaildGameWorld)
                {
                    // 探针：战局确实是被这次过境结束掉的（与"发起"分开记，见字段注释）
                    McsBenchmarkRunState.LastRaidEndedByTransit = true;
                    McsBenchmarkLog.Info("本局战局已结束，等待下一局加载后继续跑「转移」相位的测试项"
                                       + "（下一局若不是基准地图，说明过境目的地没生效）");
                    yield break;
                }

                // 兜底路径（走 `InteractWithTransit` → 倒计时 → `method_8` → `method_7`）里，
                // `method_7` 是在倒计时结束后才跑的 ⇒ 队列内容只能在这里反复补抓，抓到就不再覆盖。
                CaptureBotPlayerFilterResult(player);

                if (Time.realtimeSinceStartup >= nextReportTime)
                {
                    nextReportTime = Time.realtimeSinceStartup + 10f;
                    McsBenchmarkLog.Info($"仍在等待转移生效…{DescribeTransitState()}");
                }

                yield return waitSecond;
            }

            McsBenchmarkLog.Error($"等待转移生效超时（{TransitApplyTimeoutSeconds:F0}s）：{DescribeTransitState()}");
        }

        /// <summary>
        /// 转移前的"护航侧"准备（用户 2026-10-07 要求）。两件事：
        ///
        /// **① 把护航临时登记到真玩家名下。** 产线的护航转移逻辑挂在 `TransitPointPatch1`
        ///（`method_7` 的 Prefix）上，而它只认 `McsMgr.IsMcsLeadPlayer(playerId)`
        /// + `GetAllMcsSquadMembersByMcsLeadId(playerId)`。基准里护航登记在**假老板**名下、转移用的 id
        /// 却是**真玩家** ⇒ 那条 Prefix 一个都不加：转移队列（过境界面左侧列表的数据源）永远空着，
        /// 护航在下一局被整批重生、**无视死亡** —— 转移测试等于什么都没验。
        /// 这里用产线自己的 `AddMcsSquadMember` 把护航**同时**登记到真玩家名下；
        /// ⚠️ **不动**护航各自的 `McsBotPlayerData.LeadPlayer` / `McsAILeadPlayer`（那俩是只读弱引用，
        /// 改它们要动生产代码，而且对转移过滤毫无必要）⇒ 护航在游戏里的行为完全不变。
        ///
        /// **② 打死至少一名**（存活 ≥2 名时才做）。死的会被 Prefix 的 `else` 分支记进死亡名单，
        /// 活的进转移队列 —— 这正是"过滤机制有没有生效"的唯一验证手段。
        /// 所以**死的那名也要登记**进真玩家的 squad，否则 Prefix 根本看不见它、分支走不到。
        /// </summary>
        private static void PrepareBotPlayerFilterBeforeTransit(Player player)
        {
            var gameWorld = Singleton<GameWorld>.Instance;
            var mcsMgr = MgrAccessor.Get<McsMgr>();
            if (gameWorld == null || mcsMgr == null || player == null)
            {
                return;
            }

            var botPlayers = new List<Player>();
            foreach (var botPlayerId in McsBenchmarkEnvironment.SpawnedBotPlayerIds)
            {
                var botPlayer = gameWorld.GetEverExistedPlayerByID(botPlayerId);
                if (botPlayer != null)
                {
                    botPlayers.Add(botPlayer);
                }
            }

            var aliveBotPlayers = botPlayers.Where(botPlayer => botPlayer.HealthController.IsAlive).ToList();

            McsBenchmarkRunState.TransitBotPlayerTotal = botPlayers.Count;
            McsBenchmarkRunState.TransitBotPlayerAlive = aliveBotPlayers.Count;
            McsBenchmarkRunState.TransitReattachedLeadId = player.ProfileId.ToString();

            // ① 改绑（活的和死的都要登记，理由见方法说明）
            foreach (var botPlayer in botPlayers)
            {
                mcsMgr.AddMcsSquadMember(player.ProfileId, botPlayer.ProfileId);
            }

            if (botPlayers.Count > 0)
            {
                McsBenchmarkLog.Info($"转移前已把 {botPlayers.Count} 名护航临时登记到真玩家（{player.ProfileId}）名下："
                                   + "产线的 `TransitPointPatch1` 只认 Mcs 老板，转移时按这份登记分流「活的进队列 / 死的记死亡」");
            }

            // ② 打死一名（≥2 名存活才做；打完接缝立刻还原，见 `McsBenchmarkBotPlayerKill`）
            if (aliveBotPlayers.Count < 2)
            {
                McsBenchmarkLog.Info($"本局只有 {aliveBotPlayers.Count} 名护航存活（需要 ≥2 名才杀得成）"
                                   + " —— 本次转移不做死亡过滤验证（如实记录，不判红）");
                return;
            }

            var killedBotPlayer = aliveBotPlayers[UnityEngine.Random.Range(0, aliveBotPlayers.Count)];
            if (!McsBenchmarkBotPlayerKill.TryKill(killedBotPlayer, out var killReason))
            {
                McsBenchmarkLog.Warning($"转移前打死护航失败：{killReason} —— 本次的死亡过滤验不出来（如实记录）");
                return;
            }

            McsBenchmarkRunState.TransitKilledBotPlayerId = killedBotPlayer.ProfileId.ToString();
            McsBenchmarkLog.Info($"转移前已打死 1 名护航（{aliveBotPlayers.Count} 名存活中随机取）：{killedBotPlayer.ProfileId}"
                               + $" —— 剩下 {aliveBotPlayers.Count - 1} 名应当进转移队列，这一名应当被过滤掉"
                               + "（不进队列、记进死亡名单、下一局不再生成）");
        }

        /// <summary>
        /// 转移发起之后把"护航到底有没有进队列 / 死的那名有没有被记进死亡名单"抓下来。
        ///
        /// 时机很关键：`McsMgr.McsTransitBotPlayers` 会在过境界面显示时被
        /// `MatchmakerTimeHasComePatch` 消费掉（`groupPlayerViewModels.Clear()`），战局结束后就读不到了。
        /// 队列**抓到就不再覆盖**（防止战局结束时那本字典已被清空、把好数据冲掉）；
        /// 死亡名单是单调的，取"或"即可。
        /// </summary>
        private static void CaptureBotPlayerFilterResult(Player player)
        {
            var mcsMgr = MgrAccessor.Get<McsMgr>();
            if (mcsMgr == null || player == null)
            {
                return;
            }

            if (McsBenchmarkRunState.TransitQueueIds.Count == 0
                && mcsMgr.McsTransitBotPlayers.TryGetValue(player.ProfileId, out var transitMembers))
            {
                foreach (var memberId in transitMembers.Keys)
                {
                    McsBenchmarkRunState.TransitQueueIds.Add(memberId.ToString());
                }
            }

            if (!McsBenchmarkRunState.TransitDeadMarked
                && !string.IsNullOrEmpty(McsBenchmarkRunState.TransitKilledBotPlayerId))
            {
                McsBenchmarkRunState.TransitDeadMarked =
                    mcsMgr.IsMcsBotPlayerDead(new MongoID(McsBenchmarkRunState.TransitKilledBotPlayerId));

                if (McsBenchmarkRunState.TransitDeadMarked)
                {
                    // 产线已经把这名护航记进死亡名单（`TransitPointPatch1` 的 else 分支）⇒
                    // 下一局应当**少生成一名**（会话级累计）。`TransitDeadMarked` 一次性，不会重复累加。
                    McsBenchmarkRunState.FilteredBotPlayerCount++;
                    McsBenchmarkLog.Info("产线已把这名护航记进死亡名单（`McsMgr.McsBotPlayerDead`）"
                                       + $" —— 下一局将少生成 {McsBenchmarkRunState.FilteredBotPlayerCount} 名护航");
                }
            }
        }

        /// <summary>挑出"控制器 + 真玩家 + 一个过境点"三件套；任一缺失都给出人话原因。</summary>
        private static bool ResolveTransitTarget(
            out TransitController controller, out Player player, out TransitPoint point, out string reason)
        {
            controller = null;
            player = null;
            point = null;
            reason = null;

            var gameWorld = Singleton<GameWorld>.Instance;
            controller = gameWorld?.TransitController;
            if (controller == null)
            {
                reason = "本局没有 TransitController（transitSettings 未启用 / 该图没有过境点）";
                return false;
            }

            player = gameWorld.MainPlayer;
            if (player == null)
            {
                reason = "找不到 MainPlayer，无法转移";
                return false;
            }

            var points = CollectUsableTransitPoints();
            if (points.Count == 0)
            {
                reason = "pointsById 为空（没有任何 active 的过境点）";
                return false;
            }

            // 挑离玩家最近的那个，日志里读起来最直观
            var playerPosition = McsBenchmarkPlacement.GetWorldPosition(player);
            var bestDistance = float.MaxValue;
            foreach (var candidate in points)
            {
                var distance = Vector3.Distance(candidate.transform.position, playerPosition);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    point = candidate;
                }
            }

            if (point == null)
            {
                reason = "没能选出过境点";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 过境点的触发体中心：优先用它的碰撞体 bounds（触发盒的实际位置），取不到才退回 transform。
        /// 过境点是 `IPhysicsTrigger`，触发盒挂在它自己或子节点上。
        /// </summary>
        private static Vector3 ResolveTriggerPosition(TransitPoint point)
        {
            try
            {
                var collider = point.GetComponent<Collider>() ?? point.GetComponentInChildren<Collider>(true);
                if (collider != null)
                {
                    return collider.bounds.center;
                }
            }
            catch (Exception)
            {
                // 读不到就用 transform
            }

            return point.transform.position;
        }

        /// <summary>把真玩家传送到触发体里（真玩家走 <see cref="McsBenchmarkPlacement.TryTeleportAny"/>，会自己关/开 CharacterController）。</summary>
        private static bool TryMovePlayerIntoTrigger(Player player, Vector3 triggerPosition, out string reason)
        {
            reason = null;

            // 触发盒中心可能悬在半空（触发体往往是一个大盒子），先贴到导航网格上、保证落点是可站立的
            var destination = triggerPosition;
            if (McsBenchmarkPlacement.TryResolveOnNavMesh(triggerPosition, triggerPosition, out var snapped, out _))
            {
                destination = snapped;
            }

            if (!McsBenchmarkPlacement.TryTeleportAny(player, destination))
            {
                reason = $"把真玩家送到过境点触发体失败（{McsBenchmarkLog.FormatVector(destination)}）";
                return false;
            }

            if (Vector3.Distance(McsBenchmarkPlacement.GetWorldPosition(player), triggerPosition) > 8f)
            {
                reason = $"真玩家传送后仍离触发体很远（{McsBenchmarkLog.FormatVector(McsBenchmarkPlacement.GetWorldPosition(player))}）";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 让过境点处于"可过境"：
        ///   · `Enabled` —— 战局开始时会由 `BaseLocalGame` 的 `EnablePoints(true)` 置上，这里兜底再置一次
        ///     （`OnTriggerEnter` / `Update` 的第一道闸门就是它）；
        ///   · `IsActive` —— 由 `activateAfterSec` 倒数到 0 后置上；补丁已把它改成 0，这里同样兜底
        ///     （没它 `OnTriggerEnter` 只会进 `InactivePointNotification` 分支、不登记）。
        /// </summary>
        private static void EnsurePointUsable(TransitPoint point)
        {
            point.Enabled = true;
            point.IsActive = true;
        }

        /// <summary>发出过境交互（生产路径）。失败只代表交互没发出去，不代表过境不会发生。</summary>
        private static bool TryIssueTransit(
            TransitController controller, Player player, TransitPoint point, out string reason)
        {
            reason = null;

            EnsurePointUsable(point);

            var pointId = point.parameters.id;
            var keyId = string.Empty;
            if (controller is ClientTransitController clientTransitController)
            {
                // 需要钥匙的地图才拿得到 keyId；储备站不需要，取不到就走空串（与原版无钥匙时一致）
                clientTransitController.TryGetAccessToLocation(player, pointId, out keyId);
            }

            try
            {
                // 生产路径：就是 `LocalPlayer.TransitInteraction` 内部那一句（`LocalPlayer.cs:297-302`）。
                // 直接调它而不是 `player.TransitInteraction(...)`：主机侧玩家未必是 LocalPlayer 子类，
                // 而这一句对所有 Player 子类都成立，且照样会走到 Fika 的重写实现上。
                controller.InteractWithTransit(player, controller.GetInteractPacket(pointId, keyId, EDateTime.CURR));
            }
            catch (Exception exception)
            {
                reason = $"调用 InteractWithTransit 抛异常：{exception}";
                return false;
            }

            var registered = controller.transitPlayers != null
                             && controller.transitPlayers.ContainsKey(player.ProfileId);

            McsBenchmarkLog.Info($"已发起原地转移：pointId={pointId}（{point.parameters.name}），"
                               + $"目的地={point.parameters.location}，倒计时={point.parameters.time}s，"
                               + $"玩家距过境点 {Vector3.Distance(McsBenchmarkPlacement.GetWorldPosition(player), point.transform.position):F1}m，"
                               + $"已登记过境={registered}。"
                               + "本局将由 `LocalGame.Stop(ExitStatus.Transit)` 收尾，下一局仍应是储备站。");

            if (!registered)
            {
                // 走到这里说明闸门把它拦了（Fika 的 CheckForPlayers / 访问权限 / 触发区没登记）
                reason = "交互已发出，但控制器没有登记过境玩家（八成为了 Fika 的过境闸门）";
                McsBenchmarkLog.Warning($"{reason}：{DescribeFikaTransitGate(controller)}");
            }

            return true;
        }

        /// <summary>把转移相关的现场状态打成人话，超时/排查时用。</summary>
        public static string DescribeTransitState()
        {
            var gameWorld = Singleton<GameWorld>.Instance;
            var controller = gameWorld?.TransitController;
            if (controller == null)
            {
                return "TransitController=<null>";
            }

            var player = gameWorld.MainPlayer;
            var playerId = player == null ? string.Empty : player.ProfileId.ToString();

            // 注意：不要用 `IsTransitPlayer` 判断"有没有登记" —— 它判的是 `summonedTransits[id].count > 0`
            //（`TransitController.cs:171-181`），而首局的 transitionCount 恒为 0，永远返回 false，纯误导。
            var registered = playerId.Length > 0
                             && controller.transitPlayers != null
                             && controller.transitPlayers.ContainsKey(playerId);

            var parts = new List<string>();
            foreach (var point in CollectUsableTransitPoints())
            {
                parts.Add($"{point.parameters.id}/{point.parameters.name}"
                        + $"(Enabled={point.Enabled},IsActive={point.IsActive},"
                        + $"time={point.parameters.time},dest={point.parameters.location})");
            }

            return $"已登记过境={registered}；{DescribeFikaTransitGate(controller)}；过境点："
                 + (parts.Count == 0 ? "（无）" : string.Join("；", parts));
        }

        /// <summary>
        /// 反射读 Fika 的过境闸门现场：`FikaHostTransitController._playersInTransitZone`。
        /// 非 Fika 控制器读不到，返回说明串。它是"为什么 Fika 不放行"的唯一直接证据。
        /// </summary>
        private static string DescribeFikaTransitGate(TransitController controller)
        {
            try
            {
                var field = FindFieldInHierarchy(controller.GetType(), "_playersInTransitZone");
                if (field == null)
                {
                    return "触发区登记=非 Fika 控制器（无 _playersInTransitZone）";
                }

                if (field.GetValue(controller) is not IDictionary dictionary)
                {
                    return "触发区登记=<读不到>";
                }

                var parts = new List<string>();
                foreach (DictionaryEntry entry in dictionary)
                {
                    var player = entry.Key as Player;
                    parts.Add((player == null ? "<null>" : player.ProfileId.ToString()) + "→" + entry.Value);
                }

                return $"触发区登记 {parts.Count} 人"
                     + (parts.Count == 0 ? "（**空** ⇒ Fika 的 CheckForPlayers 必然拒绝）" : "：" + string.Join("，", parts));
            }
            catch (Exception exception)
            {
                return "触发区登记读取失败(" + exception.Message + ")";
            }
        }

        private static FieldInfo FindFieldInHierarchy(Type type, string fieldName)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                var field = AccessTools.Field(current, fieldName);
                if (field != null)
                {
                    return field;
                }
            }

            return null;
        }
    }
}
#endif
