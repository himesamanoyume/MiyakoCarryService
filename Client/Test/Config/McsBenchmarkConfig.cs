#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using MiyakoCarryService.Client.Api;
using MiyakoCarryService.Client.Test.Anchors;
using MiyakoCarryService.Client.Test.Harness;
using MiyakoCarryService.Client.Test.Model;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Config
{
    /// <summary>
    /// 基准测试在 ConfigurationManager 里的入口：自己的分类 + 联机角色 / 数量 / 等级 / 等待时间等参数
    /// +「开始基准测试」「停止并重置」等按钮。
    /// 每测试项一行（首轮测试 / 转移测试 复选框 + 直接测试按钮）会在测试项落地后追加到这里。
    /// 不引入任何快捷键。
    ///
    /// ⚠️ **"自动进图 / 自动出图"没有开关**：基准一头自动跳过 Fika 的「开始战局」、一头自动撤离，
    /// 都由 Fika 是否安装决定走哪条实现（用户 2026-10-05 明确要求去掉这两个配置项）。
    /// </summary>
    internal static class McsBenchmarkConfig
    {
        /// <summary>
        /// 配置分类名。用独立的分类，避免污染 Mcs 生产配置页。
        /// 这个名字会经 McsLocalized()：查不到 locale key 时原样返回，所以直接写中文即可正常显示。
        /// </summary>
        public const string SectionName = "基准测试";

        private const int SectionOrder = 2100;

        /// <summary>勾选状态序列化的两个键名（形如 `FirstRound=Id1,Id2;Transfer=Id3`）。</summary>
        private const string FirstRoundKeyName = "FirstRound";
        private const string TransferKeyName = "Transfer";

        private static bool _isRegistered;
        private static ConfigEntry<EMcsBenchmarkRoleSetting> _roleEntry;
        private static ConfigEntry<string> _hostServerIdEntry;
        private static ConfigEntry<string> _locationEntry;
        internal static string LocationId => _locationEntry?.Value ?? "RezervBase";
        private static ConfigEntry<int> _localBotPlayerCountEntry;
        private static ConfigEntry<int> _remoteBotPlayerCountEntry;
        private static ConfigEntry<int> _botPlayerLevelEntry;
        private static ConfigEntry<int> _transferCountEntry;
        private static ConfigEntry<int> _testIntervalSecondsEntry;
        private static ConfigEntry<bool> _spawnFakeLeadPlayerEntry;
        private static ConfigEntry<int> _preTestWaitSecondsEntry;
        private static ConfigEntry<int> _postTestWaitSecondsEntry;
        private static ConfigEntry<bool> _movePlayerToTestOriginEntry;
        private static ConfigEntry<string> _reportOutputDirectoryEntry;
        private static ConfigEntry<string> _enabledTestsEntry;
        private static ConfigEntry<bool> _forceBotPlayersSpeakEntry;
        private static ConfigEntry<bool> _forceBotPlayerSubtitlesEntry;
        private static ConfigEntry<bool> _suppressEmergencyLootingEntry;
        private static ConfigEntry<bool> _teleportMainPlayerWithTestUnitEntry;
        private static ConfigEntry<bool> _preferBorrowedFixedContainerEntry;
        private static ConfigEntry<bool> _outputAiChainDiagnosticsEntry;
        private static ConfigEntry<bool> _branchCoverageEntry;
        private static ConfigEntry<int> _branchInstallBatchEntry;

        /// <summary>本机在基准测试里的角色设定（默认自动）。</summary>
        public static EMcsBenchmarkRoleSetting RoleSetting =>
            _roleEntry == null ? EMcsBenchmarkRoleSetting.Auto : _roleEntry.Value;

        /// <summary>副机要加入的主机标识（就是主机的 ProfileId，也是 Fika 的 ServerId / GroupId）。</summary>
        public static string HostServerId =>
            _hostServerIdEntry == null ? string.Empty : _hostServerIdEntry.Value.Trim();

        /// <summary>本机这一侧要生成的护航数量（0~4）。</summary>
        public static int LocalBotPlayerCount =>
            _localBotPlayerCountEntry == null ? 0 : _localBotPlayerCountEntry.Value;

        /// <summary>对端预期会有几个护航（0~4）。只用于描述与报告，本机不生成它们。</summary>
        public static int RemoteBotPlayerCount =>
            _remoteBotPlayerCountEntry == null ? 0 : _remoteBotPlayerCountEntry.Value;

        /// <summary>测试护航的等级（1~5，即 Mcs 的 CarryServiceLevel；决定武器/装备/物品）。</summary>
        public static int BotPlayerLevel =>
            _botPlayerLevelEntry == null ? 1 : _botPlayerLevelEntry.Value;

        /// <summary>
        /// 转移次数（1~5）。语义：**只要勾了任意一个「转移测试」复选框**，跑完首轮后就连续转移这么多次；
        /// 每次转移后跑一遍那些转移测试项，最后一次跑完再撤离、出报告。
        ///
        /// 转移目的地**不需要配置**：`McsBenchmarkTransitPatch` 一律把它改写成基准地图（储备站），
        /// 所以每次转移都是"原地转移"，锚点 / 测试起点 / 场景物跨局保持有效。
        /// </summary>
        public static int TransferCount =>
            _transferCountEntry == null ? 1 : _transferCountEntry.Value;

        /// <summary>
        /// 相邻两个测试项之间的间隔（0~10 秒，默认 2）。
        ///
        /// 为什么要它：测试项之间**状态是串联的** —— 上一个测试项刚把护航挪到某处、刚让它跨了一次缺口、
        /// 刚改过 `McsBotPlayerData` 的字段，下一个测试项紧接着跑就会把这些残留当成"自己的前提"来解读。
        /// 最典型的一次（2026-10-05）：`Nav.LedgeWalkOff` 让护航走下沿（结束了一次 hop）之后，
        /// 紧接着的翻窗 / 代理三项 / 固定武器在**同一帧**里做完整套放置重试，全部落在
        /// `PlayerTeleportPatch` 的 3 秒 hop 拦截窗口内 ⇒ 全部"传送失败"，看起来像四个独立故障。
        /// 有间隔之后，每一项都从一个安静下来的状态开始，失败也不再连环。
        ///
        /// ⚠️ 注意它**不是**传送拦截的修复：拦截窗口是 3 秒，默认 2 秒 < 3 秒，仍然可能落在窗口内
        ///（绕开闸门见 `NavGapExecutor.SuppressHopTeleportGuard`）。它负责的是"归因卫生"，不是绕闸门。
        /// </summary>
        public static int TestIntervalSeconds =>
            _testIntervalSecondsEntry == null ? 2 : _testIntervalSecondsEntry.Value;

        /// <summary>是否生成静止的假老板。关掉则退回"真玩家当老板"（护航会围着你转）。</summary>
        public static bool SpawnFakeLeadPlayer =>
            _spawnFakeLeadPlayerEntry == null || _spawnFakeLeadPlayerEntry.Value;

        /// <summary>
        /// 战局生成完测试单位之后、开始跑测试项之前等待多少秒。
        /// 战局刚 Started 时护航的层注入 / NavMesh / 联机部署都还在收尾，立刻开测会测到"半初始化"的状态。
        /// </summary>
        public static int PreTestWaitSeconds =>
            _preTestWaitSecondsEntry == null ? 10 : _preTestWaitSecondsEntry.Value;

        /// <summary>
        /// 全部测试项跑完、撤离之前等待多少秒。留出时间让测试项造成的异步收尾跑完，
        /// 避免在收尾中途把战局拆掉（阶段 7 的过境前等待也复用它）。
        /// </summary>
        public static int PostTestWaitSeconds =>
            _postTestWaitSecondsEntry == null ? 5 : _postTestWaitSecondsEntry.Value;

        /// <summary>
        /// 进图就绪后是否先把真玩家送到「测试起点」（见 <see cref="McsBenchmarkAnchors.TestOrigin"/>）。
        /// 储备站很多出生点过于狭小，先站到开阔地再搭环境，跑动类测试才有意义。**只在储备站生效**。
        /// </summary>
        public static bool MovePlayerToTestOrigin =>
            _movePlayerToTestOriginEntry == null || _movePlayerToTestOriginEntry.Value;

        /// <summary>
        /// 基准期间强制护航**正常说话**（忽略插件里的「护航沉默」）。
        /// 目的很直接：测的时候要能听见/看见护航有没有正确播报，静默了就没法判断。
        /// </summary>
        public static bool ForceBotPlayersSpeak => _forceBotPlayersSpeakEntry == null || _forceBotPlayersSpeakEntry.Value;

        /// <summary>
        /// 基准期间强制**显示护航字幕**（写进老板的 `McsBotPlayerConfig.EnableSubtitles`，
        /// 因此不受插件全局「是否显示字幕」影响）。联机时主机侧的字幕包照常发给副机。
        /// </summary>
        public static bool ForceBotPlayerSubtitles => _forceBotPlayerSubtitlesEntry == null || _forceBotPlayerSubtitlesEntry.Value;

        /// <summary>
        /// 基准期间压掉「应急补给拾取」：护航缺弹匣/缺药时不再自己跑出去找补给。
        /// 那个分支在 `EnableLooting` 判断**之前**，所以即使关了拾取也照样会跑，
        /// 实测能让一名护航在开测前等待期就跑到 26m 外、整局不回来。
        /// </summary>
        public static bool SuppressEmergencyLooting => _suppressEmergencyLootingEntry == null || _suppressEmergencyLootingEntry.Value;

        /// <summary>
        /// 测试项传送被测单位时，是否把**真玩家主角色**也送到附近。
        ///
        /// 用途：站在旁边看测试过程。**老板**不受本开关控制 —— 凡是测试项传送了被测单位，
        /// 老板一律跟着走（否则护航会立刻把目标点改回老板身边、跑回几十米外；
        /// 或老板被独自留在上一个测试点，护航只能镜像一个静止的老板）。
        /// </summary>
        public static bool TeleportMainPlayerWithTestUnit =>
            _teleportMainPlayerWithTestUnitEntry == null || _teleportMainPlayerWithTestUnitEntry.Value;

        /// <summary>
        /// 固定容器类战利品用哪种容器。
        ///
        ///   · **开（默认）** —— 借用**地图上现成的真容器**：测试会特意把假老板 30m 内最近的那个容器
        ///     **保留下来**（其余照旧清理）给它用；一个都没有时该轮改走地面散落物并标注「容器路径未实跑」，不判红。
        ///     为什么默认改成这个：自建容器 `DoorState=None`（`WorldInteractiveObject` 的门/声音字段是序列化的），
        ///     **不是真正的可搜容器**，拿它测「护航能不能开容器取物」得出的结论无效（用户 2026-10-05 指出）。
        ///   · 关 —— 允许退而**自建**（位置自由、能放老板身边，仅供排查用；结论不可靠）。
        /// </summary>
        public static bool PreferBorrowedFixedContainer =>
            _preferBorrowedFixedContainerEntry == null || _preferBorrowedFixedContainerEntry.Value;

        /// <summary>
        /// 是否装载「AI 链路诊断补丁组」（13 个：BotOwner / BotMover / PatrollingData / BotPlayerFollowData /
        /// CharacterMovementSpeed / AICoreController）。**默认关**。
        ///
        /// 它们唯一的产出是 `移动观测` / `链路计数` 那两组计数器 —— 用来回答"AI 决策链到底跑没跑、
        /// 哪一环停了"。**不参与任何断言**，所以默认不装。
        ///
        /// 为什么必须默认关（2026-10-07 实测）：脚本引擎重载之后，启动时连续 apply 这些 ILHook
        /// 会让 Mono 在 `MonoMod…Detour.Apply → RuntimeMethodHandle.GetFunctionPointer` 处**原生崩溃**
        ///（两次日志逐字相同、崩点固定；详见 SKILL §4.40）。要排查链路问题时再打开，改完重载脚本生效。
        /// </summary>
        public static bool OutputAiChainDiagnostics =>
            _outputAiChainDiagnosticsEntry != null && _outputAiChainDiagnosticsEntry.Value;

        /// <summary>
        /// 是否装载「分支覆盖探针」（L1b：② 动作层 + ③ 收尾层的逐 `ret` 打点）。**默认开**。
        ///
        /// 决策层（①）不需要它 —— 那条链路的每条 `return` 都带唯一 reason 串，靠现有动作锚点就能区分。
        /// 它只补 ②③ 那两块"一条字符串都不带"的分支。产出写进报告的 `coverage.branches`。
        ///
        /// 为什么留开关：它要连续 apply 约 70 个 ILHook，是全项目最重的一处；
        /// 实测环境曾在"连装 ILHook"上撞过 Mono 原生崩溃（见 SKILL §4.40），留个能一键退出的闸门。
        /// 与 `输出 AI 链路诊断` 不同，本项**参与覆盖率结论**，所以默认开。
        /// </summary>
        public static bool BranchCoverageEnabled =>
            _branchCoverageEntry == null || _branchCoverageEntry.Value;

        /// <summary>
        /// 分支探针**每帧**安装多少个方法（1~32，默认 4）。
        /// 把"一次性连装约 70 个 ILHook"摊到多帧，降低与脚本重载叠在一起时的突发风险。
        /// </summary>
        public static int BranchInstallBatchSize =>
            _branchInstallBatchEntry == null ? 4 : _branchInstallBatchEntry.Value;

        /// <summary>阶段 5 报告（`run-*.json` / `report.html`）的输出目录；留空则用 <see cref="DefaultReportOutputDirectory"/>。</summary>
        public static string ReportOutputDirectory
        {
            get
            {
                var configured = _reportOutputDirectoryEntry == null ? string.Empty : _reportOutputDirectoryEntry.Value;
                return string.IsNullOrWhiteSpace(configured) ? DefaultReportOutputDirectory : configured.Trim();
            }
        }

        /// <summary>默认报告目录：游戏侧 `BepInEx/plugins/MiyakoCarryServiceClient/BenchmarkReports`。</summary>
        public static string DefaultReportOutputDirectory =>
            Path.Combine(BepInEx.Paths.PluginPath, "MiyakoCarryServiceClient", "BenchmarkReports");

        public static void Register()
        {
            if (_isRegistered)
            {
                return;
            }

            _isRegistered = true;

            // —— 联机测试（Fika）相关。单机时全部保持默认即可。 ——
            // ⚠️ 这里**没有**「自动跳过开始战局」与「自动撤离」两个开关了（用户 2026-10-05 要求删掉）：
            // 这两件事现在是**无条件**行为 —— 基准就该一头自动进图、一头自动出图，不该由开关决定。
            // 只有"具体怎么出图"会按 Fika 是否安装走不同实现（见 `McsBenchmarkRaidDriver.ExfilNow`）。
            _locationEntry = McsConfigApi.RegisterConfig(SectionName, SectionOrder, "基准地图", "RezervBase",
                "下一轮进图生效。储备站运行原有测试，其他地图仅运行适用的导航测试；特殊出生通行需要至少两名护航。",
                acceptableValues: new AcceptableValueList<string>("RezervBase", "factory4_day", "factory4_night", "TarkovStreets",
                    "Labyrinth", "Shoreline", "Sandbox", "Sandbox_high", "Woods", "bigmap", "Interchange", "Lighthouse", "laboratory"), needNotify: false);

            _roleEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "联机角色",
                EMcsBenchmarkRoleSetting.Auto,
                "本机在基准测试里扮演的角色。联机测试必须显式选主机/副机——进图前 Fika 的 ClientType 两边都还是 None，自动判断不出来",
                needNotify: false);

            _hostServerIdEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "主机标识（副机用）",
                string.Empty,
                "副机要加入的主机标识：填主机的 ProfileId（Fika 的 ServerId / GroupId 就是它）",
                needNotify: false);

            _localBotPlayerCountEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "本机护航数量",
                0,
                "本机这一侧要生成的护航数量（0~4）。主机侧填在主机上，副机侧填在副机上，两边都要填才能组成「双方都有护航」",
                acceptableValues: new AcceptableValueRange<int>(0, 4),
                needNotify: false);

            _remoteBotPlayerCountEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "对端护航数量（预期）",
                0,
                "对端预期会有几个护航（0~4）。只用于描述与报告，本机不生成它们",
                acceptableValues: new AcceptableValueRange<int>(0, 4),
                needNotify: false);

            _botPlayerLevelEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "测试护航等级",
                1,
                "测试护航的等级（1~5）。它就是 Mcs 的 CarryServiceLevel，决定护航用哪一档武器/装备/物品",
                acceptableValues: new AcceptableValueRange<int>(1, 5),
                needNotify: false);

            _transferCountEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "转移次数",
                1,
                "勾了任意一个「转移测试」时，跑完首轮后连续转移这么多次（每次转移后跑一遍那些转移测试项）。"
                + "转移目的地固定为本轮基准地图（原地转移），不提供配置 —— 每次转移后锚点与测试起点仍然有效",
                acceptableValues: new AcceptableValueRange<int>(1, 5),
                needNotify: false);

            _testIntervalSecondsEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "测试项间隔（秒）",
                2,
                "每跑完一个测试项，静置这么多秒再跑下一个。测试项之间状态是串联的（护航的位置 / 刚跨过的缺口 /"
                + "刚改过的数据字段都会残留），间隔能让每一项从一个干净状态开始，失败也不会连环误判",
                acceptableValues: new AcceptableValueRange<int>(0, 10),
                needNotify: false);

            _spawnFakeLeadPlayerEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "生成静止假老板",
                true,
                "生成一个静止的 AI 假老板，让测试护航以它为老板（你的真玩家则对全部测试 AI 透明、可自由走动）。关掉则退回真玩家当老板",
                needNotify: false);

            // —— 等待时间（两个都用配置项，因为不同测试项需要的稳定时间不一样） ——
            _preTestWaitSecondsEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "开测前等待（秒）",
                10,
                "战局生成完测试单位后、开始跑测试项之前等多少秒。战局刚开局时护航的层注入 / NavMesh / 联机部署都还在收尾，立刻开测会测到半初始化的状态",
                acceptableValues: new AcceptableValueRange<int>(0, 120),
                needNotify: false);

            _postTestWaitSecondsEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "收尾前等待（秒）",
                5,
                "全部测试项跑完、撤离（或过境）之前等多少秒。留出时间让异步收尾跑完，避免在收尾中途把战局拆掉",
                acceptableValues: new AcceptableValueRange<int>(0, 120),
                needNotify: false);

            _movePlayerToTestOriginEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "把玩家传送到测试起点",
                true,
                "进图就绪后先把真玩家送到测试起点（锚点 Reserved.TestOrigin），再围绕它生成假老板与护航。"
                + "储备站很多出生点过于狭小，先站到开阔地再搭环境，跑动类测试才有意义。只在储备站生效",
                needNotify: false);

            _reportOutputDirectoryEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "报告输出目录",
                string.Empty,
                "阶段 5 的 run-*.json 与 report.html 落在这里。留空用默认目录"
                + "（游戏侧 BepInEx/plugins/MiyakoCarryServiceClient/BenchmarkReports）",
                needNotify: false);

            // —— 基准期间的行为覆盖：都只影响基准战局，收尾自动还原 ——
            _forceBotPlayersSpeakEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "基准期间护航不沉默",
                true,
                "基准战局里强制护航正常说话（忽略插件里的「护航沉默」），这样你能直接听/看它有没有正确播报。"
                + "只作用于本局基准老板的配置，收尾自动还原",
                needNotify: false);

            _forceBotPlayerSubtitlesEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "基准期间显示护航字幕",
                true,
                "基准战局里强制打开护航字幕（写进老板的 EnableSubtitles，不受插件全局「是否显示字幕」影响）。"
                + "联机时主机侧的字幕数据包照常发给副机",
                needNotify: false);

            _suppressEmergencyLootingEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "基准期间禁止应急补给拾取",
                true,
                "压掉护航的「缺弹匣/缺药就自己跑出去捡」行为（那个分支在 EnableLooting 判断之前，关拾取也拦不住）。"
                + "关掉它可以让护航在测试期间自由去补给 —— 但跑动类测试会被它搅乱",
                needNotify: false);

            _teleportMainPlayerWithTestUnitEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "是否与测试目标一同传送",
                true,
                "勾选时：测试项传送被测单位（护航）的同时，把你的真玩家主角色也送到它附近，方便站在旁边观察。"
                + "**老板不受本开关控制** —— 凡是测试项传送了被测单位，老板一律跟着走，"
                + "否则护航会立刻把目标点改回老板身边、跑回几十米外，或者老板被独自留在上一个测试点",
                needNotify: false);

            _preferBorrowedFixedContainerEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "固定容器战利品优先借用地图容器",
                true,
                "战利品测试里的「固定容器」载体用哪种容器：**开（默认）**=借用地图上现成的真容器"
                + "（门一定是好的；测试会特意把 30m 内最近的那个容器**保留下来**给它用；一个都没有时本轮改走"
                + "地面散落物并标注「容器路径未实跑」，不判红）；关=允许退而自建一个容器放在老板身边"
                + "（位置自由，但自建对象是 `DoorState=None`、不是真正的可搜容器，测出来的结论不可靠）",
                needNotify: false);

            _outputAiChainDiagnosticsEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "输出 AI 链路诊断",
                false,
                "**排查用，默认关**。打开后才会装载 13 个「AI 链路」诊断补丁，`移动观测` / `链路计数` 才有数据"
                + "（用来回答「AI 决策链跑没跑、哪一环停了」）。它们不参与任何断言，"
                + "而代价是启动时要连续 apply 13 次 ILHook —— 实测在脚本引擎重载之后会撞上 Mono 的原生崩溃，"
                + "所以默认不装。改完需要重载脚本才生效",
                needNotify: false);

            _branchCoverageEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "分支覆盖采集",
                true,
                "装载「分支覆盖探针」：对 ② 各 Logic 的 Update、③ McsBaseLayer 的收尾判定逐 ret 打点，"
                + "产出报告的 coverage.branches（点亮 / 从未触发）。决策层不需要它。"
                + "约 70 个 ILHook，分帧安装；出问题可关掉。改完需要重载脚本才生效",
                needNotify: false);

            _branchInstallBatchEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "分支采集每帧安装数",
                4,
                "分支探针每帧安装多少个方法（1~32）。把一次性连装约 70 个 ILHook 摊到多帧，降低突发风险",
                acceptableValues: new AcceptableValueRange<int>(1, 32),
                needNotify: false);

            // —— 勾选状态的持久化载体（隐藏行，不占界面） ——
            // 脚本引擎热重载会把插件的静态状态全部清掉、测试项实例重新构造，勾选全没了；
            // 存成一行文本挂在这里，重载后 Register() 里读回来，不用再一项一项勾。
            _enabledTestsEntry = McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "EnabledTests",
                string.Empty,
                "内部用：记录哪些测试项勾了「首轮测试」/「转移测试」，脚本引擎热重载后自动恢复。不需要手动改",
                isHide: true,
                needNotify: false);

            // —— 标定工具：站到目标位置点一下，日志会打印可直接粘贴的锚点片段 ——
            McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "把当前位置标定为锚点",
                string.Empty,
                "站在要标定的位置点一下，日志会打印可直接粘进 Client/Test/Anchors/ 的锚点代码片段",
                customAttributes: new ConfigurationManagerAttributes
                {
                    HideDefaultButton = true,
                    CustomDrawer = DrawAnchorCalibrationButton,
                },
                needNotify: false);

            // —— 批量勾选：就在标定按钮下方，两个按钮排在同一行 ——
            McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "批量勾选测试项",
                string.Empty,
                "一行两个按钮：全选 / 取消全选「首轮测试」，全选 / 取消全选「转移测试」。勾选状态会自动保存，热重载后不用重新勾。正常伤害专项须单独勾选，不参与全选和恢复。",
                customAttributes: new ConfigurationManagerAttributes
                {
                    HideDefaultButton = true,
                    CustomDrawer = DrawToggleAllTestsRow,
                },
                needNotify: false);

            // —— 总控按钮：放在**第一个测试项上方** ——
            // 测试项只会越加越多，这四个按钮要是留在列表末尾，每次都得滚到底才点得到「开始基准测试」。
            McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "开始基准测试",
                string.Empty,
                "进入所选地图并运行适用的已勾选测试项",
                customAttributes: new ConfigurationManagerAttributes
                {
                    HideDefaultButton = true,
                    CustomDrawer = DrawRunAllButton,
                },
                needNotify: false);

            McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "作为副机接入当前战局",
                string.Empty,
                "副机用：不强制进图，直接在当前（已经由 Fika 正常加入的）战局里开始基准会话",
                customAttributes: new ConfigurationManagerAttributes
                {
                    HideDefaultButton = true,
                    CustomDrawer = DrawAttachButton,
                },
                needNotify: false);

            McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "立即撤离",
                string.Empty,
                "立刻结束当前基准战局（随机挑一个可用撤离点）并收尾",
                customAttributes: new ConfigurationManagerAttributes
                {
                    HideDefaultButton = true,
                    CustomDrawer = DrawExfilButton,
                },
                needNotify: false);

            McsConfigApi.RegisterConfig(
                SectionName,
                SectionOrder,
                "停止并重置",
                string.Empty,
                "停止正在跑的基准测试并重置状态",
                customAttributes: new ConfigurationManagerAttributes
                {
                    HideDefaultButton = true,
                    CustomDrawer = DrawResetButton,
                },
                needNotify: false);

            // —— 每个测试项一行：「首轮测试」「转移测试」两个复选框 + 「直接测试」按钮 ——
            // 顺序即注册顺序：全局开关 → 标定/批量勾选 → 总控按钮 → 测试项列表。
            foreach (var test in McsBenchmarkTestRegistry.Tests)
            {
                var capturedTest = test;
                McsConfigApi.RegisterConfig(
                    SectionName,
                    SectionOrder,
                    capturedTest.Title,
                    string.Empty,
                    capturedTest.ConfigDescription,
                    customAttributes: new ConfigurationManagerAttributes
                    {
                        HideDefaultButton = true,
                        CustomDrawer = entry => DrawTestRow(entry, capturedTest),
                    },
                    needNotify: false);
            }

            // 测试项都注册好了，把上次的勾选恢复回来（热重载后最关键的一步）
            RestoreTestsSelection();
        }

        /// <summary>
        /// 一个测试项一行的绘制：两个相位复选框 +「直接测试」按钮。
        ///
        /// 按钮可用性（对应计划里的 D4）：处在基准战局里 ∧ 当前相位命中该测试项已勾选的相位 ∧ 没有测试在跑。
        /// 单机/联机都靠这个判定；不满足时按钮变灰。
        /// </summary>
        private static void DrawTestRow(ConfigEntryBase entry, McsBenchmarkTestBase test)
        {
            GUILayout.BeginHorizontal();

            var benchmarkMgr = McsBenchmarkMgr.Instance;
            var live = test.IsLiveCombat;
            GUI.enabled = live ? benchmarkMgr?.CanSelectLiveCombat != false : !McsBenchmarkTestRegistry.LiveCombatSelected;
            var firstRound = GUILayout.Toggle(test.EnabledFirstRound, live ? "单独首轮（可能阵亡）" : "首轮测试", GUILayout.ExpandWidth(false));
            var transfer = !live && GUILayout.Toggle(test.EnabledTransfer, "转移测试", GUILayout.ExpandWidth(false));

            // 勾选一变就存盘：热重载会清掉静态状态，不存就得每次重头勾一遍
            if (firstRound != test.EnabledFirstRound || transfer != test.EnabledTransfer)
            {
                test.EnabledFirstRound = firstRound;
                test.EnabledTransfer = transfer;
                if (!live) SaveTestsSelection();
            }

            var canRunDirectTest = benchmarkMgr != null && benchmarkMgr.CanRunDirectTest(test);

            GUI.enabled = canRunDirectTest;
            if (GUILayout.Button("直接测试", GUILayout.ExpandWidth(true)))
            {
                benchmarkMgr.RunSingleTest(test);
            }

            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        /// <summary>两个批量勾选按钮（同一行）：首轮 / 转移。</summary>
        private static void DrawToggleAllTestsRow(ConfigEntryBase entry)
        {
            GUILayout.BeginHorizontal();

            GUI.enabled = !McsBenchmarkTestRegistry.LiveCombatSelected;
            if (GUILayout.Button(BuildToggleAllLabel(EMcsBenchmarkPhase.FirstRound), GUILayout.ExpandWidth(true)))
            {
                ToggleAllTests(EMcsBenchmarkPhase.FirstRound);
            }

            if (GUILayout.Button(BuildToggleAllLabel(EMcsBenchmarkPhase.Transfer), GUILayout.ExpandWidth(true)))
            {
                ToggleAllTests(EMcsBenchmarkPhase.Transfer);
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        /// <summary>按钮文字直接写"点下去会发生什么"：已经全勾着就显示"取消全选"，否则显示"全选"。</summary>
        private static string BuildToggleAllLabel(EMcsBenchmarkPhase phase)
        {
            var name = PhaseDisplayName(phase);
            return AreAllTestsEnabled(phase) ? $"取消全选{name}" : $"全选{name}";
        }

        private static string PhaseDisplayName(EMcsBenchmarkPhase phase)
        {
            return phase == EMcsBenchmarkPhase.Transfer ? "转移测试" : "首轮测试";
        }

        private static bool AreAllTestsEnabled(EMcsBenchmarkPhase phase)
        {
            var tests = McsBenchmarkTestRegistry.Tests;
            if (tests.Count == 0)
            {
                return false;
            }

            foreach (var test in tests)
            {
                if (test.IsLiveCombat) continue;
                if (!IsTestEnabledIn(test, phase))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>全选 / 取消全选某个相位：先看现在是不是"全勾着"，是就取消、否则就全勾。</summary>
        private static void ToggleAllTests(EMcsBenchmarkPhase phase)
        {
            var target = !AreAllTestsEnabled(phase);
            foreach (var test in McsBenchmarkTestRegistry.Tests)
            {
                if (test.IsLiveCombat) test.EnabledFirstRound = test.EnabledTransfer = false;
                else SetTestEnabledIn(test, phase, target);
            }

            SaveTestsSelection();
            McsBenchmarkLog.Info($"批量勾选：{PhaseDisplayName(phase)} → {(target ? "全选" : "取消全选")}"
                               + $"（不含正常伤害专项）");
        }

        private static bool IsTestEnabledIn(McsBenchmarkTestBase test, EMcsBenchmarkPhase phase)
        {
            return phase == EMcsBenchmarkPhase.Transfer ? test.EnabledTransfer : test.EnabledFirstRound;
        }

        private static void SetTestEnabledIn(McsBenchmarkTestBase test, EMcsBenchmarkPhase phase, bool value)
        {
            if (phase == EMcsBenchmarkPhase.Transfer)
            {
                test.EnabledTransfer = value;
                return;
            }

            test.EnabledFirstRound = value;
        }

        /// <summary>
        /// 把全部勾选状态写进隐藏配置项，并**立刻落盘**。
        ///
        /// 不能只靠插件卸载时的自动保存 —— 脚本引擎热重载 / 崩溃时那一步可能来不及跑，
        /// "勾好的选择"就白勾了。写之前先比一遍，值没变就不落盘（CM 每帧都会重绘本行）。
        /// </summary>
        private static void SaveTestsSelection()
        {
            if (_enabledTestsEntry == null)
            {
                return;
            }

            var firstRoundIds = McsBenchmarkTestRegistry.Tests
                .Where(test => test.EnabledFirstRound && !test.IsLiveCombat)
                .Select(test => test.Id);
            var transferIds = McsBenchmarkTestRegistry.Tests
                .Where(test => test.EnabledTransfer && !test.IsLiveCombat)
                .Select(test => test.Id);

            var value = $"{FirstRoundKeyName}={string.Join(",", firstRoundIds)};"
                        + $"{TransferKeyName}={string.Join(",", transferIds)}";
            if (_enabledTestsEntry.Value == value)
            {
                return;
            }

            _enabledTestsEntry.Value = value;

            try
            {
                MiyakoCarryServicePlugin.Instance?.Config.Save();
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"保存测试项勾选失败（下次热重载会丢，不影响本次测试）：{exception.Message}");
            }
        }

        /// <summary>
        /// 从隐藏配置项把勾选状态读回来。
        /// 热重载会清掉全部静态状态、测试项实例会重新构造，所以每次 Register() 都得补这一步。
        /// </summary>
        private static void RestoreTestsSelection()
        {
            if (_enabledTestsEntry == null)
            {
                return;
            }

            var raw = _enabledTestsEntry.Value;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var firstRoundIds = new HashSet<string>();
            var transferIds = new HashSet<string>();
            foreach (var part in raw.Split(';'))
            {
                var separatorIndex = part.IndexOf('=');
                if (separatorIndex <= 0)
                {
                    continue;
                }

                var key = part.Substring(0, separatorIndex).Trim();
                HashSet<string> target;
                if (key == FirstRoundKeyName)
                {
                    target = firstRoundIds;
                }
                else if (key == TransferKeyName)
                {
                    target = transferIds;
                }
                else
                {
                    continue;
                }

                foreach (var id in part.Substring(separatorIndex + 1).Split(','))
                {
                    var trimmed = id.Trim();
                    if (trimmed.Length > 0)
                    {
                        target.Add(trimmed);
                    }
                }
            }

            var changed = 0;
            foreach (var test in McsBenchmarkTestRegistry.Tests)
            {
                var firstRound = !test.IsLiveCombat && firstRoundIds.Contains(test.Id);
                var transfer = !test.IsLiveCombat && transferIds.Contains(test.Id);
                if (test.EnabledFirstRound == firstRound && test.EnabledTransfer == transfer)
                {
                    continue;
                }

                test.EnabledFirstRound = firstRound;
                test.EnabledTransfer = transfer;
                changed++;
            }

            McsBenchmarkLog.Info($"测试项勾选已恢复（首轮 {firstRoundIds.Count} 项 / 转移 {transferIds.Count} 项，"
                               + $"本次改动 {changed} 项）");
        }


        /// <summary>
        /// 标定工具：把本地玩家当前位置打印成可直接粘贴的锚点代码片段。
        /// 场景物（高台阶 / 窗户 / 栅栏）没法运行时枚举，只能靠人工标定一次后写进代码。
        /// </summary>
        private static void DrawAnchorCalibrationButton(ConfigEntryBase entry)
        {
            if (!GUILayout.Button("把当前位置标定为锚点", GUILayout.ExpandWidth(true)))
            {
                return;
            }

            var mainPlayer = GameLoop.Instance?.MyPlayer;
            if (mainPlayer == null)
            {
                McsBenchmarkLog.Error("标定失败：当前取不到本地玩家（要在战局里才有效）");
                return;
            }

            var position = mainPlayer.Position;
            McsBenchmarkLog.Info("锚点标定 —— 把下面这一行粘进 Client/Test/Anchors/ 里的锚点清单：\n"
                                 + $"    new McsBenchmarkAnchor(\"待命名\", {McsBenchmarkLog.FormatVector(position)}),"
                                 + $"\n  （平面移动量参考：x={position.x:F2}, y={position.y:F2}, z={position.z:F2}）");
            McsBenchmarkLog.Info("如果这个锚点的随机放置反复失败：站到它外圈 15~20m 处一个可通行的位置，"
                                 + "再点一次本按钮，然后把打印出的坐标接成 `.WithApproach(...)`。"
                                 + "默认不要设它 —— 优先靠随机 + 重试 + 范围退让自动找落点。");
        }

        private static void DrawAttachButton(ConfigEntryBase entry)
        {
            var benchmarkMgr = McsBenchmarkMgr.Instance;
            GUI.enabled = benchmarkMgr != null && benchmarkMgr.IsIdle;
            if (GUILayout.Button("作为副机接入当前战局", GUILayout.ExpandWidth(true)))
            {
                benchmarkMgr.AttachToCurrentRaid();
            }

            GUI.enabled = true;
        }

        private static void DrawExfilButton(ConfigEntryBase entry)
        {
            var benchmarkMgr = McsBenchmarkMgr.Instance;
            GUI.enabled = benchmarkMgr != null && benchmarkMgr.IsBenchmarkRaid;
            if (GUILayout.Button("立即撤离", GUILayout.ExpandWidth(true)))
            {
                benchmarkMgr.RequestExfil();
            }

            GUI.enabled = true;
        }

        private static void DrawRunAllButton(ConfigEntryBase entry)
        {
            var benchmarkMgr = McsBenchmarkMgr.Instance;
            GUI.enabled = benchmarkMgr != null && benchmarkMgr.IsIdle;
            if (GUILayout.Button("开始基准测试", GUILayout.ExpandWidth(true)))
            {
                benchmarkMgr.RunAll();
            }

            GUI.enabled = true;
        }

        private static void DrawResetButton(ConfigEntryBase entry)
        {
            var benchmarkMgr = McsBenchmarkMgr.Instance;
            GUI.enabled = benchmarkMgr != null;
            if (GUILayout.Button("停止并重置", GUILayout.ExpandWidth(true)))
            {
                benchmarkMgr.ResetState();
            }

            GUI.enabled = true;
        }
    }
}
#endif
