#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using MiyakoCarryService.Client.Test.Config;
using MiyakoCarryService.Client.Test.Harness;
using MiyakoCarryService.Client.Test.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MiyakoCarryService.Client.Test.Report
{
    /// <summary>
    /// 阶段 5：把一次基准会话的结果落成 JSON，并顺带把查看器（`report.html` / `report-latest.html`）写到同一目录。
    ///
    /// 为什么要有 JSON：日志是一次性的，想回答"这次和上次比，哪个断言从绿变红""哪个决策分支不再被触发了"，
    /// 必须有结构化的、可跨次对比的产物。正文里的 `McsBenchmarkCheck.Evidence` 就是为它准备的。
    ///
    /// 落盘位置见 <see cref="McsBenchmarkConfig.ReportOutputDirectory"/>（可配置，默认在游戏目录侧）。
    /// </summary>
    internal static class McsBenchmarkReportWriter
    {
        /// <summary>把本次会话的结果写成 `run-*.json` + 查看器。任何失败只记日志，绝不打断收尾流程。</summary>
        public static void Write(IReadOnlyList<McsBenchmarkTestResult> results)
        {
            try
            {
                var directory = McsBenchmarkConfig.ReportOutputDirectory;
                Directory.CreateDirectory(directory);

                var utcNow = DateTime.UtcNow;
                var runId = $"{utcNow:yyyyMMdd-HHmmss}-{McsBenchmarkRaidDriver.BenchmarkLocationId}";
                var payload = BuildPayload(results, runId, utcNow);
                var json = payload.ToString(Formatting.Indented);

                var jsonPath = Path.Combine(directory, $"run-{runId}.json");
                File.WriteAllText(jsonPath, json, new UTF8Encoding(false));

                var viewerPath = Path.Combine(directory, "report.html");
                File.WriteAllText(viewerPath, McsBenchmarkReportTemplate.Html, new UTF8Encoding(false));

                var latestPath = Path.Combine(directory, "report-latest.html");
                File.WriteAllText(latestPath, McsBenchmarkReportTemplate.BuildLatest(json), new UTF8Encoding(false));

                McsBenchmarkLog.Info("报告已写出："
                                   + $"\n          JSON：{jsonPath}"
                                   + $"\n          查看器（拖入多份 JSON 可跨次对比）：{viewerPath}"
                                   + $"\n          本次内联版（双击即看）：{latestPath}");
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"写报告失败（不影响测试结论）：{exception}");
            }
        }

        private static JObject BuildPayload(IReadOnlyList<McsBenchmarkTestResult> results, string runId, DateTime utcNow)
        {
            var phases = new JObject
            {
                [nameof(EMcsBenchmarkPhase.FirstRound)] = BuildPhase(results, EMcsBenchmarkPhase.FirstRound),
                [nameof(EMcsBenchmarkPhase.Transfer)] = BuildPhase(results, EMcsBenchmarkPhase.Transfer),
            };

            return new JObject
            {
                ["runId"] = runId,
                ["utc"] = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["assemblyVersion"] = ResolveAssemblyVersion(),
                ["session"] = new JObject
                {
                    ["role"] = McsBenchmarkSession.LocalRole.ToString(),
                    ["botPlayerDistribution"] = McsBenchmarkSession.BotPlayerDistribution.ToString(),
                    ["localBotPlayerCount"] = McsBenchmarkSession.LocalBotPlayerCount,
                    ["remoteBotPlayerCount"] = McsBenchmarkSession.RemoteBotPlayerCount,
                    ["botPlayerLevel"] = McsBenchmarkConfig.BotPlayerLevel,
                    ["transferCount"] = McsBenchmarkConfig.TransferCount,
                },
                ["raid"] = new JObject
                {
                    ["location"] = McsBenchmarkRaidDriver.BenchmarkLocationId,
                },
                ["phases"] = phases,
                ["coverage"] = BuildCoverage(),
                ["actionTimeline"] = BuildTimeline(),
            };
        }

        /// <summary>
        /// 覆盖率账本（L3）。三层各给"分母 / 命中 / 从未触发"：
        ///   · `decision`（① 决策层）—— 分母是 <see cref="McsBenchmarkBranchManifest.DecisionReasons"/> 的全部 reason，
        ///     命中集是 `McsBenchmarkObservation.UsedReasons`；因为每条 `return` 现在都有唯一 reason，两者可直接对账；
        ///   · `action` / `endAction`（②③）—— 分母与命中都来自分支探针（transpiler 逐 `ret` 打点，
        ///     label 形如 `GoToPointLogic.Update#2`）。探针关闭时这两层为空；
        ///   · `entry` —— 每个方法开头的"进入"标记，**只看"有没有被调用"**，
        ///     用来把"方法没被调用"与"调用了但分支被绕过"分开（后者不会点亮任何分支）。
        /// 另附 `executedLogics`：由 ② 的命中反推出的 Logic 类型名。
        /// </summary>
        private static JObject BuildCoverage()
        {
            var usedReasons = new HashSet<string>(McsBenchmarkObservation.UsedReasons);
            var decisionUniverse = McsBenchmarkBranchManifest.DecisionReasons;

            var decisionHit = decisionUniverse
                .Where(usedReasons.Contains)
                .OrderBy(reason => reason, StringComparer.Ordinal)
                .ToArray();
            var decisionNever = decisionUniverse
                .Where(reason => !usedReasons.Contains(reason))
                .OrderBy(reason => reason, StringComparer.Ordinal)
                .ToArray();

            return new JObject
            {
                // 兼容旧字段：本次触发过哪些 reason（跨次 diff 仍在用）
                ["triggered"] = new JArray(McsBenchmarkObservation.UsedReasons.OrderBy(reason => reason, StringComparer.Ordinal)),

                // 分母指纹：生产源码一改，②③ 的 #N 序号会整体漂移 ⇒ 指纹变了就说明
                // "这一次的分母和上一次不是同一把尺子"，历史覆盖率不可直接比。
                ["manifestHash"] = McsBenchmarkBranchManifest.ComputeUniverseFingerprint(),
                ["branches"] = new JObject
                {
                    ["decision"] = new JObject
                    {
                        ["universe"] = decisionUniverse.Length,
                        ["hit"] = new JArray(decisionHit),
                        ["never"] = new JArray(decisionNever),
                    },
                    ["action"] = BuildProbeLayer(McsBenchmarkBranchProbe.LayerAction),
                    ["endAction"] = BuildProbeLayer(McsBenchmarkBranchProbe.LayerEndAction),
                    // 诊断层：每个靶子方法开头的"进入"标记 —— 用来区分"方法没被调用"与"调用了但分支被绕过"
                    ["entry"] = BuildProbeLayer(McsBenchmarkBranchProbe.LayerEntry),
                },
                // "返回的 action 真的被执行"：② 的某个 `Update` 分支被点亮 ⇒ 该 Logic 真跑了一帧。
                // 不再依赖单独的观测补丁（那版挂在 `CustomLogicWrapper.UpdateNodeByMain` 上，
                // 而本版 BigBrain 并没有 override 它，实测永远不触发）。
                ["executedLogics"] = new JArray(
                    McsBenchmarkBranchProbe.CollectHitTypeNames(McsBenchmarkBranchProbe.LayerAction)),
            };
        }

        /// <summary>② 或 ③ 一层的账：分母 = 命中 + 从未触发（探针登记的分支总数）。</summary>
        private static JObject BuildProbeLayer(string layer)
        {
            var hit = McsBenchmarkBranchProbe.CollectHitLabels(layer);
            var never = McsBenchmarkBranchProbe.CollectNeverHitLabels(layer);

            return new JObject
            {
                ["universe"] = hit.Count + never.Count,
                ["hit"] = new JArray(hit),
                ["never"] = new JArray(never),
            };
        }

        private static JArray BuildPhase(IReadOnlyList<McsBenchmarkTestResult> results, EMcsBenchmarkPhase phase)
        {
            var array = new JArray();
            foreach (var result in results.Where(result => result.Phase == phase))
            {
                var checks = new JArray();
                foreach (var check in result.Checks)
                {
                    var checkObject = new JObject
                    {
                        ["id"] = check.Id,
                        ["description"] = check.Description,
                        ["passed"] = check.Passed,
                        ["elapsedSeconds"] = Math.Round(check.ElapsedSeconds, 2),
                        ["evidence"] = check.Evidence,
                    };

                    // 分支覆盖类断言（L2）：把"期望集 / 未点亮"做成结构化字段，别只塞在 evidence 文本里，
                    // 否则 L3 收官没法按分支对账。非分支断言保持不写这两个键。
                    if (check.BranchExpected != null)
                    {
                        checkObject["branchExpected"] = new JArray(check.BranchExpected);
                        checkObject["branchMissing"] = new JArray(check.BranchMissing ?? System.Array.Empty<string>());
                    }

                    checks.Add(checkObject);
                }

                array.Add(new JObject
                {
                    ["testId"] = result.TestId,
                    ["title"] = result.Title,
                    // 第几次转移之后跑出来的（1 起；首轮为 0）。转移次数可配 1~5，
                    // 同一个测试项会有多轮同名结果 —— 查看器靠这一列区分。
                    ["round"] = result.TransferRound,
                    ["passed"] = result.Passed,
                    ["passedCount"] = result.PassedCount,
                    ["failedSummary"] = result.FailedSummary,
                    ["durationSeconds"] = Math.Round(result.DurationSeconds, 2),
                    ["startedAtSeconds"] = Math.Round(result.StartedAtSeconds, 2),
                    ["checks"] = checks,
                });
            }

            return array;
        }

        private static JArray BuildTimeline()
        {
            var array = new JArray();
            foreach (var record in McsBenchmarkObservation.ActionTimeline)
            {
                array.Add(new JObject
                {
                    ["t"] = Math.Round(McsBenchmarkObservation.RaidRelativeTime(record.Time), 2),
                    ["bot"] = record.BotPlayerId,
                    ["logic"] = record.LogicType,
                    ["reason"] = record.Reason,
                });
            }

            return array;
        }

        private static string ResolveAssemblyVersion()
        {
            try
            {
                return Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }
}
#endif
