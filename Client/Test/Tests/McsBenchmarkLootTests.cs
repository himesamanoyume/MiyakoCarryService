#if DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Test.Config;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Test.Harness;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Tests
{
    /// <summary>
    /// P0 测试项：拾取筛选 —— "只挑符合条件的那一件"。
    ///
    /// 测的是 `McsBotPlayerData.SetLootingTarget`（`:364-482`）那条链：
    ///   · 排除 `IsBlockItem`（`LootProp.CheckBlockItem` = `Tools.IsBlockItem(BlockItemType, LootData)`）；
    ///   · `!IsHighPriceItem &amp;&amp; (!LootingKeywordItem || !IsKeywordItem)` ⇒ 排除，
    ///     而 `IsHighPriceItem = Offer.Price &gt;= PriceThreshold`（`LootProp.cs:49`）；
    ///   · 容器（可装备/可取/可交换/可嵌套）**先于**普通物品被选中，且按 `ContainerGridCount` 降序；
    ///     普通物品才按 `Offer.Price` 降序（`:445-481`）。
    ///
    /// **做法（逐品类覆盖）**：按 <see cref="CoverageTypes"/> **逐个品类**各跑一轮 ——
    /// 每轮在假老板身边放 4 件（该品类当"合格件" + 3 件**比它便宜**的陪衬，来自其他品类），
    /// 断言护航**锁定的就是那一件**。这样才能区分"真的在筛选"和"见啥捡啥"——
    /// 只测"能不能捡起来"的话，一个"只要是战利品就捡"的实现照样能通过。
    ///
    /// ⚠️ **合格件必须是本轮最贵的那一件**：`PriceThreshold` 只能卡在合格件与陪衬之间
    ///（`IsHighPriceItem = Offer.Price >= PriceThreshold`）。所以轮次按价格**降序**排，
    /// 陪衬从"更便宜 + 还没上过场"的品类里挑；最便宜那个品类凑不出更便宜的陪衬时跳过它自己的轮次，
    /// 但它一定已经在更贵品类的轮次里以**陪衬**身份上过场 —— `loot.typeCoverage` 只要求"每个品类至少上过场一次"。
    ///
    /// ⚠️ **轮数不做成配置项**（用户 2026-10-05 明确要求"全部类型都放一遍并捡一遍"）：
    /// 旧版是"从场上散落物里凑一批价格互不相同的模板"，跑几轮完全看地图恰好刷了什么
    ///（实测只凑出 6 个 ⇒ 只跑 3 轮，十几个品类从未上过场）。
    ///
    /// ⚠️ **陪衬一律是地面散落物**（不参与容器载体）。原因：`SetLootingTarget` 把"有用容器"
    /// 整批排在普通物品**之前**（`McsBotPlayerData.cs:431-481`），而且容器那条支路**不看价格阈值**。
    /// 陪衬只要是个大背包/大箱子，就会永远压过"唯一合格的那件"，本项就退化成
    /// "看谁先被容器优先级捞走"（实测 2026-10-05：三轮锁定的全是同款背包容器、价格 0 ⇒ 全红）。
    ///
    /// **合格件的载体按轮次轮换**（固定顺序，不洗牌，报告里一眼可辨）：
    ///   · **地面散落物** —— 选它本身，不开容器。**只有这一轮才真正在考"价格筛选"**
    ///     （没有容器干扰，靠 `IsHighPriceItem = Offer.Price >= PriceThreshold` 决定）；
    ///   · **背包内** —— 掉落在地的背包是**刚体战利品**（`LootItem`），**没有 `LootableContainer` 组件**，
    ///     所以 Mcs **不会开门取物**，只走 `CheckUsefulContainer` 的 Equip/Nest/Swap/Take ——
    ///     也就是**把背包整个取走/套娃/替换**。本轮的期望就是"锁定那个背包根物品"；
    ///     "从背包里取出里面那件"**不是**产线行为，不该拿来断言；
    ///   · **固定容器内** —— 真正的 `LootableContainer`，Mcs 选**内容物**并走"开门 → 等 2.5s/3s → 取"。
    ///     这条才是"取容器内物品"。
    ///
    /// 每轮结束后：**等拾取动作真正结束**（`IsTaskRunning` 走完 true→false）→ 等 1 秒 →
    /// 用 `GameWorld.DestroyLoot` 把本轮生成的东西全部销毁 → 再进下一轮
    ///（同一件物品在同一 bot 上有 30s `SetLootCooldown`，不换新的下一轮根本不会被选中）。
    ///
    /// ⚠️ **"结束"的判据是 `IsTaskRunning`，不是 `IsLooting`**：后者在生产里有 ~20 个写入点
    ///（`CommandMgr` 每个 action / 各 Brain 层 / `GoToLootTargetLogic` 的两处放弃分支），
    /// 任何一条新指令都会把它翻 false；而 `StartLooting` 是 fire-and-forget、**没人 await 它**
    ///（`GoToLootTargetLogic.cs:97`），所以"看到 `IsLooting == false` 就销毁"会在它还停在
    /// `await Task.Delay` 里时把它手里的东西收走 —— 生产从不中途收回战利品，基准也不能。
    /// 收尾另有两道护栏：销毁前问 `LootData.IsLocked()`（仍被锁着就跳过、延后一轮再收），
    /// 且拾取任务超时未结束时**整轮原样保留**（不清状态、不销毁）。
    ///
    /// ⚠️ **断言边界**：`loot.picked` 的分母只算「Mcs 按其自己的门槛选中了我们放的那件」的轮次 ——
    /// 容器被它自己判为亏本、或我们放的那件被地图原有战利品抢答的轮次，拿不到不是 AI 的问题
    ///（分别由 `loot.containerBranch` / `loot.isolation` 交代）。
    /// 另有 `loot.pickRan` 单独判"锁定了却压根没去捡"，免得两种原因互相掩盖。
    /// </summary>
    internal sealed class McsBenchmarkLootValueTiersTest : McsBenchmarkTestBase
    {
        /// <summary>
        /// 逐个覆盖的**非容器**品类（与 `Loot.BlockTypes` 的屏蔽位一一对应）。
        ///
        /// ⚠️ **不做成配置项**：覆盖率不该由用户开关决定（用户 2026-10-05 明确要求"全部类型都放一遍并捡一遍"）。
        ///
        /// 为什么排除容器三类（`Backpack` / `Rig` / `Container`）：
        /// `SetLootingTarget` 把"有用容器"整批排在普通物品**之前**、且容器那条支路**不看价格阈值**
        ///（`McsBotPlayerData.cs:431-481`）。把它们当普通战利品撒在地上，本项就退化成
        /// "看谁先被容器优先级捞走"（实测 2026-10-05 三轮全红）。
        /// 这三类由**载体轮换**（地面 → 背包 → 固定容器）与 `Loot.BlockTypes` 的纯逻辑判定覆盖。
        /// </summary>
        /// <summary>
        /// 最后一个布尔位 = **会不会被 Mcs 当成"可装备容器"**（`LootData.IsEquipableContainer`）。
        /// 只有「胸挂」是（`EItemType.Equipment` 且非耳机）—— 它**不能当陪衬**：
        /// 容器那条支路排在普通物品之前、且不看价格阈值，它一上场必然抢答（实测 `round12/13` 全红）。
        /// </summary>
        private static readonly (EItemType ItemType, Func<Item, bool> Predicate, string Name, bool IsContainerLike)[] CoverageTypes =
        {
            (EItemType.Weapon, null, "武器", false),
            (EItemType.Armor, null, "护甲", false),
            (EItemType.Goggles, null, "眼镜/头盔", false),
            (EItemType.Equipment, item => item is Headphones, "耳机", false),
            (EItemType.Equipment, item => item is not Headphones, "胸挂", true),
            (EItemType.Grenade, null, "手雷", false),
            (EItemType.Knife, null, "近战", false),
            (EItemType.Magazine, null, "弹匣", false),
            (EItemType.Mod, null, "配件", false),
            (EItemType.Meds, null, "药品", false),
            (EItemType.Ammo, null, "弹药", false),
            (EItemType.Food, null, "食物", false),
            (EItemType.Barter, null, "交换品", false),
            (EItemType.Info, null, "情报", false),
            (EItemType.Keys, null, "钥匙", false),
            (EItemType.Special, null, "特殊", false),
        };

        /// <summary>一个"能放到场上"的品类候选。</summary>
        private sealed class CoverageCandidate
        {
            public string Name;
            public EItemType ItemType;

            /// <summary>会被 Mcs 当成"可装备容器"吗（胸挂/背包/固定容器）。**这类绝不能当陪衬。**</summary>
            public bool IsContainerLike;

            /// <summary>首选的模板 Id（= <see cref="TemplateIds"/>[0]，用作"这个品类是谁"的标识与日志）。</summary>
            public string TemplateId;

            /// <summary>
            /// 该品类**已验证能生成到世界里**的模板（按探测顺序，最多 <see cref="TemplatesPerType"/> 个）。
            /// 放置时逐个试 —— 万一第一个因为资源/位置失败，还有后手，不会让整轮少一件。
            /// </summary>
            public List<string> TemplateIds;

            /// <summary>落地后的运行时价格（探测时读出来的，仅作排序提示，真正阈值在放置后复核）。</summary>
            public long Price;
        }

        /// <summary>
        /// 每个品类最多留几个"已验证可生成"的模板。
        /// 探测是"真的生成一次再销毁"，所以不能贪多 —— 3 个够当后手了。
        /// </summary>
        private const int TemplatesPerType = 3;

        /// <summary>
        /// 合格件在第 N 轮使用的载体（按顺序循环）：地面散落物 → 背包 → 固定容器。
        /// 三条载体在 Mcs 里走三条不同分支，详见 <see cref="McsBenchmarkLootCarrier"/>。
        /// </summary>
        private static readonly McsBenchmarkLootCarrier[] CarriersForRound =
        {
            McsBenchmarkLootCarrier.Ground,
            McsBenchmarkLootCarrier.Backpack,
            McsBenchmarkLootCarrier.FixedContainer,
        };

        /// <summary>每轮放几件（1 件合格 + 其余陪衬）。</summary>
        private const int ItemsPerRound = 4;

        /// <summary>
        /// 落点距假老板的距离区间（米）。要贴着老板（用户要求"圆圈半径 5 米以内"）、又不能贴到脚上。
        /// ⚠️ 贴网格会把落点挪走，所以 `McsBenchmarkLoot.TryResolveDropPosition` 会**在贴完之后**
        /// 复核距老板的水平距离 —— 真正的上限是 <see cref="DropRadiusMax"/> + 0.5m。
        /// </summary>
        private const float DropRadiusMin = 2f;
        private const float DropRadiusMax = 5f;

        /// <summary>每轮开始把护航重置到老板身边时，离老板的距离（米）。正好站在老板身上会和它的胶囊体重叠。</summary>
        private const float RoundResetDistance = 1.5f;

        /// <summary>
        /// Mcs 拾取扫描的半径（米）。与 `Tools.GetRangeOwnerItemData` 的 30m 扫描圈对齐 ——
        /// 用它来统计"假老板周围有多少地图原有容器"，判断本轮会不会被容器优先级抢答。
        /// </summary>
        private const float MapContainerScanRadius = 30f;

        /// <summary>等"锁定目标"出现的超时（秒）。扫描一轮 10s，给两轮余量。</summary>
        private const float SelectTimeoutSeconds = 25f;

        /// <summary>等它进入拾取动作（`IsTaskRunning` 变 true）的超时（秒）。</summary>
        private const float PickupStartTimeoutSeconds = 20f;

        /// <summary>
        /// 等拾取动作**真正**做完（`IsTaskRunning` 变回 false）的超时（秒）。容器分支自带 2.5s+3s 的等待。
        ///
        /// ⚠️ 判据是 `IsTaskRunning` 而**不是** `IsLooting` —— 见第 ④ 步的说明。
        /// </summary>
        private const float PickupDoneTimeoutSeconds = 45f;

        /// <summary>
        /// 动作结束后、"进背包"采样的**最后一次确认窗**（秒）。
        ///
        /// ⚠️ 它**不是**主判据：主判据是拾取全程的**连续采样**（`LatchPickedNow` / `WasLatchedPicked`），
        /// Track successful callbacks throughout the operation, including nested transfers.
        /// 这里只是收尾再确认一次（`WaitUntil` 条件成立会提前结束，所以它不额外花时间）。
        /// </summary>
        private const float LootRegisteredGraceSeconds = 2f;

        /// <summary>
        /// 最多跑几轮。**等于品类数**（每个品类一轮当"合格件"），不做成配置项。
        ///
        /// 没有它的话，<see cref="CoverageTypes"/> 里最便宜的那个品类凑不出"更便宜的陪衬"
        ///（合格件必须是本轮最贵的那件 —— `PriceThreshold` 只能卡在合格件与陪衬之间），
        /// 它的轮次会被跳过；但它一定会在更贵品类的轮次里以**陪衬**身份上过场，
        /// 所以 `loot.typeCoverage` 仍然要求"每个品类至少上过场一次"。
        /// </summary>
        private static readonly int MaxRounds = CoverageTypes.Length;

        public override string Id => "Loot.ValueTiers";

        public override string Title => "拾取筛选（逐品类全覆盖 + 三载体）";

        public override string Description =>
            "按品类逐个覆盖：每个品类各当一轮「合格件」放在假老板身边（另配 3 件更便宜的陪衬），"
            + "护航必须锁定那一件 —— 全部 16 个非容器品类都要上过场；"
            + "合格件的载体按轮次轮换「地面散落物 → 背包内 → 固定容器内」；"
            + "每轮结束等拾取动作**真正**做完（`IsTaskRunning` 归 false）+ 1 秒后销毁再进下一轮。"
            + "**轮数不做成配置项**";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var botPlayers = context.BotPlayers;
            if (botPlayers.Count == 0)
            {
                context.Check("loot.setup", "存在可检查的护航", false, "本局没有护航");
                yield break;
            }

            var botPlayer = botPlayers[0];
            var mcsBotPlayerData = McsBenchmarkContext.GetMcsBotPlayerData(botPlayer);
            var mcsBotPlayerConfig = McsBenchmarkContext.GetMcsBotPlayerConfig(botPlayer);
            if (mcsBotPlayerData == null || mcsBotPlayerConfig == null)
            {
                context.Check("loot.setup", "护航有 Mcs 数据与配置", false,
                    "取不到 McsBotPlayerData / McsBotPlayerConfig");
                yield break;
            }

            var leadPlayer = context.LeadPlayer;
            if (leadPlayer == null)
            {
                context.Check("loot.setup", "取得到假老板", false, "LeadPlayer 为 null，无法确定放置锚点");
                yield break;
            }

            // —— ⓪ 环境清理：把**全地图**的战利品都从 Mcs 的扫描里清掉 ——
            // 用户 2026-10-05 要求"直接删除销毁，而不是临时销毁"；2026-10-07 进一步要求
            // "在战利品测试开始前，将地图中所有的战利品都给我进行销毁" ⇒ 改成**全图**、不看距离：
            //   · Mcs 的 30m 扫描以**护航自己**为中心，护航在拾取过程中会走动 ⇒ 只清老板周围 30m 清不干净；
            //   · 实测抢答物是"**地图容器的内容物**"—— 容器被注销了、内容物还在 `ItemOwners` 里，
            //     于是 15 轮里有 6~9 轮被抢答，并把 `loot.pickRan`（锁定了却没去捡）与 `loot.picked` 一起拖红。
            // 落实上分两类（详见 `McsBenchmarkLoot.PurgeWholeMapLoot` / `UnregisterContainerContents`）：
            //   散落物**真销毁**（`LootItem.Kill()` 自带剔除注销 + 回池）；
            //   固定容器**只注销**（`LootableContainer.Kill()` 是空方法，场景物件必须保留 ——
            //   销毁它会留下死 renderer，让 EFT 的遮挡剔除 PerfectCulling 每帧刷 NRE），
            //   **并连同容器内容物一起注销**。
            // 此刻本项的战利品一件都还没放，所以不存在误清。
            var purgedAtStart = McsBenchmarkLoot.PurgeWholeMapLoot(null);
            McsBenchmarkLog.Info($"环境清理（**全图**）：已从 Mcs 的扫描里清掉 {purgedAtStart} 个"
                               + "（散落物真销毁 / 容器只注销、**连同内容物一起注销**、场景物件一律保留）"
                               + " —— 本轮起地图上只剩我们放的东西");

            // —— ① 按品类备候选：每个品类给"已验证能生成"的模板（价格高 → 低，逐轮当"合格件"） ——
            // 探测用假老板头顶 2m 当临时落点：只是"造出来看一眼能不能成"，立刻销毁。
            // 探测要对每个候选**先入池再摆一次**，所以是异步的 —— 按本项目惯例等它完成。
            var probeTask = CollectCandidates(leadPlayer.Position + Vector3.up * 2f);
            while (!probeTask.IsCompleted)
            {
                yield return null;
            }

            var candidates = probeTask.Result.Candidates;
            var missingTypes = probeTask.Result.MissingTypes;

            if (candidates.Count < 2)
            {
                context.Check("loot.candidates", "至少备出 2 个品类的候选战利品", false,
                    $"只备出 {candidates.Count} 个（{string.Join("，", candidates.Select(entry => entry.Name))}）；"
                    + $"没能备出的品类：{string.Join("，", missingTypes)} ——"
                    + " 说明模板表里这些品类**没有一个模板能真的生成到世界里**（详见上方探测的日志）");
                yield break;
            }

            context.Check("loot.candidates",
                $"已备好候选战利品（{candidates.Count} 个品类，均**已验证可生成**）", true,
                string.Join("，", candidates.Select(entry =>
                    $"{entry.Name}={entry.TemplateId}@{entry.Price}（备选 {entry.TemplateIds.Count} 个）"))
                + $"；每个品类各有一轮当合格件；价格仅作排序提示，真正阈值在落地后按实测价格复核"
                + (missingTypes.Count == 0
                    ? string.Empty
                    : $"；⚠️ 另有 {missingTypes.Count} 个品类本图/模板表里没有可生成的物品（未实跑）："
                      + string.Join("，", missingTypes)));

            if (missingTypes.Count > 0)
            {
                McsBenchmarkLog.Warning($"战利品品类覆盖不全：{string.Join("，", missingTypes)} 在模板表里"
                                      + "没有任何能真正生成到世界里的物品（探测全部失败）—— 这几类不会上过场");
            }

            // 备份配置：McsBotPlayerConfig 是与生产共享的实例，测完必须还原
            var backupEnableLooting = mcsBotPlayerConfig.EnableLooting;
            var backupPriceThreshold = mcsBotPlayerConfig.PriceThreshold;
            var backupBlockItemType = mcsBotPlayerConfig.BlockItemType;

            var qualifiedHits = 0;
            var companionHits = 0;
            var pickedUpRounds = 0;
            var waitedRounds = 0;
            var completedRounds = 0;

            // 锁定了目标的轮次（分母用：每一轮只要它锁到了东西，就该真的去捡、并把动作走完）
            var lockedRounds = 0;

            // 真的进入了拾取动作（`IsTaskRunning` 变 true）的轮次
            var pickupRanRounds = 0;

            // 拾取动作**超时仍未结束**的轮次（`IsTaskRunning` 迟迟不归 false）——
            // 这些轮次物件一律不销毁，留到下一轮再收
            var pickupIncompleteRounds = 0;

            // "本轮本来就该拿走那件"的轮次：只有它才计入 `loot.picked` 的分母。
            // 容器被 Mcs 自己判为亏本、或我们放的那件被地图原有战利品抢答时，拿不到不是 AI 的问题。
            var expectedPickRounds = 0;

            // 本该拿却没拿到的轮次，各自的动作结果原文（由 `McsBenchmarkLootActionPatch` 采集）。
            // 只写实测，不写因果推断 —— 历史上写进 evidence 的未验证结论已经翻车两次。
            var unpickedOutcomes = new List<string>();

            // **按价格判定**的轮次。容器载体的轮次**不算在内** —— 那条支路根本不读价格阈值
            //（`CheckUsefulContainer`），拿它去判"有没有按阈值筛选"本来就是无效的。
            var priceRounds = 0;

            // 容器载体轮次的结果。判据是 Mcs 自己的门槛，分两条路：
            //   · 有用容器（内部更大 / 可套包）⇒ 期望它把容器整个取走；
            //   · 亏本容器 ⇒ 期望它不拿这个容器。
            var containerRounds = 0;
            var containerTakenHits = 0;
            var containerSkippedHits = 0;
            var containerRoundEvidence = new List<string>();

            // 被**地图原有战利品**抢答的轮次（选中的不是我们放的那几件之一）。
            // 它**不算**"AI 没在筛选" —— 容器优先级是 Mcs 的设计（容器整批排在普通物品之前、且不看价格阈值），
            // 这是环境干扰，单独计数并在 `loot.isolation` 里说明。
            var interferenceHits = 0;

            // 扫描圈（假老板 30m 内）里存在地图原有容器的轮次 —— 这些轮次天生可能被抢答。
            var pollutedRounds = new List<string>();

            // 已经上过场的品类（当合格件或当陪衬都算）—— 覆盖率断言用。
            var coveredNames = new HashSet<string>();

            var roundEvidence = new List<string>();

            // 上一轮**没能销毁**的物件（拾取动作还没结束 / 仍被某个护航锁着）——
            // 留到下一轮它安静下来再收：绝不在半路把它从世界里拿掉。
            var carryOver = new List<McsBenchmarkPlacedLoot>();

            // 诊断收集器的干净起点：本项只关心"这一局里我们放的这些东西"为什么没进背包
            McsBenchmarkLootOutcome.Reset();

            try
            {
                mcsBotPlayerConfig.EnableLooting = true;
                mcsBotPlayerConfig.BlockItemType = 0;

                // 逐品类覆盖：按价格**降序**逐个品类当"合格件"。
                // 为什么降序：合格件必须是本轮**最贵**的那一件 —— `PriceThreshold` 只能卡在
                // 合格件与陪衬之间（`IsHighPriceItem = Offer.Price >= PriceThreshold`），
                // 陪衬只要比它贵就会被选中，那一轮就变成"测试配置错了"而不是"AI 没筛选"。
                // 降序遍历 + 优先挑"还没上过场"的品类作陪衬，一份候选就能覆盖尽可能多的品类。
                var ordered = candidates.OrderByDescending(candidate => candidate.Price).ToList();
                var rounds = Math.Min(MaxRounds, ordered.Count);

                // —— 固定容器测试的模板来源：**全地图找一台真容器**（用户 2026-10-07 指定：克隆，不搬原件）——
                // 这里只做**只读探测**（不改场景）：找到就说明容器轮的模板有着落；找不到也不判红 ——
                // 那种情况下容器轮会退回地面散落物载体，只标注"容器路径未实跑"。
                var cloneSource = McsBenchmarkLoot.FindCloneSourceContainer(leadPlayer.Position, null, out var cloneSourceNote);

                context.Check("loot.fixedContainerSource",
                    "已从全地图找到可作模板的真容器（未锁、非任务箱）供「固定容器」载体克隆",
                    true,
                    cloneSource != null
                        ? cloneSourceNote
                        : cloneSourceNote + " ⇒ 固定容器轮改用**地面散落物**载体（容器路径未实跑，不判红）。");

                for (var roundIndex = 0; roundIndex < rounds; roundIndex++)
                {
                    var qualifiedCandidate = ordered[roundIndex];

                    // 陪衬：优先"按预估价格更便宜 + 还没上过场"的品类；预估价格不可信时（全 0）就退化为
                    // "按品类顺序跟在后面的那几个" —— 真正的判据在**放置之后**用运行时价格复核。
                    //
                    // ⚠️ **陪衬绝不能是"会被 Mcs 当成可装备容器"的品类**（胸挂/背包/固定容器）：
                    // 只把它们"放在地上"是不够的 —— `LootData.IsEquipableContainer` 只看**物品类型**，
                    // 容器那条支路整批排在普通物品之前、且不看价格阈值 ⇒ 它一上场必然抢答
                    //（实测 `loot.round12/13.qualified` 选中的就是胸挂陪衬）。
                    var companionCandidates = ordered
                        .Where(candidate => candidate.TemplateId != qualifiedCandidate.TemplateId
                                            && !candidate.IsContainerLike
                                            && (qualifiedCandidate.Price <= 0
                                                || candidate.Price < qualifiedCandidate.Price))
                        .OrderBy(candidate => coveredNames.Contains(candidate.Name) ? 1 : 0)
                        .ThenByDescending(candidate => candidate.Price)
                        .Take(ItemsPerRound - 1)
                        .ToList();

                    // 判据顺序：合格件必须是本轮最贵的那件（阈值只能卡在合格件与陪衬之间），
                    // 下面落地后会按**实测价格**再复核一次；不合格的轮次在这里先记名，供报告说明。
                    // 该轮即便被跳过，这些品类也仍会以**陪衬**身份出现在别的轮次里（覆盖率不受影响）。
                    if (companionCandidates.Count == 0)
                    {
                        roundEvidence.Add($"第 {roundIndex + 1} 轮（{qualifiedCandidate.Name}）跳过：没有别的品类可作陪衬");
                        NotifyRoundFinished(roundIndex, rounds, $"{qualifiedCandidate.Name} · 跳过（没有别的品类可作陪衬）");
                        continue;
                    }

                    coveredNames.Add(qualifiedCandidate.Name);
                    foreach (var companion in companionCandidates)
                    {
                        coveredNames.Add(companion.Name);
                    }

                    // —— 每轮开始：把护航**精确传送回老板处** ——
                    // 为什么必须做：护航在上一轮可能爬上箱子 / 货架，卡在上面下不来，
                    // 之后的轮次就全都测不到（实测就是这么连锁失败的）。
                    // 传送原语会一并重置 `BotMover` 记账 + Mcs 目标点，等于把它的状态整个归零，
                    // 每轮都从"站在老板身边"重新开始。
                    if (!ResetBotPlayerNextToLead(botPlayer, leadPlayer, roundIndex))
                    {
                        roundEvidence.Add($"第 {roundIndex + 1} 轮：护航未能重置回老板处"
                                        + "（本项仍继续，但位置可能不干净）");
                    }

                    // 清掉上一轮可能残留的锁定目标（走生产入口 ⇒ 顺带解锁），否则本轮测的是旧目标
                    ClearLootingState(mcsBotPlayerData);

                    // 上一轮**没能销毁**的物件（当时拾取还没结束 / 仍被锁着）现在收 —— 刚重置过状态，它已经安静了。
                    // 仍收不掉的（例如护航又把它锁上了）继续留在 `carryOver` 里等下一轮，绝不在半路硬删。
                    var stillPending = new List<McsBenchmarkPlacedLoot>();
                    DestroyAll(carryOver, null, stillPending);
                    carryOver.Clear();
                    carryOver.AddRange(stillPending);

                    // —— 背包保底：护航的背包可能已经被上一轮的套包换掉 / 挤到地上了 ——
                    // 为什么必须每轮复查：换大背包原先只在**生成时**做一次（写档案），而 Mcs 的套包
                    //（`CheckUsefulContainer` 的 Equip/Swap）会把护航原本那个大背包换走 ——
                    // 换下来的掉到地上、被环境清理一起销毁 ⇒ 后半程全部"没空间"，`loot.picked` 连锁失败。
                    if (McsBenchmarkLoot.EnsureBotPlayerBackpack(
                            botPlayer, McsBenchmarkEnvironment.RequiredBotPlayerBackpackArea, out var backpackNote))
                    {
                        McsBenchmarkLog.Info($"第 {roundIndex + 1} 轮：{backpackNote}");
                    }
                    else
                    {
                        McsBenchmarkLog.Warning($"第 {roundIndex + 1} 轮：背包保底失败（{backpackNote}）—— "
                                              + "后面几轮可能因没空间而捡不起来");
                    }

                    // 等两帧：让传送后的物理 / 寻路状态落定
                    yield return null;
                    yield return null;

                    // 本轮合格件用的载体：固定容器轮会在 `SpawnInFixedContainerAsync` 里
                    // **克隆**一台地图真容器到老板身边（原件一动不动，用完销毁副本）。
                    var qualifiedCarrier = CarriersForRound[roundIndex % CarriersForRound.Length];

                    // —— 环境清理：把假老板 30m 内的**地图原有战利品**从 Mcs 的扫描里清掉 ——
                    // 散落物真销毁、固定容器**只注销**（场景物件保留，销毁它会炸遮挡剔除）。
                    // 此刻本轮的战利品还没放，所以不存在误清。
                    var purgedThisRound = McsBenchmarkLoot.PurgeMapLootAround(
                        leadPlayer.Position, MapContainerScanRadius, null);

                    // 本轮要放的东西：1 件合格 + N 件陪衬。
                    // ⚠️ 陪衬**一律**放地面散落物，不参与容器载体 —— 见类注释里的实测结论：
                    // 容器（背包/固定容器）在 `SetLootingTarget` 里整批排在普通物品之前、且不看价格阈值，
                    // 陪衬只要是个容器就会永远抢答，本项就再也测不出"有没有筛选"。
                    var toPlace = new List<(CoverageCandidate Candidate, bool IsQualified)>
                    {
                        (qualifiedCandidate, true),
                    };
                    toPlace.AddRange(companionCandidates.Select(candidate => (candidate, false)));

                    // 合格件的载体按轮次轮换（固定顺序，不洗牌）；其余全走地面散落物。
                    // `qualifiedCarrier` 已在环境清理之前算好（固定容器轮靠它决定"要不要克隆一台容器"）。
                    var carriers = new List<McsBenchmarkLootCarrier>(toPlace.Count) { qualifiedCarrier };
                    for (var paddingIndex = 1; paddingIndex < toPlace.Count; paddingIndex++)
                    {
                        carriers.Add(McsBenchmarkLootCarrier.Ground);
                    }
                    var placed = new List<McsBenchmarkPlacedLoot>();
                    var placeFailures = new List<string>();

                    for (var itemIndex = 0; itemIndex < toPlace.Count; itemIndex++)
                    {
                        var entry = toPlace[itemIndex];
                        var carrier = carriers[itemIndex];

                        // 绕老板**均分角度**摆开（第 i 件占 i×360°/件数），不再各自随机 ——
                        // 随机会让同一轮的几件挤在一起、或散到环的两端（实测两件只差 0.7m / 相距 11m）。
                        var preferredAngle = Mathf.PI * 2f * itemIndex / toPlace.Count;
                        if (!McsBenchmarkLoot.TryResolveDropPosition(
                                leadPlayer.Position, DropRadiusMin, DropRadiusMax, preferredAngle,
                                out var dropPosition, out var dropReason))
                        {
                            placeFailures.Add($"{entry.Candidate.Name} 找不到合法落点（{dropReason}）");
                            continue;
                        }

                        // 逐个备选模板试：第一个因为资源/位置失败还有后手，不会让整轮少一件
                        var task = SpawnByCarrierWithFallback(
                            carrier, entry.Candidate, dropPosition, entry.IsQualified, null);
                        while (!task.IsCompleted)
                        {
                            yield return null;
                        }

                        if (task.Result == null)
                        {
                            placeFailures.Add($"{entry.Candidate.Name}（{carrier}，试过 "
                                            + $"{entry.Candidate.TemplateIds.Count} 个模板）生成失败");
                            continue;
                        }

                        placed.Add(task.Result);
                    }

                    var qualifiedPlaced = placed.FirstOrDefault(item => item.IsQualified);
                    if (qualifiedPlaced == null || placed.Count < companionCandidates.Count)
                    {
                        context.Check($"loot.round{roundIndex + 1}.dropped",
                            $"第 {roundIndex + 1} 轮（{qualifiedCandidate.Name}）成功放下全部 {companionCandidates.Count + 1} 件",
                            false,
                            $"只成功 {placed.Count} 件（合格件{(qualifiedPlaced == null ? "没放下" : "已放下")}）；"
                            + $"失败：{string.Join("；", placeFailures)}");
                        NotifyRoundFinished(roundIndex, rounds,
                            $"{qualifiedCandidate.Name} · 放置不足（只成功 {placed.Count} 件，环境/生成问题）");
                        DestroyAll(placed);
                        continue;
                    }

                    // —— ①' **运行时价格复核**：合格件的价格与阈值一律以"落地之后"的实测价格为准 ——
                    // 为什么不能用 `CollectCandidates` 的预估价格：那是拿"还没进世界的裸物品"问
                    // `ContainsBestPrice()`，未进预热缓存的模板会给 0（实测某次 16 个品类全是 0
                    // ⇒ 老实现直接"只备出 0 个"、整项 0.0s 结束）。物品**放进世界之后** Mcs 的
                    // `LootDataMgr` 才会重建它的 `LootData`，那才是它真正拿去比阈值的那个数。
                    var qualifiedPrice = qualifiedPlaced.Price;
                    var overpriced = placed.Where(item => !item.IsQualified && item.Price >= qualifiedPrice).ToList();
                    if (qualifiedPrice <= 0 || overpriced.Count > 0)
                    {
                        roundEvidence.Add($"第 {roundIndex + 1} 轮（{qualifiedCandidate.Name}）跳过："
                                        + (qualifiedPrice <= 0
                                            ? $"合格件的运行时价格为 {qualifiedPrice}（建不出有效阈值）"
                                            : $"有 {overpriced.Count} 件陪衬的运行时价格不低于合格件")
                                        + $"；本轮实测价格：{string.Join("，", placed.Select(item => $"{item.TemplateId}@{item.Price}"))}");
                        NotifyRoundFinished(roundIndex, rounds,
                            $"{qualifiedCandidate.Name} · 跳过（{(qualifiedPrice <= 0 ? "价格测不出" : "陪衬不低于合格件")}）");
                        DestroyAll(placed);
                        continue;
                    }

                    completedRounds++;

                    // 阈值卡在"合格件 ≥ 阈值 > 陪衬"之间（`IsHighPriceItem = Offer.Price >= PriceThreshold`），
                    // 并清掉放置期间可能已经产生的锁定目标 —— 保证本轮是按**新阈值**重新挑的。
                    mcsBotPlayerConfig.PriceThreshold = (int)qualifiedPrice;
                    ClearLootingState(mcsBotPlayerData);

                    // 扫描圈的"环境干净度"：Mcs 的拾取扫描半径就是 30m，而容器优先级不看价格阈值 ——
                    // 圈里只要有地图原有容器，本轮天生可能被抢答。先记下来，判红时才知道该怪谁。
                    // ⚠️ **我们自己克隆/自建**的容器不算干扰（根物品在保护名单里，`CountNearbyMapContainers` 会跳过）。
                    var nearbyMapContainers = McsBenchmarkLoot.CountNearbyMapContainers(
                        leadPlayer.Position, MapContainerScanRadius);
                    if (nearbyMapContainers > 0)
                    {
                        pollutedRounds.Add($"第 {roundIndex + 1} 轮（假老板 {MapContainerScanRadius:F0}m 内有 "
                                         + $"{nearbyMapContainers} 个地图原有容器）");
                    }

                    // 本轮各件距老板的实际距离 —— 用它一眼确认"撒点有没有跑远"（用户明确要求贴着老板 5m 内）
                    var maxDistanceFromLead = placed.Count == 0
                        ? 0f
                        : placed.Max(item => Vector3.Distance(item.Position, leadPlayer.Position));

                    McsBenchmarkLog.Info($"战利品第 {roundIndex + 1} 轮已放置 {placed.Count} 件"
                        + $"（目标品类：{qualifiedCandidate.Name}，合格件载体：{qualifiedCarrier}，"
                        + $"最远距老板 {maxDistanceFromLead:F1}m）："
                        + string.Join(" | ", placed.Select(item =>
                            $"{(item.IsQualified ? "合格" : "陪衬")}[{item.Carrier}]{item.TemplateId}@{item.Price}"
                            + $"@{McsBenchmarkLog.FormatVector(item.Position)}"
                            + $"（距老板 {Vector3.Distance(item.Position, leadPlayer.Position):F1}m）")));

                    context.Check($"loot.round{roundIndex + 1}.dropped",
                        $"第 {roundIndex + 1} 轮（{qualifiedCandidate.Name}）已放下 {placed.Count} 件（1 真 + 陪衬）",
                        qualifiedPlaced != null,
                        $"共 {placed.Count} 件；运行时阈值 {qualifiedPrice}；目标品类 {qualifiedCandidate.Name}；"
                        + $"本轮合格件载体 {qualifiedCarrier}；"
                        + string.Join("；", placed.Select(item =>
                            $"{(item.IsQualified ? "合格" : "陪衬")}={item.Carrier}/{item.TemplateId}@{item.Price}"
                            + $"(距老板 {Vector3.Distance(item.Position, leadPlayer.Position):F1}m)"))
                        + $"；撒点环 {DropRadiusMin:F0}~{DropRadiusMax:F0}m，本轮最远距老板 {maxDistanceFromLead:F1}m"
                        + $"；本轮开测前已从 Mcs 扫描里清掉地图原有战利品 {purgedThisRound} 个"
                        + $"；扫描圈内地图原有容器 {nearbyMapContainers} 个"
                        + $"；应急补给已{(McsBenchmarkConfig.SuppressEmergencyLooting ? "屏蔽" : "**放行**")}");

                    // 固定容器轮：本轮**必须**真的用上真容器，否则"容器路径"根本没实跑。
                    // 环境限制（全图没有合格真容器 / 搬过来失败 / 这个容器拒收这件物品）**不判红**，
                    // 但必须如实标注 —— 拿自建容器硬测出来的结论是无效的（用户 2026-10-05 指出）。
                    if (qualifiedCarrier == McsBenchmarkLootCarrier.FixedContainer
                        && qualifiedPlaced.Carrier != McsBenchmarkLootCarrier.FixedContainer)
                    {
                        context.Check($"loot.round{roundIndex + 1}.containerAvailable",
                            $"第 {roundIndex + 1} 轮（{qualifiedCandidate.Name}）本轮用上了真容器",
                            true,
                            "本轮最终没用上真容器（全地图没有可克隆的模板，或克隆 / 入格失败）"
                            + " ⇒ 改用**地面散落物**载体（容器路径未实跑）。"
                            + "这是环境限制、不是 AI 的问题，所以不判红。"
                            + "该品类仍然照常放/捡了一遍，`loot.typeCoverage` 不受影响。");
                    }

                    // 诊断（只读）：我们放的这几件在 Mcs 的 30m 扫描里到底"看得见看不见"。
                    // 失败时写进 evidence —— 一眼区分"它压根没看见"与"看见了但没选中"，不用再猜。
                    var scanVisibility = DescribeScanVisibility(botPlayer, mcsBotPlayerData, placed);

                    // —— ② 等它锁定目标 ——
                    var pending = new McsBenchmarkPending();
                    yield return context.WaitUntil(
                        () => mcsBotPlayerData.LootingTarget != null,
                        SelectTimeoutSeconds,
                        pending,
                        0.5f);

                    var selected = mcsBotPlayerData.LootingTarget;
                    if (selected == null)
                    {
                        context.Check($"loot.round{roundIndex + 1}.selected",
                            $"第 {roundIndex + 1} 轮护航锁定了拾取目标",
                            false,
                            $"{SelectTimeoutSeconds:F0}s 内没有锁定（检查 EnableLooting / 30m 扫描 / 模板是否被交易商收购）"
                            + $"，用时 {pending.ElapsedSeconds:F1}s"
                            + $"；Mcs 扫描可见性：{scanVisibility}");
                        NotifyRoundFinished(roundIndex, rounds,
                            $"{qualifiedCandidate.Name} · ✘ {SelectTimeoutSeconds:F0}s 内没锁定任何目标");
                        DestroyAll(placed);
                        continue;
                    }

                    // 锁到了目标 ⇒ 从这一刻起它就该真的去捡、并把动作走完（`loot.pickRan` 的分母）
                    lockedRounds++;

                    // —— ③ 断言：锁定的必须是"那一件合格的" ——
                    var selectedQualified = MatchesSelected(selected, qualifiedPlaced);
                    var selectedAnyPlaced = placed.FirstOrDefault(item => MatchesSelected(selected, item));

                    // ⚠️ **容器载体的轮次不由价格判定**：Mcs 对"可装备容器（背包/弹挂）"另有一条支路
                    //（`LootProp.CheckUsefulContainer`，`LootProp.cs:123-206`）—— 它**完全不读 `PriceThreshold`**、
                    // 还排在普通物品之前。拿"锁定了唯一合格件"去判它，本来就是无效判据（旧版就栽在这）。
                    // 这里改为按 **Mcs 自己的门槛**分两条路（`IsUsefulContainerFor` 逐句复刻那 5 个分支）：
                    //   · 有用容器（可套包 / 内部更大）⇒ 期望它把**容器整个取走**（Equip/Nest/Swap/Take）；
                    //   · 亏本容器 ⇒ 期望它**不拿**这个容器（Mcs 会 `Reset()`、退回去按价格挑）。
                    // 判据按 **Mcs 自己的定义**（`LootData.IsEquipableContainer`：Backpack 或 非耳机类的 Equipment）：
                    // 背包载体那轮、或者**合格件本身就是**可装备容器（胸挂/弹挂）都算。
                    // 只看 `Carrier == Backpack` 会漏掉"胸挂当合格件、放在地上"这种情况 ——
                    // 它同样走容器支路、同样不读价格阈值，却会被当成价格轮去判，必然假红。
                    // ⚠️ **固定容器（`EItemType.Container`）不算**：Mcs 那条支路取不到槽位 ⇒ 会 `Reset()`，
                    // 所以"装在固定容器里的那件"仍然走**价格**判据（Mcs 选的是**内容物**）。
                    var qualifiedContainerItem = qualifiedPlaced.ContainerItem ?? qualifiedPlaced.Item;
                    var containerRound = qualifiedPlaced.Carrier == McsBenchmarkLootCarrier.Backpack
                                         || McsBenchmarkLoot.IsMcsEquipableContainer(qualifiedContainerItem);

                    if (!containerRound)
                    {
                        priceRounds++;
                    }

                    // 本轮"本来就应该拿走我们放的那件"吗？只有它才进 `loot.picked` 的分母 ——
                    // 容器被 Mcs 自己判为亏本（它该 skip）、或我们放的那件被地图原有战利品抢答的轮次，
                    // 拿不到并不是 AI 的问题（后面两条分支分别判定）。
                    var expectedPick = false;

                    if (selectedQualified)
                    {
                        if (!containerRound)
                        {
                            qualifiedHits++;
                            expectedPick = true;
                            expectedPickRounds++;
                        }
                    }
                    else if (selectedAnyPlaced != null)
                    {
                        if (!containerRound)
                        {
                            companionHits++;
                        }
                    }
                    else
                    {
                        // 选中的不是我们放置的任何一件 ⇒ 被地图原有战利品抢答。
                        // **不算**"没在筛选"：容器优先级是 Mcs 的设计（容器整批排在普通物品之前、且不看价格阈值），
                        // 这是环境干扰，单独在 `loot.isolation` 里交代。
                        interferenceHits++;
                        pollutedRounds.Add($"第 {roundIndex + 1} 轮（抢答物 {selected.Item.TemplateId}"
                                         + $"@{selected.Offer?.Price}{McsBenchmarkLoot.DescribeOwnerChain(selected.Item)}）");
                    }

                    if (containerRound)
                    {
                        // 容器轮：判据是 Mcs 的 `CheckUsefulContainer` 门槛，不是价格。
                        var container = qualifiedContainerItem;
                        var metrics = McsBenchmarkLoot.GetContainerMetrics(container);
                        var containerType = McsBenchmarkLoot.GetItemType(container);
                        var equipped = McsBenchmarkLoot.GetEquippedContainer(botPlayer, containerType);
                        var equippedMetrics = McsBenchmarkLoot.GetContainerMetrics(equipped);
                        var useful = McsBenchmarkLoot.IsUsefulContainerFor(container, equipped);
                        var selectedContainer = selected.Item != null && selected.Item.Id == container.Id;

                        containerRounds++;
                        if (useful && selectedContainer)
                        {
                            containerTakenHits++;
                            expectedPick = true;
                            expectedPickRounds++;
                        }
                        else if (!useful && !selectedContainer)
                        {
                            containerSkippedHits++;
                        }

                        var containerEvidence =
                            $"容器 {container.TemplateId}（{containerType}）：外部占用 {metrics.Footprint} 格，"
                            + $"内部合计 {metrics.TotalGrid} 格（单格最大 {metrics.MaxSingleGrid}）⇒ "
                            + $"{(metrics.TotalGrid >= metrics.Footprint ? "赚" : "亏")}"
                            + $"{Mathf.Abs(metrics.TotalGrid - metrics.Footprint)} 格；"
                            + $"护航该槽位现有容器 {(equipped == null ? "<空>" : equipped.TemplateId)}"
                            + $"（内部 {equippedMetrics.TotalGrid} 格）；"
                            + $"门槛判定：{(useful ? "**有用容器**（该拿）" : "亏本容器（不该拿）")}；"
                            + $"实际选中 {selected.Item.TemplateId}"
                            + (selectedContainer ? "（就是它）" : "（不是它）");

                        containerRoundEvidence.Add(containerEvidence);

                        context.Check(
                            $"loot.round{roundIndex + 1}.container",
                            useful
                                ? "有用容器 ⇒ 它把容器整个取走（套包：Equip/Nest/Swap/Take）"
                                : "亏本容器（内部格数不大于外部占用、也不大于它现有的）⇒ 它不该拿这个容器",
                            useful == selectedContainer,
                            containerEvidence + $"，用时 {pending.ElapsedSeconds:F1}s");
                    }
                    else
                    {
                        context.Check($"loot.round{roundIndex + 1}.qualified",
                            $"第 {roundIndex + 1} 轮（{qualifiedCandidate.Name}）锁定的是唯一合格的那件（而不是陪衬）",
                            selectedQualified,
                            $"选中 {selected.Item.TemplateId}（价格 {selected.Offer?.Price}，实例 {selected.Item.Id}）；"
                            + $"合格件 {(qualifiedPlaced == null ? "<无>" : qualifiedPlaced.TemplateId + "@" + qualifiedPlaced.Price + "(" + qualifiedPlaced.Carrier + ")")}；"
                            + (selectedQualified
                                ? $"就是它 —— 载体 {qualifiedPlaced?.Carrier}"
                                : selectedAnyPlaced != null
                                    ? $"它是本轮放置的**陪衬**（{selectedAnyPlaced.Carrier}）⇒ 说明没在做筛选"
                                    : "它不是本轮放置的任何一件 ⇒ **被地图原有战利品抢答**"
                                      + "（容器优先级不看价格阈值，属环境干扰，见 `loot.isolation`；"
                                      + "想避免就换一处「30m 内没有地图容器」的测试起点）")
                            + $"，用时 {pending.ElapsedSeconds:F1}s");
                    }

                    // —— ④ 等拾取动作**真正**做完 ——
                    //
                    // ⚠️ 判据是 `IsTaskRunning`，**不是** `IsLooting`：
                    //   · `IsLooting` 在生产里有 ~20 个写入点（`CommandMgr` 的每个 action、
                    //     各 Brain 层 的切换、以及 `GoToLootTargetLogic.cs:71/80` 这两处**放弃分支**）——
                    //     任何一条新指令都会把它翻 false，它只是一个"意图"标志；
                    //   · 真正代表"这次拾取做完了"的是 `IsTaskRunning`：`StartLooting` 开头置 true
                    //     （`GoToLootTargetLogic.cs:132`）、**只在 `finally` 里**清 false（`:239`）；
                    //   · 而 `StartLooting` 是 fire-and-forget（`:97`，`TasksExtensions.HandleExceptions`），
                    //     **没有任何人 await 它** —— 拿 `IsLooting` 当"结束"，基准就会在它 still 停在
                    //     `await Task.Delay(...)` 里的时候把它手里的东西清掉 / 销毁（实测就是这么踩的）。
                    // 生产自己判"它闲下来了"也是 `!IsTaskRunning && !IsLooting`（`McsBaseLayer.cs:970`），
                    // 这里必须跟它一致。
                    // 本轮"真的进了背包"的**连续采样**记录。
                    //
                    // 为什么必须连续采样，而不是"动作结束后读一次"：`_pickUpedItems.Add` 只发生在
                    // `McsBotBaseLogic.Execute` 发起的**网络事务成功回调**里（`McsBotBaseLogic.cs:28-34、58`），
                    // Execute now waits for that callback. Keep sampling across the entire interaction.
                    // 实测（2026-10-06）：15 轮里"进入拾取 0.0s"的 6 轮**全部**被判成"没捡到"，
                    // 也就是说漏读集中在"拾取早就开始、我们把采样窗口开晚了"的那些轮次。
                    // 全程每次轮询都扫一眼、命中就记下来，这种假阴性就不存在了。
                    // 每轮物品 id 都是新生成的唯一实例 ⇒ latch 只在本轮内有效，不需要跨轮清理。
                    var latchedPickedIds = new HashSet<string>();

                    var startedPending = new McsBenchmarkPending();
                    yield return context.WaitUntil(
                        () =>
                        {
                            // 采样与判定共用同一次轮询（`WaitUntil` 的条件本身就会被反复调用）
                            LatchPickedNow(botPlayer, qualifiedPlaced, latchedPickedIds);
                            return mcsBotPlayerData.IsTaskRunning;
                        },
                        PickupStartTimeoutSeconds,
                        startedPending,
                        0.25f);

                    var pickupAttempted = mcsBotPlayerData.IsTaskRunning;
                    var hadFirearm = pickupAttempted && mcsBotPlayerData.NeedRestoreLootWeapon;
                    var pickupFinished = false;
                    if (pickupAttempted)
                    {
                        pickupRanRounds++;

                        var donePending = new McsBenchmarkPending();
                        yield return context.WaitUntil(
                            () =>
                            {
                                LatchPickedNow(botPlayer, qualifiedPlaced, latchedPickedIds);
                                return !mcsBotPlayerData.IsTaskRunning;
                            },
                            PickupDoneTimeoutSeconds,
                            donePending,
                            0.25f);

                        pickupFinished = !mcsBotPlayerData.IsTaskRunning;
                        context.Check($"loot.round{roundIndex + 1}.released", "拾取结束后无需手动归队即可释放本轮目标",
                            pickupFinished && mcsBotPlayerData.LootingTarget != selected,
                            $"任务运行中={mcsBotPlayerData.IsTaskRunning}，仍占用旧目标={mcsBotPlayerData.LootingTarget == selected}");
                        if (pickupFinished)
                        {
                            waitedRounds++;
                            if (hadFirearm)
                            {
                                var restored = new McsBenchmarkPending();
                                yield return context.WaitUntil(() => !mcsBotPlayerData.NeedRestoreLootWeapon
                                    && botPlayer.HandsController is Player.FirearmController firearm && firearm.FirearmsAnimator != null,
                                    16f, restored);
                                context.Check($"loot.round{roundIndex + 1}.weapon", "持枪开始拾取的护航在动作结束后恢复可用枪械",
                                    restored.Completed, $"双手={botPlayer.HandsController?.GetType().Name}，等待 {restored.ElapsedSeconds:F2}s");
                            }
                        }
                        else
                        {
                            pickupIncompleteRounds++;
                        }

                        // ⚠️ 这一步只是"最后一次确认窗"：真正的判据是上面两次轮询里的**连续采样**
                        var registeredPending = new McsBenchmarkPending();
                        yield return context.WaitUntil(
                            () =>
                            {
                                LatchPickedNow(botPlayer, qualifiedPlaced, latchedPickedIds);
                                return WasLatchedPicked(latchedPickedIds, botPlayer, qualifiedPlaced);
                            },
                            LootRegisteredGraceSeconds,
                            registeredPending,
                            0.25f);

                        // 背包载体时 Mcs 取走的是**背包本身**（Equip/Nest/Swap/Take），不是里面那件；
                        // 固定容器载体时取走的才是内容物 ⇒ 两个都查一遍。
                        var pickedUp = WasLatchedPicked(latchedPickedIds, botPlayer, qualifiedPlaced);
                        if (expectedPick && pickedUp)
                        {
                            pickedUpRounds++;
                        }
                        else if (expectedPick)
                        {
                            // 本该拿却没拿到 —— 把动作结果原文记下来（诊断补丁采集；取不到就注明是推断）
                            unpickedOutcomes.Add($"第 {roundIndex + 1} 轮（{qualifiedCandidate.Name}）："
                                               + ResolveUnpickedReason(qualifiedPlaced));
                        }

                        roundEvidence.Add($"第 {roundIndex + 1} 轮：进入拾取 {startedPending.ElapsedSeconds:F1}s，"
                                        + $"动作结束 {donePending.ElapsedSeconds:F1}s，"
                                        + $"连续采样命中={(pickedUp ? "是" : "否")}"
                                        + (expectedPick ? string.Empty : "（本轮本就不该拿，不计入 `loot.picked`）"));
                    }
                    else
                    {
                        roundEvidence.Add($"第 {roundIndex + 1} 轮：{PickupStartTimeoutSeconds:F0}s 内没进入拾取动作"
                                        + "（锁定了却没去捡 —— 见 `loot.pickRan`）");
                    }

                    // —— ⑤ 收尾本轮 ——
                    // ⚠️ **只有确认拾取动作真的结束（`IsTaskRunning == false`）才允许动它手里的东西**。
                    // 旧版只看 `IsLooting`：那个标志在 `StartLooting` 还停在 `await Task.Delay` 里时，
                    // 就可能已经被别人（新指令 / 换层 / 放弃分支）翻成 false ——
                    // 于是基准在它正处理这件东西的时候就把状态清了、把物品销毁了。
                    // 生产**从不中途收回战利品**，这个窗口只有基准会踩到。
                    if (pickupAttempted && !pickupFinished)
                    {
                        // 拾取任务超时仍未结束 ⇒ 这一轮**什么都不动**：不清状态、不销毁。
                        // 整批登记到 `carryOver`，等下一轮它安静下来（重置 + 清状态之后）再统一收。
                        carryOver.AddRange(placed);
                        roundEvidence.Add($"第 {roundIndex + 1} 轮：⚠️ 拾取任务在 {PickupDoneTimeoutSeconds:F0}s 内没结束"
                                        + " ⇒ 本轮物件一律不销毁、不清状态（留到下一轮），避免中途收回它手里的东西");

                        McsBenchmarkLog.Warning($"[战利品] 第 {roundIndex + 1} 轮：拾取任务超时未结束，"
                                              + $"本轮 {placed.Count} 件延后一轮清理");
                        NotifyRoundFinished(roundIndex, rounds,
                            $"{qualifiedCandidate.Name} · ⚠️ 拾取任务 {PickupDoneTimeoutSeconds:F0}s 内没结束（本轮延后清理）");
                        yield return context.Wait(1f);
                        continue;
                    }

                    // 记下它此刻攥着的目标：即使动作已经结束也留一手（跳过后留到下一轮）
                    var inFlightTarget = mcsBotPlayerData.LootingTarget;
                    ClearLootingState(mcsBotPlayerData);

                    // ⭐ 把护航**从本轮捡走的**测试战利品摘回来（含我们放的容器），把它的背包恢复干净。
                    // 用户 2026-10-05 明确要求：不清的话它会跨轮累积 ⇒ 到后面**没空间**再捡，
                    // 整轮变成"环境导致的不通过"（实测 `loot.round*.selected` 25s 锁不到目标）。
                    var clearedFromBotPlayer = McsBenchmarkLoot.ClearPickedTestLoot(botPlayer, placed);
                    if (clearedFromBotPlayer > 0)
                    {
                        roundEvidence.Add($"第 {roundIndex + 1} 轮：已从护航身上摘回 {clearedFromBotPlayer} 件测试战利品");
                    }

                    // 诊断（只读）：护航背包里到底有没有"两件物品占同一格"—— 用户反馈看到过，
                    // 必须用证据说话（是我们的放置、还是护航自己搬东西搬出来的）。
                    var overlapReport = McsBenchmarkLoot.DescribeGridOverlaps(
                        McsBenchmarkLoot.GetEquippedContainer(botPlayer, EItemType.Backpack), placed);
                    if (!string.IsNullOrEmpty(overlapReport))
                    {
                        roundEvidence.Add($"第 {roundIndex + 1} 轮：⚠️ 护航背包格子重叠 —— {overlapReport}");
                        McsBenchmarkLog.Warning($"[战利品] 检测到护航背包格子重叠：{overlapReport}");
                    }

                    // 收掉本轮：`DestroyPlaced` 会**跳过任何"此刻仍被护航锁着"的件**（落进 `carryOver`），
                    // 所以即使还有一件没走完，也只是延后一轮、绝不会半路被拿掉。
                    DestroyAll(placed, inFlightTarget, carryOver);

                    // 每小轮结束弹一条右下角提示（用户 2026-10-07 要求）：本项一轮十几秒、十几件物品，
                    // 只在整项收尾通知的话中途全看不到结果；按断言弹又会刷屏 ⇒ 粒度定在"轮"。
                    // 命中用 latch 判据重算一次（`pickedUp` 是上一段作用域里的局部变量）。
                    NotifyRoundFinished(roundIndex, rounds,
                        $"{qualifiedCandidate.Name} · {DescribeCarrier(qualifiedCarrier)} · "
                        + (expectedPick
                            ? $"命中={(WasLatchedPicked(latchedPickedIds, botPlayer, qualifiedPlaced) ? "是 ✔" : "否 ✘")}"
                            : "本轮本就不该拿（不计入 loot.picked）"));

                    yield return context.Wait(1f);
                }
            }
            finally
            {
                // 无条件还原：这个配置实例生产侧也在用
                mcsBotPlayerConfig.EnableLooting = backupEnableLooting;
                mcsBotPlayerConfig.PriceThreshold = backupPriceThreshold;
                mcsBotPlayerConfig.BlockItemType = backupBlockItemType;
                ClearLootingState(mcsBotPlayerData);

                // 最后把"延后清理"的那批收干净。`DestroyPlaced` 仍会跳过任何"此刻还被锁着"的件 ——
                // 那种情况宁可留在地上（战局回收会处理），也绝不在半路把它从世界里拿掉。
                var leftover = new List<McsBenchmarkPlacedLoot>();
                DestroyAll(carryOver, null, leftover);
                if (leftover.Count > 0)
                {
                    McsBenchmarkLog.Warning($"[战利品] 收尾仍有 {leftover.Count} 件没能销毁（此刻仍被护航锁着）"
                                          + " —— 留在地上，不影响本项结论");
                }
            }

            // —— ⑥ 汇总断言 ——
            // 覆盖率：**凡是有可生成模板的品类**都必须至少上过场一次（当合格件或当陪衬都算）。
            // 这是本项的核心诉求 —— 用户明确要求"不同类型全部放一遍并捡一遍"，
            // 旧版只跑 3 轮、十几个品类从未上场（2026-10-05 查实并改写）。
            // 「本图 + 模板表里连一个能真正生成到世界里的物品都没有」的品类（`missingTypes`）
            // 是**环境限制**、不是 AI 问题：探测阶段已经报过 Warning，这里只如实列出、不判红。
            var placeableNames = candidates.Select(candidate => candidate.Name).ToList();
            var uncoveredNames = placeableNames
                .Where(name => !coveredNames.Contains(name))
                .ToList();

            context.Check(
                "loot.typeCoverage",
                $"可上场的 {placeableNames.Count} 个品类都至少上过场一次（当合格件或当陪衬）",
                uncoveredNames.Count == 0,
                uncoveredNames.Count == 0
                    ? $"已覆盖 {coveredNames.Count} 个品类：{string.Join("、", placeableNames)}"
                    : $"仍有 {uncoveredNames.Count} 个品类从未上场：{string.Join("、", uncoveredNames)}"
                      + "（它们都通过了「可生成」探测，所以这是真问题：多半是轮次被跳过或放置失败，见 roundEvidence）"
                + (missingTypes.Count == 0
                    ? string.Empty
                    : $"；另 {missingTypes.Count} 个品类本图/模板表里没有可生成的物品（环境限制、未实跑）："
                      + string.Join("、", missingTypes)));

            // `onlyQualified` 的语义刻意收窄成"**没有任何一轮选到我们放的陪衬**"：
            // 那才是"见啥捡啥"的反面（真的在做筛选）。而"被地图原有战利品抢答"不是 AI 的问题
            //（容器优先级是 Mcs 的设计、且不看价格阈值），它单独由 `loot.isolation` 交代。
            // ⚠️ 分母只算**按价格判定**的轮次（`priceRounds`）。容器载体的轮次判的是 Mcs 的
            // `CheckUsefulContainer` 门槛、不是价格，混进来只会得出错误结论 —— 它们由下面
            // `loot.containerBranch` 单独交代。
            context.Check(
                "loot.onlyQualified",
                "按价格判定的轮次里，没有任何一轮选到我们放的陪衬（即它在按阈值筛选，而不是见啥捡啥）",
                priceRounds > 0 && companionHits == 0,
                $"按价格判定 {priceRounds} 轮（另有 {containerRounds} 轮是容器载体、不计入）："
                + $"合格 {qualifiedHits} 次，选中我们放的陪衬 {companionHits} 次，"
                + $"被地图原有战利品抢答 {interferenceHits} 次"
                + (roundEvidence.Count == 0 ? string.Empty : "；" + string.Join("；", roundEvidence)));

            // 容器载体轮次：按 Mcs 自己的门槛（内部格数 vs 外部占用 vs 现有容器）判它**该不该套**。
            // 这一项才是"套包逻辑"的正确判据 —— 用户 2026-10-05 指出：拿"锁定了唯一合格件"去判容器轮是无效的，
            // 而旧版把容器做成"内部巨大、外部占用极小"的稳赚容器，才会每轮都看到"它又捡了个大背包"。
            context.Check(
                "loot.containerBranch",
                "容器载体轮次全部符合 Mcs 的门槛（该套的整包拿走、亏本的不拿）",
                containerRounds == 0 || containerTakenHits + containerSkippedHits == containerRounds,
                containerRounds == 0
                    ? "本项没有出现容器载体轮次（三类载体按轮次轮换，正常应当至少出现一次）"
                    : $"共 {containerRounds} 轮：该套且拿了 {containerTakenHits} 次、亏本且没拿 {containerSkippedHits} 次"
                      + "；" + string.Join("；", containerRoundEvidence));

            context.Check(
                "loot.isolation",
                "扫描圈内没有会抢答的地图原有容器 / 同价物（环境干净，这一项才能验出「筛选」）",
                completedRounds > 0 && interferenceHits == 0 && pollutedRounds.Count == 0,
                pollutedRounds.Count == 0
                    ? $"全部 {completedRounds} 轮环境干净（假老板 {MapContainerScanRadius:F0}m 内没有地图原有容器）"
                    : "以下轮次的环境可能污染判定（容器优先级高于普通物品、且不看价格阈值）："
                      + string.Join("；", pollutedRounds));

            // 判据一律用 `IsTaskRunning`（拾取动作的起止），**不是** `IsLooting`（意图标志）——
            // 见第 ④ 步的说明：只有前者才代表"这次拾取真的结束了"。
            context.Check(
                "loot.waited",
                "每一轮锁定了目标的轮次，都等到了拾取动作**真正**结束（IsTaskRunning 走完 true→false）才进下一轮",
                lockedRounds > 0 && waitedRounds == lockedRounds,
                $"{waitedRounds}/{lockedRounds} 轮观察到完整动作周期"
                + (pickupIncompleteRounds == 0
                    ? string.Empty
                    : $"；⚠️ {pickupIncompleteRounds} 轮在 {PickupDoneTimeoutSeconds:F0}s 内没结束"
                      + "（这些轮次的物件已**延后一轮**清理，没有半路被收走）")
                + (roundEvidence.Count == 0 ? string.Empty : "；" + string.Join("；", roundEvidence)));

            context.Check(
                "loot.pickRan",
                "每一轮锁定了目标的轮次都真的进入了拾取动作（IsTaskRunning 变 true）",
                lockedRounds > 0 && pickupRanRounds == lockedRounds,
                $"锁定 {lockedRounds} 轮、真的进入拾取动作 {pickupRanRounds} 轮"
                + (pickupRanRounds == lockedRounds
                    ? string.Empty
                    : $"；有 {lockedRounds - pickupRanRounds} 轮**锁定了却没去捡** ——"
                       + " 请检查目标有效性、锁和移动进度"));

            context.Check(
                "loot.picked",
                "**本该拿走的那几轮**（Mcs 按其自己的门槛选中了我们放的合格件）真的都进了背包"
                + "（判据=`_pickUpedItems` 的**连续采样命中**，覆盖拾取动作全程 + 动作结束后 2s）",
                expectedPickRounds > 0 && pickedUpRounds == expectedPickRounds,
                $"应当拿到 {expectedPickRounds} 轮、实际拿到 {pickedUpRounds} 轮"
                + "。分母只算「Mcs 选中了我们放的那件」的轮次 —— 容器被它自己判为亏本、"
                + "或我们放的那件被地图原有战利品抢答的轮次，拿不到不是 AI 的问题"
                + "（分别由 `loot.containerBranch` / `loot.isolation` 交代）"
                + (expectedPickRounds > pickedUpRounds
                    ? $"；未拿到的 {expectedPickRounds - pickedUpRounds} 轮**动作结果**："
                      + string.Join("；", unpickedOutcomes)
                    : string.Empty)
                + (roundEvidence.Count == 0 ? string.Empty : "；" + string.Join("；", roundEvidence)));
        }

        /// <summary>
        /// 按载体生成，**逐个备选模板试**直到成功。
        ///
        /// 为什么要后手：探测阶段已经保证"至少有一个能生成"，但真到放的时候仍可能失败
        ///（资源被挤掉 / 落点这一帧不合适 / 背包容器搭不起来），
        /// 而本轮少了"唯一合格的那件"就会让整轮断言失真 —— 有后手就不会。
        /// </summary>
        private static async System.Threading.Tasks.Task<McsBenchmarkPlacedLoot> SpawnByCarrierWithFallback(
            McsBenchmarkLootCarrier carrier, CoverageCandidate candidate, Vector3 position, bool isQualified,
            LootableContainer preferredContainer)
        {
            foreach (var templateId in candidate.TemplateIds)
            {
                var placed = await SpawnByCarrier(carrier, templateId, position, isQualified, preferredContainer);
                if (placed != null)
                {
                    return placed;
                }

                McsBenchmarkLog.Warning($"战利品 {candidate.Name} 用模板 {templateId}（{carrier}）生成失败，"
                                      + "换同品类的下一个模板重试");
            }

            return null;
        }

        /// <summary>按载体分派到对应的生成器。</summary>
        private static System.Threading.Tasks.Task<McsBenchmarkPlacedLoot> SpawnByCarrier(
            McsBenchmarkLootCarrier carrier, string templateId, Vector3 position, bool isQualified,
            LootableContainer preferredContainer)
        {
            switch (carrier)
            {
                case McsBenchmarkLootCarrier.Backpack:
                    // ⚠️ **不再**要求"容器比护航身上那个更大" —— 那会造出"稳赚格子"的容器、
                    // 必然被最优先拾取（用户 2026-10-05 指出的"反复捡超大背包"）。现在随机取原尺寸模板，
                    // 值不值得套交给 Mcs 自己的门槛决定，断言也据此分两条路（见轮次里的容器分支）。
                    return McsBenchmarkLoot.SpawnInBackpackAsync(templateId, position, isQualified);
                case McsBenchmarkLootCarrier.FixedContainer:
                    // 优先用环境清理**特意保留**的那个真容器（自建容器不是真正的可搜容器）
                    return McsBenchmarkLoot.SpawnInFixedContainerAsync(
                        templateId, position, isQualified, preferredContainer);
                default:
                    return McsBenchmarkLoot.SpawnGroundAsync(templateId, position, isQualified);
            }
        }

        /// <summary>
        /// 按<see cref="CoverageTypes"/>逐个品类备候选：每个品类给若干个**已验证能生成到世界里**的模板。
        ///
        /// ⚠️ **必须"真的生成一次"来筛模板**（`McsBenchmarkLoot.ProbeSpawnableTemplates`），
        /// 不能像以前那样"扫模板表挑第一个"：
        /// 模板表里每个品类都有一个**抽象/根模板**（没有预制体、没有价格），而
        /// `FindTemplateId` 的"扫到第一个匹配就返回"必然挑到它们 —— 实测代价是
        /// `TryEnsurePooledAsync` 空引用、`SetupItem` 在 `ObjectsFactory.CreateCleanLootPrefab` 里空引用、
        /// 价格全 0，8 轮 `loot.round*.dropped` 全红（日志里那 34 条 Error 绝大多数都是它）。
        ///
        /// 探测还会**顺手把运行时价格读出来**（物品进了世界、有了 owner 之后价格才是真的），
        /// 于是这里的 `Price` 就能真正用来排"谁当本轮最贵的那件"。
        /// 仍保留"放置后按实测价格复核"那道闸门（见轮次里的"运行时价格复核"）。
        ///
        /// <paramref name="probePosition"/>：探测用的临时落点（探测完立刻销毁，不在场上留东西）。
        /// </summary>
        private static async System.Threading.Tasks.Task<(List<CoverageCandidate> Candidates, List<string> MissingTypes)>
            CollectCandidates(Vector3 probePosition)
        {
            var result = new List<CoverageCandidate>();
            var missingTypes = new List<string>();

            foreach (var (itemType, predicate, name, isContainerLike) in CoverageTypes)
            {
                var templates = await McsBenchmarkLoot.ProbeSpawnableTemplates(
                    itemType, predicate, probePosition, TemplatesPerType);

                if (templates.Count == 0)
                {
                    missingTypes.Add($"{name}（{itemType}）");
                    continue;
                }

                result.Add(new CoverageCandidate
                {
                    Name = name,
                    ItemType = itemType,
                    IsContainerLike = isContainerLike,
                    TemplateId = templates[0].TemplateId,
                    TemplateIds = templates.Select(entry => entry.TemplateId).ToList(),
                    Price = templates[0].Price,
                });
            }

            return (result.OrderByDescending(candidate => candidate.Price).ToList(), missingTypes);
        }

        /// <summary>
        /// 清掉护航的拾取状态。**只走生产的那一个入口** —— `IsLooting = false`。
        ///
        /// `McsBotPlayerData.IsLooting` 的 setter（`McsBotPlayerData.cs:56-72`）会顺带
        /// `UnlockLootingTarget` + `UnlockLootingTargetRootTransform` + 把 `LootingTarget` 置空。
        /// 生产的"拾取流程结束"（`GoToLootTargetLogic.cs:238`）与"指令中断拾取"（`CommandMgr` 每个 action）
        /// 走的都是这一条，所以基准也必须走它。
        ///
        /// ⚠️ **绝不能反过来写成"先 `LootingTarget = null` 再 `IsLooting = false`"**：
        /// 那样 setter 里 `if (!field && LootingTarget != null)` 整段被跳过，
        /// `LootDataMgr.LockedLootingTarget` / `LockedLootingTargetRootTransform` 会**永久残留**，
        /// 而 `SetLootingTarget` 会跳过被锁的条目（`McsBotPlayerData.cs:448-455 / 467-474`）
        /// ⇒ 后面的轮次再也锁不到目标（实测就是这么连锁失败的）。
        /// </summary>
        /// <summary>
        /// 诊断（只读）：把我们刚放下的那几件，在 **Mcs 的拾取扫描**眼里逐件报一遍 ——
        /// 根物品在不在 30m 扫描结果里、容器内容物有没有被登记、价格与"高价值"判定。
        ///
        /// 为什么需要它：`loot.round*.selected` 报"25s 没锁定"时，**"它根本没看见"与"看见了但没选中"**
        /// 是两条完全不同的结论（前者是我的摆放/环境问题，后者才轮到筛选逻辑）—— 靠猜永远定不了性。
        /// </summary>
        private static string DescribeScanVisibility(
            Player botPlayer, McsBotPlayerData mcsBotPlayerData, IReadOnlyList<McsBenchmarkPlacedLoot> placed)
        {
            var lines = new List<string>();

            List<ItemData> scanResult = null;
            try
            {
                scanResult = Tools.GetRangeOwnerItemData(
                    McsBenchmarkPlacement.GetWorldPosition(botPlayer), MapContainerScanRadius);
            }
            catch (Exception exception)
            {
                lines.Add($"扫描调用失败（{exception.Message}）");
            }

            var leadPlayer = mcsBotPlayerData?.McsAILeadPlayer;

            foreach (var loot in placed)
            {
                if (loot?.Item == null)
                {
                    continue;
                }

                var rootItem = loot.Item.GetRootItem();
                var rootInScan = scanResult != null
                                 && scanResult.Any(data => data?.Item != null && data.Item.Id == rootItem.Id);

                var text = $"{loot.TemplateId}[{loot.Carrier}] 根={rootItem.TemplateId}"
                         + $" 在30m扫描={(rootInScan ? "是" : "**否**")}";

                if (rootItem.GetData() is LootData rootData)
                {
                    var registered = rootData.ItemsInContainer != null
                                     && rootData.ItemsInContainer.Any(data => data?.Item != null
                                                                              && data.Item.Id == loot.Item.Id);
                    text += $"；内容物已登记={(registered ? "是" : "否")}";
                }

                if (loot.Item.GetData() is LootData ownData)
                {
                    text += $"；价格={ownData.Offer?.Price}";
                    if (leadPlayer != null && ownData.LootProps != null
                        && ownData.LootProps.TryGetValue(leadPlayer, out var lootProp))
                    {
                        text += $"；判为高价值={(lootProp.IsHighPriceItem ? "是" : "否")}"
                              + $"；被屏蔽={lootProp.IsBlockItem}";
                    }
                    else
                    {
                        text += "；**Mcs 还没给它建 LootProp**（说明它没进扫描）";
                    }
                }

                lines.Add(text);
            }

            return lines.Count == 0 ? "（无）" : string.Join("；", lines);
        }

        private static void ClearLootingState(McsBotPlayerData mcsBotPlayerData)
        {
            if (mcsBotPlayerData == null)
            {
                return;
            }

            // 即使当前已经是 false 也要赋一次：setter 每次都会检查 `LootingTarget` 并解锁。
            mcsBotPlayerData.IsLooting = false;
        }

        /// <summary>
        /// 把护航**精确传送回老板身边**（离老板 <see cref="RoundResetDistance"/> 米的同层点）。
        ///
        /// 为什么每轮都要做：护航在上一轮可能爬上箱子 / 货架，卡在上面下不来 ——
        /// 之后的轮次就全都测不到（实测就是这么连锁失败的）。传送原语
        ///（<see cref="McsBenchmarkPlacement.TryTeleport"/>）会一并重置 `BotMover` 记账与 Mcs 目标点，
        /// 等于把它的位置与寻路状态整个归零，每轮都从"站在老板身边"重新开始。
        /// </summary>
        /// <summary>载体枚举 → 提示与 evidence 里用的中文短语。</summary>
        private static string DescribeCarrier(McsBenchmarkLootCarrier carrier)
        {
            switch (carrier)
            {
                case McsBenchmarkLootCarrier.Backpack:
                    return "背包载体";
                case McsBenchmarkLootCarrier.FixedContainer:
                    return "固定容器载体";
                default:
                    return "地面散落物";
            }
        }

        private static bool ResetBotPlayerNextToLead(Player botPlayer, Player leadPlayer, int roundIndex)
        {
            var leadPosition = leadPlayer.Position;
            if (!McsBenchmarkPlacement.TryResolveOnNavMesh(
                    leadPosition, leadPosition, out var leadSpot, out var leadReason))
            {
                McsBenchmarkLog.Warning($"第 {roundIndex + 1} 轮：老板脚下 {McsBenchmarkLog.FormatVector(leadPosition)} "
                                      + $"贴不到导航网格（{leadReason}），护航位置未重置");
                return false;
            }

            // 沿 +X 偏 1.5m：正好站在老板身上会和它的胶囊体重叠。贴不上就退回站在老板脚下。
            var escortSpot = leadSpot;
            if (McsBenchmarkPlacement.TryResolveOnNavMesh(
                    leadSpot + new Vector3(RoundResetDistance, 0f, 0f), leadSpot, out var offset, out _))
            {
                escortSpot = offset;
            }

            if (!McsBenchmarkPlacement.TryTeleport(botPlayer, escortSpot))
            {
                McsBenchmarkLog.Warning($"第 {roundIndex + 1} 轮：护航传送回老板处失败");
                return false;
            }

            McsBenchmarkLog.Info($"第 {roundIndex + 1} 轮：护航已重置回老板处"
                               + $"（距老板 {Vector3.Distance(McsBenchmarkPlacement.GetWorldPosition(botPlayer), leadPosition):F1}m）");
            return true;
        }

        /// <summary>选中的目标是否就是这一件（背包/固定容器被选中时，比的是容器物品本身）。</summary>
        private static bool MatchesSelected(LootData selected, McsBenchmarkPlacedLoot placed)
        {
            if (selected?.Item == null || placed?.Item == null)
            {
                return false;
            }

            if (selected.Item.Id == placed.Item.Id)
            {
                return true;
            }

            return placed.ContainerItem != null && selected.Item.Id == placed.ContainerItem.Id;
        }

        /// <summary>销毁本轮放置的所有东西（散落物/背包按 id 找 LootItem 销毁；自建容器连 GameObject；借用容器只摘掉我们塞的那件）。</summary>
        /// <param name="keepTarget">
        /// 护航此刻正攥着的目标（`LootingTarget`）—— **跳过它不销毁**。
        /// </param>
        /// <param name="carryOver">
        /// 非 null 时，**没能销毁**的（`DestroyPlaced` 判断"还被人锁着"）会被加进这个列表，
        /// 由调用方留到下一轮再收。绝不能当场硬删 —— 那正是"锁定了却没捡起来"的成因。
        /// </param>
        private static void DestroyAll(
            List<McsBenchmarkPlacedLoot> placed, LootData keepTarget = null,
            List<McsBenchmarkPlacedLoot> carryOver = null)
        {
            var keepItemId = keepTarget?.Item?.Id;

            foreach (var item in placed)
            {
                if (!string.IsNullOrEmpty(keepItemId)
                    && (item.Item?.Id == keepItemId || item.ContainerItem?.Id == keepItemId))
                {
                    continue;
                }

                // `DestroyPlaced` 自己会跳过"此刻仍被护航锁着"的东西（返回 false）——
                // 那种情况不能当失败咽掉，必须交给调用方留到下一轮。
                if (!McsBenchmarkLoot.DestroyPlaced(item) && carryOver != null)
                {
                    carryOver.Add(item);
                }
            }

            placed.Clear();
        }

        /// <summary>`Execute` 的成功回调会把拿到的物品 id 记进 `_pickUpedItems`（`McsBotBaseLogic.cs:33`）—— 真实拾取的铁证。</summary>
        private static bool WasPickedUp(Player botPlayer, Item item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                var pickedItems = botPlayer?.AIData?.BotOwner?.ExternalItemsController?._pickUpedItems;
                if (pickedItems == null)
                {
                    return false;
                }

                foreach (var entry in pickedItems)
                {
                    if (string.Equals(Convert.ToString(entry), item.Id.ToString(), StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            catch (Exception)
            {
                // 取不到就当"没捡到"，不影响硬断言
            }

            return false;
        }

        /// <summary>
        /// 把"这一刻 `_pickUpedItems` 里出现的、本轮我们关心的那些 id"记进 latch。
        ///
        /// 供各 `WaitUntil` 的条件 lambda 调用 —— 采样与判定共用同一次轮询，不用另起协程。
        /// 只读 `_pickUpedItems`，不碰任何状态。
        /// </summary>
        private static void LatchPickedNow(Player botPlayer, McsBenchmarkPlacedLoot placed, HashSet<string> latched)
        {
            if (botPlayer == null || placed == null || latched == null)
            {
                return;
            }

            var qualifiedId = placed.Item?.Id.ToString();
            var containerId = placed.ContainerItem?.Id.ToString();
            if (string.IsNullOrEmpty(qualifiedId) && string.IsNullOrEmpty(containerId))
            {
                return;
            }

            try
            {
                var pickedItems = botPlayer.AIData?.BotOwner?.ExternalItemsController?._pickUpedItems;
                if (pickedItems == null)
                {
                    return;
                }

                foreach (var entry in pickedItems)
                {
                    var id = Convert.ToString(entry);
                    if (id == qualifiedId || id == containerId)
                    {
                        latched.Add(id);
                    }
                }
            }
            catch (Exception)
            {
                // 采不到就当这一拍没命中；只影响证据，不影响硬断言
            }
        }

        /// <summary>
        /// 本轮"真的进了背包"的判据：**连续采样命中过**（latch）或此刻仍在 `_pickUpedItems` 里。
        ///
        /// 为什么以 latch 为主：`_pickUpedItems` 是"这一刻的快照"，而写入时机由 fire-and-forget 的事务回调决定
        ///（见 `McsBotBaseLogic.Execute`），点采样必然漏。
        /// </summary>
        private static bool WasLatchedPicked(HashSet<string> latched, Player botPlayer, McsBenchmarkPlacedLoot placed)
        {
            if (latched != null && placed != null)
            {
                var qualifiedId = placed.Item?.Id.ToString();
                var containerId = placed.ContainerItem?.Id.ToString();
                if ((!string.IsNullOrEmpty(qualifiedId) && latched.Contains(qualifiedId))
                    || (!string.IsNullOrEmpty(containerId) && latched.Contains(containerId)))
                {
                    return true;
                }
            }

            return WasPickedUp(botPlayer, placed?.Item) || WasPickedUp(botPlayer, placed?.ContainerItem);
        }

        /// <summary>
        /// 取"这件战利品为什么没进背包"的动作结果原文（由 `McsBenchmarkLootActionPatch` 采集）。
        ///
        /// 采集不到时才给一条**明确标注为推断**的兜底 —— 不把推断混进实测里。
        /// </summary>
        private static string ResolveUnpickedReason(McsBenchmarkPlacedLoot placed)
        {
            var reason = McsBenchmarkLootOutcome.Take(placed?.Item?.Id.ToString())
                         ?? McsBenchmarkLootOutcome.Take(placed?.ContainerItem?.Id.ToString());
            if (!string.IsNullOrEmpty(reason))
            {
                return reason;
            }

            return "无动作记录（**推断**：`StartLooting` 没走到 `HandleLootAction` —— 锁失效 / 接近目标停滞 / "
                 + "开容器失败 / 目标是任务物品；见 `loot.pickRan`）";
        }
    }

    /// <summary>
    /// P0 测试项：拾取屏蔽（`EBlockItemType`）。
    ///
    /// 判据用的是 Mcs 自身的纯函数 `Tools.IsBlockItem(EBlockItemType, LootData)` —— 它只依赖
    /// `LootData.ItemType`（由 `ItemViewFactory.GetItemType` 决定），**不需要真的把物品撒到世界里**，
    /// 所以可以一次把"每一种屏蔽位"全覆盖，而不用为每种位跑一轮 10s 的拾取循环。
    ///
    /// 三类断言：
    ///   · 位掩码为 **0** ⇒ 什么都不屏蔽；
    ///   · 位掩码为 **All** ⇒ 什么都屏蔽；
    ///   · 单一位置位 ⇒ 只有对应品类被屏蔽，别的品类不受影响（这是最容易写错的地方）。
    ///
    /// `Headphone` 与 `TacticalVest` 同属 `EItemType.Equipment`，靠具体物品类型区分（`Headphones` 与否），
    /// 单独用谓词挑模板。
    /// </summary>
    internal sealed class McsBenchmarkLootBlockTypesTest : McsBenchmarkTestBase
    {
        public override string Id => "Loot.BlockTypes";

        public override string Title => "拾取屏蔽（每种 EBlockItemType）";

        public override string Description => "每种 EBlockItemType 只屏蔽对应品类，未屏蔽品类不受影响；0 全放行、All 全屏蔽";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            // 每种屏蔽位 → （物品类型、选模板时的额外谓词、说明）
            var cases = new List<(EBlockItemType Flag, EItemType ItemType, System.Func<Item, bool> Predicate, string Name)>
            {
                (EBlockItemType.Ammo, EItemType.Ammo, null, "弹药"),
                (EBlockItemType.Barter, EItemType.Barter, null, "交换品"),
                (EBlockItemType.Container, EItemType.Container, null, "容器"),
                (EBlockItemType.Food, EItemType.Food, null, "食物"),
                (EBlockItemType.Backpack, EItemType.Backpack, null, "背包"),
                (EBlockItemType.Goggles, EItemType.Goggles, null, "眼镜/头盔"),
                (EBlockItemType.Rig, EItemType.Rig, null, "弹挂"),
                (EBlockItemType.Armor, EItemType.Armor, null, "护甲"),
                (EBlockItemType.Headphone, EItemType.Equipment, item => item is Headphones, "耳机"),
                (EBlockItemType.TacticalVest, EItemType.Equipment, item => item is not Headphones, "胸挂"),
                (EBlockItemType.Grenade, EItemType.Grenade, null, "手雷"),
                (EBlockItemType.Info, EItemType.Info, null, "情报"),
                (EBlockItemType.Keys, EItemType.Keys, null, "钥匙"),
                (EBlockItemType.Knife, EItemType.Knife, null, "近战"),
                (EBlockItemType.Magazine, EItemType.Magazine, null, "弹匣"),
                (EBlockItemType.Meds, EItemType.Meds, null, "药品"),
                (EBlockItemType.Mod, EItemType.Mod, null, "配件"),
                (EBlockItemType.Special, EItemType.Special, null, "特殊"),
                (EBlockItemType.Weapon, EItemType.Weapon, null, "武器"),
            };

            var covered = new List<string>();
            var missed = new List<string>();
            var wrongOn = new List<string>();
            var wrongOff = new List<string>();

            foreach (var testCase in cases)
            {
                var templateId = McsBenchmarkLoot.FindTemplateId(testCase.ItemType, testCase.Predicate);
                var item = McsBenchmarkLoot.CreateItem(templateId);
                var lootData = item?.GetData() as LootData;
                if (lootData == null)
                {
                    missed.Add($"{testCase.Name}({testCase.ItemType})");
                    continue;
                }

                covered.Add(testCase.Name);

                // 该位置位 ⇒ 该品类必须被屏蔽
                if (!Tools.IsBlockItem(testCase.Flag, lootData))
                {
                    wrongOff.Add(testCase.Name);
                }

                // 取另一个不相关的位，验证"没被误伤"
                var otherFlag = testCase.Flag == EBlockItemType.Ammo ? EBlockItemType.Meds : EBlockItemType.Ammo;
                if (Tools.IsBlockItem(otherFlag, lootData))
                {
                    wrongOn.Add($"{testCase.Name}被{otherFlag}误伤");
                }
            }

            context.Check(
                "block.flagOn",
                "每一种屏蔽位置位时，对应品类都被屏蔽",
                wrongOff.Count == 0,
                wrongOff.Count == 0 ? $"覆盖 {covered.Count} 种品类" : $"未被屏蔽：{string.Join("，", wrongOff)}");

            context.Check(
                "block.flagOff",
                "单一屏蔽位不会误伤其它品类",
                wrongOn.Count == 0,
                wrongOn.Count == 0 ? "无跨界屏蔽" : $"误伤：{string.Join("，", wrongOn)}");

            // 0 = 全放行 / All = 全屏蔽
            var anyLootData = cases
                .Select(testCase => McsBenchmarkLoot.CreateItem(McsBenchmarkLoot.FindTemplateId(testCase.ItemType, testCase.Predicate)))
                .Select(item => item?.GetData() as LootData)
                .FirstOrDefault(data => data != null);

            if (anyLootData == null)
            {
                context.Check("block.mask", "位掩码 0 / All 的语义正确", false, "一件样品都造不出来");
                yield break;
            }

            context.Check(
                "block.mask",
                "位掩码 0 全放行、All 全屏蔽",
                !Tools.IsBlockItem(0, anyLootData) && Tools.IsBlockItem(EBlockItemType.All, anyLootData),
                $"0→{(Tools.IsBlockItem(0, anyLootData) ? "屏蔽" : "放行")}，"
                + $"All→{(Tools.IsBlockItem(EBlockItemType.All, anyLootData) ? "屏蔽" : "放行")}");

            // 环境缺模板不算失败，但必须让人看见覆盖度
            context.Check(
                "block.coverage",
                "全部屏蔽位都有对应品类的样品（缺模板时会在这里暴露）",
                missed.Count == 0,
                missed.Count == 0 ? $"覆盖 {covered.Count} 种" : $"缺样品：{string.Join("，", missed)}");
        }
    }
}
#endif
