#if DEBUG
using System.Collections;
using System.Collections.Generic;
using MiyakoCarryService.Client.Test.Anchors;
using MiyakoCarryService.Client.Test.Config;
using MiyakoCarryService.Client.Test.Harness.Patches;
using MiyakoCarryService.Client.Test.Report;
using MiyakoCarryService.Client.Test.Model;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试调度器：相位状态机 + 跑全套 / 跑单项。
    /// 挂在 GameLoop 的 GameObject 上（与 Mcs 的管理器同一宿主）。
    /// </summary>
    internal sealed class McsBenchmarkMgr : MonoBehaviour
    {
        public static McsBenchmarkMgr Instance { get; private set; }

        /// <summary>
        /// 当前是否处在基准战局里（假老板与测试护航已就绪）。
        /// **读的是跨战局的静态会话状态** —— 过境会把战局整个换掉，
        /// 只有这样才能保证"过境后那一局"开局时 `SuppressProductionBotPlayerSpawn` /
        /// `McsBenchmarkTransitPatch` 这些接缝就已经在生效。
        /// </summary>
        public bool IsBenchmarkRaid => McsBenchmarkRunState.IsSessionActive;

        /// <summary>当前相位：首轮（转移前）/ 转移后。</summary>
        public EMcsBenchmarkPhase CurrentPhase { get; private set; } = EMcsBenchmarkPhase.FirstRound;

        /// <summary>当前是否空闲（既不在基准战局里、也没有测试在跑）。</summary>
        public bool IsIdle { get; private set; } = true;

        /// <summary>当前是否有测试项正在执行。</summary>
        public bool IsRunningTest { get; private set; }

        /// <summary>
        /// 本次会话累计的测试结果（阶段 5 的 JSON 报告会消费它）。
        /// **跨战局累积**：过境前后两个相位的结果最后写进同一份报告。
        /// </summary>
        public List<McsBenchmarkTestResult> Results => McsBenchmarkRunState.Results;

        /// <summary>过境后那一局的接续是否已经启动（防止每帧重复起协程）。</summary>
        private bool _continuationStarted;
        private bool _manualRaidReady;
        internal bool CanSelectLiveCombat => IsIdle || _manualRaidReady && !IsRunningTest && Tools.IsHost
            && McsBenchmarkSession.LocalRole != EMcsBenchmarkRole.Client && McsBenchmarkRaidDriver.IsRaidReady();

        /// <summary>发起过境时所在的那个 GameWorld —— 用它区分"还是这一局"与"已经换到下一局"。</summary>
        private EFT.GameWorld _transitSourceGameWorld;

        /// <summary>下一次检查能否接续的时间（限制成每秒一次，别每帧都去探战局就绪）。</summary>
        private float _nextContinuationCheckTime;

        /// <summary>开始等"转移后的那一局"的时刻（0 = 还没开始等）。用于给接续设总超时。</summary>
        private float _awaitingTransferSince;

        /// <summary>
        /// 发起转移后，等"转移后的那一局"接上来的最长时间（秒）。
        ///
        /// 为什么要它：转移一旦"发起了但没生效"（目的地解析不到、战局停在主界面、加载失败…），
        /// 会话就会**悬在半空** —— `Update` 每秒探一次、永远探不到新战局，
        /// 玩家只能自己干预，而这一轮的结果一份都落不下来（实测 2026-10-05 就是这样）。
        /// 超时后按"转移失败"收尾：写报告 + 自动撤离，绝不留悬空会话。
        /// </summary>
        private const float TransferContinuationTimeoutSeconds = 150f;

        public static void Enable()
        {
            if (GameLoop.Instance.GetComponent<McsBenchmarkMgr>() != null)
            {
                return;
            }

            // 旧程序集留下的那个同名组件由 `McsBenchmarkReloadCleaner.DestroyStaleManagers()` 负责销毁 ——
            // 泛型 `GetComponent<McsBenchmarkMgr>()` 看不见它（重载后是**另一个类型**），
            // 所以这里的判据只能管本程序集的这一个，不能指望它顺手去重。
            GameLoop.Instance.gameObject.AddComponent<McsBenchmarkMgr>();
        }

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                McsBenchmarkEnvironment.EndLiveCombat();
                Instance = null;
            }
        }

        /// <summary>
        /// 过境后的接续入口。
        ///
        /// 为什么要在 Update 里轮询而不是靠协程：过境会把当前战局整个结束掉，
        /// 那一刻起 `GameWorld` 与战局内的对象全部作废，而"下一局什么时候加载完"只有在它加载完之后才知道。
        /// 判据有两条，缺一不可：
        ///   · 出现了**另一个** `GameWorld`（不是发起过境那一局的那个）—— 否则会误判成"还在这一局"，
        ///     在旧战局里重复生成一批单位；
        ///   · 战局已经 `IsRaidReady()`（HUD / 主玩家 / `Status=Started` 都就绪）——
        ///     否则会在半加载状态里生成单位（这正是当初 Fika `OnVaulting` NRE 的成因）。
        /// </summary>
        /// <summary>
        /// 每帧把**假老板**钉成"站立 + 满速"。
        ///
        /// 为什么必须做（一劳永逸地解决"护航被老板降速 / 蹲着走"）：
        /// 护航的速度与姿势是**镜像老板**的，生产里有三处一模一样的写法 ——
        ///   · `GoToPointLogic.cs:40 / :44`
        ///   · `GoToExcuteProxyActionLogic.cs:51 / :57`
        ///   · `EscortToPointByWayLogic.cs:40 / :46`
        /// 都是 `UpdateToGo(false, leaderMovementContext.CharacterMovementSpeed, leaderMovementContext.PoseLevel)`，
        /// 判据是 `PoseLevel &lt; 1f || (PoseLevel == 1f &amp;&amp; 相对速度 &lt; 1f)` ——
        /// **老板只要不是"站姿 + 满速"，护航就被塞进老板的绝对速度与姿势**（`PoseLevel &lt; 1` 甚至走 0 速那支）。
        ///
        /// 基准里"老板"是**站着不动的假 AI**，它的 `MovementContext` 会被 EFT 的物理 / 限速器拖成 0 速
        /// 或残留的蹲姿，于是护航在跟随 / 翻窗 / 走到位 / 代理 / 战利品里到处被降速
        ///（之前只修了"跟随"那一个测试的驱动方式，其余照旧 —— 用户指出"非常多情况下都在降速走"）。
        ///
        /// 放在 `LateUpdate`：每帧最后把值钉住，下一帧大脑读到的就是我们的值。
        /// 生产代码零改动 —— 这只是"基准里把老板定义成标准行走姿态"的环境设定。
        /// </summary>
        private void LateUpdate()
        {
            if (!McsBenchmarkRunState.IsSessionActive)
            {
                return;
            }

            var movementContext = McsBenchmarkEnvironment.ResolveLeadPlayer()?.MovementContext;
            if (movementContext == null)
            {
                return;
            }

            movementContext.CharacterMovementSpeed = movementContext.MaxSpeed;
            movementContext.SetPoseLevel(1f, true);
            movementContext.SmoothedPoseLevel = 1f;
        }

        private void Update()
        {
            if (McsBenchmarkEnvironment.LiveCombatExpired) McsBenchmarkEnvironment.EndLiveCombat();
            // 分支探针分批安装（L1b）：与"过境接续"无关，必须放在下面那个 early-return **之前**，
            // 否则没在等转移时这一批永远推不动。
            if (McsBenchmarkBranchAnchorPatch.IsInstalling)
            {
                McsBenchmarkBranchAnchorPatch.InstallNextBatch(McsBenchmarkConfig.BranchInstallBatchSize);
            }

            if (!McsBenchmarkRunState.IsAwaitingTransferRaid)
            {
                _awaitingTransferSince = 0f;
                return;
            }

            if (_continuationStarted || Time.realtimeSinceStartup < _nextContinuationCheckTime)
            {
                return;
            }

            _nextContinuationCheckTime = Time.realtimeSinceStartup + 1f;

            if (_awaitingTransferSince <= 0f)
            {
                _awaitingTransferSince = Time.realtimeSinceStartup;
            }

            var gameWorld = Comfort.Common.Singleton<EFT.GameWorld>.Instance;

            // 兜底总超时：无论卡在哪一步（战局没结束 / 结束了但没有新战局 / 新战局迟迟不就绪），
            // 只要"转移后的那一局"接不上来，就判转移失败、收尾写报告 —— 不能把会话悬在半空。
            if (Time.realtimeSinceStartup - _awaitingTransferSince > TransferContinuationTimeoutSeconds)
            {
                McsBenchmarkLog.Error($"等待「转移后的那一局」超时（{TransferContinuationTimeoutSeconds:F0}s）："
                                    + $"当前 GameWorld={(gameWorld == null ? "<null>" : gameWorld.LocationId)}，"
                                    + "判定转移未生效 —— 自动收尾并写出本轮报告");

                McsBenchmarkRunState.IsAwaitingTransferRaid = false;
                _awaitingTransferSince = 0f;

                // 还在战局里才需要撤离；已经回到主界面（gameWorld 为空）就直接收尾
                if (McsBenchmarkRaidDriver.IsRaidReady())
                {
                    StartCoroutine(ExfilCoroutine());
                }
                else
                {
                    FinishRun();
                }

                return;
            }

            if (gameWorld == null || gameWorld == _transitSourceGameWorld)
            {
                return;
            }

            if (!McsBenchmarkRaidDriver.IsRaidReady())
            {
                return;
            }

            _continuationStarted = true;
            _awaitingTransferSince = 0f;
            StartCoroutine(ContinueAfterTransitCoroutine());
        }

        /// <summary>跑全套：强制进图 → 首轮测试 →（原地过境 → 转移测试）→ 撤离 → 报告。**主机 / 单机专用**。</summary>
        public void RunAll()
        {
            if (!IsIdle)
            {
                McsBenchmarkLog.Warning("已有测试在跑，忽略本次请求");
                return;
            }

            _continuationStarted = false;
            _transitSourceGameWorld = null;
            McsBenchmarkRunState.IsAwaitingTransferRaid = false;

            StartCoroutine(RunAllCoroutine());
        }

        /// <summary>
        /// 副机接入：**不**强制进图，直接在当前战局里起基准会话。
        ///
        /// 联机测试里副机的战局是由主机开的、副机用 Fika 自己的界面加入进来的，
        /// 所以副机不能走 `RunAll`（那会把战局整个重建）。它要做的只是：
        /// 校验自己确实是已加入的副机 → 等战局完整加载 → 冻结计时器 → 标记基准会话。
        /// </summary>
        public void AttachToCurrentRaid()
        {
            if (!IsIdle)
            {
                McsBenchmarkLog.Warning("已有测试在跑，忽略本次接入请求");
                return;
            }

            StartCoroutine(AttachCoroutine());
        }

        private IEnumerator AttachCoroutine()
        {
            McsBenchmarkLog.Info($"===== 副机接入当前战局：{McsBenchmarkSession.Describe()} =====");

            if (McsBenchmarkSession.LocalRole != EMcsBenchmarkRole.Client)
            {
                McsBenchmarkLog.Error("本机不是副机角色（请把「联机角色」设为副机），放弃接入");
                yield break;
            }

            if (!FikaBenchmarkAdapter.IsJoinedAsClient())
            {
                McsBenchmarkLog.Error("本机还不是已加入状态的 Fika 副机，请先用 Fika 的界面加入主机的战局");
                yield break;
            }

            if (!McsBenchmarkRaidDriver.IsRaidReady())
            {
                McsBenchmarkLog.Info("战局尚未完整加载，等待中…");
                yield return McsBenchmarkRaidDriver.WaitForBenchmarkRaidStarted();
            }

            if (!McsBenchmarkRaidDriver.IsRaidReady())
            {
                McsBenchmarkLog.Error("战局未完整加载，放弃接入");
                yield break;
            }

            BeginSession(EMcsBenchmarkPhase.FirstRound);

            yield return MovePlayerToTestOriginCoroutine();

            // 按配置生成本机这一侧的测试单位（假老板 + 1~4 名护航）
            McsBenchmarkLog.Info($"副机已接入基准会话；本机这一侧将生成 {McsBenchmarkSession.LocalBotPlayerCount} 名护航。"
                              + "结束用「立即撤离」或「停止并重置」。");
            yield return SpawnTestUnitsCoroutine();

            // 与主机侧一致：生成完等战局静下来，之后再点「直接测试」才测得到稳定状态
            yield return WaitSeconds(McsBenchmarkConfig.PreTestWaitSeconds, "开测前等待");

            // 副机接入后**不**自动撤离：留在战局里等你用「直接测试」跑单项，或手动收尾
        }

        /// <summary>生成本机这一侧的测试单位（假老板 + 护航）。失败只记日志，不中断会话。</summary>
        private IEnumerator SpawnTestUnitsCoroutine()
        {
            var spawnTask = McsBenchmarkEnvironment.SpawnTestUnitsAsync();
            while (!spawnTask.IsCompleted)
            {
                yield return null;
            }

            if (spawnTask.IsFaulted)
            {
                McsBenchmarkLog.Error($"生成测试单位时抛异常：{spawnTask.Exception}");
                yield break;
            }

            if (!spawnTask.Result)
            {
                McsBenchmarkLog.Error("测试单位生成失败（详见上面的日志）");
            }

            // 生成完先确认它们真的被激活了：没走到 BotOwner 的 Active 状态就不会被 tick，
            // 后面的测试项只会在一堆"完全不动"的单位上跑出一个假结果
            yield return McsBenchmarkBotProbe.WaitForActivationCoroutine();

            // 激活后跟一段移动观测：蹲姿慢走这类移动问题要靠 Pose/Speed 的实测数值定位
            //（护航的姿势与速度是镜像老板的，先看老板的 TargetPose 与 PoseLevel 是否一致）
            // 非阻塞起观测：**必须覆盖测试项执行期间**。
            // 上一版把观测串行放在测试之前（20 次 × 2.5s ≈ 50s），结果全部落在"老板待命"阶段，
            // 一次都没采到"行走中"的姿态 —— 蹲姿问题因此一直没被抓到。
            StartCoroutine(McsBenchmarkBotProbe.MovementWatchCoroutine(120, 2.5f));
        }

        /// <summary>停止正在跑的基准测试并重置状态（解冻计时器、清空观测数据）。</summary>
        public void ResetState()
        {
            StopAllCoroutines();
            McsBenchmarkEnvironment.EndLiveCombat();
            IsRunningTest = false;

            // 收尾前先把"过境接续"这件事掐掉：否则下一局一加载完就会自动接着跑转移相位
            _continuationStarted = false;
            _transitSourceGameWorld = null;
            _awaitingTransferSince = 0f;
            McsBenchmarkRunState.IsAwaitingTransferRaid = false;

            // 「停止并重置」是明确的用户收尾：解除"自动回主菜单"的武装，
            // 否则之后某一次普通撤离的结算界面还会被我们代点一次
            McsBenchmarkRunState.DisarmAutoReturnToMainMenu();

            FinishRun();
            McsBenchmarkObservation.Reset();
            McsBenchmarkDiagnostics.EndCapture();
            McsBenchmarkFirstChanceObserver.Detach();

            McsBenchmarkLog.Info("状态已重置");
        }

        /// <summary>
        /// 进入基准会话：起日志时钟、冻结计时器、置标记位、开始记录观测。
        ///
        /// <paramref name="phase"/> 为 <see cref="EMcsBenchmarkPhase.FirstRound"/> 时视为**全新会话**
        ///（清空上一轮的累计结果与过境标记）；为 <see cref="EMcsBenchmarkPhase.Transfer"/> 时
        /// 是过境接续，**保留首轮的结果**，只把会话重新置为活跃。
        /// </summary>
        private void BeginSession(EMcsBenchmarkPhase phase)
        {
            _manualRaidReady = false;
            McsBenchmarkObservation.Reset();
            McsBenchmarkVaultProbe.Reset();

            // 分支探针（L1）的命中集按会话清空；登记表（分母）来自安装期，跨会话保留
            McsBenchmarkBranchProbe.BeginSession();

            if (phase == EMcsBenchmarkPhase.FirstRound)
            {
                McsBenchmarkRaidDriver.BenchmarkLocationId = McsBenchmarkRaidDriver.IsRaidReady()
                    ? Comfort.Common.Singleton<EFT.GameWorld>.Instance.MainPlayer.Location : McsBenchmarkConfig.LocationId;
                McsBenchmarkRunState.BeginFreshSession();
            }
            else
            {
                McsBenchmarkRunState.IsSessionActive = true;
            }

            // AI 链路诊断：开始采集 + 订阅 FirstChance 异常观察器（只在采集窗口内生效）
            McsBenchmarkDiagnostics.BeginCapture();
            McsBenchmarkFirstChanceObserver.Attach();
            RaidTimerFreezePatch.Freeze();
            IsIdle = false;
            CurrentPhase = phase;

            // 日志时钟从这一刻起算，之后每条基准日志都带 `[+X.XXs]` 前缀
            McsBenchmarkLog.BeginSession(Time.time);
            McsBenchmarkLog.Info($"===== 基准会话开始（{phase}） =====");
        }

        /// <summary>
        /// 等待若干秒（配置项可调）。0 或负数直接跳过。
        /// 「开测前等待」让战局彻底静下来（护航层注入、NavMesh、联机部署都在收尾），
        /// 「收尾前等待」避免在异步收尾还没跑完时就拆战局 —— 之前 Fika 的 OnVaulting NRE 就是这么来的。
        /// </summary>
        private IEnumerator WaitSeconds(int seconds, string reason)
        {
            if (seconds <= 0)
            {
                yield break;
            }

            McsBenchmarkLog.Info($"{reason}：等待 {seconds}s");
            yield return new WaitForSeconds(seconds);
        }

        private IEnumerator RunAllCoroutine()
        {
            BeginSession(EMcsBenchmarkPhase.FirstRound);

            McsBenchmarkLog.Info($"{McsBenchmarkSession.Describe()}");

            var raidSettings = McsBenchmarkRaidDriver.BuildBenchmarkRaidSettings();
            if (raidSettings == null)
            {
                FinishRun();
                yield break;
            }

            // 让外部联机子系统（Fika）先备好状态，否则它的 LocalGameMatching 补丁会走客户端分支并抛 NRE
            var prepareTask = McsBenchmarkRaidDriver.PrepareMultiplayerAsync(raidSettings);
            while (!prepareTask.IsCompleted)
            {
                yield return null;
            }

            if (prepareTask.IsFaulted || !prepareTask.Result)
            {
                FinishRun();
                yield break;
            }

            // 进图前最后一刻再确认一次，避免联机子系统"看起来准备好了、实际没生效"
            if (!McsBenchmarkRaidDriver.IsMultiplayerReady())
            {
                FinishRun();
                yield break;
            }

            _ = McsBenchmarkRaidDriver.EnterBenchmarkRaidAsync(raidSettings);
            yield return McsBenchmarkRaidDriver.WaitForBenchmarkRaidStarted();

            if (!McsBenchmarkRaidDriver.IsRaidReady())
            {
                McsBenchmarkLog.Error("基准战局未就绪，中止本次基准测试");
                FinishRun();
                yield break;
            }

            McsBenchmarkObservation.BeginRaid(Time.time);

            // 先把真玩家送到开阔的「测试起点」，再搭环境：护航与假老板是围绕玩家生成的，
            // 出生点太窄会让它们挤成一团，后面的跑动类测试全部失真。
            yield return MovePlayerToTestOriginCoroutine();

            // 阶段 3：按配置生成本机这一侧的测试单位（假老板 + 1~4 名护航）
            yield return SpawnTestUnitsCoroutine();

            // 开测前等待：让战局与护航彻底静下来再开测。
            // 战局刚 Started 时护航的层注入、NavMesh、联机部署都还在收尾，
            // 立刻开测会测到"半初始化"的状态（这也正是当初 Fika OnVaulting NRE 的成因）。
            yield return WaitSeconds(McsBenchmarkConfig.PreTestWaitSeconds, "开测前等待");

            // 跑当前相位下已勾选的测试项（阶段 7 会在这之后插过境 + 转移测试，阶段 5 会落报告）
            var hasFirstRound = McsBenchmarkTestRegistry.AnyEnabled(EMcsBenchmarkPhase.FirstRound);
            var hasTransfer = McsBenchmarkTestRegistry.AnyEnabled(EMcsBenchmarkPhase.Transfer);
            if (!hasFirstRound && !hasTransfer)
            {
                _manualRaidReady = true;
                McsBenchmarkLog.Info("当前没有勾选任何测试项，基准战局保持就绪（计时器已冻结）。"
                                  + "要结束战局请点「立即撤离」或「停止并重置」；"
                                  + "也可以在配置管理器里给测试项勾上「首轮测试」，再点它的「直接测试」。");
                yield break;
            }

            yield return RunEnabledTestsCoroutine();

            // —— 阶段 7：勾了「转移测试」的测试项 ⇒ 跑完首轮后连续转移（次数 = 配置「转移次数」） ——
            // 目的地固定为基准地图（储备站，由 `McsBenchmarkTransitPatch` 无条件改写），
            // 所以每次都是"原地转移"，锚点 / 测试起点 / 场景物跨局保持有效。
            if (hasTransfer)
            {
                McsBenchmarkRunState.TransferTarget = Mathf.Clamp(McsBenchmarkConfig.TransferCount, 1, 5);
                McsBenchmarkLog.Info($"勾选了转移测试：首轮跑完将连续转移 {McsBenchmarkRunState.TransferTarget} 次"
                                   + "（每次转移后跑一遍这些转移测试项，目的地为本轮基准地图）");

                yield return WaitSeconds(McsBenchmarkConfig.PostTestWaitSeconds, "转移前等待");
                yield return TransitCoroutine();
                yield break;   // 战局会被转移结束掉；报告留到最后一轮跑完统一写
            }

            // 收尾前等待：留出时间让测试项造成的异步收尾跑完
            yield return WaitSeconds(McsBenchmarkConfig.PostTestWaitSeconds, "收尾前等待");

            yield return ExfilCoroutine();
        }

        /// <summary>跑当前相位下已勾选的测试项。相位内没有勾选项时只记一行日志（不算失败）。</summary>
        private IEnumerator RunEnabledTestsCoroutine()
        {
            var enabledTests = McsBenchmarkTestRegistry.EnabledIn(CurrentPhase);
            if (enabledTests.Count == 0)
            {
                McsBenchmarkLog.Info($"「{CurrentPhase}」相位没有勾选任何测试项，跳过本相位");
                yield break;
            }

            McsBenchmarkLog.Info($"开始执行 {enabledTests.Count} 个测试项（{CurrentPhase}）");
            for (var index = 0; index < enabledTests.Count; index++)
            {
                yield return RunSingleTestCoroutine(enabledTests[index]);

                // 测试项间隔（配置「测试项间隔（秒）」，默认 2）：
                // 上一个测试项刚把护航挪到某处 / 刚让它跨过一次缺口 / 刚改过 McsBotPlayerData 的字段，
                // 紧接着跑下一项就会把残留当成"自己的前提"来解读（最坏时会让几个项连环失败、误判成多个独立故障）。
                // 最后一项之后不等 —— 相位收尾另有「收尾前等待」。
                if (index < enabledTests.Count - 1)
                {
                    yield return WaitSeconds(
                        McsBenchmarkConfig.TestIntervalSeconds,
                        $"测试项间隔（下一个：{enabledTests[index + 1].Id}）");
                }
            }

            McsBenchmarkLog.Info($"「{CurrentPhase}」相位执行完毕：本会话累计 {Results.Count} 个结果");
        }

        /// <summary>
        /// 阶段 7：发起一次**原地转移**。先把这一局的痕迹收干净，再发起转移并等它把战局结束掉。
        ///
        /// 会按配置「转移次数」重复调用：每局开头（首轮跑完、以及每次转移测试跑完）都由它发起下一次。
        /// 注意这里**不**调 `FinishRun()`：`Results` 是跨战局累积的（见 <see cref="McsBenchmarkRunState"/>），
        /// 报告要等最后一轮跑完统一写 —— 这样一份报告里同时有 FirstRound 与 N 轮 Transfer。
        /// </summary>
        private IEnumerator TransitCoroutine()
        {
            var nextRound = McsBenchmarkRunState.CompletedTransfers + 1;
            McsBenchmarkLog.Info($"准备第 {nextRound}/{McsBenchmarkRunState.TransferTarget} 次转移："
                               + "目的地为本轮基准地图（原地转移），下一局还是这张图，"
                               + "锚点与测试起点保持有效");

            // 转移前把本局的痕迹收干净：合成任务会被服务端用 postRaidProfile 整体覆盖写回，必须在这里还原
            McsBenchmarkQuestSynthesizer.RestoreAll();
            McsBenchmarkEnvironment.ReleaseFakeLeadPlayer();

            // 计时器解冻：下一局的那一个 GameTimer 要重新冻一次，否则会沿用上一局的冻结值
            RaidTimerFreezePatch.Unfreeze();

            // 记住"发起转移的那一局"，Update 里靠它区分新旧战局
            _transitSourceGameWorld = Comfort.Common.Singleton<EFT.GameWorld>.Instance;

            // 每一次转移都要重新武装"接续"：轮询是靠这一个 bool 触发的，不清掉第二次就不会接续
            _continuationStarted = false;
            _nextContinuationCheckTime = 0f;

            McsBenchmarkRunState.PendingTransferLocation = McsBenchmarkRaidDriver.ResolveBenchmarkLocationString();
            McsBenchmarkRunState.IsAwaitingTransferRaid = true;

            // 过境探针清零：转移相位的测试项读的是"这一次"的结果，不能串上一次的
            McsBenchmarkRunState.ResetTransitProbes();

            yield return McsBenchmarkTransitDriver.TransitNowAndWait();
        }

        /// <summary>
        /// 转移后那一局的接续：切到「转移」相位，重新搭环境、跑转移测试项；
        /// 还没到「转移次数」就再发一次转移，到数了就撤离并写报告。
        ///
        /// 环境搭建与首轮**完全同一套** —— 每次转移都换了一整个战局，假老板与护航都是新的，
        /// 必须重新生成（`SpawnTestUnitsAsync` 自己会清掉上一轮的静态登记）。
        /// </summary>
        private IEnumerator ContinueAfterTransitCoroutine()
        {
            var round = McsBenchmarkRunState.CompletedTransfers + 1;
            var target = Mathf.Max(1, McsBenchmarkRunState.TransferTarget);

            McsBenchmarkLog.Info($"===== 第 {round}/{target} 次转移归来：本局地图应为 "
                               + $"{McsBenchmarkRaidDriver.BenchmarkLocationId}（原地转移成功）⇒ 开始「转移」相位 =====");

            BeginSession(EMcsBenchmarkPhase.Transfer);
            McsBenchmarkRunState.IsAwaitingTransferRaid = false;
            McsBenchmarkRunState.ArrivedByBenchmarkTransit = true;
            McsBenchmarkRunState.CompletedTransfers = round;
            McsBenchmarkObservation.BeginRaid(Time.time);

            yield return MovePlayerToTestOriginCoroutine();
            yield return SpawnTestUnitsCoroutine();
            yield return WaitSeconds(McsBenchmarkConfig.PreTestWaitSeconds, "开测前等待");

            yield return RunEnabledTestsCoroutine();

            if (round < target)
            {
                McsBenchmarkLog.Info($"第 {round}/{target} 次转移后的测试已完成，准备下一次转移");
                yield return WaitSeconds(McsBenchmarkConfig.PostTestWaitSeconds, "转移前等待");
                yield return TransitCoroutine();
                yield break;   // 战局会被转移结束掉；下一局继续接续
            }

            McsBenchmarkLog.Info($"已完成全部 {target} 次转移，收尾并出报告");
            yield return WaitSeconds(McsBenchmarkConfig.PostTestWaitSeconds, "收尾前等待");
            yield return ExfilCoroutine();
        }

        /// <summary>
        /// 「直接测试」按钮的可用性：处在基准战局里 ∧ 当前相位命中该测试项的勾选 ∧ 没有测试在跑。
        /// </summary>
        public bool CanRunDirectTest(McsBenchmarkTestBase test)
        {
            return test != null && IsBenchmarkRaid && !IsRunningTest && test.IsEnabledIn(CurrentPhase)
                && (!test.IsLiveCombat || CanSelectLiveCombat);
        }

        /// <summary>立即执行单个测试项（供 CM 的「直接测试」按钮调用）。</summary>
        public void RunSingleTest(McsBenchmarkTestBase test)
        {
            if (test == null)
            {
                return;
            }

            if (!IsBenchmarkRaid)
            {
                McsBenchmarkLog.Warning("当前不在基准战局里，忽略「直接测试」请求");
                return;
            }

            if (IsRunningTest)
            {
                McsBenchmarkLog.Warning("已有测试项在跑，忽略本次请求");
                return;
            }

            if (!CanRunDirectTest(test))
            {
                McsLogger.LogWarning($"[McsBenchmark]「{test.Title}」没有勾选当前相位（{CurrentPhase}），忽略本次请求");
                return;
            }

            StartCoroutine(RunSingleTestCoroutine(test));
        }

        private IEnumerator RunSingleTestCoroutine(McsBenchmarkTestBase test)
        {
            IsRunningTest = true;
            try
            {
                yield return RunTestCoroutine(test);
            }
            finally
            {
                IsRunningTest = false;
            }
        }

        private IEnumerator RunTestCoroutine(McsBenchmarkTestBase test)
        {
            var phaseLabel = CurrentPhase == EMcsBenchmarkPhase.Transfer
                ? $"{CurrentPhase} 第 {McsBenchmarkRunState.CompletedTransfers}/{Mathf.Max(1, McsBenchmarkRunState.TransferTarget)} 轮"
                : CurrentPhase.ToString();
            McsBenchmarkLog.Info($"▸ 测试项 {test.Id}（{phaseLabel}）：{test.Title}");

            var context = new McsBenchmarkContext(CurrentPhase);
            var startTime = Time.realtimeSinceStartup;

            // 分支覆盖基线（L2）：本测试项的"点亮"只算**这一项期间**新点亮的 ——
            // 否则前一项点亮过的分支会让本项的期望集凭空变绿（假绿）。
            // ⚠️ 必须走断言助手的门面：① 决策层（reason 源）与 ②③（探针源）是**两套独立数据源**，两边都要打基线。
            // ⚠️ 这里打的是**测试项级**基线；测试项内部的子场景若要收窄窗口，自己在开头调 `BeginScenario()`。
            McsBenchmarkBranchAssert.BeginTestItem();

            yield return test.Execute(context);

            var result = new McsBenchmarkTestResult
            {
                TestId = test.Id,
                Title = test.Title,
                Phase = CurrentPhase,
                DurationSeconds = Time.realtimeSinceStartup - startTime,
                StartedAtSeconds = McsBenchmarkLog.ElapsedSeconds,
                // 首轮 = 0；转移相位 = 第几次转移之后（1 起）。转移次数可配 1~5，
                // 同一个测试项会出多条同名结果，没有这个字段报告里就分不清是哪一轮。
                TransferRound = CurrentPhase == EMcsBenchmarkPhase.Transfer
                    ? McsBenchmarkRunState.CompletedTransfers
                    : 0,
            };
            result.Checks.AddRange(context.Checks);
            Results.Add(result);

            if (result.Passed)
            {
                McsBenchmarkLog.Info($"▸ {test.Id} 通过（{result.PassedCount}/{result.Checks.Count}），耗时 {result.DurationSeconds:F1}s");

                // 每个测试项收尾都在右下角弹一条：日志刷得快，光看日志根本来不及知道结果
                McsBenchmarkNotify.TestFinished(result);
                yield break;
            }

            McsBenchmarkLog.Error($"▸ {test.Id} 未通过（{result.PassedCount}/{result.Checks.Count}）：{result.FailedSummary}，耗时 {result.DurationSeconds:F1}s");
            McsBenchmarkNotify.TestFinished(result);
        }

        /// <summary>请求立即撤离并收尾（供 CM 的「立即撤离」按钮调用）。</summary>
        public void RequestExfil()
        {
            if (!IsBenchmarkRaid)
            {
                McsBenchmarkLog.Warning("当前不在基准战局里，忽略撤离请求");
                return;
            }

            _manualRaidReady = false;
            if (McsBenchmarkTestRegistry.LiveCombatSelected || McsBenchmarkEnvironment.LiveCombat || McsBenchmarkEnvironment.LiveCombatExpired)
            {
                StopAllCoroutines();
                IsRunningTest = false;
            }
            StartCoroutine(ExfilCoroutine());
        }

        /// <summary>
        /// 撤收：结束战局 → 收尾（还原档案 / 解冻计时器 / 写报告）。
        ///
        /// **无条件撤离**（用户 2026-10-05 要求去掉「自动撤离」开关）：跑完 / 转移失败自动收尾、
        /// 以及手动点「立即撤离」，走的都是这里。怎么结束战局由
        /// <see cref="McsBenchmarkRaidDriver.ExfilNow"/> 按 **Fika 是否安装**决定
        ///（有 Fika 就按 Fika 自己的撤离语义收尾，见那里的说明）。
        /// </summary>
        private IEnumerator ExfilCoroutine()
        {
            McsBenchmarkEnvironment.EndLiveCombat();
            yield return McsBenchmarkRaidDriver.ExfilNow();
            FinishRun();
        }

        /// <summary>
        /// 进图就绪后、生成测试单位之前，把真玩家送到「测试起点」。
        ///
        /// 储备站相当多的出生点在走廊 / 楼梯间里过于狭小：护航与假老板围绕玩家生成后挤成一团，
        /// 跟随、绕障、翻越这些"要跑动"的测试在那儿测不出东西。先站到开阔地再搭环境，
        /// 后面所有测试就都在这个可控地点进行。
        /// </summary>
        private IEnumerator MovePlayerToTestOriginCoroutine()
        {
            if (McsBenchmarkRaidDriver.BenchmarkLocationId != "RezervBase" || !McsBenchmarkConfig.MovePlayerToTestOrigin)
            {
                McsBenchmarkLog.Info("「把玩家传送到测试起点」已关闭，沿用当前出生点");
                yield break;
            }

            var gameWorld = Comfort.Common.Singleton<EFT.GameWorld>.Instance;
            var mainPlayer = gameWorld == null ? null : gameWorld.MainPlayer;
            if (mainPlayer == null)
            {
                McsBenchmarkLog.Error("取不到真玩家，无法传送到测试起点");
                yield break;
            }

            var origin = McsBenchmarkAnchors.TestOrigin;
            var before = mainPlayer.Position;

            // 先从"玩家当前位置"算一遍路径；算不通就退化成"只要求起点贴在导航网格上"。
            // 出生点本身有时就在网格边缘，强求路径会把这一步整个卡掉。
            if (!McsBenchmarkPlacement.TryResolveOnNavMesh(origin.Target, before, out var resolved, out var reason)
                && !McsBenchmarkPlacement.TryResolveOnNavMesh(origin.Target, origin.Target, out resolved, out reason))
            {
                McsBenchmarkLog.Error($"测试起点不可用（{reason}）：{McsBenchmarkLog.FormatVector(origin.Target)}"
                                   + $"，继续用当前出生点 {McsBenchmarkLog.FormatVector(before)}");
                yield break;
            }

            if (!McsBenchmarkPlacement.TryTeleportAny(mainPlayer, resolved))
            {
                McsBenchmarkLog.Error($"传送到测试起点失败，继续用当前出生点 {McsBenchmarkLog.FormatVector(before)}");
                yield break;
            }

            // 等 CharacterController / 相机 / 环境光照跟上，再生成护航 —— 否则它们会在旧位置附近出现
            yield return new WaitForSeconds(0.5f);
            yield return new WaitForEndOfFrame();

            McsBenchmarkLog.Info($"测试起点：真玩家 {McsBenchmarkLog.FormatVector(before)} → {McsBenchmarkLog.FormatVector(resolved)}"
                               + $"（{Vector3.Distance(before, resolved):F1}m，锚点 {origin.Id}）");
        }

        private void FinishRun()
        {
            _manualRaidReady = false;
            McsBenchmarkEnvironment.EndLiveCombat();
            McsBenchmarkTestRegistry.ClearLiveSelection();
            // 代理类测试会往真玩家档案里**注入合成任务**，收尾必须删掉 ——
            // 存档回写只认 `SessionResult` 里那份 profile，而它是在撤离前就序列化好的，
            // 所以这一步不能拖到战局结束事件里（幂等，正常路径下测试项的 finally 已经还原过）
            McsBenchmarkQuestSynthesizer.RestoreAll();

            // 先把假老板从 McsMgr 登记里摘掉再解冻：它是 bot，残留条目会让下一局的
            // PlayerDataMgr 每秒巡检读到已销毁对象（实测抛过 NullReferenceException）
            McsBenchmarkEnvironment.ReleaseFakeLeadPlayer();

            RaidTimerFreezePatch.Unfreeze();
            McsBenchmarkRunState.EndSession();
            CurrentPhase = EMcsBenchmarkPhase.FirstRound;
            IsIdle = true;
            _continuationStarted = false;
            _transitSourceGameWorld = null;

            McsBenchmarkLog.Info("===== 基准测试结束 =====");

            // 阶段 5：把本次会话落成 JSON + 查看器。写在最后，失败也只记日志，不影响收尾。
            // 走完过境的话，这里落的是"首轮 + 转移"两个相位的合并结果。
            McsBenchmarkReportWriter.Write(Results);
        }
    }
}
#endif
