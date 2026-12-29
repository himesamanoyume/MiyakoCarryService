#if DEBUG
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 分支覆盖探针（L1 的"分支锚点"）。
    ///
    /// 背景：① 决策层（<c>McsBrainLayer.GetNextAction</c>）的每条 `return` 现在都有一条**唯一的 reason 串**，
    /// 靠现有 `McsBrainActionAnchorPatch` 的 Postfix 就能精确区分"走到了哪一条"，所以决策层**不需要**探针。
    /// 但 ② 动作层（每个 Logic 的 `Update` 里的 early return）与 ③ 收尾层
    ///（`McsBaseLayer` 的 `IsCurrentActionEnding` 与全部 `End*` 谓词）**没有任何字符串可对**，
    /// 只能靠 transpiler 在每条 `ret` 前插一次 <see cref="Hit"/> 来点亮。
    ///
    /// 用法：
    ///   · 安装期由 `McsBenchmarkBranchAnchorPatch` 的 transpiler 逐个调 <see cref="RegisterBranch"/>，
    ///     把"第几条 ret"登记成一条带 label 的分支（id 全局自增，顺序即安装顺序）；
    ///   · 运行期由注入的 <c>Hit(id)</c> 点亮；**只在基准会话内**记录（非会话期直接返回，零开销）。
    ///
    /// 为什么 id 不放方法内序号：报告要能一眼看出"哪个方法里的哪条出口从没被走到"，
    /// label 形如 `GoToPointLogic.Update#2` / `McsBaseLayer.EndGoToPoint#5`。
    /// 生产源码一改、序号会漂，所以报告里同时给 label 与命中集合，跨版本不可比要在报告里说明。
    /// </summary>
    internal static class McsBenchmarkBranchProbe
    {
        /// <summary>② 动作层（逻辑的 `Update`）。</summary>
        public const string LayerAction = "Action";

        /// <summary>③ 收尾层（`IsCurrentActionEnding` 与 `End*` 谓词）。</summary>
        public const string LayerEndAction = "EndAction";

        /// <summary>
        /// 进入层：每个靶子方法**开头**插一个探针，只回答"这个方法到底有没有被调用"。
        ///
        /// 为什么要有它（2026-10-08 加）：只登记逐 `ret` 的分支时，"0 命中"是歧义的 ——
        /// 既可能是"方法压根没被调用"，也可能是"调用了、但分支被绕过（编译器把多个 return 合并到
        /// 同一个收尾 `ret`，而那个 `ret` 是分支目标：标号没搬走的话，所有 `br` 都直接跳到 `ret`，
        /// 把紧挨着插进去的探针跳过去）"。有了它，下次一眼就能分辨这两种情形。
        /// </summary>
        public const string LayerEntry = "Entry";

        private static readonly Dictionary<int, string> _labels = new();
        private static readonly Dictionary<int, string> _layers = new();
        private static readonly HashSet<int> _hits = new();

        /// <summary>每条分支**最后一次**被执行的时间（`Time.time`）。判"本项期间有没有走到"靠它。</summary>
        private static readonly Dictionary<int, float> _lastHitTimeById = new();

        /// <summary>同一条 label 只会登记一次（transpiler 万一被跑两次也不会重复计数）。</summary>
        private static readonly Dictionary<string, int> _idByLabel = new();

        /// <summary>本会话点亮了哪些分支（跨战局保持，`BeginSession` 时清）。</summary>
        public static int HitCount => _hits.Count;

        /// <summary>
        /// **场景级**基线：本**子场景**开始的时间（`Time.time`）。
        ///
        /// 为什么要基线：`_hits` 是**整局累计**的（会话级），若不做基线，
        /// 前面跑过的东西会让后面的期望集凭空变绿（假绿）。
        ///
        /// ⚠️ **必须是"时间"而不是"当时已点亮的集合"**（2026-10-08 实测踩到）：集合差只能判
        /// "这条分支**有史以来第一次**被点亮"，于是一个会话里被多次执行的分支（例如
        /// `GoToExcuteProxyActionLogic.Update#…` 在三个代理测试项里各跑一次）从第二项起**永远是红**（假红）。
        /// 改成"最后一次命中时间 ≥ 本项开始时间"之后，重复走到也能正确计为本项命中。
        /// </summary>
        private static float _scenarioStartTime;

        /// <summary>
        /// **测试项级**基线：本**测试项**开始的时间（`Time.time`）。
        ///
        /// 与 <see cref="_scenarioStartTime"/> 是两个不同的口径，**两个都要有**（2026-10-08 实测踩到）：
        ///   · 硬断言（`ExpectGroups` / `ExpectBranches`）用**场景级** —— 一个测试项里可以有多个子场景，
        ///     各自的期望集必须只算自己那段窗口，否则前一个子场景的命中会把后一个的"保底组"带绿；
        ///   · 收尾账本（`ReportObserved`）用**测试项级** —— 它回答的是"这一项到底盖了多少"，
        ///     若也用场景级，账本就只剩最后一个子场景的视野（实测：真实并集 8 条，账本只报了 3 条）。
        /// </summary>
        private static float _testItemStartTime;

        /// <summary>本次安装登记到的分支总数（分母）。</summary>
        public static int UniverseCount => _labels.Count;

        /// <summary>登记一条分支，返回它的全局 id。同一个方法按 `ret` 出现顺序依次拿到递增的序号。</summary>
        public static int RegisterBranch(MethodBase method, string layer, int ordinal)
        {
            return Register(BuildLabel(method, ordinal), layer);
        }

        /// <summary>登记一个"方法进入"标记（每个靶子方法一条）。</summary>
        public static int RegisterEntry(MethodBase method)
        {
            var typeName = method.DeclaringType == null ? "<未知类型>" : method.DeclaringType.Name;
            return Register($"{typeName}.{method.Name}#entry", LayerEntry);
        }

        /// <summary>
        /// 登记"直接落到收尾 `ret`"的那条出口 —— 也就是源码里最后一个 `return` / 方法末尾自然结束。
        ///
        /// 为什么单独起一个名字而不是接着编号：编译器会把大部分 `return` 编译成**跳向收尾 `ret` 的分支**
        ///（那些按 IL 顺序拿 `#0 / #1 / …`），剩下这一条是"落下来"的。给它 `#fallthrough` 这个名字，
        /// 报告里若它未被点亮，一眼就知道是"这个方法没有走直接落下的路径"，而不是漏测。
        /// </summary>
        public static int RegisterFallThrough(MethodBase method, string layer)
        {
            var typeName = method.DeclaringType == null ? "<未知类型>" : method.DeclaringType.Name;
            return Register($"{typeName}.{method.Name}#fallthrough", layer);
        }

        /// <summary>按 label 登记（同 label 只登记一次 —— transpiler 万一被跑两遍也不会重复计数）。</summary>
        private static int Register(string label, string layer)
        {
            if (_idByLabel.TryGetValue(label, out var existing))
            {
                return existing;
            }

            var id = _labels.Count;
            _labels[id] = label;
            _layers[id] = layer;
            _idByLabel[label] = id;
            return id;
        }

        /// <summary>注入到目标方法里的探针。**非基准会话期直接返回**（常态零开销）。</summary>
        public static void Hit(int id)
        {
            if (!McsBenchmarkRunState.IsSessionActive)
            {
                return;
            }

            _hits.Add(id);
            _lastHitTimeById[id] = Time.time;
        }

        /// <summary>开一次基准会话：清空命中集合（登记表跨会话保留 —— 它是"分母"，来自安装期）。</summary>
        public static void BeginSession()
        {
            _hits.Clear();
            _lastHitTimeById.Clear();
            _scenarioStartTime = 0f;
            _testItemStartTime = 0f;
        }

        /// <summary>
        /// 开一个**测试项**：只由 `McsBenchmarkMgr.RunTestCoroutine` 在每个测试项开跑前调用。
        ///
        /// 同时把**场景级**基线也一起打点 —— 这样"没有子场景的测试项"（绝大多数）行为与以前完全一致，
        /// 而"有子场景的测试项"只要在子场景开头再调一次 <see cref="BeginScenario"/> 就能收窄窗口。
        /// </summary>
        public static void BeginTestItem()
        {
            _testItemStartTime = Time.time;
            _scenarioStartTime = _testItemStartTime;
        }

        /// <summary>开一个**子场景**：把场景级基线收窄到此刻（测试项级基线不动）。</summary>
        public static void BeginScenario()
        {
            _scenarioStartTime = Time.time;
        }

        /// <summary>这条 label 是否登记在案（测试项把 label 写错时用它报警，否则会永远"未点亮"）。</summary>
        public static bool HasLabel(string label)
        {
            return label != null && _idByLabel.ContainsKey(label);
        }

        /// <summary>本场景（自 <see cref="BeginScenario"/> 起）是否**执行过**这条 label。</summary>
        public static bool IsHitSinceScenarioStart(string label)
        {
            return IsHitSince(label, _scenarioStartTime);
        }

        /// <summary>本**测试项**（自 <see cref="BeginTestItem"/> 起）是否**执行过**这条 label。</summary>
        public static bool IsHitSinceTestItemStart(string label)
        {
            return IsHitSince(label, _testItemStartTime);
        }

        private static bool IsHitSince(string label, float sinceTime)
        {
            return label != null
                   && _idByLabel.TryGetValue(label, out var id)
                   && _lastHitTimeById.TryGetValue(id, out var lastHitTime)
                   && lastHitTime >= sinceTime;
        }

        /// <summary>本场景点亮的（按给定顺序）。</summary>
        public static List<string> CollectHitSinceScenarioStart(IReadOnlyList<string> labels)
        {
            var result = new List<string>();
            if (labels == null)
            {
                return result;
            }

            foreach (var label in labels)
            {
                if (IsHitSinceScenarioStart(label))
                {
                    result.Add(label);
                }
            }

            return result;
        }

        /// <summary>本场景**未**点亮的（按给定顺序）。</summary>
        public static List<string> CollectMissingSinceScenarioStart(IReadOnlyList<string> labels)
        {
            var result = new List<string>();
            if (labels == null)
            {
                return result;
            }

            foreach (var label in labels)
            {
                if (!IsHitSinceScenarioStart(label))
                {
                    result.Add(label);
                }
            }

            return result;
        }

        /// <summary>给出的 label 里，有哪些**根本没登记过**（多半是测试项写错了名字）。</summary>
        public static List<string> CollectUnknownLabels(IReadOnlyList<string> labels)
        {
            var result = new List<string>();
            if (labels == null)
            {
                return result;
            }

            foreach (var label in labels)
            {
                if (!HasLabel(label))
                {
                    result.Add(label);
                }
            }

            return result;
        }

        /// <summary>本次会话**点亮**的分支 label（按名字排序）。</summary>
        public static List<string> CollectHitLabels(string layer)
        {
            var result = new List<string>();
            foreach (var id in _hits)
            {
                if (_layers.TryGetValue(id, out var idLayer) && idLayer == layer)
                {
                    result.Add(_labels[id]);
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        /// <summary>
        /// 命中的分支所属的**类型名**（去重、排序）。用它回答"哪些 Logic 真的被执行过" ——
        /// ② 的某个 `Update` 分支被点亮，就等价于"这个 action 真的跑了一帧"，
        /// 不需要再挂一个观测补丁（原先那版挂错了目标方法，见 2026-10-08 的 HarmonyX 警告）。
        /// </summary>
        public static List<string> CollectHitTypeNames(string layer)
        {
            var typeNames = new HashSet<string>();
            foreach (var id in _hits)
            {
                if (!_layers.TryGetValue(id, out var idLayer) || idLayer != layer)
                {
                    continue;
                }

                var label = _labels[id];
                var separatorIndex = label.IndexOf('.');
                if (separatorIndex > 0)
                {
                    typeNames.Add(label.Substring(0, separatorIndex));
                }
            }

            var result = new List<string>(typeNames);
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        /// <summary>本次安装登记、但**从未被点亮**的分支 label（按名字排序）。</summary>
        public static List<string> CollectNeverHitLabels(string layer)
        {
            var result = new List<string>();
            foreach (var pair in _labels)
            {
                if (_layers.TryGetValue(pair.Key, out var idLayer) && idLayer == layer && !_hits.Contains(pair.Key))
                {
                    result.Add(pair.Value);
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        /// <summary>按层统计登记到的分支数（用于安装完成时的日志）。</summary>
        public static int CountLabels(string layer)
        {
            var count = 0;
            foreach (var idLayer in _layers.Values)
            {
                if (idLayer == layer)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>安装/重载时整体清空（登记表 + 命中集）。</summary>
        public static void ResetAll()
        {
            _labels.Clear();
            _layers.Clear();
            _hits.Clear();
            _lastHitTimeById.Clear();
            _idByLabel.Clear();
            _scenarioStartTime = 0f;
            _testItemStartTime = 0f;
        }

        /// <summary>
        /// 本次安装登记到的**全部** label（按名字排序）。
        ///
        /// 用途：给报告算"分母指纹"。生产源码一改，②③ 的 `#N` 序号会漂，
        /// 没有指纹就没法判断"上一次的覆盖率数字跟这次能不能比"。
        /// </summary>
        public static List<string> CollectAllLabels()
        {
            var labels = new List<string>(_labels.Values);
            labels.Sort(StringComparer.Ordinal);
            return labels;
        }

        private static string BuildLabel(MethodBase method, int ordinal)
        {
            var typeName = method.DeclaringType == null ? "<未知类型>" : method.DeclaringType.Name;
            return $"{typeName}.{method.Name}#{ordinal}";
        }
    }
}
#endif
