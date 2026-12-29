#if DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using EFT;
using EFT.Quests;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Test.Anchors;
using MiyakoCarryService.Client.Test.Harness;
using MiyakoCarryService.Client.Test.Model;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Tests
{
    /// <summary>
    /// P0：非三类条件的任务必须被代理**拒绝**。
    ///
    /// 这一项**不需要合成任务、不需要触发器、不写玩家档案** ——
    /// `QuestData.IsProxyActionDisabled()` 只依赖条件的运行时类型
    ///（`ConditionVisitPlace / ConditionLeaveItemAtLocation / ConditionPlaceBeacon` 放行，其余一律 `true`），
    /// 所以直接 `new` 一个 `QuestData` 就能断言，零副作用。
    ///
    /// 顺带把三类"该放行"的也断言一遍 —— 否则一个"永远返回 true"的实现也能骗过这个测试。
    /// </summary>
    internal sealed class McsBenchmarkProxyRejectUnsupportedTest : McsBenchmarkTestBase
    {
        public override string Id => "Proxy.RejectUnsupported";

        public override string Title => "代理只接受三类条件";

        public override string Description =>
            "VisitPlace / PlaceBeacon / LeaveItemAtLocation 三类放行，其余条件一律被拒绝（IsProxyActionDisabled）";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var probeObject = new GameObject("McsBenchmarkProxyRejectProbe");

            try
            {
                // 支持的三类
                var supported = new (string Name, Condition Condition)[]
                {
                    ("VisitPlace", new ConditionVisitPlace { target = "any" }),
                    ("PlaceBeacon", new ConditionPlaceBeacon { zoneId = "any", plantTime = 1f, target = new[] { "any" } }),
                    ("LeaveItemAtLocation", new ConditionLeaveItemAtLocation { zoneId = "any", plantTime = 1f, target = new[] { "any" } }),
                };

                var wronglyDisabled = new List<string>();
                foreach (var entry in supported)
                {
                    var questData = new QuestData(BuildQuest(), probeObject.transform, entry.Condition);
                    if (questData.IsProxyActionDisabled())
                    {
                        wronglyDisabled.Add(entry.Name);
                    }

                    questData.Dispose();
                }

                context.Check(
                    "proxy.supportedEnabled",
                    "三类代理条件都必须被放行",
                    wronglyDisabled.Count == 0,
                    wronglyDisabled.Count == 0 ? "三类全部放行" : $"被误拒：{string.Join("，", wronglyDisabled)}");

                // 不支持的条件：拿几个肯定不在三类里的类型
                var unsupported = new (string Name, Condition Condition)[]
                {
                    ("ConditionInZone", new ConditionInZone()),
                    ("ConditionZone", new ConditionZone()),
                    ("ConditionExitName", new ConditionExitName()),
                    ("ConditionLaunchFlare", new ConditionLaunchFlare()),
                };

                var wronglyEnabled = new List<string>();
                foreach (var entry in unsupported)
                {
                    var questData = new QuestData(BuildQuest(), probeObject.transform, entry.Condition);
                    if (!questData.IsProxyActionDisabled())
                    {
                        wronglyEnabled.Add(entry.Name);
                    }

                    questData.Dispose();
                }

                context.Check(
                    "proxy.unsupportedDisabled",
                    "非三类条件必须被拒绝",
                    wronglyEnabled.Count == 0,
                    wronglyEnabled.Count == 0
                        ? $"检查了 {unsupported.Length} 种非代理条件，全部被拒"
                        : $"未被拒绝：{string.Join("，", wronglyEnabled)}");
            }
            finally
            {
                UnityEngine.Object.Destroy(probeObject);
            }

            yield break;
        }

        private static QuestDataClass BuildQuest()
        {
            return new QuestDataClass
            {
                Id = MongoID.Generate().ToString(),
                Status = EQuestStatus.Started,
            };
        }
    }

    /// <summary>
    /// 「合成任务 → 驱动护航 → 断言停留时长与恢复自主」的公共骨架。
    ///
    /// 三个子类只差"条件类型 + 期望的执行时长 + 有没有档案副作用"，
    /// 流程（造触发器 → 注入任务 → 催重载 → **把护航放到任务区附近** → 下令 → 轮询 hold → 还原）完全一样。
    ///
    /// 判定模型（`GoToExcuteProxyActionLogic` → `QuestData.ForceCompleteQuest`）：
    ///   到位（水平 3m / 垂直 3m）→ 置 `ShouldHoldPosition` → `ForceCompleteQuest` 里
    ///   `await Task.Delay(plantTime)` → `RemoveIntent(ShouldQuestProxyAction, ShouldHoldPosition, …)` 恢复自主。
    /// 所以 **"停住"的时长 = `ShouldHoldPosition` 的持续时长**，这就是判据。
    ///
    /// ⚠️ **必须先把护航送到任务区附近（15~20m）再下令**：「到达后的状态/动作」类测试按项目既有约定
    /// 就该这么驱动。上一版没做，结果 `Reserved.ProxyZone` 离护航当时位置约 130m，
    /// 45s 内它根本走不到，三项全红在"没走到"上，白白浪费一轮。
    /// </summary>
    internal abstract class McsBenchmarkProxyActionTestBase : McsBenchmarkTestBase
    {
        /// <summary>任务区锚点 Id（可选的 `Reserved.ProxyZone`）。</summary>
        private const string ProxyZoneAnchorId = "Reserved.ProxyZone";

        /// <summary>锚点没标定时的程序化选点：护航前方多远。</summary>
        private const float ProgrammaticZoneDistance = 8f;

        /// <summary>
        /// 下令前把护航放到任务区外的距离区间（米）。
        ///
        /// 从 15~20m 收到 6~8m：护航的速度是**镜像老板**的（假老板静止 ⇒ 镜像速度≈0），
        /// 实测 15~20m 它走了将近 60 秒才到位，刚好卡在本项窗口边缘 ——
        /// 结果就是"看着已经到了、结果还是判超时"。距离短了以后最后一段几秒就能走完。
        /// </summary>
        private const float ZoneApproachMin = 6f;
        private const float ZoneApproachMax = 8f;

        /// <summary>等待"停住并恢复"的超时（秒）。要先从 6~8m 外走过去，再等 plantTime。</summary>
        protected virtual float WaitTimeoutSeconds => 60f;

        /// <summary>该条件类型期望的执行时长（秒）。VisitPlace 恒为 3s，Beacon/Leave 为 plantTime。</summary>
        protected abstract float ExpectedExecuteSeconds { get; }

        /// <summary>三类条件里挑一个造出来。</summary>
        protected abstract Condition CreateCondition(string zoneId, string templateId);

        /// <summary>造条件时要不要用物品模板 Id（Beacon / LeaveItem 会用到）。</summary>
        protected virtual bool NeedsTemplateId => false;

        /// <summary>是否断言"档案侧收到了放置事件"（只有 Beacon / LeaveItem 有）。</summary>
        protected virtual bool ExpectItemDroppedEvent => false;

        /// <summary>
        /// 一行"代理状态签名"：代理链路的每一个可能卡点都摊开。
        /// 用它一次定位"卡在哪"：`TargetPos` 没值 ⇒ `GoToExcuteProxyActionLogic` 会静默空转；
        /// 四个 proxy intent 全空 ⇒ 意图没设上 / 被别处清掉；有 `ShouldHoldPosition` 却没释放 ⇒ 卡在条件完成。
        /// </summary>
        private static string DescribeProxyState(McsBotPlayerData data)
        {
            if (data == null)
            {
                return "McsBotPlayerData=<null>";
            }

            return $"TargetPos={(data.TargetPos.HasValue ? McsBenchmarkLog.FormatVector(data.TargetPos.Value) : "<无>")}"
                 + $" ProxyTargetId={data.ProxyTargetId?.ToString() ?? "<无>"}"
                 + $" intent[Quest={data.HasIntent(Intents.ShouldQuestProxyAction)}"
                 + $" Loot={data.HasIntent(Intents.ShouldLootProxyAction)}"
                 + $" Interact={data.HasIntent(Intents.ShouldInteractionProxyAction)}"
                 + $" Stationary={data.HasIntent(Intents.ShouldStationaryWeaponProxyAction)}"
                 + $" Hold={data.HasIntent(Intents.ShouldHoldPosition)}]"
                 + $" IsTaskRunning={data.IsTaskRunning} IsLooting={data.IsLooting}";
        }

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var botPlayers = context.BotPlayers;
            if (botPlayers.Count == 0)
            {
                context.Check("proxy.setup", "存在可驱动的护航", false, "本局没有护航");
                yield break;
            }

            var botPlayer = botPlayers[0];
            var botOwner = botPlayer.AIData?.BotOwner;
            var mcsBotPlayerData = McsBenchmarkContext.GetMcsBotPlayerData(botPlayer);
            var mainPlayer = context.MainPlayer;
            if (botOwner == null || mcsBotPlayerData == null || mainPlayer?.Profile == null)
            {
                context.Check("proxy.setup", "护航的 Mcs 数据与玩家档案都可取", false,
                    "取不到 BotOwner / McsBotPlayerData / Profile");
                yield break;
            }

            // —— ① 任务区位置：优先人工锚点，其次程序化选点；统一做 NavMesh 吸附 ——
            var zoneAnchor = McsBenchmarkAnchors.Find(ProxyZoneAnchorId);
            Vector3 rawZonePosition;
            var zoneSource = "人工锚点 " + ProxyZoneAnchorId;
            if (McsBenchmarkAnchors.IsCalibrated(zoneAnchor))
            {
                rawZonePosition = zoneAnchor.Target;
            }
            else
            {
                zoneSource = "程序化选点（锚点未标定）";
                var candidate = botPlayer.Position + botPlayer.LookDirection.normalized * ProgrammaticZoneDistance;
                if (!McsBenchmarkPlacement.TryResolveOnNavMesh(candidate, botPlayer.Position, out rawZonePosition, out var reason))
                {
                    context.Check("proxy.zone", "能为任务区找到一个可通行的位置", false,
                        $"程序化选点失败（{reason}）；可以给锚点 {ProxyZoneAnchorId} 标一个坐标");
                    yield break;
                }
            }

            if (!McsBenchmarkPlacement.TryResolveOnNavMesh(
                    rawZonePosition, rawZonePosition, out var zonePosition, out var zoneReason))
            {
                context.Check("proxy.zone", "任务区落在可行走面上", false,
                    $"{McsBenchmarkLog.FormatVector(rawZonePosition)} 不在导航网格上（{zoneReason}）—— 请重新标定 {ProxyZoneAnchorId}");
                yield break;
            }

            context.Check("proxy.zone", "任务区落在可行走面上", true,
                $"{McsBenchmarkLog.FormatVector(zonePosition)}（{zoneSource}）");

            var zoneId = $"McsBenchmarkProxy_{DateTime.UtcNow.Ticks % 100000000}";
            var templateId = NeedsTemplateId ? McsBenchmarkLoot.FindTemplateId(EItemType.Meds) : null;
            var condition = CreateCondition(zoneId, NeedsTemplateId ? (templateId ?? "any") : null);

            string droppedTarget = null;
            string droppedZone = null;
            void OnItemZoneDroppedHandler(string target, string droppedZoneId)
            {
                droppedTarget = target;
                droppedZone = droppedZoneId;
            }

            var holdSeconds = -1f;
            var recovered = false;
            var startedMoving = false;
            var minDistanceToZone = float.MaxValue;

            try
            {
                // —— ② 造触发器 + 合成任务 + 催 Mcs 重载 ——
                var triggerZone = McsBenchmarkQuestSynthesizer.CreateTriggerZone(zoneId, zonePosition);
                var triggerCollider = triggerZone == null ? null : triggerZone.GetComponent<BoxCollider>();
                var quest = McsBenchmarkQuestSynthesizer.InjectQuest(condition, $"{Id} 的合成条件");

                var questDataMgr = MgrAccessor.Get<QuestDataMgr>();
                var questData = questDataMgr?.FindQuestData(zoneId);
                context.Check(
                    "proxy.recognized",
                    "合成的任务被 QuestDataMgr 认到（否则说明触发器缓存没刷新 / 条件字段没匹配上）",
                    quest != null && questData != null,
                    questData == null
                        ? $"FindQuestData(\"{zoneId}\") 返回 null —— 检查 _triggersWithIds 是否刷新、zoneId/target 是否匹配"
                        : $"任务 {quest.Id} 已建，代理项 Id={questData.Id()}");

                if (questData == null)
                {
                    yield break;
                }

                // —— ③ 先把护航送到任务区附近：既有的"到达后状态/动作"驱动约定 ——
                var approachAnchor = new McsBenchmarkAnchor("Proxy.ZoneApproach", zonePosition)
                    .WithApproachDistance(ZoneApproachMin, ZoneApproachMax);
                if (!context.PlaceNear(botPlayer, approachAnchor, out var placedDistance))
                {
                    context.Check("proxy.placed", $"护航能被放到任务区附近（{ZoneApproachMin:F0}~{ZoneApproachMax:F0}m）", false,
                        "放置失败：随机 + 重试 + 范围退让都用完了");
                    yield break;
                }

                context.Check("proxy.placed", "护航已放到任务区附近", true,
                    $"落点距任务区 {placedDistance:F1}m");

                yield return context.Wait(1f);

                if (ExpectItemDroppedEvent)
                {
                    mainPlayer.Profile.OnItemZoneDropped += OnItemZoneDroppedHandler;
                }

                // —— ④ 通过生产指令层下令（与菜单点任务代理同源） ——
                McsBenchmarkCommand.QuestProxy(context.LeadPlayer, botPlayer, questData.Id(), zonePosition);

                // —— ⑤ 轮询：走进代理动作 → 停住 → 恢复自主（每 2 秒打一行诊断） ——
                var holdStartTime = -1f;
                var longestHoldSeconds = 0f;
                var nextDiagnosticTime = 0f;
                var lastStateSignature = string.Empty;
                var stateTrace = new List<string>();
                var pending = new McsBenchmarkPending();
                yield return context.WaitUntil(
                    () =>
                    {
                        var data = McsBenchmarkContext.GetMcsBotPlayerData(botPlayer);
                        if (data == null)
                        {
                            return false;
                        }

                        // ⚠️ 判据必须是"**本测试项期间**才出现的"：
                        // 原来用的 `McsBenchmarkObservation.HasReason(botOwner, …)` 是**整局累计**的，
                        // 只要本项之前出现过一次就会绿 —— 实测就是靠 t=44~74 那几条历史命中假绿的
                        //（本项窗口从会话 114s 起，期间时间线一条新记录都没有）。
                        // 代价：这条判据不区分是哪名护航（多护航时偏松），单护航局等价。
                        startedMoving |= McsBenchmarkObservation.IsReasonSinceScenarioStart("Mcs:GoToExcuteProxyAction");
                        var distanceToZone = Vector3.Distance(botPlayer.Position, zonePosition);
                        minDistanceToZone = Mathf.Min(minDistanceToZone, distanceToZone);

                        var holding = data.HasIntent(Intents.ShouldHoldPosition);
                        if (holding)
                        {
                            if (holdStartTime < 0f)
                            {
                                holdStartTime = Time.time;
                            }

                            var currentHold = Time.time - holdStartTime;
                            if (currentHold > longestHoldSeconds)
                            {
                                longestHoldSeconds = currentHold;
                            }
                        }
                        else if (holdStartTime >= 0f)
                        {
                            holdSeconds = Time.time - holdStartTime;
                            holdStartTime = -1f;
                            recovered = !data.HasIntent(Intents.ShouldQuestProxyAction);
                            return true;
                        }

                        if (Time.time >= nextDiagnosticTime)
                        {
                            nextDiagnosticTime = Time.time + 2f;

                            var signature = DescribeProxyState(data);
                            if (signature != lastStateSignature)
                            {
                                lastStateSignature = signature;
                                stateTrace.Add($"+{McsBenchmarkLog.ElapsedSeconds:F1}s {signature}");
                            }

                            McsBenchmarkLog.Info(
                                $"代理诊断 +{McsBenchmarkLog.ElapsedSeconds:F1}s：距任务区 {distanceToZone:F2}m"
                                + $"（触发体中心 {McsBenchmarkLog.FormatVector(zonePosition)}"
                                + $"，脚下在触发体内={(triggerCollider != null && triggerCollider.bounds.Contains(botPlayer.Position))}）"
                                + $" {signature}");
                        }

                        return false;
                    },
                    WaitTimeoutSeconds,
                    pending,
                    0.1f);

                context.Check(
                    "proxy.moving",
                    "护航进入了代理动作（Mcs:GoToExcuteProxyAction）",
                    startedMoving,
                    startedMoving
                        ? $"动作时间线里出现了；最近时距任务区 {minDistanceToZone:F1}m"
                        : $"动作时间线里没有这条 —— 检查意图是否被设上（最近时距任务区 {minDistanceToZone:F1}m）");

                // 超时（没等到 hold 消失）时用"最长连续 hold"兜底：
                // 「一直挂着没释放」和「压根没进 hold」是两码事，前者其实说明停住了、只是没恢复自主，
                // 应该让它走 proxy.recovered 那条断言去红，而不是两条一起红、什么信息都没有。
                var measuredHold = holdSeconds >= 0f ? holdSeconds : longestHoldSeconds;
                var holdIsContinuous = measuredHold >= ExpectedExecuteSeconds - 0.5f;

                context.Check(
                    "proxy.holdDuration",
                    $"执行期间原地停留至少 {ExpectedExecuteSeconds:F1}s（VisitPlace 就是 Task.Delay(3s)）",
                    holdIsContinuous,
                    measuredHold >= 0f
                        ? $"最长连续停留 {measuredHold:F2}s（期望 ≥ {ExpectedExecuteSeconds:F1}s）"
                          + (holdSeconds < 0f ? "，窗口结束时仍处于 hold（没等到释放）" : string.Empty)
                        : $"整个 {WaitTimeoutSeconds:F0}s 窗口内都没出现 ShouldHoldPosition —— "
                          + $"最近时只走到距任务区 {minDistanceToZone:F2}m（到位要求水平 ≤3m、垂直 <3m）");

                // 无论通过与否，都把这个窗口里的意图变化打出来 ——
                // 这是判断"卡在走位 / 卡在到位判定 / 卡在 hold 释放"的唯一依据
                McsBenchmarkLog.Info($"代理状态时间线（共 {stateTrace.Count} 次变化，窗口 {pending.ElapsedSeconds:F1}s"
                                   + (pending.TimedOut ? "，超时" : string.Empty) + "）："
                                   + "\n  " + (stateTrace.Count == 0 ? "（无）" : string.Join("\n  ", stateTrace)));

                var dataNow = McsBenchmarkContext.GetMcsBotPlayerData(botPlayer);
                var stillHeld = new List<string>();
                if (dataNow != null)
                {
                    if (dataNow.HasIntent(Intents.ShouldQuestProxyAction))
                    {
                        stillHeld.Add("ShouldQuestProxyAction");
                    }

                    if (dataNow.HasIntent(Intents.ShouldHoldPosition))
                    {
                        stillHeld.Add("ShouldHoldPosition");
                    }
                }

                context.Check(
                    "proxy.recovered",
                    "执行完毕后移除了代理意图、恢复自主",
                    recovered,
                    recovered
                        ? "ShouldQuestProxyAction / ShouldHoldPosition 都已移除"
                        : $"仍然挂着：{string.Join("、", stillHeld)}");

                if (ExpectItemDroppedEvent)
                {
                    context.Check(
                        "proxy.itemDropped",
                        "档案侧收到了放置事件（Profile.OnItemZoneDropped）",
                        droppedZone == zoneId,
                        $"收到的 zoneId='{droppedZone ?? "<无>"}'（期望 '{zoneId}'），target='{droppedTarget ?? "<无>"}'");
                }

                // —— 分支覆盖（L2 / Wave 1）——
                // 本项存在的意义就是"把护航推进代理动作"，所以期望集只放这一条决策出口。
                // 它与上面的 `proxy.moving` 是**同一条判据**（都看 `Mcs:GoToExcuteProxyAction`），
                // 因此加它不会引入新的失败模式 —— 纯粹用来验证「分支账本」这条链路是活的。
                McsBenchmarkBranchAssert.ExpectBranches(
                    context,
                    "branch.proxy",
                    "代理决策分支被点亮（与 proxy.moving 同一判据）",
                    McsBenchmarkBranchAssert.Seq("Mcs:GoToExcuteProxyAction"));

                // —— 本项账本（L2 / Wave 2）：代理层 + 通用层的候选，**只记录、不判红** ——
                // 产出是"下一轮该把哪些固化成硬断言"的工单。口径是**本测试项**（收尾账本用测试项级基线）。
                McsBenchmarkBranchAssert.ReportObserved(
                    context,
                    "branch.proxy.observed",
                    "代理层 + 通用层的出口点亮情况（只记录、不判红）",
                    McsBenchmarkBranchAssert.Merge(
                        McsBenchmarkBranchManifest.ProxyReasons,
                        McsBenchmarkBranchManifest.CommonReasons));
            }
            finally
            {
                if (ExpectItemDroppedEvent && mainPlayer.Profile != null)
                {
                    mainPlayer.Profile.OnItemZoneDropped -= OnItemZoneDroppedHandler;
                }

                // 必须在撤离前还原：存档回写只认 SessionResult 里那份 profile
                McsBenchmarkQuestSynthesizer.RestoreAll();
            }
        }
    }

    /// <summary>P0：`VisitPlace` —— 到位后原地停 3 秒再恢复自主（用户例 5）。</summary>
    internal sealed class McsBenchmarkProxyVisitPlaceTest : McsBenchmarkProxyActionTestBase
    {
        public override string Id => "Proxy.VisitPlace";

        public override string Title => "代理：前往地点";

        public override string Description => "合成 ConditionVisitPlace，断言护航走到任务区、原地停 3 秒、然后恢复自主";

        protected override float ExpectedExecuteSeconds => 3f;

        protected override Condition CreateCondition(string zoneId, string templateId)
        {
            return new ConditionVisitPlace { target = zoneId };
        }
    }

    /// <summary>P0：`PlaceBeacon` —— 按 `plantTime` 判定完成与时序，并有档案副作用。</summary>
    internal sealed class McsBenchmarkProxyPlaceBeaconTest : McsBenchmarkProxyActionTestBase
    {
        /// <summary>合成的安放时长（秒）。取短一点，别让测试等太久。</summary>
        private const float PlantSeconds = 3f;

        public override string Id => "Proxy.PlaceBeacon";

        public override string Title => "代理：放置信标";

        public override string Description => $"合成 ConditionPlaceBeacon(plantTime={PlantSeconds}s)，断言停留时长与档案放置事件";

        protected override float ExpectedExecuteSeconds => PlantSeconds;

        protected override bool NeedsTemplateId => true;

        protected override bool ExpectItemDroppedEvent => true;

        protected override Condition CreateCondition(string zoneId, string templateId)
        {
            // target 是 string[]，Mcs 会取 FirstOrDefault() —— 不能为 null
            return new ConditionPlaceBeacon
            {
                zoneId = zoneId,
                plantTime = PlantSeconds,
                target = new[] { templateId },
            };
        }
    }

    /// <summary>P0：`LeaveItemAtLocation` —— 与 PlaceBeacon 同一套，只是语义是"把物品留在某处"。</summary>
    internal sealed class McsBenchmarkProxyLeaveItemTest : McsBenchmarkProxyActionTestBase
    {
        private const float PlantSeconds = 3f;

        public override string Id => "Proxy.LeaveItemAtLocation";

        public override string Title => "代理：在指定地点留下物品";

        public override string Description => $"合成 ConditionLeaveItemAtLocation(plantTime={PlantSeconds}s)，断言停留时长与档案放置事件";

        protected override float ExpectedExecuteSeconds => PlantSeconds;

        protected override bool NeedsTemplateId => true;

        protected override bool ExpectItemDroppedEvent => true;

        protected override Condition CreateCondition(string zoneId, string templateId)
        {
            return new ConditionLeaveItemAtLocation
            {
                zoneId = zoneId,
                plantTime = PlantSeconds,
                target = new[] { templateId },
            };
        }
    }
}
#endif
