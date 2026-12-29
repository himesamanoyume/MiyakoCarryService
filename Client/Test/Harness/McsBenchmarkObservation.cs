#if DEBUG
using System;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Extensibility;
using System.Collections.Generic;
using EFT;
using MiyakoCarryService.Client.Enums;
using UnityEngine;
using MiyakoCarryService.Client.Utils;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试的观测总线。
    /// 第一版只做"动作时间线"：它是判定一切行为的基础，也是 reason 覆盖率统计的来源。
    /// </summary>
    internal static class McsBenchmarkObservation
    {
        internal readonly struct McsActionRecord
        {
            public readonly float Time;
            public readonly string BotPlayerId;
            public readonly string LogicType;
            public readonly string Reason;

            public McsActionRecord(float time, string botPlayerId, string logicType, string reason)
            {
                Time = time;
                BotPlayerId = botPlayerId;
                LogicType = logicType;
                Reason = reason;
            }
        }

        private static readonly List<McsActionRecord> _actionTimeline = new();
        public static event Action<BotOwner, string, float> OnDecision;
        private static readonly Dictionary<string, (string Target, float Start, float Angle)> _switches = new();
        private static readonly Dictionary<string, (string Target, float Start, float Delay)> _firstShots = new();
        private static readonly Dictionary<string, string> _routes = new();
        internal static float LiveDamage { get; set; }
        internal static int ShotCount { get; private set; }
        internal static int RetargetCount { get; private set; }
        internal static int ResumedFireCount { get; private set; }

        internal static void RecordRoute(BotOwner owner, string detail)
        {
            if (!IsRecording || owner == null || !owner.IsMcsBotPlayer) return;
            _routes[owner.ProfileId] = detail;
        }

        internal static void RecordRetarget(BotOwner owner, EnemyInfo previous, EnemyInfo next)
        {
            if (!IsRecording || owner == null || !owner.IsMcsBotPlayer) return;
            var id = owner.ProfileId;
            _switches.Remove(id);
            _firstShots.Remove(id);
            if (next?.Person == null || !next.IsVisible || previous.Person?.ProfileId == next.Person.ProfileId || owner.GetPlayer == null) return;
            var angle = Vector3.Angle(owner.GetPlayer.LookDirection, next.CurrPosition - owner.Position);
            _switches[id] = (next.Person.ProfileId, Time.time, angle);
            RetargetCount++;
        }

        internal static void RecordShot(BotOwner owner)
        {
            if (!IsRecording || owner == null || !owner.IsMcsBotPlayer) return;
            ShotCount++;
            var id = owner.ProfileId;
            var goal = owner.Memory?.GoalEnemy;
            if (!_switches.TryGetValue(id, out var change) || goal?.Person?.ProfileId != change.Target || !goal.IsVisible || !goal.CanShoot) return;
            // OnMakingShot 的 force 是枪根与发射点之差，不能当成弹道方向。
            var player = owner.GetPlayer;
            if (player?.HandsController?.TryCast<Player.FirearmController>() is not { } gun) return;
            var eyes = gun.IsAIShootFromEyes?.Invoke() == true;
            if (eyes ? owner.LookSensor == null : gun.CurrentFireport == null) return;
            var direction = eyes ? player.LookDirection : gun.WeaponDirection;
            var from = eyes ? owner.LookSensor.ShootStartPos : gun.CurrentFireport.position;
            if (!FacingTarget(direction, goal.GetBodyPartPosition() - from)) return;
            var elapsed = Time.time - change.Start;
            _switches.Remove(id);
            _firstShots[id] = (change.Target, change.Start, elapsed);
            ResumedFireCount++;
            McsLogger.LogDebug($"换敌后首发：{id} → {change.Target}，初始偏角 {change.Angle:F1}°，耗时 {elapsed:F3}s");
        }

        internal static bool FacingTarget(Vector3 direction, Vector3 offset) => direction.sqrMagnitude > 0.001f
            && offset.sqrMagnitude > 0.001f && Vector3.Angle(direction, offset) <= Mathf.Clamp(6f + 45f / offset.magnitude, 8f, 30f);

        internal static bool FiredAfter(BotOwner owner, string target, float since, out float delay)
        {
            delay = -1f;
            if (!_firstShots.TryGetValue(owner.ProfileId, out var shot) || shot.Target != target || shot.Start < since) return false;
            delay = shot.Delay;
            return true;
        }
        private static readonly HashSet<string> _usedReasons = new();

        /// <summary>每条 reason **最后一次**被记录的时间（`Time.time`）。判"本项期间有没有走到"靠它。</summary>
        private static readonly Dictionary<string, float> _lastSeenTimeByReason = new();

        /// <summary>
        /// **场景级**基线：本**子场景**开始的时间。
        ///
        /// 为什么必须做基线：`_usedReasons` 是**整局累计**的，若不做基线，
        /// 前面走过一次的决策出口会让后面的期望集凭空变绿（假绿）。
        /// 与 ②③ 的 `McsBenchmarkBranchProbe._scenarioStartTime` 是同一套路，
        /// 但**数据源不同**：① 的 reason 根本不经过探针，所以两边要各记各的。
        ///
        /// ⚠️ **必须是"时间"而不是"当时已出现过的集合"**（2026-10-08 实测踩到）：
        /// 集合差只能判"这条 reason **有史以来第一次**出现"，于是同一会话里被反复走到的出口
        ///（例如 `Mcs:GoToExcuteProxyAction` 在三个代理测试项里各走一次）从第二项起**永远是红**（假红）。
        /// 改成"最后一次出现时间 ≥ 本项开始时间"之后，重复走到也能正确计为本项命中。
        /// </summary>
        private static float _reasonScenarioStartTime;

        /// <summary>
        /// **测试项级**基线：本**测试项**开始的时间。与 <see cref="_reasonScenarioStartTime"/> 的分工见
        /// `McsBenchmarkBranchProbe._testItemStartTime` 的注释 —— 硬断言用场景级、收尾账本用测试项级。
        /// </summary>
        private static float _reasonTestItemStartTime;

        /// <summary>
        /// 窗口开始时各 bot 正处于的 reason（**场景级**快照）。
        ///
        /// 补的是一个时间戳覆盖不到的角落：某出口在窗口开始时**就已经是当前决策**、期间一直没变更
        /// ⇒ 不会有新的记录去刷新 `_lastSeenTimeByReason`，纯按时间判会误报"本项没走到"。
        /// 有了这份快照，判据可以写成"**开始就在、现在还一直在**" —— 因为"变了又变回来"必然伴随新记录，
        /// 那种情况下第一个条件早就成立了。
        /// </summary>
        private static readonly HashSet<string> _reasonsActiveAtScenarioStart = new();

        /// <summary>同上，但属于**测试项级**窗口（给收尾账本用）。</summary>
        private static readonly HashSet<string> _reasonsActiveAtTestItemStart = new();

        // GetNextAction 每帧都会被调用，用"每个 bot 上次的 reason"来去重，只在决策真正变化时记点
        private static readonly Dictionary<IntPtr, string> _lastReasonByBotOwner = new();
        private static readonly Dictionary<string, int> _actionCounts = new();
        private static int _gapCount;
        private static int _landingCount;
        public static bool IsRecording { get; private set; }

        // 战局开始时的 Time.time，用来把绝对时间戳换算成"战局相对时间"
        private static float _raidStartTime;

        /// <summary>
        /// 一次"跨缺口"（走下沿 / 翻越）的开始，来源是 `NavGapExecutor.Begin`。
        ///
        /// `Position` 是**开始规划**那一刻 bot 的位置。它在**起点旁边**是正常的 ——
        /// 判"跨的是不是我们标的那个缺口"不要用它，要用 <see cref="FarPoint"/>
        ///（缺口的另一侧落点，`NavGapInfo.FarPoint`）：那才是"它打算落到哪里"。
        /// </summary>
        internal readonly struct McsNavGapRecord
        {
            public readonly float Time;
            public readonly string BotPlayerId;
            public readonly ENavGapType Type;
            public readonly Vector3 Position;

            /// <summary>缺口的近侧边缘（`NavGapInfo.NearPoint`）—— 就在障碍的这边。</summary>
            public readonly Vector3 NearPoint;

            /// <summary>缺口的远侧落点（`NavGapInfo.FarPoint`）—— 跨过去之后要落到的地方。</summary>
            public readonly Vector3 FarPoint;

            public McsNavGapRecord(
                float time, string botPlayerId, ENavGapType type, Vector3 position, Vector3 nearPoint, Vector3 farPoint)
            {
                Time = time;
                BotPlayerId = botPlayerId;
                Type = type;
                Position = position;
                NearPoint = nearPoint;
                FarPoint = farPoint;
            }
        }

        private static readonly List<McsNavGapRecord> _navGaps = new();
        private static readonly List<McsNavGapRecord> _landings = new();
        private static readonly Dictionary<string, float> _teleports = new();

        internal static void RecordLanding(BotOwner owner, ENavGapType type, Vector3 edge, Vector3 actual)
        {
            if (!IsRecording || owner == null || !owner.IsMcsBotPlayer) return;
            if (_landings.Count >= 256) _landings.RemoveRange(0, 128);
            _landingCount++;
            _landings.Add(new McsNavGapRecord(Time.time, owner.ProfileId, type, actual, edge, actual));
        }

        internal static void RecordTeleport(BotOwner owner)
        {
            if (IsRecording && owner != null && owner.IsMcsBotPlayer) _teleports[owner.ProfileId] = Time.time;
        }

        internal static bool Walked(BotOwner owner, float since) => owner != null && (!_teleports.TryGetValue(owner.ProfileId, out var time) || time < since);

        internal static bool Landed(BotOwner owner, float since, Models.ENavPassage passage, out float time)
        {
            time = 0f;
            if (!Walked(owner, since)) return false;
            foreach (var record in _landings)
            {
                if (record.Time < since || record.BotPlayerId != owner.ProfileId) continue;
                if (!Utils.NavGapDetector.Beyond(passage, record.Position)
                    && !(passage == Models.ENavPassage.Office && Utils.NavGapDetector.Beyond(Models.ENavPassage.Crate, record.Position))) continue;
                time = record.Time;
                return true;
            }
            return false;
        }

        public static IReadOnlyList<McsActionRecord> ActionTimeline => _actionTimeline;

        public static IReadOnlyCollection<string> UsedReasons => _usedReasons;

        /// <summary>
        /// 开一个**测试项**：只由 `McsBenchmarkMgr.RunTestCoroutine` 在每个测试项开跑前调用。
        ///
        /// 同时把**场景级**基线也一起打点 —— 这样"没有子场景的测试项"（绝大多数）行为与以前完全一致，
        /// 而"有子场景的测试项"只要在子场景开头再调一次 <see cref="BeginReasonScenario"/> 就能收窄窗口。
        /// </summary>
        public static void BeginReasonTestItem()
        {
            _reasonTestItemStartTime = Time.time;
            SnapshotActiveReasons(_reasonsActiveAtTestItemStart);

            BeginReasonScenario();
        }

        /// <summary>开一个**子场景**：把场景级基线收窄到此刻（测试项级基线不动）。</summary>
        public static void BeginReasonScenario()
        {
            _reasonScenarioStartTime = Time.time;
            SnapshotActiveReasons(_reasonsActiveAtScenarioStart);
        }

        /// <summary>记下"此刻各 bot 正处于哪些 reason"（两个窗口各存一份）。</summary>
        private static void SnapshotActiveReasons(HashSet<string> target)
        {
            target.Clear();
            foreach (var currentReason in _lastReasonByBotOwner.Values)
            {
                if (!string.IsNullOrEmpty(currentReason))
                {
                    target.Add(currentReason);
                }
            }
        }

        /// <summary>本场景（自 <see cref="BeginReasonScenario"/> 起）是否走到过这条决策出口。</summary>
        public static bool IsReasonSinceScenarioStart(string reason)
        {
            return IsReasonSince(reason, _reasonScenarioStartTime, _reasonsActiveAtScenarioStart);
        }

        /// <summary>本**测试项**（自 <see cref="BeginReasonTestItem"/> 起）是否走到过这条决策出口。</summary>
        public static bool IsReasonSinceTestItemStart(string reason)
        {
            return IsReasonSince(reason, _reasonTestItemStartTime, _reasonsActiveAtTestItemStart);
        }

        private static bool IsReasonSince(string reason, float sinceTime, HashSet<string> activeAtStart)
        {
            if (string.IsNullOrEmpty(reason))
            {
                return false;
            }

            // 主判据：窗口内被记录过（重复走到也成立）
            if (_lastSeenTimeByReason.TryGetValue(reason, out var lastSeenTime) && lastSeenTime >= sinceTime)
            {
                return true;
            }

            // 补判据：窗口开始时就已经在该决策、且现在还一直在（"变了又变回来"会先命中的是主判据）
            if (!activeAtStart.Contains(reason))
            {
                return false;
            }

            foreach (var currentReason in _lastReasonByBotOwner.Values)
            {
                if (currentReason == reason)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>本局出现过的"跨缺口"记录（走下沿 / 翻越）。</summary>
        public static IReadOnlyList<McsNavGapRecord> NavGaps => _navGaps;

        /// <summary>
        /// 记一次跨缺口。判定"AI 是真的走边缘 / 翻过去，而不是绕楼梯"就靠它 ——
        /// 只看位移是分不出这两种走法的，而 `NavGapExecutor` 内部是唯一知道"我在跨缺口"的地方。
        /// </summary>
        public static void RecordNavGap(
            BotOwner botOwner, ENavGapType type, float time, Vector3 position, Vector3 nearPoint, Vector3 farPoint)
        {
            if (botOwner == null)
            {
                return;
            }

            _gapCount++;
            if (_navGaps.Count >= 256) _navGaps.RemoveRange(0, 128);
            _navGaps.Add(new McsNavGapRecord(time, botOwner.ProfileId, type, position, nearPoint, farPoint));
        }

        /// <summary>
        /// 某个 bot 是否在 <paramref name="sinceTime"/> 之后实际落地完成一次 <paramref name="type"/> 的缺口，
        /// 且该缺口的**落点（`FarPoint`）就在我们标的那个目标点附近**。
        ///
        /// 这是"跨缺口"类测试的**主判据**：它直接回答"它跨的是不是我们标的那个缺口"，
        /// 而且**完全不涉及台阶多高、水平多远** —— 短台阶、小落差一样能通过。
        ///
        /// 为什么不按"事件位置离起点够远 / 离起点→目标线段够近"来判：
        ///   · `NavGapExecutor.Begin` 是**开始规划**的那一刻触发的，此时 bot 就站在起点旁边，
        ///     于是"距起点 ≥1.5m"这条护栏会把**真正想要的那条记录**筛掉
        ///     （实测 2026-10-05：真事件距起点 1.455m，被 1.5m 门槛误杀 ⇒ 假红）；
        ///   · 按"落点靠近目标点"判定则不受这些几何巧合影响，同时天然排除
        ///     "传送前排好的旧缺口计划"（它的落点在别处，不在我们标的目标点附近）。
        /// </summary>
        public static bool HasNavGapLandingNear(
            BotOwner botOwner, ENavGapType type, Vector3 landingTarget, float landingRadius, float sinceTime,
            out McsNavGapRecord matched, out float matchedDistance)
        {
            matched = default;
            matchedDistance = 0f;

            if (botOwner == null)
            {
                return false;
            }

            var botPlayerId = botOwner.ProfileId;
            foreach (var record in _landings)
            {
                if (record.BotPlayerId != botPlayerId || record.Type != type)
                {
                    continue;
                }

                if (record.Time < sinceTime)
                {
                    continue;
                }

                var distance = Vector3.Distance(record.FarPoint, landingTarget);
                if (distance > landingRadius)
                {
                    continue;
                }

                matched = record;
                matchedDistance = distance;
                return true;
            }

            return false;
        }

        /// <summary>某个 bot 是否记录过指定类型的跨缺口（`StepDown` = 走下沿，`Vault` = 翻越）。</summary>
        /// <summary>
        /// 某个 bot 是否在**我们标的那个缺口处**、且**在本项下令之后**完成过指定类型的跨缺口。
        ///
        /// 为什么要"锚定"：`NavGapExecutor.Begin` 在 bot 跨过**任何**缺口时都会触发 ——
        /// 只按类型查，那么"它绕远路时顺带爬了个箱子 / 翻了别处的栏杆"也会被算成本项通过，
        /// 而它其实根本没翻我们标的这扇窗。锚定条件 = 事件位置落在"起点→目标"这条**线段附近**
        /// 且时间在下令之后，这样才能确知它跨的就是我们标的那个缺口。
        ///
        /// <paramref name="matched"/> 给出命中的那条记录（含位置与时刻），用于写 evidence。
        /// </summary>
        /// <param name="minDistanceFromStart">
        /// 事件位置离起点的最小距离（米）。默认 0 = 不限制。
        /// **跨缺口项必须给一个正值**：放置（传送）刚落地的下一帧，bot 可能把"传送前就排好的那个缺口"
        /// 补执行掉 —— 于是会记到一条"位置 == 起点、下令后 0.0s"的假事件，而它其实一步没走。
        /// 要求"已经离开起点一段距离"才认，正好把这类假事件挡掉。
        /// </param>
        public static bool HasNavGapNear(
            BotOwner botOwner, ENavGapType type, Vector3 from, Vector3 to, float maxDistanceFromPath,
            float sinceTime, out McsNavGapRecord matched, out float matchedDistance,
            float minDistanceFromStart = 0f)
        {
            matched = default;
            matchedDistance = 0f;

            if (botOwner == null)
            {
                return false;
            }

            var botPlayerId = botOwner.ProfileId;
            foreach (var record in _landings)
            {
                if (record.BotPlayerId != botPlayerId || record.Type != type)
                {
                    continue;
                }

                if (record.Time < sinceTime)
                {
                    continue;
                }

                if (minDistanceFromStart > 0f
                    && Vector3.Distance(record.Position, from) < minDistanceFromStart)
                {
                    // 它还没离开起点就"跨了个缺口" ⇒ 多半是传送残留的旧计划，不算数
                    continue;
                }

                var distance = DistanceToSegment(record.Position, from, to);
                if (distance > maxDistanceFromPath)
                {
                    continue;
                }

                matched = record;
                matchedDistance = distance;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 把某个 bot 在 <paramref name="sinceTime"/> 之后记录过的跨缺口列成一行。
        /// 不通过时用它回答"它到底跨了什么、在哪里跨的" —— 否则日志里只有一个 false，什么也看不出来。
        /// </summary>
        public static string DescribeNavGaps(BotOwner botOwner, float sinceTime)
        {
            if (botOwner == null)
            {
                return "（单位无效）";
            }

            var botPlayerId = botOwner.ProfileId;
            var parts = new List<string>();
            foreach (var record in _navGaps)
            {
                if (record.BotPlayerId != botPlayerId || record.Time < sinceTime)
                {
                    continue;
                }

                parts.Add($"{record.Type}@{record.Position.x:F1},{record.Position.y:F1},{record.Position.z:F1}"
                          + $"→落点 {record.FarPoint.x:F1},{record.FarPoint.y:F1},{record.FarPoint.z:F1}"
                          + $"(+{RaidRelativeTime(record.Time):F1}s)");
            }

            if (_routes.TryGetValue(botPlayerId, out var detail)) parts.Add(detail);
            return parts.Count == 0 ? "（无）" : string.Join("；", parts);
        }

        /// <summary>点到线段的距离（米）。</summary>
        private static float DistanceToSegment(Vector3 point, Vector3 from, Vector3 to)
        {
            var segment = to - from;
            var lengthSqr = segment.sqrMagnitude;
            if (lengthSqr <= 0.0001f)
            {
                return Vector3.Distance(point, from);
            }

            var ratio = Mathf.Clamp01(Vector3.Dot(point - from, segment) / lengthSqr);
            return Vector3.Distance(point, from + segment * ratio);
        }



        public static void BeginRaid(float time)
        {
            Reset();
            _raidStartTime = time;
            McsSubsystemBootstrap.OnNavLanded = RecordLanding;
            McsSubsystemBootstrap.OnNavTeleport = RecordTeleport;
            McsSubsystemBootstrap.OnRouteReview = RecordRoute;
            McsSubsystemBootstrap.OnRetarget = RecordRetarget;
            McsSubsystemBootstrap.OnShot = RecordShot;
            IsRecording = true;
        }

        public static void EndRaid()
        {
            if (!IsRecording) return;
            try
            {
                var reasons = new List<string>();
                foreach (var reason in McsBenchmarkBranchManifest.DecisionReasons)
                {
                    if (_actionCounts.TryGetValue(reason, out var count)) reasons.Add($"{reason}={count}");
                }
                _actionCounts.TryGetValue("Mcs:Exception", out var errors);
                McsLogger.LogInfo($"[McsBenchmark] 本局决策覆盖 {reasons.Count}/{McsBenchmarkBranchManifest.DecisionReasons.Length}，"
                    + $"跨越规划 {_gapCount} 次，落地 {_landingCount} 次，开火 {ShotCount} 次，换敌 {RetargetCount} 次，恢复射击 {ResumedFireCount} 次，异常决策 {errors} 次。各决策切入次数：{string.Join(", ", reasons)}");
            }
            finally
            {
                Reset();
            }
        }

        /// <summary>把 Time.time 的绝对值换算成从战局开始起算的秒数。</summary>
        public static float RaidRelativeTime(float time)
        {
            return time - _raidStartTime;
        }

        public static void RecordAction(BotOwner botOwner, Type logicType, string reason, float time)
        {
            if (botOwner == null)
            {
                return;
            }

            // 无论算不算"决策变更"，都先刷新这条 reason 的最后出现时间 ——
            // 它是 `IsReasonSinceScenarioStart` 的唯一时间依据，漏了它就会退化成"只能命中一次"。
            if (!string.IsNullOrEmpty(reason))
            {
                _lastSeenTimeByReason[reason] = time;
            }

            OnDecision?.Invoke(botOwner, reason, time);
            var key = botOwner.Pointer;
            if (string.IsNullOrEmpty(reason) || (_lastReasonByBotOwner.TryGetValue(key, out var lastReason) && lastReason == reason))
            {
                return;
            }

            _lastReasonByBotOwner[key] = reason;
            _actionCounts.TryGetValue(reason, out var count);
            _actionCounts[reason] = count + 1;
            if (_actionTimeline.Count >= 4096) _actionTimeline.RemoveRange(0, 2048);
            _actionTimeline.Add(new McsActionRecord(time, botOwner.ProfileId, logicType?.Name ?? string.Empty, reason));
            _usedReasons.Add(reason);
        }

        /// <summary>某个 bot 是否出现过指定的决策 reason（例如 `Mcs:GoToExcuteProxyAction`）。</summary>
        public static bool HasReason(BotOwner botOwner, string reason)
        {
            if (botOwner == null)
            {
                return false;
            }

            var botPlayerId = botOwner.ProfileId;
            foreach (var record in _actionTimeline)
            {
                if (record.BotPlayerId == botPlayerId && record.Reason == reason)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 某个 bot 在 <paramref name="sinceTime"/>（`Time.time`）之后记录过多少次**决策变更**。
        ///
        /// 用途：判"它到底有没有在重新决策"。BigBrain 的自定义层只要 `IsCurrentActionEnding()` 返回 false，
        /// 当前 action 就会一直跑下去、`GetNextAction()` 再也不会被调用（见 skill §4.20）——
        /// 那种"锁死"状态下这个计数恒为 0，也就是"它对新出现的敌人毫无反应"的确切证据。
        /// </summary>
        public static int CountActionsSince(BotOwner botOwner, float sinceTime)
        {
            if (botOwner == null)
            {
                return 0;
            }

            var botPlayerId = botOwner.ProfileId;
            var count = 0;
            foreach (var record in _actionTimeline)
            {
                if (record.BotPlayerId == botPlayerId && record.Time >= sinceTime)
                {
                    count++;
                }
            }

            return count;
        }

        public static void Reset()
        {
            IsRecording = false;
            McsSubsystemBootstrap.OnNavLanded = null;
            McsSubsystemBootstrap.OnNavTeleport = null;
            McsSubsystemBootstrap.OnRouteReview = null;
            McsSubsystemBootstrap.OnRetarget = null;
            McsSubsystemBootstrap.OnShot = null;
            _landingCount = 0;
            _gapCount = 0;
            _actionCounts.Clear();
            OnDecision = null;
            _actionTimeline.Clear();
            _usedReasons.Clear();
            _lastSeenTimeByReason.Clear();
            _lastReasonByBotOwner.Clear();
            _navGaps.Clear();
            _landings.Clear();
            _teleports.Clear();
            _routes.Clear();
            _switches.Clear();
            _firstShots.Clear();
            LiveDamage = 0f;
            ShotCount = RetargetCount = ResumedFireCount = 0;
            _reasonsActiveAtScenarioStart.Clear();
            _reasonsActiveAtTestItemStart.Clear();
            _reasonScenarioStartTime = 0f;
            _reasonTestItemStartTime = 0f;
            _raidStartTime = 0f;
        }
    }
}
#endif
