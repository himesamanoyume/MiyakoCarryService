#if DEBUG
using System.Collections.Generic;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// L2：**逐分支场景**的断言助手。
    ///
    /// 把 L1 的"观测"变成"回归测试"：测试项事先声明"我应该点亮哪些分支"，
    /// 跑完由这里核对"本测试项期间"（基线由调度器在每项开跑前调 <see cref="BeginScenario"/> 打点）
    /// 到底点亮了哪些。
    ///
    /// ⚠️ **两套数据源，必须按 label 路由**（2026-10-08 踩坑）：
    ///   · **① 决策层** 的出口是 `Mcs:XXX` 这类 reason，走 `McsBenchmarkObservation`
    ///     （全集见 `McsBenchmarkBranchManifest.DecisionReasons`）；
    ///   · **②③ 动作/收尾层** 的出口是 `类型.方法#序号`，走 `McsBenchmarkBranchProbe`（transpiler 逐 `ret` 打点）。
    /// 两条链路**完全独立**。首版只查了探针，于是所有 `Mcs:` 开头的 label 都被误报成"未登记"——
    /// 表现为三个代理项的 `branch.proxy` 全红（证据里那句"⚠️ 未登记的 label：Mcs:GoToExcuteProxyAction"）。
    /// 本类负责把 label 路由到正确的源。
    ///
    /// 两种用法：
    ///   · <see cref="ExpectBranches"/> —— **硬断言**，期望集必须全部点亮，缺的列进 evidence 并判红；
    ///   · <see cref="ReportObserved"/> —— **只记录不判红**，把一批候选的"点亮/未触发"摊进报告当工单。
    ///
    /// label 名字写错时**不会**静默变成"未点亮"，而是进 `未知 label` 一栏并判红 ——
    /// 否则一个拼写错误会伪装成"分支永远没被触发"。
    /// </summary>
    internal static class McsBenchmarkBranchAssert
    {
        /// <summary>
        /// 一个"择一"分支组：组内**任一条**被点亮，这一组就算通过。
        ///
        /// 为什么需要它（L2 / Wave 2）：交战线这类区块的出口是**互斥择一**的 ——
        /// `Mcs:AttackMovingClose` / `Mcs:AttackMoving` / `Mcs:StandAndShoot` 三条里**必然只有一个**被选中，
        /// 选哪个取决于"有没有到达巡逻点""有没有待命意图"这些**逐帧变化的内部状态**。
        /// 把它们逐条硬断言 ⇒ 得到一张永远红的表；只断言其中一条 ⇒ 漏掉另外两条的回归。
        /// 正解 = 断言"**这一族至少命中一条**"，再用 <see cref="ReportObserved"/> 把族内细节摊开。
        /// </summary>
        internal sealed class McsBenchmarkBranchGroup
        {
            public McsBenchmarkBranchGroup(string name, string[] anyOf)
            {
                Name = name;
                AnyOf = anyOf ?? new string[0];
            }

            /// <summary>这一组的名字（写进 evidence，一眼看出是哪一组全灭）。</summary>
            public string Name { get; }

            /// <summary>组内任一条被点亮即算这一组通过。</summary>
            public string[] AnyOf { get; }
        }

        /// <summary>构造一个"择一"分支组。</summary>
        public static McsBenchmarkBranchGroup Group(string name, params string[] anyOf)
        {
            return new McsBenchmarkBranchGroup(name, anyOf);
        }

        /// <summary>
        /// 开一个**测试项**：**两个数据源 + 两个口径**都要打基线。由 `McsBenchmarkMgr` 在每个测试项开跑前调用。
        ///
        /// 漏掉任一边，那一层的期望集就会因为"整局累计"而假绿。
        /// </summary>
        public static void BeginTestItem()
        {
            McsBenchmarkObservation.BeginReasonTestItem();
            McsBenchmarkBranchProbe.BeginTestItem();
        }

        /// <summary>
        /// 开一个**子场景**：只收窄**场景级**基线（测试项级基线不动）。
        ///
        /// 一个测试项里若有多个子场景，各自都要在开头调一次 —— 否则前一个子场景的命中会把
        /// 后一个的"保底组"带绿（2026-10-08 实测踩到）。
        /// </summary>
        public static void BeginScenario()
        {
            McsBenchmarkObservation.BeginReasonScenario();
            McsBenchmarkBranchProbe.BeginScenario();
        }

        /// <summary>
        /// 分组硬断言：**每一组**都必须至少命中一条。
        ///
        /// 与 <see cref="ExpectBranches"/> 的区别只在判据语义：那个要求"期望集里每一条都命中"，
        /// 这个只要求"每组里至少一条命中"。前者适合**确定性出口**（例如"待命意图必须被接住"这种单条），
        /// 后者适合**互斥择一的出口族**（交战线绝大部分都是）。
        /// </summary>
        public static void ExpectGroups(
            McsBenchmarkContext context,
            string checkId,
            string description,
            McsBenchmarkBranchGroup[] groups,
            string[] notApplicableLabels = null)
        {
            var expected = new List<string>();
            var missing = new List<string>();
            var unknown = new List<string>();
            var passedGroups = new List<string>();
            var failedGroups = new List<string>();

            foreach (var group in groups)
            {
                expected.AddRange(group.AnyOf);

                foreach (var label in CollectUnknown(group.AnyOf))
                {
                    if (!unknown.Contains(label))
                    {
                        unknown.Add(label);
                    }
                }

                var hit = CollectHit(group.AnyOf);
                if (hit.Count > 0)
                {
                    passedGroups.Add($"{group.Name}·命中 {hit.Count}/{group.AnyOf.Length}[{string.Join(" ", hit)}]");
                    continue;
                }

                failedGroups.Add($"{group.Name}·{group.AnyOf.Length} 条全灭[{string.Join(" ", group.AnyOf)}]");
                missing.AddRange(group.AnyOf);
            }

            var evidence = $"通过 {passedGroups.Count}/{groups.Length} 组{DescribeLayers(expected.ToArray())}";
            if (passedGroups.Count > 0)
            {
                evidence += $"；已通过：{string.Join("；", passedGroups)}";
            }

            if (failedGroups.Count > 0)
            {
                evidence += $"；未通过：{string.Join("；", failedGroups)}";
            }

            if (unknown.Count > 0)
            {
                evidence += $"；⚠️ 未知 label（两个数据源都不认识，多半是名字写错）：{string.Join(", ", unknown)}";
            }

            evidence += DescribeNotApplicable(notApplicableLabels);

            context.Check(
                checkId,
                description,
                unknown.Count == 0 && failedGroups.Count == 0,
                evidence,
                expected.ToArray(),
                missing.ToArray());
        }

        /// <summary>硬断言：期望集里的分支必须在本测试项期间**全部**点亮。</summary>
        public static void ExpectBranches(
            McsBenchmarkContext context,
            string checkId,
            string description,
            string[] expectedLabels,
            string[] notApplicableLabels = null)
        {
            var unknown = CollectUnknown(expectedLabels);
            var missing = CollectMissing(expectedLabels);
            var hitCount = expectedLabels.Length - missing.Count;

            var evidence = $"{hitCount}/{expectedLabels.Length} 点亮{DescribeLayers(expectedLabels)}";
            if (missing.Count > 0)
            {
                evidence += $"；未点亮：{string.Join(", ", missing)}";
            }

            if (unknown.Count > 0)
            {
                evidence += $"；⚠️ 未知 label（两个数据源都不认识，多半是名字写错）：{string.Join(", ", unknown)}";
            }

            evidence += DescribeNotApplicable(notApplicableLabels);

            context.Check(
                checkId,
                description,
                unknown.Count == 0 && missing.Count == 0,
                evidence,
                expectedLabels,
                missing.ToArray());
        }

        /// <summary>
        /// 只记录、不判红：把候选分支里"本项点亮了哪些 / 没点亮哪些"摊进报告。
        /// 存在的意义是给"补空档"提供工单，所以**永远判绿**，不引入新的失败点。
        /// </summary>
        public static void ReportObserved(
            McsBenchmarkContext context,
            string checkId,
            string description,
            string[] candidates,
            string[] notApplicableLabels = null)
        {
            var unknown = CollectUnknown(candidates);

            // ⚠️ 账本口径 = **测试项级**（不是场景级）：它回答的是"这一项到底盖了多少"。
            // 用场景级的话，有多个子场景的测试项只会剩下最后一个子场景的视野
            //（2026-10-08 实测：真实并集 8 条，账本只报了 3 条）。
            var hit = CollectHit(candidates, sinceTestItem: true);
            var missing = CollectMissing(candidates, sinceTestItem: true);

            var evidence = $"（本**测试项**口径）点亮 {hit.Count} / 未触发 {missing.Count}（候选 {candidates.Length} 条）"
                           + DescribeLayers(candidates);
            if (hit.Count > 0)
            {
                evidence += $"；已点亮：{string.Join(", ", hit)}";
            }

            if (missing.Count > 0)
            {
                evidence += $"；未触发：{string.Join(", ", missing)}";
            }

            if (unknown.Count > 0)
            {
                evidence += $"；⚠️ 未知 label（两个数据源都不认识，多半是名字写错）：{string.Join(", ", unknown)}";
            }

            evidence += DescribeNotApplicable(notApplicableLabels);

            context.Check(
                checkId,
                description,
                true,
                evidence,
                candidates,
                missing.ToArray());
        }

        /// <summary>批量构造 label 数组的语法糖（`Seq("a", "b")` 比 `new[] { "a", "b" }` 短一点）。</summary>
        public static string[] Seq(params string[] labels)
        {
            return labels;
        }

        /// <summary>
        /// 把几组 label 拼成一组 —— region 账本的候选集经常要"代理层 + 通用层"这样合起来。
        /// 比 `a.Concat(b).ToArray()` 短，也不用为 Debug-only 的测试代码引入 Linq。
        /// </summary>
        public static string[] Merge(params string[][] groups)
        {
            var total = 0;
            if (groups != null)
            {
                foreach (var group in groups)
                {
                    if (group != null)
                    {
                        total += group.Length;
                    }
                }
            }

            var result = new string[total];
            var index = 0;
            if (groups != null)
            {
                foreach (var group in groups)
                {
                    if (group == null)
                    {
                        continue;
                    }

                    foreach (var label in group)
                    {
                        result[index] = label;
                        index++;
                    }
                }
            }

            return result;
        }

        // ============================================================================================
        // label → 数据源 的路由
        // ============================================================================================

        /// <summary>这条 label 是不是 ① 决策层的出口（`Mcs:` 系列）。</summary>
        private static bool IsDecisionLabel(string label)
        {
            return McsBenchmarkBranchManifest.Contains(label);
        }

        /// <summary>
        /// 窗口内是否点亮过（自动路由到 ① 或 ②③ 的源）。
        /// <paramref name="sinceTestItem"/> = true 用**测试项级**窗口，false 用**场景级**窗口。
        /// </summary>
        private static bool IsHitInWindow(string label, bool sinceTestItem)
        {
            if (label == null)
            {
                return false;
            }

            if (IsDecisionLabel(label))
            {
                return sinceTestItem
                    ? McsBenchmarkObservation.IsReasonSinceTestItemStart(label)
                    : McsBenchmarkObservation.IsReasonSinceScenarioStart(label);
            }

            return sinceTestItem
                ? McsBenchmarkBranchProbe.IsHitSinceTestItemStart(label)
                : McsBenchmarkBranchProbe.IsHitSinceScenarioStart(label);
        }

        /// <summary>两个数据源里任一个认识它，就不算"名字写错"。</summary>
        private static bool IsKnownLabel(string label)
        {
            return label != null
                   && (IsDecisionLabel(label) || McsBenchmarkBranchProbe.HasLabel(label));
        }

        private static List<string> CollectHit(string[] labels, bool sinceTestItem = false)
        {
            var result = new List<string>();
            if (labels == null)
            {
                return result;
            }

            foreach (var label in labels)
            {
                if (IsHitInWindow(label, sinceTestItem))
                {
                    result.Add(label);
                }
            }

            return result;
        }

        private static List<string> CollectMissing(string[] labels, bool sinceTestItem = false)
        {
            var result = new List<string>();
            if (labels == null)
            {
                return result;
            }

            foreach (var label in labels)
            {
                if (!IsHitInWindow(label, sinceTestItem))
                {
                    result.Add(label);
                }
            }

            return result;
        }

        private static List<string> CollectUnknown(string[] labels)
        {
            var result = new List<string>();
            if (labels == null)
            {
                return result;
            }

            foreach (var label in labels)
            {
                if (!IsKnownLabel(label))
                {
                    result.Add(label);
                }
            }

            return result;
        }

        /// <summary>候选/期望集里 ① 与 ②③ 各占多少条 —— 报告里一眼看出"缺的是哪一层"。</summary>
        private static string DescribeLayers(string[] labels)
        {
            if (labels == null || labels.Length == 0)
            {
                return string.Empty;
            }

            var decisionCount = 0;
            foreach (var label in labels)
            {
                if (IsDecisionLabel(label))
                {
                    decisionCount++;
                }
            }

            return $"（① 决策 {decisionCount} 条 / ②③ 分支 {labels.Length - decisionCount} 条）";
        }

        /// <summary>环境不可得的分支单列一栏 —— 必须能标注，否则 BTR / 炮击这类会把整张表拖红。</summary>
        private static string DescribeNotApplicable(string[] notApplicableLabels)
        {
            return notApplicableLabels == null || notApplicableLabels.Length == 0
                ? string.Empty
                : $"；不适用（环境不可得）：{string.Join(", ", notApplicableLabels)}";
        }
    }
}
#endif
