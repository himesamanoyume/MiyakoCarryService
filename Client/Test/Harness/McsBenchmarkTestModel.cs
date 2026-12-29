#if DEBUG
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MiyakoCarryService.Client.Test.Model;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>一条断言的观测结果。`Evidence` 用来记录"当时到底是什么情况"，不通过时靠它定位。</summary>
    internal sealed class McsBenchmarkCheck
    {
        public string Id;
        public string Description;
        public bool Passed;
        public string Evidence;

        /// <summary>这条断言是在会话开始后第几秒下的（-1 表示当时还没有会话时钟）。</summary>
        public float ElapsedSeconds = -1f;

        /// <summary>分支覆盖类断言：本条声明的**期望分支集**（非分支断言时为 null）。</summary>
        public string[] BranchExpected;

        /// <summary>分支覆盖类断言：本条里**未**点亮的那些分支（非分支断言时为 null）。</summary>
        public string[] BranchMissing;
    }

    /// <summary>一个测试项在某一个相位下的完整结果。</summary>
    internal sealed class McsBenchmarkTestResult
    {
        public string TestId;
        public string Title;
        public EMcsBenchmarkPhase Phase;
        public float DurationSeconds;
        public readonly List<McsBenchmarkCheck> Checks = new();

        /// <summary>测试项开始执行时的会话时间（秒）；用于报告里按时间排序。</summary>
        public float StartedAtSeconds = -1f;

        /// <summary>
        /// 这是"第几次转移之后"跑出来的结果（1 起）；首轮相位为 0。
        /// 转移次数可以配 1~5，同一个测试项会在多轮各出一条结果 —— 没有这个字段就分不清是哪一轮。
        /// </summary>
        public int TransferRound;

        public bool Passed => Checks.Count > 0 && Checks.All(check => check.Passed);

        public int PassedCount => Checks.Count(check => check.Passed);

        /// <summary>不通过的断言，按 id 列出；全通过时为空串。</summary>
        public string FailedSummary => string.Join(", ", Checks.Where(check => !check.Passed).Select(check => check.Id));
    }

    /// <summary>
    /// 一个基准测试项。
    ///
    /// 编写方式（计划里的 D6）：测试项只负责"写步骤 + 下断言"，
    /// 环境（假老板 / 护航 / 等级）由 harness 按配置统一搭好，测试项里不再重复搭环境的代码。
    /// </summary>
    internal abstract class McsBenchmarkTestBase
    {
        /// <summary>稳定标识，写进报告、也是跨次对比的键。形如 `Setup.FollowsLeadPlayer`。</summary>
        public abstract string Id { get; }
        internal bool IsLiveCombat => Id == "Combat.LiveDamage";

        /// <summary>配置管理器里显示的名字。</summary>
        public abstract string Title { get; }

        /// <summary>说明（配置管理器里作为描述显示）。</summary>
        public virtual string Description => string.Empty;

        /// <summary>「首轮测试」勾选状态。</summary>
        public bool EnabledFirstRound { get; set; }

        /// <summary>「转移测试」勾选状态。</summary>
        public bool EnabledTransfer { get; set; }

        /// <summary>本测试项在给定相位下是否需要执行。</summary>
        public bool IsEnabledIn(EMcsBenchmarkPhase phase)
        {
            if (IsLiveCombat) return EnabledFirstRound && phase == EMcsBenchmarkPhase.FirstRound;
            if (McsBenchmarkTestRegistry.LiveCombatSelected) return false;
            var map = McsBenchmarkRaidDriver.BenchmarkLocationId;
            if (Id == "Nav.SpawnPassage" && map is not ("factory4_day" or "factory4_night" or "TarkovStreets")) return false;
            if (map != "RezervBase" && (Id is not ("Nav.SpawnPassage" or "Nav.VaultClearance" or "Nav.MapRoutes")
                || phase == EMcsBenchmarkPhase.Transfer)) return false;
            if ((phase & EMcsBenchmarkPhase.Transfer) != 0)
            {
                return EnabledTransfer;
            }

            return EnabledFirstRound;
        }

        /// <summary>步骤 + 断言。用协程写，手感与直接写顺序代码一样。</summary>
        public abstract IEnumerator Execute(McsBenchmarkContext context);

        /// <summary>
        /// 多轮测试项在**每一小轮结束时**弹一条右下角提示（用户 2026-10-07 要求）。
        ///
        /// 为什么粒度定在"轮"而不是"每条断言"：像战利品这种项一轮就要十几秒、十几件物品，
        /// 只在整项收尾弹一次的话，中途每一轮的结果都只能事后翻报告；而按断言弹又会把提示刷屏。
        /// 所以一轮一条，内容只放那一轮的**关键结论**（品类 / 载体 / 命中与否）。
        /// </summary>
        protected void NotifyRoundFinished(int roundIndex, int roundCount, string summary)
        {
            McsBenchmarkNotify.Info($"{Id} 第 {roundIndex + 1}/{roundCount} 轮：{summary}");
        }

        /// <summary>配置管理器里那一行的描述文本。</summary>
        public string ConfigDescription => string.IsNullOrEmpty(Description)
            ? $"[{Id}]"
            : $"[{Id}] {Description}";
    }
}
#endif
