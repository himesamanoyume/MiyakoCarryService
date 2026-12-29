#if DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using EFT;
using HarmonyLib;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>诊断阶段（决定计数器落在哪一列）。</summary>
    internal enum McsDiagStage
    {
        UpdateManual,
        CalcGoal,
        MoverUpdateEnter,
        MoverUpdateDone,
        MoverFixedUpdate,
        PoseInterpolate,
        SpeedInterpolate,
        SetPose,
        SetTargetMoveSpeed,
        PatrollingDataUpdate,
        FollowDataUpdate,
        CharacterMovementSpeed,
        AiCoreUpdate,
        AiLayerUpdate,
    }

    /// <summary>
    /// 一个基准测试单位的链路计数器（区间增量，每次打印后清零；累计值由中心另行累加）。
    /// </summary>
    internal sealed class McsDiagCounters
    {
        public int UpdateManual;
        public int CalcGoal;
        public int MoverUpdateEnter;
        public int MoverUpdateDone;
        public int MoverFixedUpdate;
        public int PoseInterpolate;
        public int SpeedInterpolate;
        public int SetPose;
        public int SetTargetMoveSpeed;
        public int PatrollingDataUpdate;
        public int FollowDataUpdate;
        public int CharacterMovementSpeed;
        public int AiCoreUpdate;
        public int AiLayerUpdate;
    }

    /// <summary>
    /// 基准测试的「AI 链路诊断中枢」。
    ///
    /// 为什么需要它：4.1 有几处把 AI 更新整段包进**静默 catch**，异常既不打日志也不改状态，
    /// 表现就是"bot 半死不活但日志干干净净"：
    ///   · <c>BotsList.UpdateByUnity</c>（BotsList.cs:254-264）罩住整个 <c>BotOwner.UpdateManual</c>；
    ///   · <c>AICoreController.Update</c>（AICoreController.cs:36-47）罩住整条 AI 决策链；
    ///   · <c>BotOwner.method_10</c>（:2770-2773）激活失败静默转 ActiveFail；
    ///   · <c>BotStandBy.Update</c>（:91-95）静默吞掉并移除 Neutrals。
    /// Harmony <c>Finalizer</c> 只能看见"从被补方法抛出"的异常，上面这些 catch 在方法**内部**，
    /// 因此由 <c>McsBenchmarkAiExceptionPatch</c> 用 <c>FirstChanceException</c> 兜底。
    ///
    /// 本类只采集与格式化，不改变任何游戏行为；非采集窗口（<see cref="IsCapturing"/> 为 false）时
    /// 所有入口第一时间返回，热路径开销 ≈ 一次 bool 判断。
    /// </summary>
    internal static class McsBenchmarkDiagnostics
    {
        private static readonly (string FieldName, string ShortName)[] CounterColumns =
        {
            (nameof(McsDiagCounters.UpdateManual), "UM"),
            (nameof(McsDiagCounters.CalcGoal), "CG"),
            (nameof(McsDiagCounters.MoverUpdateEnter), "MU入"),
            (nameof(McsDiagCounters.MoverUpdateDone), "MU完"),
            (nameof(McsDiagCounters.MoverFixedUpdate), "MF"),
            (nameof(McsDiagCounters.PoseInterpolate), "P18"),
            (nameof(McsDiagCounters.SpeedInterpolate), "P19"),
            (nameof(McsDiagCounters.SetPose), "SP"),
            (nameof(McsDiagCounters.SetTargetMoveSpeed), "SS"),
            (nameof(McsDiagCounters.PatrollingDataUpdate), "PD"),
            (nameof(McsDiagCounters.FollowDataUpdate), "BF"),
            (nameof(McsDiagCounters.CharacterMovementSpeed), "CS"),
            (nameof(McsDiagCounters.AiCoreUpdate), "AIC"),
            (nameof(McsDiagCounters.AiLayerUpdate), "Lyr"),
        };

        private static readonly FieldInfo[] CounterFields = BuildCounterFields();

        private static readonly Dictionary<BotOwner, McsDiagCounters> Counters = new();
        private static readonly Dictionary<BotOwner, McsDiagCounters> Totals = new();
        private static readonly Dictionary<BotOwner, string> States = new();
        private static readonly Dictionary<string, ExceptionRecord> Exceptions = new();
        private static readonly object SyncRoot = new();

        private static bool _isCapturing;
        private static int _printedExceptionCount;
        private static int _artifactIdExceptionCount;
        private static int _globalAiCoreUpdate;
        private static int _globalAiCoreTotal;
        private static int _globalAiLayerUpdate;
        private static int _globalAiLayerTotal;
        private static int _lastSeenAiCorePrinted = -1;

        /// <summary>是否处于基准采集窗口（非窗口内所有入口立即返回）。</summary>
        public static bool IsCapturing => _isCapturing;

        /// <summary>当前正在执行的测试单位（由补丁 Prefix/Postfix 维护），用于把被外层吞掉的异常归因到具体 bot。</summary>
        public static BotOwner CurrentUnit { get; private set; }

        /// <summary>登记一个测试单位（引用相等，不做字符串过滤）。</summary>
        public static void Track(BotOwner botOwner)
        {
            if (botOwner == null)
            {
                return;
            }

            lock (SyncRoot)
            {
                Counters[botOwner] = new McsDiagCounters();
                Totals[botOwner] = new McsDiagCounters();
            }
        }

        public static void BeginCapture()
        {
            lock (SyncRoot)
            {
                _isCapturing = true;
                _printedExceptionCount = 0;
                _artifactIdExceptionCount = 0;
                _globalAiCoreUpdate = 0;
                _globalAiCoreTotal = 0;
                _globalAiLayerUpdate = 0;
                _globalAiLayerTotal = 0;
                _lastSeenAiCorePrinted = -1;
                Exceptions.Clear();
                _lastObservedCounterSums.Clear();
            }
        }

        /// <summary>退出采集窗口并清空全部状态（战局结束/重置时调用）。</summary>
        public static void EndCapture()
        {
            lock (SyncRoot)
            {
                _isCapturing = false;
                CurrentUnit = null;
                Counters.Clear();
                Totals.Clear();
                States.Clear();
                Exceptions.Clear();
                _printedExceptionCount = 0;
                _artifactIdExceptionCount = 0;
                _globalAiCoreUpdate = 0;
                _globalAiCoreTotal = 0;
                _globalAiLayerUpdate = 0;
                _globalAiLayerTotal = 0;
                _lastObservedCounterSums.Clear();
            }
        }

        public static void SetUnitState(BotOwner botOwner, EBotState botState)
        {
            if (!_isCapturing || botOwner == null)
            {
                return;
            }

            lock (SyncRoot)
            {
                States[botOwner] = botState.ToString();
            }
        }

        public static void PushUnit(BotOwner botOwner)
        {
            if (_isCapturing)
            {
                CurrentUnit = botOwner;
            }
        }

        public static void PopUnit()
        {
            if (_isCapturing)
            {
                CurrentUnit = null;
            }
        }

        /// <summary>计一次某个阶段。热路径入口：非采集窗口立即返回；<paramref name="botOwner"/> 为 null 时只累加全局项。</summary>
        public static void Count(McsDiagStage stage, BotOwner botOwner)
        {
            if (!_isCapturing)
            {
                return;
            }

            lock (SyncRoot)
            {
                if (botOwner == null)
                {
                    if (stage == McsDiagStage.AiCoreUpdate)
                    {
                        _globalAiCoreUpdate++;
                    }
                    else if (stage == McsDiagStage.AiLayerUpdate)
                    {
                        _globalAiLayerUpdate++;
                    }

                    return;
                }

                if (!Counters.TryGetValue(botOwner, out var counters))
                {
                    return;
                }

                Bump(counters, stage);
            }
        }

        /// <summary>记录一条异常（按"单位|阶段|类型|栈首"去重，每 key 最多打 3 条完整堆栈）。</summary>
        public static void OnException(BotOwner botOwner, string stage, Exception exception)
        {
            if (!_isCapturing || exception == null)
            {
                return;
            }

            var unitLabel = DescribeUnitLabel(botOwner);
            var topFrames = DescribeTopFrames(exception);
            var key = unitLabel + "|" + stage + "|" + exception.GetType().Name + "|" + topFrames;

            lock (SyncRoot)
            {
                if (!Exceptions.TryGetValue(key, out var record))
                {
                    record = new ExceptionRecord
                    {
                        UnitLabel = unitLabel,
                        Stage = stage,
                        ExceptionType = exception.GetType().Name,
                        TopFrames = topFrames,
                        FullText = exception.ToString(),
                    };
                    Exceptions[key] = record;
                }

                if (record.Printed < 3 && _printedExceptionCount < 200)
                {
                    record.Printed++;
                    _printedExceptionCount++;
                }
                else
                {
                    record.Suppressed++;
                }

                if (botOwner == null)
                {
                    _artifactIdExceptionCount++;
                }
            }
        }

        /// <summary>
        /// 一行的「链路计数」（各单位区间增量 / 累计 + 全局 AI 链计数）。
        ///
        /// ⚠️ 格式要求（用户 2026-10-07 ："日志太长"）：**整条消息只有一行**，单位之间用 ` | ` 分隔；
        /// 原来那种"每个单位一行、单位里再带一整段 `Brain=...`"会一次刷 5~6 行。
        /// `Brain=...`（Last/Same/Problem/Layer）**只在 <see cref="TryGetBrainProblem"/> 为真时才附上**——
        /// 它单独就占 ~90 字符，而"卡在同一个节点"是少数情况。
        /// 注意本方法会把区间增量**清零并累加进累计值**，所以非必要的调用要避免（见 `McsBenchmarkBotProbe`）。
        /// </summary>
        public static string FormatCounters(int tick)
        {
            var builder = new StringBuilder();
            builder.Append("链路计数 #").Append(tick).Append("（Δ最近一段 / Σ累计）：");

            lock (SyncRoot)
            {
                if (Counters.Count == 0)
                {
                    builder.Append(" 没有登记到任何测试单位");
                    return builder.ToString();
                }

                foreach (var pair in Counters)
                {
                    var botOwner = pair.Key;
                    var counters = pair.Value;
                    var totals = Totals[botOwner];

                    builder.Append(' ').Append(DescribeUnitLabel(botOwner)).Append('[').Append(ShortId(botOwner)).Append(']')
                           .Append(" State=").Append(States.TryGetValue(botOwner, out var state) ? state : "<未记录>");

                    for (var index = 0; index < CounterColumns.Length; index++)
                    {
                        var field = CounterFields[index];
                        if (field == null)
                        {
                            continue;
                        }

                        var delta = (int)field.GetValue(counters);
                        var total = (int)field.GetValue(totals) + delta;
                        field.SetValue(totals, total);
                        field.SetValue(counters, 0);

                        builder.Append(' ').Append(CounterColumns[index].ShortName).Append('=').Append(delta).Append('/').Append(total);
                    }

                    if (TryGetBrainProblem(botOwner, out var brainText))
                    {
                        builder.Append(' ').Append(brainText);
                    }

                    builder.Append(" |");
                }

                _globalAiCoreTotal += _globalAiCoreUpdate;
                _globalAiLayerTotal += _globalAiLayerUpdate;
                builder.Append(" 全局 AIC=").Append(_globalAiCoreUpdate).Append('/').Append(_globalAiCoreTotal)
                       .Append(" Lyr=").Append(_globalAiLayerUpdate).Append('/').Append(_globalAiLayerTotal);
                _globalAiCoreUpdate = 0;
                _globalAiLayerUpdate = 0;
            }

            return builder.ToString();
        }

        /// <summary>每轮的「链路异常」行；没有异常且原版也没吞到东西时返回空串（不打印）。</summary>
        public static string FormatExceptions()
        {
            var builder = new StringBuilder();

            lock (SyncRoot)
            {
                var recorded = 0;
                foreach (var record in Exceptions.Values)
                {
                    recorded += record.Printed + record.Suppressed;
                }

                var swallowed = DescribeSwallowed();

                if (recorded == 0 && swallowed.Length == 0)
                {
                    return string.Empty;
                }

                builder.Append("链路异常：本窗口记录 ").Append(recorded).Append(" 条");
                if (_artifactIdExceptionCount > 0)
                {
                    builder.Append("（其中无单位归属 ").Append(_artifactIdExceptionCount).Append(" 条）");
                }

                if (swallowed.Length > 0)
                {
                    builder.Append("；原版吞没快照 ").Append(swallowed);
                }

                foreach (var record in Exceptions.Values)
                {
                    if (record.Printed == 0)
                    {
                        builder.Append("\n  ").Append(record.UnitLabel).Append(' ').Append(record.ExceptionType)
                               .Append(" @ ").Append(record.Stage)
                               .Append("（已压制 ").Append(record.Suppressed).Append(" 条）");
                        continue;
                    }

                    builder.Append("\n  ").Append(record.UnitLabel).Append(' ').Append(record.ExceptionType)
                           .Append(" @ ").Append(record.Stage)
                           .Append("（已打印 ").Append(record.Printed).Append("，压制 ").Append(record.Suppressed).Append("）");
                    builder.Append("\n     栈首：").Append(record.TopFrames);

                    if (record.Printed == 1 && record.FullText != null)
                    {
                        builder.Append("\n     ").Append(record.FullText.Replace("\n", "\n     "));
                    }
                }
            }

            return builder.ToString();
        }

        /// <summary>
        /// 决策层状态：<c>botOwner.Brain.BaseBrain</c> 是 <c>AICoreStrategy&lt;BotLogicDecision&gt;</c>（不是 AICoreAgentBase），
        /// 真正持有 LastNode / 重复计数的是它的 <c>_coreAgent</c>（AICoreAgentBase），所以先直转、失败再反射取。
        ///
        /// 返回 true = **EFT 自己判定它"卡在同一个节点"**（<c>AICoreAgentBase.IsProblem()</c>）。
        /// 这段文字（含 Last/Same/Problem/Layer）单独就占 ~90 字符、而且会**持续为真**，
        /// 正是"日志太长"的元凶之一 ⇒ 常规快照里只在为真时才附上它（见 <see cref="FormatCounters"/>）。
        /// </summary>
        public static bool TryGetBrainProblem(BotOwner botOwner, out string description)
        {
            description = null;

            try
            {
                var baseBrain = botOwner?.Brain?.BaseBrain;
                if (baseBrain == null)
                {
                    return false;
                }

                // BaseBrain 是 AICoreStrategy<BotLogicDecision>，不是 AICoreAgentBase；
                // 真正持有 LastNode / 重复计数的是策略在 Activate(coreAgent) 时记下的 _coreAgent。
                var agent = Traverse.Create(baseBrain).Field("_coreAgent").GetValue() as AICoreAgentBase;
                if (agent == null)
                {
                    return false;
                }

                var isProblem = agent.IsProblem();
                description = "Brain=Last=" + (agent.LastNode ?? "<null>")
                            + " Same=" + agent.NodeSame
                            + " Problem=" + isProblem
                            + " Layer=" + (agent.UsingLayer ?? "<null>");
                return isProblem;
            }
            catch (Exception)
            {
                description = null;
                return false;
            }
        }

        /// <summary>上一次观察到的"各单位区间计数器之和"，用来判链路有没有推进（<see cref="HasCounterProgress"/>）。</summary>
        private static readonly Dictionary<BotOwner, long> _lastObservedCounterSums = new();

        /// <summary>
        /// AI 链路计数器**有没有在推进**（非破坏性：不清零、不累加）。
        ///
        /// 用途：判"这条链路是不是整条停了" —— 那正是 `BotsList.UpdateByUnity` / `AICoreController.Update`
        /// 静默吞异常之后的典型形态（"bot 半死不活但日志干干净净"），值得单独报一条。
        /// 常规快照（移动观测 / 链路计数）默认不打，就是靠它 + <see cref="TryGetBrainProblem"/> + `BotState`
        /// 三个判据共同决定"要不要打"（见 `McsBenchmarkBotProbe.MovementWatchCoroutine`）。
        /// 还没有基线时一律返回 true，避免开局误报。
        /// </summary>
        public static bool HasCounterProgress()
        {
            lock (SyncRoot)
            {
                if (Counters.Count == 0)
                {
                    return true;
                }

                var progressed = false;
                foreach (var pair in Counters)
                {
                    long sum = 0;
                    foreach (var field in CounterFields)
                    {
                        if (field != null)
                        {
                            sum += (int)field.GetValue(pair.Value);
                        }
                    }

                    if (!_lastObservedCounterSums.TryGetValue(pair.Key, out var lastSeen) || sum != lastSeen)
                    {
                        progressed = true;
                    }

                    _lastObservedCounterSums[pair.Key] = sum;
                }

                return progressed;
            }
        }

        /// <summary>反射读原版"吞异常名单"：BotsList._loggedErrors / AICoreController._listOfErrors、_errorsPrinted。</summary>
        private static string DescribeSwallowed()
        {
            try
            {
                var botGame = Comfort.Common.Singleton<IBotGame>.Instance;
                var botsController = botGame?.BotsController;
                if (botsController == null)
                {
                    return string.Empty;
                }

                var parts = new List<string>();

                // 只在"真的吞过东西"时才有话可说：全为 0 / 读不到一律返回空串，
                // 否则调用方会拿着一个占位字符串（如 "AICore.err=<读不到>"）每轮误报一条 Error。
                var botsList = botsController.Bots;
                if (botsList != null)
                {
                    var loggedField = AccessTools.Field(botsList.GetType(), "_loggedErrors");
                    if (loggedField?.GetValue(botsList) is ICollection logged && logged.Count > 0)
                    {
                        parts.Add("BotsList.主tick吞=" + logged.Count);
                    }
                }

                var aiCoreField = AccessTools.Field(botsController.GetType(), "AICoreController");
                var aiCore = aiCoreField?.GetValue(botsController);
                if (aiCore != null)
                {
                    var errorsField = AccessTools.Field(aiCore.GetType(), "_listOfErrors");
                    var printedField = AccessTools.Field(aiCore.GetType(), "_errorsPrinted");
                    var errorCount = (errorsField?.GetValue(aiCore) as ICollection)?.Count ?? 0;
                    var printedCount = 0;
                    if (printedField?.GetValue(aiCore) is object printedValue)
                    {
                        int.TryParse(printedValue.ToString(), out printedCount);
                    }

                    // `_errorsPrinted` 是**累计值**：一旦 >0 就永远 >0。这里踩过两次误报，两条都堵上：
                    //   ① 原来按 `printedCount > 0` 判断 ⇒ 每 2.5s 一次的移动观测都打一条
                    //     「链路异常：本窗口记录 0 条」的 Error（实测 127 条 Error 里 95 条全是它）；
                    //   ② 只按"又涨了"判断还不够 —— **第一次**观测时基线尚未建立，
                    //     会把"开局就存在的那个数字"当成"刚涨的"再报一条（实测 2026-10-05 剩下的那 1 条）。
                    //   ⇒ 第一次读只**立基线**、不说话。
                    var hasBaseline = _lastSeenAiCorePrinted >= 0;
                    var printedGrew = hasBaseline && printedCount > _lastSeenAiCorePrinted;
                    _lastSeenAiCorePrinted = printedCount;

                    if (errorCount > 0 || printedGrew)
                    {
                        parts.Add("AICore.err=" + errorCount + " printed=" + printedCount);
                    }
                }

                return string.Join(" ", parts);
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static void Bump(McsDiagCounters counters, McsDiagStage stage)
        {
            switch (stage)
            {
                case McsDiagStage.UpdateManual:
                    counters.UpdateManual++;
                    return;
                case McsDiagStage.CalcGoal:
                    counters.CalcGoal++;
                    return;
                case McsDiagStage.MoverUpdateEnter:
                    counters.MoverUpdateEnter++;
                    return;
                case McsDiagStage.MoverUpdateDone:
                    counters.MoverUpdateDone++;
                    return;
                case McsDiagStage.MoverFixedUpdate:
                    counters.MoverFixedUpdate++;
                    return;
                case McsDiagStage.PoseInterpolate:
                    counters.PoseInterpolate++;
                    return;
                case McsDiagStage.SpeedInterpolate:
                    counters.SpeedInterpolate++;
                    return;
                case McsDiagStage.SetPose:
                    counters.SetPose++;
                    return;
                case McsDiagStage.SetTargetMoveSpeed:
                    counters.SetTargetMoveSpeed++;
                    return;
                case McsDiagStage.PatrollingDataUpdate:
                    counters.PatrollingDataUpdate++;
                    return;
                case McsDiagStage.FollowDataUpdate:
                    counters.FollowDataUpdate++;
                    return;
                case McsDiagStage.CharacterMovementSpeed:
                    counters.CharacterMovementSpeed++;
                    return;
                case McsDiagStage.AiCoreUpdate:
                    counters.AiCoreUpdate++;
                    return;
                case McsDiagStage.AiLayerUpdate:
                    counters.AiLayerUpdate++;
                    return;
                default:
                    return;
            }
        }

        private static FieldInfo[] BuildCounterFields()
        {
            var fields = new FieldInfo[CounterColumns.Length];
            for (var index = 0; index < CounterColumns.Length; index++)
            {
                fields[index] = typeof(McsDiagCounters).GetField(CounterColumns[index].FieldName);
            }

            return fields;
        }

        private static string DescribeTopFrames(Exception exception)
        {
            var stackTrace = exception.StackTrace;
            if (string.IsNullOrEmpty(stackTrace))
            {
                return "<无堆栈>";
            }

            var lines = stackTrace.Split('\n');
            var builder = new StringBuilder();
            var appended = 0;
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (appended > 0)
                {
                    builder.Append(" ← ");
                }

                builder.Append(trimmed);
                appended++;
                if (appended >= 3)
                {
                    break;
                }
            }

            return builder.ToString();
        }

        private static string DescribeUnitLabel(BotOwner botOwner)
        {
            if (botOwner == null)
            {
                return "无归属";
            }

            try
            {
                var isLead = botOwner.BotFollower == null || botOwner.BotFollower.BossToFollow == null;
                return isLead ? "老板" : "护航";
            }
            catch (Exception)
            {
                return "单位";
            }
        }

        private static string ShortId(BotOwner botOwner)
        {
            try
            {
                var text = botOwner.ProfileId.ToString();
                return text.Length <= 6 ? text : text.Substring(text.Length - 6);
            }
            catch (Exception)
            {
                return "<id?>";
            }
        }

        private sealed class ExceptionRecord
        {
            public string UnitLabel;
            public string Stage;
            public string ExceptionType;
            public string TopFrames;
            public string FullText;
            public int Printed;
            public int Suppressed;
        }
    }
}
#endif
