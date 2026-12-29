#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Test.Config;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 战利品在基准测试里的"载体"。
    ///
    /// ⚠️ 这三种载体在 Mcs 里走的是**三条不同的分支**，所以断言不能一把尺子：
    ///   · <see cref="Ground"/>       —— 散落物：Mcs 直接选它本身，`isActuallyInContainer=false`，不开容器；
    ///   · <see cref="Backpack"/>     —— 装在背包里：根物品是 Backpack ⇒ `IsEquipableContainer=true`，
    ///     走 `CheckUsefulContainer` 的 Equip/Nest/Swap/Take 分支（`LootProp.cs:123-206`）**且不开容器**
    ///     （掉落出来的背包没有 `LootableContainer` 组件，`GoToLootTargetLogic.cs:165-166`）；
    ///   · <see cref="FixedContainer"/> —— 装在固定容器里：容器根物品多为 `EItemType.Container`
    ///     ⇒ `IsEquipableContainer=false`，Mcs 改选**内容物**，并走"开门 → 等 2.5s/3s → 取"（`GoToLootTargetLogic.cs:168-188`）。
    /// </summary>
    internal enum McsBenchmarkLootCarrier
    {
        Ground,
        Backpack,
        FixedContainer,
    }

    /// <summary>一次"放置"的句柄：既描述它是什么，也留着收尾销毁/还原所需的一切。</summary>
    internal sealed class McsBenchmarkPlacedLoot
    {
        /// <summary>参与测试的那件战利品（断言要用的就是它）。</summary>
        public Item Item;

        public LootData Data;

        /// <summary>它所在的容器物品（散落物时为 null）。</summary>
        public Item ContainerItem;

        public string TemplateId;
        public Vector3 Position;
        public long Price;
        public bool IsQualified;
        public McsBenchmarkLootCarrier Carrier;

        /// <summary>自建的固定容器（收尾要销毁它）。</summary>
        public LootableContainer BuiltContainer;

        /// <summary>借用的地图容器（收尾只把我们塞进去的那件摘掉，容器本身保持原样）。</summary>
        public LootableContainer BorrowedContainer;
    }

    /// <summary>
    /// 基准测试的"战利品生成"原语：在指定世界坐标造一件散落物 / 一个装着战利品的容器。
    ///
    /// 为什么走 `GameWorld.SetupItem` 而不是自己造 GameObject：
    /// 它内部一次做完四件事 —— `new ItemController`（挂 owner）、`CreateLootPrefab`（造预制体）、
    /// **`RegisterLoot`（同时写 `ItemOwners` / `LootItems` / `LootList`）**、摆到精确坐标并设 `isKinematic`。
    /// 而 Mcs 的拾取扫描读的正是 `GameWorld.ItemOwners`（`Tools.GetRangeOwnerItemData`，30m / 每 10s 一轮），
    /// 所以只有走这条路散落物才会被 Mcs "看见"；手工往 `LootItems` 里塞是看不见的。
    ///
    /// 两个必须注意的前提（任一不满足就静默不工作 / 直接 NRE）：
    ///   · **物品必须是新造的**（没有旧 owner）：`LootItem.Init` 第一句就是 `item.Parent.GetOwner()`，
    ///     拿别人背包里的物品来放会注册到错误的 owner 上，位置也就取不到；
    ///   · **该 tpl 的预制体必须在池里**：`SetupItem` 里对 `CreateLootPrefab` 的返回值没有判空，
    ///     没入池就会 NullReferenceException。所以这里先 `LoadBundlesAndCreatePools` 再摆。
    /// </summary>
    internal static class McsBenchmarkLoot
    {
        /// <summary>`EItemType` → 模板 Id 的缓存。避免每次生成都遍历整个模板表。</summary>
        private static readonly Dictionary<EItemType, string> _templateIdByItemType = new();

        /// <summary>
        /// 容器模板**候选池**的缓存：`"equip"` / `"fixed"` → 该类别的全部模板 Id。
        /// 缓存的是整批候选（**不再**按尺寸取"最大的那一个"），每次调用从中**随机**取一个 —— 见
        /// <see cref="PickEquipableContainerTemplateId"/> 的说明（"稳赚容器"就是这么造出来的）。
        /// </summary>
        private static readonly Dictionary<string, List<string>> _containerCandidates = new();

        /// <summary>
        /// 探测期间压掉"生成失败"的 Error 日志。
        /// 模板表里每个品类都有一个**抽象/根模板**（没有预制体），逐个试必然大量失败 ——
        /// 不压的话日志会被刷爆（上一局 34 条 Error 绝大多数就是这么来的）。
        /// </summary>
        private static bool _quietSetupFailure;

        /// <summary>
        /// **绝不允许被清理销毁**的物品 id（只记根物品 id）。
        ///
        /// 用途：护航装备槽上那个背包一旦被 Mcs 的套包挤下来，就会掉到地上成为普通 `LootItem` ——
        /// 而我们每轮开测前的"环境清理"会把假老板 30m 内的地面战利品**永久销毁**，顺带把它也删了。
        /// 实测后果：护航后半程背包槽为空、`loot.picked` 连锁失败（用户 2026-10-06 报的"大背包被销毁"）。
        /// 所以凡是基准亲手给护航装上的装备，都登记到这里。
        /// </summary>
        private static readonly HashSet<string> _protectedItemIds = new();

        /// <summary>指定给护航的"最大背包"模板（懒算并缓存 —— `FindLargestBackpackTemplateId` 要遍历整个模板表）。</summary>
        private static string _largestBackpackTemplateId;
        private static int _largestBackpackGridArea;

        /// <summary>每个距离档里先随机试几次方向。</summary>
        private const int DropRandomAttempts = 12;

        /// <summary>随机没中时按固定角度扫一圈（室内可用落点常集中在少数走廊上）。</summary>
        private const int DropSweepDirections = 24;

        /// <summary>撒点与参考点的最大垂直差（米）。超过就认为"不是同一层"，护航不一定捡得到。</summary>
        private const float DropMaxVerticalDelta = 2f;

        /// <summary>
        /// 撒点贴网格的搜索半径（米）。**故意比放置原语小得多**（那是 3m）——
        /// 撒点要的是"就近落地"，不是"一定能落地"。给 3m 的话，一个本该 5m 的东西会被贴到
        /// 环外十几米（用户实测反馈"战利品跑到老板 20 多米外"就是这么来的）。
        /// </summary>
        private const float DropSnapRadius = 1.5f;

        /// <summary>贴完网格后，落点距参考点的**硬上限**允许超出量（米）。超过就换方向重试。</summary>
        private const float DropDistanceSlack = 0.5f;

        /// <summary>给了首选方向时，先按"该方向 ±若干度"试这几个（度）。命中不了才退回随机 / 全向扫。</summary>
        private static readonly float[] DropPreferredAngleOffsets = { 0f, 20f, -20f, 40f, -40f };

        /// <summary>借用地图容器时允许的最大距离（米）。太远的话护航（速度镜像静止老板）走不过去。</summary>
        private const float BorrowContainerMaxDistance = 30f;

        // ============================================================================================
        // 放置：散落物 / 背包装 / 固定容器装
        // ============================================================================================

        /// <summary>散落物载体：在指定坐标生成一件散落物。</summary>
        public static Task<McsBenchmarkPlacedLoot> SpawnGroundAsync(string templateId, Vector3 position, bool isQualified)
        {
            return SpawnGroundInternalAsync(templateId, position, isQualified);
        }

        private static async Task<McsBenchmarkPlacedLoot> SpawnGroundInternalAsync(
            string templateId, Vector3 position, bool isQualified)
        {
            var item = CreateItem(templateId);
            if (item == null)
            {
                McsBenchmarkLog.Error($"生成散落物失败：模板 {templateId} 造不出物品");
                return null;
            }

            if (!await TryEnsurePooledAsync(item) || !TrySetupItem(item, position))
            {
                return null;
            }

            return BuildPlaced(item, null, position, isQualified, McsBenchmarkLootCarrier.Ground);
        }

        /// <summary>
        /// 背包载体：**随机**取一个能装下目标物品的背包/弹挂模板（**按模板原本大小**），
        /// 把目标物品放进它的格子，再落到地上。
        ///
        /// ⚠️ 这里**故意不再**"挑最大的 / 保证比护航现有的更大"：那样造出来的是"内部巨大、外部占用相对极小"
        /// 的容器，按 Mcs 的 `IsContainerWithAdditionalGrid`（`ContainerGridCount > ItemGridCount`，
        /// `Datas/LootData.cs:25`）它是**稳赚格子**的套包对象，**必然**被最优先拾取 ——
        /// 于是每轮都看到"它又去捡那个超大背包"（用户 2026-10-05 指出）。改成随机原尺寸之后，
        /// 有的轮次它值得套（断言"整个取走"），有的轮次它是亏本的（Mcs 应该**放弃**它、走价格筛选），
        /// 两种情形都成了有意义的断言（判据见 <see cref="IsUsefulContainerFor"/>）。
        /// </summary>
        public static async Task<McsBenchmarkPlacedLoot> SpawnInBackpackAsync(
            string childTemplateId, Vector3 position, bool isQualified)
        {
            var child = CreateItem(childTemplateId);
            if (child == null)
            {
                McsBenchmarkLog.Error($"生成背包战利品失败：模板 {childTemplateId} 造不出物品");
                return null;
            }

            var containerTemplateId = PickEquipableContainerTemplateId(child);
            if (string.IsNullOrEmpty(containerTemplateId))
            {
                McsBenchmarkLog.Warning($"找不到能装下 {child.Width}×{child.Height} 的容器模板，本件退回散落物形式");
                return await SpawnGroundInternalAsync(childTemplateId, position, isQualified);
            }

            var container = CreateItem(containerTemplateId);
            if (container == null)
            {
                McsBenchmarkLog.Warning($"容器模板 {containerTemplateId} 造不出物品，本件退回散落物形式");
                return await SpawnGroundInternalAsync(childTemplateId, position, isQualified);
            }

            if (!TryAddChildToGrid(container, child, out var addReason))
            {
                McsBenchmarkLog.Warning($"把 {childTemplateId} 放进背包 {containerTemplateId} 失败（{addReason}），本件退回散落物形式");
                return await SpawnGroundInternalAsync(childTemplateId, position, isQualified);
            }

            // 容器与它内部的物品都要入池，否则造容器预制体时里面的东西取不到资源
            if (!await TryEnsurePooledAsync(container) || !await TryEnsurePooledAsync(child))
            {
                return null;
            }

            // 地面的背包是**刚体战利品**：一旦它的预制体没进池，`SetupItem` 会空引用。
            // 这时不能把这件物品丢掉 —— 本轮就少了「唯一合格的那件」，整轮断言都会失真。
            // 直接退回散落物形式（三载体之一，同样是三条 Mcs 分支里的一条）。
            if (!TrySetupItem(container, position))
            {
                McsBenchmarkLog.Warning($"背包 {containerTemplateId} 落地失败，本件退回散落物形式（{childTemplateId}）");
                return await SpawnGroundInternalAsync(childTemplateId, position, isQualified);
            }

            return BuildPlaced(child, container, position, isQualified, McsBenchmarkLootCarrier.Backpack);
        }

        /// <summary>
        /// 固定容器载体：把目标物品塞进一个**真正的** `LootableContainer` 里。
        ///
        /// 降级顺序（越靠前越可信）：
        ///   · **① 克隆一台地图真容器**（`TryCloneContainerNear`，用户 2026-10-07 指定的做法）——
        ///     原件一动不动，副本带真实序列化字段（`DoorState` 等），用完销毁副本；
        ///   · **② 调用方特意留给我们的那台真容器**（`preferredContainer`）；
        ///   · **③ 30m 内现成的真容器**（`TryBorrowFixedContainer`）—— 兜底；
        ///   · **④ 自建**（只有显式关掉「固定容器战利品优先借用地图容器」才会走）——
        ///     自建对象的 `DoorState=None`（门/声音字段是序列化的），**不是真正的可搜容器**，结论不可靠；
        ///   · **⑤ 地面散落物** + Warning —— 本图实在没有真容器时的诚实降级（调用方会记"容器路径未实跑"）。
        /// </summary>
        public static async Task<McsBenchmarkPlacedLoot> SpawnInFixedContainerAsync(
            string childTemplateId, Vector3 position, bool isQualified, LootableContainer preferredContainer = null)
        {
            var child = CreateItem(childTemplateId);
            if (child == null)
            {
                McsBenchmarkLog.Error($"生成容器战利品失败：模板 {childTemplateId} 造不出物品");
                return null;
            }

            // ⚠️ **容器路径的头号雷区：子物品的预制体必须先进池。**
            //
            // 容器一旦被 `LootItem.CreateLootContainer` 接管，引擎会顺着容器**内部的子物品**去
            // `ObjectsFactory.CreateItemAsync`（`CreateCleanLootPrefabAsync` → `AssembleMods` →
            // `AttachMods`）。而 `AttachMods` 那一段是 **async 且整条链上没有 try/catch**：
            // 子物品的 prefab 没进池时，`CG_CreateItemAsync` 里
            // `itemGameObject.GetComponent<AssetPoolObject>()`（`ObjectsFactory.cs:2166`）拿到 null
            // 直接 NRE，异常**逃逸到 Unity 的异常处理**（只在 `Player.log` 刷屏，我们的 try/catch 抓不到）。
            // 实测 2026-10-07：日志里那条
            //   `NullReferenceException at EFT.ObjectsFactory.CreateItemAsync (...)`
            // 就出现在这里；`SpawnInBackpackAsync` 早有这一步，容器三条路（克隆/自建）此前**漏了**。
            if (!await TryEnsurePooledAsync(child))
            {
                McsBenchmarkLog.Warning($"容器内物品 {childTemplateId} 的预制体入不了池"
                                      + " —— 本件退回地面散落物形式（免得容器预制体去造它时空引用）");
                return await SpawnGroundInternalAsync(childTemplateId, position, isQualified);
            }

            // —— ① 首选：**克隆**一台地图真容器过来（用户 2026-10-07 指定）——
            // 为什么不是"搬原件"：搬走的原件必须搬回来，挪不干净就会留在 30m 扫描圈里参与后面每一轮的候选
            //（实测 `loot.isolation` 恰好在容器轮之后的第 4/7 轮报过"有东西抢答"）；
            // 克隆则原件一动不动、副本用完即销毁，见 `TryCloneContainerNear`。
            var cloned = await TryCloneContainerNearAsync(child, position);
            if (cloned?.Container != null)
            {
                return BuildPlaced(child, cloned.Container.ItemOwner.RootItem, cloned.Position, isQualified,
                        McsBenchmarkLootCarrier.FixedContainer)
                    .WithBuiltContainer(cloned.Container);
            }

            McsBenchmarkLog.Warning($"克隆真容器失败（{cloned?.Reason}）—— 退回备用路径");

            // —— ② 调用方特意留给我们的那台真容器 ——
            if (preferredContainer != null
                && preferredContainer.ItemOwner?.RootItem != null
                && TryAddChildToGrid(preferredContainer.ItemOwner.RootItem, child, out _))
            {
                return BuildPlaced(child, preferredContainer.ItemOwner.RootItem,
                        preferredContainer.transform.position, isQualified, McsBenchmarkLootCarrier.FixedContainer)
                    .WithBorrowedContainer(preferredContainer);
            }

            // —— ② 圈里其他真容器（按距离从近到远） ——
            if (TryBorrowFixedContainer(child, position, out var borrowed, out var borrowedPosition, out var borrowReason))
            {
                return BuildPlaced(child, borrowed.ItemOwner.RootItem, borrowedPosition, isQualified, McsBenchmarkLootCarrier.FixedContainer)
                    .WithBorrowedContainer(borrowed);
            }

            // —— ③ 只有显式关掉"借真容器"时才自建（默认不允许） ——
            // 自建容器的 `DoorState=None`（`WorldInteractiveObject` 的门/声音字段是序列化的），
            // 它不是一个真正的可搜容器 ⇒ 拿它测出来的结论无效（用户 2026-10-05 指出）。
            if (!McsBenchmarkConfig.PreferBorrowedFixedContainer)
            {
                var built = await TryBuildFixedContainerAsync(child, position);
                if (built?.Container != null)
                {
                    return BuildPlaced(child, built.Container.ItemOwner.RootItem, built.Position, isQualified,
                            McsBenchmarkLootCarrier.FixedContainer)
                        .WithBuiltContainer(built.Container);
                }
            }

            // —— ④ 本图确实没有可用真容器 ⇒ 退回地面散落物，**不当作失败**（这是环境限制，不是 AI 的问题） ——
            McsBenchmarkLog.Warning($"本图 {BorrowContainerMaxDistance:F0}m 内没有可借用的真容器（{borrowReason}）"
                                  + " —— 本轮改用地面散落物载体（**容器路径未实跑**）");
            return await SpawnGroundInternalAsync(childTemplateId, position, isQualified);
        }

        private static McsBenchmarkPlacedLoot BuildPlaced(
            Item item, Item containerItem, Vector3 position, bool isQualified, McsBenchmarkLootCarrier carrier)
        {
            var data = item.GetData() as LootData;
            return new McsBenchmarkPlacedLoot
            {
                Item = item,
                Data = data,
                ContainerItem = containerItem,
                TemplateId = item.TemplateId.ToString(),
                Position = position,
                Price = data?.Offer?.Price ?? 0L,
                IsQualified = isQualified,
                Carrier = carrier,
            };
        }

        // ============================================================================================
        // 销毁 / 还原
        // ============================================================================================

        /// <summary>
        /// 收尾：把这一件产生的所有东西清掉。
        ///   · 散落物 / 背包 —— 按 item id 找到 `LootItem` 后 `GameWorld.DestroyLoot`；
        ///   · 自建容器     —— 同样 `DestroyLoot` 掉那个 `LootableContainer`，再销毁它的 GameObject；
        ///   · 借用容器     —— 只把我们塞进去的那件从格子里摘掉（地图原有容器必须保持原样）。
        ///
        /// ⚠️ **销毁前必须先问"此刻还有没有人在用它"**（<see cref="IsLootLockedByAnyBotPlayer"/>）：
        /// 生产**永远不在战利品还被人锁着的时候把它收走**（玩家捡东西时引擎自己也不会让东西消失），
        /// 只有基准会在半路销毁自己刚放下去的东西。实测代价就是这个窗口里的
        /// "锁定了却没捡起来"，以及护航侧对失效引用的空引用。
        /// 命中时**跳过并返回 false**，由调用方把它留到下一轮再收。
        /// </summary>
        /// <returns>真的清掉了返回 true；因为"还被人锁着"而跳过、或清理失败返回 false。</returns>
        public static bool DestroyPlaced(McsBenchmarkPlacedLoot placed)
        {
            if (placed == null)
            {
                return false;
            }

            var gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld == null)
            {
                return false;
            }

            // 还锁着 ⇒ 不能动。锁由 `SetLootingTarget` 在选中那一刻加上、`IsLooting = false` 时释放
            //（`McsBotPlayerData.cs:62-66`），所以"锁着"就等于"它正在处理这件东西"。
            if (IsLootLockedByAnyBotPlayer(placed.Item) || IsLootLockedByAnyBotPlayer(placed.ContainerItem))
            {
                McsBenchmarkLog.Warning($"跳过销毁 {placed.TemplateId}：此刻仍有护航锁着它（正在拾取）"
                                      + " —— 留到下一轮再收，绝不在半路把它收走");
                return false;
            }

            try
            {
                if (placed.BorrowedContainer != null)
                {
                    RemoveChildFromContainer(placed.BorrowedContainer.ItemOwner?.RootItem, placed.Item);
                    return true;
                }

                if (placed.BuiltContainer != null)
                {
                    gameWorld.DestroyLoot(placed.BuiltContainer);
                    UnityEngine.Object.Destroy(placed.BuiltContainer.gameObject);
                    return true;
                }

                var lootItem = gameWorld.LootList?
                    .OfType<LootItem>()
                    .FirstOrDefault(candidate => candidate.Item != null && candidate.Item.Id == placed.Item.Id);
                if (lootItem != null)
                {
                    gameWorld.DestroyLoot(lootItem);
                }

                return true;
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"销毁战利品 {placed.TemplateId} 失败（{exception.Message}）—— 不影响结论，只是地上多一件");
                return false;
            }
        }

        /// <summary>
        /// 这件东西此刻是否仍被**任何护航**锁着（= 正在被拾取 / 刚被选中还没走完）。
        ///
        /// 用途：一切"把它从世界里拿掉"的动作（销毁 / 环境清理）之前都必须问这一句 ——
        /// 拿掉一件别人正攥着的东西，是生产里根本不会出现的状态。
        ///
        /// 判据用 `LootData.IsLocked()`（`LootData.cs:148-151`）：它同时查 Mcs 的物品锁与根 Transform 锁，
        /// 覆盖 `SetLootingTarget` 的两处 `Lock*`。取不到数据时按"没锁"处理（战局收尾阶段 Mgr 可能已经没了）。
        /// </summary>
        public static bool IsLootLockedByAnyBotPlayer(Item item)
        {
            if (item == null)
            {
                return false;
            }

            try
            {
                return item.GetData() is LootData lootData && lootData.IsLocked();
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ============================================================================================
        // 内部：容器
        // ============================================================================================

        private static async Task<McsBenchmarkContainerPlacement> TryBuildFixedContainerAsync(Item child, Vector3 position)
        {
            var containerTemplateId = PickStationaryContainerTemplateId(child);
            if (string.IsNullOrEmpty(containerTemplateId))
            {
                return McsBenchmarkContainerPlacement.Failed(
                    position, $"找不到能装下 {child.Width}×{child.Height} 的容器模板");
            }

            var containerItem = CreateItem(containerTemplateId);
            if (containerItem == null)
            {
                return McsBenchmarkContainerPlacement.Failed(position, $"容器模板 {containerTemplateId} 造不出物品");
            }

            if (!TryAddChildToGrid(containerItem, child, out var addReason))
            {
                return McsBenchmarkContainerPlacement.Failed(position, addReason);
            }

            // 与克隆路径同理：容器物品的预制体没进池时，`CreateLootContainer` 内部的
            // `ObjectsFactory.CreateItemAsync` 会空引用、且异常逃逸（见 `SpawnInFixedContainerAsync` 的说明）。
            if (!await TryEnsurePooledAsync(containerItem))
            {
                return McsBenchmarkContainerPlacement.Failed(
                    position, $"容器物品 {containerTemplateId} 的预制体入不了池");
            }

            try
            {
                var host = new GameObject("McsBenchFixedContainer");
                host.transform.position = position;
                var lootableContainer = host.AddComponent<LootableContainer>();
                LootItem.CreateLootContainer(lootableContainer, containerItem, containerItem.ShortName, Singleton<GameWorld>.Instance);

                McsBenchmarkLog.Info($"自建固定容器：模板 {containerTemplateId}，初始 DoorState={lootableContainer.DoorState}，"
                                   + $"位置 {McsBenchmarkLog.FormatVector(position)}");
                return McsBenchmarkContainerPlacement.Succeeded(lootableContainer, position);
            }
            catch (Exception exception)
            {
                // 自建容器依赖 `WorldInteractiveObject` 的序列化字段，失败是预期内的一种可能 —— 交给调用方退回借用/散落物
                return McsBenchmarkContainerPlacement.Failed(position, exception.Message);
            }
        }

        private static bool TryBorrowFixedContainer(
            Item child, Vector3 position, out LootableContainer borrowed, out Vector3 borrowedPosition, out string reason)
        {
            borrowed = null;
            borrowedPosition = position;
            reason = null;

            try
            {
                var candidates = LocationScene.GetAllObjects<LootableContainer>(false)
                    .Where(container => container != null && container.ItemOwner?.RootItem != null)
                    // ⚠️ **借用**（不是克隆）必须要求"容器还登记在 `ItemOwners` 里"：
                    // 借用是直接往**这台现成容器**里塞东西、指望 Mcs 能看见它 —— 被注销的容器 Mcs 看不见,
                    // 借它就等于那一轮静默失效。（克隆那条路不受此限，见 `CollectCloneSources`。）
                    .Where(IsRegisteredForLooting)
                    .Select(container => new
                    {
                        Container = container,
                        Distance = Vector3.Distance(container.transform.position, position),
                    })
                    .Where(entry => entry.Distance <= BorrowContainerMaxDistance)
                    .OrderBy(entry => entry.Distance)
                    .ToList();

                if (candidates.Count == 0)
                {
                    reason = $"附近 {BorrowContainerMaxDistance:F0}m 内没有可用的地图容器";
                    return false;
                }

                foreach (var candidate in candidates)
                {
                    if (!TryAddChildToGrid(candidate.Container.ItemOwner.RootItem, child, out var addReason))
                    {
                        reason = addReason;
                        continue;
                    }

                    borrowed = candidate.Container;
                    borrowedPosition = candidate.Container.transform.position;
                    McsBenchmarkLog.Info($"借用地图容器：{borrowed.name}，距期望落点 {candidate.Distance:F1}m，"
                                       + $"DoorState={borrowed.DoorState}，位置 {McsBenchmarkLog.FormatVector(borrowedPosition)}");
                    return true;
                }

                reason ??= "候选容器都装不下这件物品";
                return false;
            }
            catch (Exception exception)
            {
                reason = exception.Message;
                return false;
            }
        }

        /// <summary>
        /// 数一数 <paramref name="around"/> 周围 <paramref name="radius"/> 米内有多少个**地图原有的**
        /// `LootableContainer`（自带根物品的那种）。
        ///
        /// 为什么战利品筛选测试需要它：Mcs 的 `SetLootingTarget` 把"有用容器"整批排在普通物品**之前**、
        /// 而且容器那条支路**不看价格阈值**。所以只要扫描圈里有一个地图原有容器，它就会抢在
        /// "我们放的那件合格品"之前被锁定 —— 那一轮测的其实不是"有没有筛选"，而是"地图上正好有个箱子"。
        /// 把这个数字写进 evidence，就能把这类情况明确标成**环境干扰**，而不是含糊地记成"AI 没在筛选"。
        /// </summary>
        public static int CountNearbyMapContainers(Vector3 around, float radius, LootableContainer exclude = null)
        {
            try
            {
                var count = 0;
                foreach (var container in LocationScene.GetAllObjects<LootableContainer>(false))
                {
                    if (container == null || container.ItemOwner?.RootItem == null)
                    {
                        continue;
                    }

                    // ⚠️ 只数**还登记在 `GameWorld.ItemOwners` 里**的那些 —— 那才是"Mcs 的 30m 扫描会不会看见它"。
                    // 环境清理现在对容器只做**注销**、不销毁场景物件（见 `PurgeMapLootAround` 容器段的说明），
                    // 所以"场景里还有这个对象"不再等于"它会被 Mcs 选中"。
                    if (!IsRegisteredForLooting(container))
                    {
                        continue;
                    }

                    // 固定容器轮会**特意保留**一个真容器给那轮用 —— 它不算"环境干扰"，别把它数进去
                    if (exclude != null && ReferenceEquals(container, exclude))
                    {
                        continue;
                    }

                    // 我们**自己克隆/自建**的容器也不算环境干扰（根物品在保护名单里）—— 它就是本轮的载体
                    if (IsProtected(container.ItemOwner?.RootItem))
                    {
                        continue;
                    }

                    if (Vector3.Distance(container.transform.position, around) <= radius)
                    {
                        count++;
                    }
                }

                return count;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>
        /// 把 <paramref name="around"/> 周围 <paramref name="radius"/> 米内的**全部地图原有战利品**
        /// 从 Mcs 的扫描里清掉（地面散落物 + 固定容器），返回清理计数。
        ///
        /// 用户 2026-10-05 的要求是"直接删除销毁，而不是临时销毁"——落到实现上分两类，
        /// 判据统一是"**Mcs 的 30m 扫描（读 `GameWorld.ItemOwners`）还能不能看见它**"：
        ///   · **地面散落物** —— 真销毁：`GameWorld.DestroyLoot(lootItem)` →
        ///     `LootItem.Kill()` 里自带 `UnregisterFromCullingObject()` + `AssetPoolObject.ReturnToPool`
        ///     （`LootItem.cs:486-498`），回池、且 EFT 自己的剔除登记也被正确摘掉；
        ///   · **固定容器** —— **只注销、不销毁场景物件**：`LootableContainer` 没重写 `Kill()`
        ///     （`InteractableObject.Kill()` 是空方法），`DestroyLoot` 只把它从 `LootList` / `ItemOwners`
        ///     摘掉 —— 对 Mcs 来说它已经"不存在"了，而场景物件原封不动。
        ///     详见容器段里那段 `Object.Destroy` 的注释（销毁它会让遮挡剔除每帧刷 NRE、拖死游戏）。
        ///
        /// 为什么战利品筛选测试非做这一步不可：Mcs 每 10s 扫一圈 30m 内的战利品，而地图原有战利品
        /// **数量多、价格常常比我们放的那件高**（实测反复锁定同一个 32760 的图内物品），
        /// 容器优先级还整批排在普通物品之前 ⇒ 不清理的话，"它锁定了我们放的那件合格品"
        /// 有相当一部分轮次**必然**失败，而失败原因是环境、不是 AI。
        ///
        /// <paramref name="excludeItemIds"/> 是"我们自己放的"物品 id（含容器根物品）—— 绝不能误删。
        ///
        /// ⚠️ **`radius &lt;= 0` = 全图**（开测前那一次走 <see cref="PurgeWholeMapLoot"/>）。
        /// 为什么需要全图：Mcs 的 30m 扫描**以护航自己的位置为中心**，而护航在拾取过程中会走动 ——
        /// 只清老板周围 30m，就会漏掉它走出圈之后看到的东西（用户 2026-10-07 要求"开测前把地图中
        /// 所有的战利品都销毁"）。
        /// </summary>
        public static int PurgeMapLootAround(Vector3 around, float radius, HashSet<string> excludeItemIds)
        {
            var removed = 0;
            var gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld == null)
            {
                return 0;
            }

            // ① 地面散落物（LootItem）
            try
            {
                var lootItems = gameWorld.LootList?.OfType<LootItem>().ToList();
                if (lootItems != null)
                {
                    foreach (var lootItem in lootItems)
                    {
                        if (lootItem == null || lootItem.Item == null)
                        {
                            continue;
                        }

                        if (excludeItemIds != null && excludeItemIds.Contains(lootItem.Item.Id))
                        {
                            continue;
                        }

                        // 基准亲手给护航/玩家装上的装备（尤其是被套包挤下来的那个背包）绝不能删
                        if (IsProtected(lootItem.Item))
                        {
                            continue;
                        }

                        // 有护航正攥着它（= 正在拾取）⇒ 绝不能删。生产从不中途收回战利品，
                        // 这个窗口只有基准会踩到（`LootingTarget` 里还留着对它的引用）。
                        if (IsLootLockedByAnyBotPlayer(lootItem.Item))
                        {
                            continue;
                        }

                        // `radius <= 0` = 全图（见 `PurgeWholeMapLoot`）
                        if (radius > 0f && Vector3.Distance(lootItem.transform.position, around) > radius)
                        {
                            continue;
                        }

                        gameWorld.DestroyLoot(lootItem);
                        removed++;
                    }
                }
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"清理地图散落物时出错（{exception.Message}）—— 已清理 {removed} 件");
            }

            // ② 固定容器（`LootableContainer`，是场景物件、不在 `LootList` 里）
            //
            // 清的方式分两步 **都只动 `ItemOwners`、绝不销毁场景物件**（原因见 `UnregisterContainerContents`）：
            //   · 先把符合条件的容器**连同挂在它下面的每一件内容物**从扫描里注销；
            //   · 圈里留着容器会参与 Mcs 的候选（容器优先级整批排在普通物品之前、且不看价格阈值）⇒ 必须清。
            //
            // ⚠️ 固定容器**测试载体**不受影响：它走的是"**克隆**一台真容器到老板身边、用完销毁副本"
            //（见 `TryCloneContainerNearAsync`）—— 克隆只看 prefab 与序列化字段，**被注销的容器照样能当模板**
            //（所以 `CollectCloneSources` 已不再要求"还登记在 `ItemOwners` 里"）。
            var sceneContainerCountBefore = 0;
            try
            {
                var sceneContainers = LocationScene.GetAllObjects<LootableContainer>(false).ToList();
                sceneContainerCountBefore = sceneContainers.Count;

                // 先只**挑出**要注销的容器；真正注销放到循环外一次性做（见 `UnregisterContainerContents`）
                var toUnregister = new List<LootableContainer>();
                foreach (var container in sceneContainers)
                {
                    if (container == null || container.ItemOwner?.RootItem == null)
                    {
                        continue;
                    }

                    if (IsProtected(container.ItemOwner.RootItem))
                    {
                        continue;
                    }

                    // 同散落物：有护航正锁着它（多半是把它当成了固定容器载体）就不能删
                    if (IsLootLockedByAnyBotPlayer(container.ItemOwner.RootItem))
                    {
                        continue;
                    }

                    if (excludeItemIds != null && excludeItemIds.Contains(container.ItemOwner.RootItem.Id))
                    {
                        continue;
                    }

                    // `radius <= 0` = 全图（见 `PurgeWholeMapLoot`）
                    if (radius > 0f && Vector3.Distance(container.transform.position, around) > radius)
                    {
                        continue;
                    }

                    // 已经注销过的（上一轮/开测时清过）不再重复计一次
                    if (!IsRegisteredForLooting(container))
                    {
                        continue;
                    }

                    // ⚠️ **只 `DestroyLoot`（注销），绝不 `Object.Destroy(container.gameObject)`。**
                    //
                    // `GameWorld.DestroyLoot(IKillable)` 已经把我们需要的都做了：
                    //   · `LootList.Remove` + `ItemOwners.Remove(container.ItemOwner)`
                    //     （`GameWorld.cs:1061-1064`）—— 而 Mcs 的 30m 扫描读的正是
                    //     `GameWorld.ItemOwners`（`Tools.GetRangeOwnerItemData`）⇒ 摘掉之后它就**再也看不见**
                    //     这个容器了，"扫描圈里只剩我们放的东西"这个目标已经达成；
                    //   · 然后调 `container.Kill()`，而 `LootableContainer` **没有重写** `Kill()` ——
                    //     基类 `InteractableObject.Kill()` 是**空方法**（`InteractableObject.cs:43-45`）
                    //     ⇒ 场景物件、碰撞体、渲染器全都原封不动。
                    //
                    // 反过来，一旦自己 `Object.Destroy(container.gameObject)`（旧实现）：
                    // 地图容器是**场景静态物件**，它的 `Renderer` 被 EFT 的遮挡剔除
                    // （`Koenigz.PerfectCulling`）烘进了 `PerfectCullingBakeGroup`。GameObject 一销毁，
                    // bake group 里就留下一个**已销毁的 Renderer** ⇒ 之后每次剔除单元切换都炸：
                    //     NullReferenceException
                    //       at UnityEngine.Renderer.set_enabled(...)
                    //       at Koenigz.PerfectCulling.PerfectCullingBakeGroup.Toggle(bool)
                    //       at Koenigz.PerfectCulling.EFT.PerfectCullingCrossSceneGroup.Update()
                    // 实测 2026-10-06：异常**每帧刷**、日志暴涨，直接把游戏拖死（Unity 的 `Player.log` 里
                    // 从 +297.5s 一直刷到文件末尾）。**生产从不销毁地图容器，只有基准的清理会** ⇒ 绝不能再这么写。
                    toUnregister.Add(container);
                }

                // —— 把这批容器**以及挂在它们下面的每一件物品**一并注销 ——
                UnregisterContainerContents(gameWorld, toUnregister, excludeItemIds, ref removed);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"清理地图容器时出错（{exception.Message}）—— 已清理 {removed} 个");
            }

            // 自检：环境清理**只允许注销**，不允许销毁场景物件 ——
            // 场景里的 `LootableContainer` 数量一旦减少，就说明又有人 `Object.Destroy` 了场景对象，
            // 那正是让 EFT 遮挡剔除（PerfectCulling）每帧刷 NRE 的成因（见上面 `DestroyLoot` 的注释）。
            // 这条自检是给未来的自己兜底：真踩了要立刻在日志里看见，而不是等到游戏卡死。
            try
            {
                var sceneContainerCountAfter = LocationScene.GetAllObjects<LootableContainer>(false).Count();
                if (sceneContainerCountAfter < sceneContainerCountBefore)
                {
                    McsBenchmarkLog.Warning($"⚠️ 环境清理把场景里的 LootableContainer 从 {sceneContainerCountBefore} 个"
                                          + $"减到 {sceneContainerCountAfter} 个 —— 清理只允许**注销**，"
                                          + "**绝不允许销毁场景物件**（销毁会让 EFT 的遮挡剔除 PerfectCulling 每帧刷 NRE）");
                }
            }
            catch (Exception)
            {
                // 自检而已，取不到就不查
            }

            return removed;
        }

        /// <summary>
        /// **全图清理**（开测前用一次）：不看距离，把地图上所有还被 Mcs 扫得到的战利品都清掉。
        ///
        /// 用户 2026-10-07 要求："在战利品测试开始前，将地图中所有的战利品都给我进行销毁"。
        /// 实测动机：只清 30m 圈会漏掉"护航走出去之后看到的地图原有战利品 + 地图容器的内容物"，
        /// 它们价格高、又排在候选前面 ⇒ 会抢答，把 `loot.isolation` / `loot.pickRan` / `loot.picked`
        /// 一起拖红（2026-10-07 那局 15 轮里有 6~9 轮被同一台容器的内容物抢答）。
        /// </summary>
        public static int PurgeWholeMapLoot(HashSet<string> excludeItemIds)
        {
            return PurgeMapLootAround(Vector3.zero, 0f, excludeItemIds);
        }

        /// <summary>
        /// 把一批地图容器**连同挂在它们下面的每一件物品**从 Mcs 的扫描里注销掉（`ItemOwners`）。
        ///
        /// ⚠️ **为什么必须连内容物一起注销**（2026-10-07 实测定性）：
        /// `GameWorld.DestroyLoot(container)` 只摘掉容器**自己**那个 owner（`GameWorld.cs:1061-1064`），
        /// 而**容器里的每件物品各自在 `GameWorld.ItemOwners` 里也有条目** —— 于是"清完容器"之后
        /// Mcs 的 30m 扫描**照样看得见里面的东西**。实测表现：
        ///   · `loot.isolation` 报"抢答物 60098b1705871270cd5352a1@10836（**是地图容器的内容物**：容器模板 …）"，
        ///     15 轮里有 6~9 轮被同一台容器的内容物抢答；
        ///   · 护航锁定这些内容物之后去捡，而那个容器**已经被我们注销** ⇒ `StartLooting` 的前置守卫不成立、
        ///     动作永远不启动 ⇒ `loot.pickRan` 报"锁定了却没去捡"。
        /// 两个红项是同一个根因，只清容器是治不了的。
        ///
        /// 判据与 `DescribeOwnerChain` 完全一致：`GetComponentInParent&lt;LootableContainer&gt;()`
        /// （它从**自身**开始找，所以容器自己那条也会命中；`DestroyLoot` 里再删一次无害）。
        ///
        /// ⚠️ 只动 `ItemOwners`，**不销毁任何场景物件** —— 这也是"克隆真容器"仍然可行的前提：
        /// 克隆只看 prefab 与序列化字段，被注销的容器照样能当模板（克隆体会被 `CreateLootContainer`
        /// 重新登记一个**全新的** owner）。
        /// </summary>
        private static void UnregisterContainerContents(
            GameWorld gameWorld, List<LootableContainer> containers, HashSet<string> excludeItemIds,
            ref int removed)
        {
            if (containers == null || containers.Count == 0)
            {
                return;
            }

            var targetContainers = new HashSet<LootableContainer>(containers);

            // 一次遍历搞定：每个 owner 只需问一次"我挂在哪台容器下"
            foreach (var pair in gameWorld.ItemOwners.ToList())
            {
                var ownerRoot = pair.Key?.RootItem;
                var ownerTransform = ownerRoot?.GetData()?.RootTransform;
                if (ownerRoot == null || ownerTransform == null)
                {
                    continue;
                }

                var ownerContainer = ownerTransform.GetComponentInParent<LootableContainer>();
                if (ownerContainer == null || !targetContainers.Contains(ownerContainer))
                {
                    continue;
                }

                // 我们自己装的/放的（保护名单、排除集）一件都不能动
                if (IsProtected(ownerRoot))
                {
                    continue;
                }

                if (excludeItemIds != null && excludeItemIds.Contains(ownerRoot.Id))
                {
                    continue;
                }

                gameWorld.ItemOwners.Remove(pair.Key);

                // 容器自己那条由下面的 `DestroyLoot` 负责计数；这里只数"内容物"
                if (!ReferenceEquals(ownerContainer.ItemOwner, pair.Key))
                {
                    removed++;
                }
            }

            // ⚠️ **只 `DestroyLoot`（注销），绝不 `Object.Destroy(container.gameObject)`** ——
            // 地图容器的 `Renderer` 被 EFT 的遮挡剔除（`Koenigz.PerfectCulling`）烘进了 bake group，
            // 一销毁就留下死 renderer ⇒ 每次剔除单元切换都炸 `Renderer.set_enabled` NRE ⇒ 每帧刷、卡死。
            // `DestroyLoot` 做的是 `LootList.Remove` + `ItemOwners.Remove` + 交互射线清理 + `Kill()`，
            // 而 `LootableContainer.Kill()` 是**空方法** ⇒ 场景物件、碰撞体、渲染器原封不动。
            foreach (var container in containers)
            {
                gameWorld.DestroyLoot(container);
                removed++;
            }
        }

        /// <summary>
        /// 选中的那件东西"**挂在谁身上**" —— 用来区分"独立的地面散落物"与"某个地图容器的内容物"。
        ///
        /// 为什么需要（用户 2026-10-07 提出）：环境清理对容器**只注销根物品**，所以需要一条能把
        /// 抢答物分门别类的证据 —— 是"环境没清干净的独立战利品"，还是"从某个容器里被翻出来的东西"。
        ///
        /// ⚠️ **事实核对（2026-10-07 读 EFT 源码后更正）**：`GameWorld.ItemOwners` 是
        /// `Dictionary&lt;IItemOwner, ItemOwnerWorldData&gt;`，**一棵物品树一个 owner** ——
        /// `DestroyLoot` 注销容器就是 `ItemOwners.Remove(lootableContainer.ItemOwner)` 这一句
        ///（`GameWorld.cs:1061-1064`）。所以"容器被注销了、它的内容物在 Mcs 眼里还活着"这个
        /// 曾经的担心**不成立**：整棵树跟着 owner 一起从 30m 扫描（`Tools.GetRangeOwnerItemData`）
        /// 里消失了。这条诊断保留的价值只在于**分类**（见上）。
        /// </summary>
        public static string DescribeOwnerChain(Item item)
        {
            if (item == null)
            {
                return string.Empty;
            }

            try
            {
                var rootTransform = item.GetData()?.RootTransform;
                if (rootTransform == null)
                {
                    return "（挂在哪儿查不到）";
                }

                var container = rootTransform.GetComponentInParent<LootableContainer>();
                if (container != null && container.ItemOwner?.RootItem != null)
                {
                    return $"（**是地图容器的内容物**：容器模板 {container.ItemOwner.RootItem.TemplateId}）";
                }

                return "（**独立的地面散落物**：不挂在任何容器上）";
            }
            catch (Exception)
            {
                return "（挂在哪儿查不到）";
            }
        }

        /// <summary>
        /// 这个容器是否还**登记在 `GameWorld.ItemOwners` 里**（= Mcs 的 30m 扫描还看得见它）。
        ///
        /// 用途：环境清理对容器只做**注销**、不销毁场景物件（见 <see cref="PurgeMapLootAround"/> 容器段），
        /// 所以"场景里还有这个 `LootableContainer`"**不等于**"它会被 Mcs 选中" ——
        /// 统计"环境干扰"、挑选可克隆/可借用的模板，都必须按这个判据过滤，
        /// 否则已经清理干净的容器会被反复计入（挑到一个已被注销的容器 = 那一轮静默失效）。
        /// </summary>
        public static bool IsRegisteredForLooting(LootableContainer container)
        {
            if (container?.ItemOwner == null)
            {
                return false;
            }

            try
            {
                var gameWorld = Singleton<GameWorld>.Instance;
                return gameWorld != null && gameWorld.ItemOwners.ContainsKey(container.ItemOwner);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>把它登记进"绝不允许被清理销毁"的名单（只记根物品 id）。</summary>
        public static void ProtectItem(Item item)
        {
            if (item != null)
            {
                _protectedItemIds.Add(item.Id);
            }
        }

        private static bool IsProtected(Item item)
        {
            return item != null && _protectedItemIds.Contains(item.Id);
        }

        // ============================================================================================
        // 固定容器：**克隆**一台地图真容器（用户 2026-10-07 指定）
        //
        // 为什么不再"搬原件"（旧做法，已废弃）：搬 = 把场景里的静态物件连同它的 `NavMeshObstacle`
        // 一起挪到老板身边、用完再挪回原位。挪不干净就会**留在 30m 扫描圈里参与后面每一轮的候选**
        //（实测 `loot.isolation` 恰好在容器轮之后的第 4/7 轮报过"有东西抢答"），
        // 而且原件挪走期间还会牵动导航网格。
        //
        // 克隆：**原件一动不动**，我们 `Instantiate` 一份**带真实序列化字段**的副本
        //（`DoorState` / `InitialDoorState` / `Grips` / `IsAlwaysLootable` / 碰撞体 / 音效全是真取值），
        // 再给它接上**自己的** `ItemOwner`，摆到老板身边；用完直接销毁副本 ——
        // 副本是我们 `Instantiate` 出来的、**不在遮挡剔除的 bake group 里**，销毁它安全
        //（当初那次卡死的 NRE 来自销毁**场景原有的**容器，不是移动）。
        //
        // ⚠️ 这正是"自建容器"不行的原因：`TryBuildFixedContainer` 走 `new GameObject` +
        // `AddComponent<LootableContainer>`，**所有序列化字段都是默认值**（`DoorState=EDoorState.None`），
        // 它压根不是一台真正的可搜容器，拿它测出来的结论无效（用户 2026-10-05 指出）。
        // ============================================================================================

        /// <summary>
        /// **只读**地在全图找"可作为克隆模板的真容器"，返回最适合的那一台（找不到返回 null）。
        ///
        /// 挑选规则：
        ///   · `LocationScene.GetAllObjects&lt;LootableContainer&gt;(false)` —— **整张图**，不是 30m 圈内；
        ///   · 排除 `DoorState == Locked`（开门必失败）与 `IsAlwaysLootable`（多半是任务/事件箱）；
        ///   · **不要求**"还登记在 `ItemOwners` 里"（开测前会全图注销容器；克隆只取 prefab 与序列化字段，
        ///     克隆体会被 `CreateLootContainer` 重新登记一个全新 owner）；
        ///   · 传了 <paramref name="child"/> 时，还要求模板的某个格子装得下它、且过滤器收它（`CanFitItem`）；
        ///   · 排序：**总格数降序**，并列时离参考点近的优先。
        ///
        /// 本方法**不改场景**（不搬、不销毁、不清内容物）—— 那一套已经淘汰。
        /// </summary>
        public static LootableContainer FindCloneSourceContainer(Vector3 near, Item child, out string note)
        {
            var candidates = CollectCloneSources(near, child);
            if (candidates.Count == 0)
            {
                note = child == null
                    ? "全地图没有可用作模板的真容器（锁着 / 任务箱 / 已被注销 / 没有格子）"
                    : $"全地图没有「某个格子装得下 {child.Width}×{child.Height} 且过滤器收它」的真容器模板";
                return null;
            }

            var picked = candidates
                .OrderByDescending(entry => entry.TotalGrid)
                .ThenBy(entry => entry.Distance)
                .First();

            note = $"可克隆的真容器模板：{picked.TemplateId}（内部合计 {picked.TotalGrid} 格、单格最大 "
                 + $"{picked.MaxSingleGrid}，DoorState={picked.Container.DoorState}），原件距参考点 "
                 + $"{picked.Distance:F0}m；候选共 {candidates.Count} 个（按总格数取最大）"
                 + "。每轮**克隆**一台到老板身边、用完销毁副本，**原件一动不动**";
            return picked.Container;
        }

        /// <summary>
        /// 把一台真容器**克隆**到 <paramref name="position"/> 附近，并把 <paramref name="child"/> 放进它的格子里。
        ///
        /// 顺序不能变：
        ///   ① `Instantiate` 原件的**整棵层级**（子物体 / 碰撞体 / 音效 / `NavMeshObstacle` 都是真取值），
        ///      立刻 `SetActive(false)` —— 此刻它的 `ItemOwner` 还**指向原件**，激活会注册出重复条目；
        ///   ② 造一台**同模板**的新容器物品、把这件测试件放进它的格子；
        ///   ③ `LootItem.CreateLootContainer(clone, item, …)` —— 游戏自己的那句
        ///     （`lc.Init(new ItemController(item, …))` + `gameWorld.RegisterLoot<LootableContainer>(lc)`），
        ///      把副本的 `ItemOwner` 换成**我们自己的**；
        ///   ④ 关掉副本的 `Obstacle`（`NavMeshObstacle` 会在老板身边雕洞，护航就走不到 3m 内）、
        ///      激活、`Physics.SyncTransforms()` 让物理/射线查询看到新位置。
        /// </summary>
        /// <summary>
        /// `TryCloneContainerNearAsync` / `TryBuildFixedContainerAsync` 的返回载体。
        ///
        /// 为什么不用 `out` 参数：**`async` 方法不允许 `out` / `ref` 参数**（C# 规范）。
        /// `Container` 为 null 即失败，失败原因看 `Reason`。
        /// </summary>
        private sealed class McsBenchmarkContainerPlacement
        {
            public LootableContainer Container;
            public Vector3 Position;
            public string Reason;

            public static McsBenchmarkContainerPlacement Succeeded(LootableContainer container, Vector3 position)
            {
                return new McsBenchmarkContainerPlacement { Container = container, Position = position };
            }

            public static McsBenchmarkContainerPlacement Failed(Vector3 position, string reason)
            {
                return new McsBenchmarkContainerPlacement { Position = position, Reason = reason };
            }

            /// <summary>失败，并把已经 `Instantiate` 出来的临时宿主销毁掉（避免留下孤儿物体）。</summary>
            public static McsBenchmarkContainerPlacement DestroyFailed(GameObject host, Vector3 position, string reason)
            {
                if (host != null)
                {
                    UnityEngine.Object.Destroy(host);
                }

                return new McsBenchmarkContainerPlacement { Position = position, Reason = reason };
            }
        }

        private static async Task<McsBenchmarkContainerPlacement> TryCloneContainerNearAsync(Item child, Vector3 position)
        {
            var clonePosition = position;

            var candidates = CollectCloneSources(position, child);
            if (candidates.Count == 0)
            {
                return McsBenchmarkContainerPlacement.Failed(
                    position, "全地图找不到「某格装得下这件、且过滤器收它」的真容器模板");
            }

            var source = candidates
                .OrderByDescending(entry => entry.TotalGrid)
                .ThenBy(entry => entry.Distance)
                .First();

            // 落点用撒点那套环带（2~5m，与战利品撒点同一档）—— 太近会与老板胶囊重叠，太远则离扫描中心太偏
            if (!TryResolveDropPosition(position, 2f, 5f, out clonePosition, out var dropReason))
            {
                return McsBenchmarkContainerPlacement.Failed(position, dropReason);
            }

            GameObject host = null;
            try
            {
                host = UnityEngine.Object.Instantiate(source.Container.gameObject);
                host.name = "McsBenchCloneContainer";
                host.SetActive(false);
                host.transform.SetPositionAndRotation(clonePosition, source.Container.transform.rotation);

                var containerItem = CreateItem(source.TemplateId);
                if (containerItem == null)
                {
                    return McsBenchmarkContainerPlacement.DestroyFailed(
                        host, clonePosition, $"模板容器 {source.TemplateId} 造不出物品");
                }

                if (!TryAddChildToGrid(containerItem, child, out var addReason))
                {
                    return McsBenchmarkContainerPlacement.DestroyFailed(host, clonePosition, addReason);
                }

                // 容器物品自己的预制体同样要入池：`CreateLootContainer` 会立刻拿它去造容器实例，
                // 没进池就是 `ObjectsFactory.CreateItemAsync` 里那句空引用（见方法注释里的实测）。
                if (!await TryEnsurePooledAsync(containerItem))
                {
                    return McsBenchmarkContainerPlacement.DestroyFailed(
                        host, clonePosition, $"容器物品 {source.TemplateId} 的预制体入不了池");
                }

                var clonedContainer = host.GetComponent<LootableContainer>();
                if (clonedContainer == null)
                {
                    return McsBenchmarkContainerPlacement.DestroyFailed(
                        host, clonePosition, "克隆出来的物体上没有 LootableContainer 组件");
                }

                LootItem.CreateLootContainer(
                    clonedContainer, containerItem, containerItem.ShortName, Singleton<GameWorld>.Instance);

                // 克隆体带着原件的 `Obstacle`（`NavMeshObstacle`）—— 不关掉会在老板身边挖一个洞
                if (clonedContainer.Obstacle != null)
                {
                    clonedContainer.Obstacle.enabled = false;
                }

                host.SetActive(true);
                Physics.SyncTransforms();

                ProtectItem(containerItem);

                McsBenchmarkLog.Info($"已克隆真容器：模板 {source.TemplateId}"
                                   + $"（原件 DoorState={source.Container.DoorState}、内部合计 {source.TotalGrid} 格）"
                                   + $" → {McsBenchmarkLog.FormatVector(clonePosition)}"
                                   + $"（距参考点 {Vector3.Distance(clonePosition, position):F1}m），"
                                   + $"克隆体 DoorState={clonedContainer.DoorState}"
                                   + $"（与原件一致才说明序列化字段真的被克隆过来了）");
                return McsBenchmarkContainerPlacement.Succeeded(clonedContainer, clonePosition);
            }
            catch (Exception exception)
            {
                return McsBenchmarkContainerPlacement.DestroyFailed(
                    host, clonePosition, exception.GetType().Name + "：" + exception.Message);
            }
        }

        /// <summary>枚举"可作为克隆模板的真容器"候选（只读）。</summary>
        private static List<(LootableContainer Container, string TemplateId, int TotalGrid, int MaxSingleGrid, float Distance)>
            CollectCloneSources(Vector3 near, Item child)
        {
            var result = new List<(LootableContainer, string, int, int, float)>();

            foreach (var container in LocationScene.GetAllObjects<LootableContainer>(false).ToList())
            {
                var rootItem = container?.ItemOwner?.RootItem;
                if (rootItem == null)
                {
                    continue;
                }

                // ⚠️ **不再要求"还登记在 `ItemOwners` 里"**（2026-10-07 改）：
                // 开测前会做一次**全图清理**（`PurgeWholeMapLoot`），把所有地图容器都注销掉；
                // 若这里仍按"还登记着"过滤，候选就永远是 0、固定容器路径全废。
                // 被注销**不影响克隆**：克隆只取它的 prefab 与序列化字段，克隆体会被
                // `LootItem.CreateLootContainer` 重新登记一个**全新的** owner ⇒ Mcs 照样看得见克隆体。
                // （"借用现成容器"那条路仍然必须过滤 —— 见 `TryBorrowFixedContainer`。）

                if (container.DoorState == EDoorState.Locked || container.IsAlwaysLootable)
                {
                    continue;
                }

                var templateId = rootItem.TemplateId.ToString();
                if (child != null && !CanFitItem(templateId, child))
                {
                    continue;
                }

                var metrics = GetContainerMetrics(rootItem);
                if (metrics.MaxSingleGrid < 4)
                {
                    continue;
                }

                result.Add((container, templateId, metrics.TotalGrid, metrics.MaxSingleGrid,
                    Vector3.Distance(container.transform.position, near)));
            }

            return result;
        }

        /// <summary>
        /// 一件已经进了世界的物品的**运行时价格**：优先用 Mcs 的 `LootData.Offer`，
        /// 没被扫描到（Offer 还是 0）时退回 Mcs 自己的取价函数 `ContainsBestPrice()`。
        /// </summary>
        private static long GetRuntimePrice(Item item)
        {
            if (item == null)
            {
                return 0L;
            }

            try
            {
                if (item.GetData() is LootData lootData && lootData.Offer != null && lootData.Offer.Price > 0)
                {
                    return lootData.Offer.Price;
                }
            }
            catch (Exception)
            {
                // 取不到就往下走
            }

            try
            {
                return item.ContainsBestPrice().Price;
            }
            catch (Exception)
            {
                return 0L;
            }
        }

        private static void RemoveChildFromContainer(Item containerItem, Item child)
        {
            var grid = GetFirstGrid(containerItem);
            if (grid == null || child == null)
            {
                return;
            }

            // `ContainedItems[child]` 取不到会抛 —— 不在这个格子里就没什么可摘的
            if (!grid.Contains(child))
            {
                return;
            }

            try
            {
                // 与放置同理：走 `Grid.RemoveItem` 才会**同时**刷新占位表
                //（只从 `ContainedItems` 里删，那个位置会一直"看起来被占着"）。
                grid.RemoveItem(child, grid.ContainedItems[child], true);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"把借用容器里的战利品摘掉失败（{exception.Message}）—— 该容器会多一件东西，不影响结论");
            }
        }

        private static Grid GetFirstGrid(Item containerItem)
        {
            if (containerItem is not ContainerCollection containerCollection)
            {
                return null;
            }

            return containerCollection.Containers.OfType<Grid>().FirstOrDefault();
        }

        private static bool TryAddChildToGrid(Item containerItem, Item child, out string reason)
        {
            reason = null;

            var grid = GetFirstGrid(containerItem);
            if (grid == null)
            {
                reason = $"{containerItem.TemplateId} 不是带格子的容器（取不到 Grid）";
                return false;
            }

            // ⚠️ **先判"这个 Grid 收不收这件物品"**：`Grid.FindFreeSpace` 返回 null 有**两种**完全不同的原因 ——
            //   · 该 Grid 的**过滤器**不接受它（`Filters.CheckItemFilter` 直接 false）⇒ 换多少位置都没用，
            //     这件东西**永远**进不了这个容器（武器箱只收武器/配件、保险箱只收贵重品就是这么回事）；
            //   · 尺寸/占位问题 ⇒ 可以换个格子或换个容器再试。
            // 实测出现过「格子 4×2、物品 1×1、已占 0 件」却报"装不下"—— 就是第一类，而旧文案把它盖住了。
            if (!grid.Filters.CheckItemFilter(child))
            {
                reason = $"{containerItem.TemplateId} 的格子**过滤器拒收**这件物品"
                       + $"（格子 {grid.GridWidth}×{grid.GridHeight}，物品 {child.Width}×{child.Height}，"
                       + $"模板 {child.TemplateId}）—— 尺寸装得下，是这个容器不收这一类";
                return false;
            }

            var location = grid.FindFreeSpace(child);
            if (location == null)
            {
                var occupied = string.Join("，", grid.ContainedItems
                    .Where(pair => pair.Key != null)
                    .Select(pair => $"{pair.Key.TemplateId}({pair.Key.Width}×{pair.Key.Height})@({pair.Value.x},{pair.Value.y})"));

                reason = $"格子 {grid.GridWidth}×{grid.GridHeight} 没有空位放下 {child.Width}×{child.Height}"
                       + $"（已占 {grid.ContainedItems.Count} 件"
                       + (occupied.Length == 0 ? string.Empty : $"：[{occupied}]") + "）";
                return false;
            }

            // ⚠️ **必须走游戏自己的插入路径 `Grid.AddItemWithoutRestrictions`**
            //（内部 = `ItemCollection.Add` + `SetLayout(...)` + `FillSpaceBuffer()`）：
            // 它既登记字典、**也刷新格子的占位表**（`Grid.Vertical` / `Horizontal`）。
            // 直接戳 `grid.ContainedItems.Add` 只做了前半句 —— 占位表不更新 ⇒ 下一件物品
            // 的 `FindFreeSpace` 仍会把同一格判成空的 ⇒ **两件物品占同一格**
            //（用户实测看到过：`护航背包格子重叠（格 (0,0) 被两件物品占据）`）。
            var result = grid.AddItemWithoutRestrictions(child, location);
            if (!result.Succeeded)
            {
                reason = $"格子 {grid.GridWidth}×{grid.GridHeight} 有空位、但插入被引擎拒绝（{result.Error}）";
                return false;
            }

            return true;
        }

        // ============================================================================================
        // 内部：模板挑选与入池
        // ============================================================================================

        /// <summary>
        /// **随机**挑一个**可装备容器**（背包 / 弹挂）模板：只要求"它有一个格子装得下
        /// <paramref name="requiredWidth"/>×<paramref name="requiredHeight"/> 这件物品"，
        /// **其余一律按模板原本的大小来**。
        ///
        /// ⚠️ **绝对不要再做"取容量最大 + 必须比护航身上那个更大"的加工**（旧版就是这么写的，已废弃）：
        /// 那样每轮都生成一个"内部巨大、外部占用相对极小"的容器，而 Mcs 的
        /// `IsContainerWithAdditionalGrid = ContainerGridCount > ItemGridCount`（`Datas/LootData.cs:25`）
        /// 是"内部格数 > 外部占用格数"——于是这个容器**稳赚格子**、**必然**成为它的最优先拾取目标，
        /// 表现成"反复捡同一个超大背包"（用户 2026-10-05 明确指出）。
        /// 塔科夫里绝大多数容器内部格数 ≈ 外部占用（少数更小），套包通常是亏本；只有**少数**才值得套。
        /// 所以这里改成随机取原尺寸模板：有的轮次是"值得套"、有的轮次是"亏本、不该拿"，
        /// 两种情形才都有意义（断言按 `IsUsefulContainerFor` 分两条路）。
        ///
        /// ⚠️ **只能挑背包 / 弹挂**：`SpawnInBackpackAsync` 要把这个容器当**地面刚体战利品**摆下去
        ///（`GameWorld.SetupItem` → `LootItem.CreateLootWithRigidbody`）。固定容器（保险箱/武器箱那种）
        /// 的预制体是**静态容器**，走 `CreateLootWithRigidbody` 时 `CreateLootPrefab` 取不到刚体件、
        /// 下一句 `GetComponent` 就空引用 —— 实测正是栽在这里（4 件只成 1 件，另外几件报
        /// `LootItem.CreateLoot[T]` 的 NRE）。
        /// </summary>
        public static string PickEquipableContainerTemplateId(Item child)
        {
            return PickContainerTemplateId(child, true);
        }

        /// <summary>
        /// **随机**挑一个**固定容器**模板（保险箱 / 武器箱那种 `EItemType.Container`），同样按模板原本大小。
        /// `TryBuildFixedContainer` 走 `LootItem.CreateLootContainer`，需要的正是这一类静态容器预制体 ——
        /// 与 <see cref="PickEquipableContainerTemplateId"/> 恰好相反，不能混用。
        /// </summary>
        public static string PickStationaryContainerTemplateId(Item child)
        {
            return PickContainerTemplateId(child, false);
        }

        /// <summary>
        /// 一件物品的容器指标，用于**预测 Mcs 会不会把它当"有用容器"**（复刻 `CheckUsefulContainer` 的判据）。
        /// </summary>
        /// <param name="Footprint">外部占用格数（`Item.Width * Item.Height`）。</param>
        /// <param name="TotalGrid">内部格子合计（`ContainerGridCount`）。</param>
        /// <param name="MaxSingleGrid">最大的单个格子面积（`MaxSingleGridCount`）。</param>
        public static (int Footprint, int TotalGrid, int MaxSingleGrid) GetContainerMetrics(Item item)
        {
            if (item == null)
            {
                return (0, 0, 0);
            }

            var footprint = item.Width * item.Height;
            if (item is not SearchableItem searchableItem)
            {
                return (footprint, 0, 0);
            }

            var total = 0;
            var maxSingle = 0;
            foreach (var grid in searchableItem.Grids)
            {
                var area = grid.GridWidth * grid.GridHeight;
                total += area;
                if (area > maxSingle)
                {
                    maxSingle = area;
                }
            }

            return (footprint, total, maxSingle);
        }

        /// <summary>
        /// **复刻 Mcs `LootProp.CheckUsefulContainer`（`LootProp.cs:123-206`）的判据**：
        /// 给定护航**对应槽位上现在装着的那个容器**，这个地上的容器会不会被当成"有用容器"。
        ///
        /// 五条（按 Mcs 的顺序）：① 槽位是空的 ⇒ Equip；② 它的最大单格装得下候选的占用格 ⇒ Nest In；
        /// ③ 候选的最大单格装得下它的占用格 ⇒ Nest Out；④ 候选内部合计更大 ⇒ Swap；
        /// ⑤ 候选 `内部 > 外部占用` ⇒ Take。都不满足 ⇒ `Reset()`，**不算有用容器**。
        ///
        /// ⚠️ **绝不能加"候选自身没有格子就判亏本"这类守卫**（我上一版加过，是错的）：
        /// Mcs 那五条**只看槽位状态**，与候选自身有没有 Grid 无关 —— 槽位为空时任何东西都是 Equip。
        /// 实测代价：1×1 且非 `SearchableItem` 的"胸挂"模板（`TotalGrid = 0`）被我误判成"亏本不该拿"，
        /// 而 Mcs 明明会拿它（TacticalVest 槽为空）⇒ `loot.round15.container` 假红。
        /// </summary>
        public static bool IsUsefulContainerFor(Item candidate, Item equippedInMatchingSlot)
        {
            if (equippedInMatchingSlot == null)
            {
                return true;
            }

            var candidateMetrics = GetContainerMetrics(candidate);
            var currentMetrics = GetContainerMetrics(equippedInMatchingSlot);
            if (currentMetrics.MaxSingleGrid >= candidateMetrics.Footprint)
            {
                return true;
            }

            if (candidateMetrics.MaxSingleGrid >= currentMetrics.Footprint)
            {
                return true;
            }

            if (candidateMetrics.TotalGrid > currentMetrics.TotalGrid)
            {
                return true;
            }

            return candidateMetrics.TotalGrid > candidateMetrics.Footprint;
        }

        /// <summary>取一件物品的 `EItemType`（转调 `ItemViewFactory`，省得调用方也要引 `EFT.UI.DragAndDrop`）。</summary>
        public static EItemType GetItemType(Item item)
        {
            return ItemViewFactory.GetItemType(item.GetType());
        }

        /// <summary>
        /// 这件物品会不会被 Mcs 当成"**可装备容器**"（走容器优先支路、且不看价格阈值）。
        ///
        /// 判据逐句对齐 `Datas/LootData.cs:26`：
        /// `IsEquipableContainer => ItemType == Backpack || (ItemType == Equipment &amp;&amp; Item is not Headphones)`。
        /// ⚠️ **胸挂（`EItemType.Equipment`、非耳机）也在这一类里**：只按"有没有 Grid"去排除容器是不够的，
        /// 胸挂/弹挂作为**陪衬**放在地上也会被容器优先级先捞走（实测 `loot.round12/13.qualified` 就是这么红的）。
        /// ⚠️ **`EItemType.Container`（固定容器如武器箱/保险箱）不算** —— Mcs 那条支路只认
        /// Backpack 与 Equipment 两种类型（取槽位时其余一律 `null` ⇒ `Reset()`）。把它算进来会让
        /// "装在固定容器里的那件"被误判成"容器轮"，从而用错判据（这是一个曾经的错）。
        /// </summary>
        public static bool IsMcsEquipableContainer(Item item)
        {
            if (item == null)
            {
                return false;
            }

            var itemType = GetItemType(item);
            if (itemType == EItemType.Backpack)
            {
                return true;
            }

            return itemType == EItemType.Equipment && item is not Headphones;
        }

        /// <summary>
        /// 找一个**格子面积最大**的 `EItemType.Backpack` 模板（给护航换成大背包用）。
        /// 只按模板原本大小挑，不做任何加工；找不到返回 null。
        /// </summary>
        public static string FindLargestBackpackTemplateId(out int gridArea)
        {
            gridArea = 0;

            var itemFactory = Singleton<ItemFactory>.Instance;
            if (itemFactory == null)
            {
                return null;
            }

            string best = null;
            foreach (var templateKey in itemFactory.ItemTemplates.Keys)
            {
                try
                {
                    var item = itemFactory.CreateItem(MongoID.Generate(), templateKey.ToString(), null);
                    if (item == null || GetItemType(item) != EItemType.Backpack)
                    {
                        continue;
                    }

                    var grid = GetFirstGrid(item);
                    if (grid == null)
                    {
                        continue;
                    }

                    var area = grid.GridWidth * grid.GridHeight;
                    if (area > gridArea)
                    {
                        gridArea = area;
                        best = templateKey.ToString();
                    }
                }
                catch (Exception)
                {
                    // 个别模板造不出来是正常的，跳过
                }
            }

            return best;
        }

        /// <summary>
        /// 把一件物品从它**当前所在的格子**里摘出来（只改物品树，不落地上）。
        /// 用途：每轮结束时清掉护航从测试里捡走的战利品，把它的背包恢复干净 ——
        /// 不清的话它会跨轮累积，到后面**没空间**再捡，整轮变成"环境导致的不通过"。
        ///
        /// ⚠️ **装备槽上的物品绝不动**（2026-10-06）：护航可能把我们的测试容器 Equip/Swap 到背包槽上，
        /// 这时把它摘掉等于**把护航的背包扒了** —— 之后每一轮都"没空间"，表现成"我给它换的大背包被销毁了"。
        /// 槽位上那个容器交给每轮的"背包保底"处理（要么留着、要么换成够大的），这里只负责格子。
        /// </summary>
        public static bool DetachFromItsParent(Item item)
        {
            var container = item?.CurrentAddress?.Container;
            if (container == null)
            {
                return false;
            }

            try
            {
                if (container is Grid grid)
                {
                    if (!grid.Contains(item))
                    {
                        return false;
                    }

                    // 与 `TryAddChildToGrid` 同理：`Grid.RemoveItem` 会刷新占位表，
                    // 直接 `RemoveInternal` 只动物品树、格子会永远留着"被占"的残影。
                    grid.RemoveItem(item, grid.ContainedItems[item], true);
                    return true;
                }

                // 落在 `Slot` 上（= 正装备着）⇒ 一律不摘，交给背包保底
                return false;
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"把 {item.TemplateId} 从它的容器里摘出来失败（{exception.Message}）");
                return false;
            }
        }

        /// <summary>
        /// 把护航**从测试里捡走的**战利品从它身上摘下来（含我们放的容器），把背包恢复干净。
        ///
        /// 为什么必须做（用户 2026-10-05 指出）：战利品测试一轮一轮把合格件塞给它，从不清的话会
        /// 跨轮累积 ⇒ 到后面**没空间**再捡，整轮变成"环境导致的不通过"
        ///（实测 `loot.round*.selected` 25s 都没锁定）。
        ///
        /// 只摘"本轮我们放的那几件"（含它们所在的容器），不动护航自带的装备/弹药。
        /// </summary>
        public static int ClearPickedTestLoot(Player botPlayer, IReadOnlyList<McsBenchmarkPlacedLoot> placed)
        {
            var inventoryController = botPlayer?.InventoryController;
            if (inventoryController == null || placed == null)
            {
                return 0;
            }

            var removed = 0;
            foreach (var loot in placed)
            {
                if (loot == null)
                {
                    continue;
                }

                // 容器载体：护航可能把**整个容器**拿走 / 套包 —— 摘掉容器，里面的东西自然一起走
                if (loot.ContainerItem != null
                    && ReferenceEquals(loot.ContainerItem.Owner, inventoryController))
                {
                    if (DetachFromItsParent(loot.ContainerItem))
                    {
                        removed++;
                    }

                    continue;
                }

                if (loot.Item != null && ReferenceEquals(loot.Item.Owner, inventoryController))
                {
                    if (DetachFromItsParent(loot.Item))
                    {
                        removed++;
                    }
                }
            }

            return removed;
        }

        /// <summary>
        /// **运行期**把护航的背包槽保底成**指定的那个最大背包**。
        ///
        /// 为什么必须有这一步（用户 2026-10-06 指出）：Mcs 套包（`LootProp.CheckUsefulContainer` 的
        /// Equip/Swap/Nest）会把护航**身上那个大背包换走**，而我们每轮又清掉它捡的测试战利品 ——
        /// 原装大背包被套进一个 30 格的测试背包里"占着格子"，可用空间大幅缩水 ⇒ 后半程"锁定了却捡不进来"。
        ///
        /// ⚠️ **判据是"必须是指定的那个最大背包"，不是"够大就行"**：实测门限设成"最大单格 ≥ 20"时，
        /// Mcs 换上来的 30/48 格测试背包同样过线，于是我一次都没补装过，`loot.picked` 掉到 5/15，
        /// 而且背包里出现"原大背包与测试件同占一格"的重叠。
        ///
        /// <paramref name="minimumGridArea"/> 只在**连模板都找不到**时当作退化的兜底判据。
        /// </summary>
        public static bool EnsureBotPlayerBackpack(Player botPlayer, int minimumGridArea, out string note)
        {
            note = null;

            try
            {
                var slot = botPlayer?.InventoryController?.Inventory?.Equipment?.GetSlot(EquipmentSlot.Backpack);
                if (slot == null)
                {
                    note = "护航没有背包槽";
                    return false;
                }

                var currentBackpack = slot.ContainedItem;
                var currentArea = GetMaxGridArea(currentBackpack);

                // 指定模板缓存：`FindLargestBackpackTemplateId` 要遍历整个模板表，不能每轮重算
                if (string.IsNullOrEmpty(_largestBackpackTemplateId))
                {
                    _largestBackpackTemplateId = FindLargestBackpackTemplateId(out _largestBackpackGridArea);
                }

                var templateId = _largestBackpackTemplateId;
                var newArea = _largestBackpackGridArea;

                if (string.IsNullOrEmpty(templateId))
                {
                    // 连模板都找不到 —— 退化成"够大就留着"
                    if (currentArea >= minimumGridArea)
                    {
                        ProtectItem(currentBackpack);
                        note = $"找不到背包模板，沿用现有背包（{currentBackpack?.TemplateId}，{currentArea} 格）";
                        return true;
                    }

                    note = "模板表里找不到任何背包模板";
                    return false;
                }

                // 装备的**就是**指定大背包 ⇒ 不动它；只登记进保护名单
                //（它一旦被套包挤到地上，下一轮的"环境清理"绝不能顺手销毁 —— 那正是"大背包被销毁"的成因）
                if (currentBackpack != null
                    && string.Equals(currentBackpack.TemplateId.ToString(), templateId, StringComparison.OrdinalIgnoreCase)
                    && currentArea >= newArea)
                {
                    ProtectItem(currentBackpack);
                    note = $"背包已是指定大背包（{templateId}，{currentArea} 格）";
                    return true;
                }

                var newBackpack = CreateItem(templateId);
                if (newBackpack == null)
                {
                    note = $"背包模板 {templateId} 造不出物品";
                    return false;
                }

                var oldText = currentBackpack == null
                    ? "<空>（0 格）"
                    : $"{currentBackpack.TemplateId}（{currentArea} 格）";

                if (currentBackpack != null)
                {
                    slot.RemoveItemInternal(false, true);
                }

                slot.ChangeContainedItemDirectly(newBackpack);
                ProtectItem(newBackpack);
                note = $"已把背包换回指定大背包：{oldText} → {templateId}（{newArea} 格）";
                return true;
            }
            catch (Exception exception)
            {
                note = exception.Message;
                return false;
            }
        }

        /// <summary>一个容器物品的最大单格面积（不是格子合计）—— 与"够不够装"无关，只用来判断要不要换大背包。</summary>
        public static int GetMaxGridArea(Item containerItem)
        {
            if (containerItem is not ContainerCollection containerCollection)
            {
                return 0;
            }

            var maxArea = 0;
            foreach (var grid in containerCollection.Containers.OfType<Grid>())
            {
                var area = grid.GridWidth * grid.GridHeight;
                if (area > maxArea)
                {
                    maxArea = area;
                }
            }

            return maxArea;
        }

        /// <summary>
        /// 诊断（只读）：检查一个容器物品的每一格，是否存在**两个物品占同一格**。
        /// 没问题返回 null，有问题返回一句可读描述（含两件物品、各自落点、以及**是谁塞的**）。
        /// 用途：把"容器里两件物品重叠"这件事从猜测变成证据 —— 是护航自己搬东西搬出来的，
        /// 还是我们放置/摘除时留下的中间态。
        /// </summary>
        /// <param name="placed">本轮我们放下去的那几件（用来在描述里标出"这不是护航自己的东西"）。</param>
        public static string DescribeGridOverlaps(Item containerItem, IReadOnlyList<McsBenchmarkPlacedLoot> placed = null)
        {
            if (containerItem is not ContainerCollection containerCollection)
            {
                return null;
            }

            foreach (var grid in containerCollection.Containers.OfType<Grid>())
            {
                var occupied = new Dictionary<(int X, int Y), string>();
                foreach (var pair in grid.ContainedItems)
                {
                    var item = pair.Key;
                    var location = pair.Value;
                    if (item == null)
                    {
                        continue;
                    }

                    var tag = $"{item.TemplateId}({item.Width}×{item.Height})@({location.x},{location.y})"
                            + DescribeLootOrigin(item, placed);
                    for (var dx = 0; dx < Math.Max(1, item.Width); dx++)
                    {
                        for (var dy = 0; dy < Math.Max(1, item.Height); dy++)
                        {
                            (int X, int Y) cell = (location.x + dx, location.y + dy);
                            if (occupied.TryGetValue(cell, out var other))
                            {
                                return $"{containerItem.TemplateId} 的格 ({cell.X},{cell.Y}) 被两件物品占据：{other} 与 {tag}";
                            }

                            occupied[cell] = tag;
                        }
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// 诊断用：给一件物品标上"它从哪来" —— 是本轮我们放下去的、还是我们先前装上去的（保护名单），
        /// 还是护航自己的 / 引擎给的。重叠时靠这个一眼分清是谁造成的。
        /// </summary>
        private static string DescribeLootOrigin(Item item, IReadOnlyList<McsBenchmarkPlacedLoot> placed)
        {
            if (placed != null
                && placed.Any(loot => loot != null
                    && (ReferenceEquals(loot.Item, item) || ReferenceEquals(loot.ContainerItem, item))))
            {
                return "【本轮基准放的】";
            }

            if (IsProtected(item))
            {
                return "【基准装的（保护名单）】";
            }

            return "【护航自己的／引擎给的】";
        }

        /// <summary>
        /// 读护航**对应槽位**上现在装备的容器（`CheckUsefulContainer` 比的就是它）：
        /// `Backpack` 比背包槽、`Equipment`（弹挂）比战术背心槽；其他类型返回 null。
        /// </summary>
        public static Item GetEquippedContainer(Player botPlayer, EItemType itemType)
        {
            try
            {
                var equipment = botPlayer?.InventoryController?.Inventory?.Equipment;
                if (equipment == null)
                {
                    return null;
                }

                // `CheckUsefulContainer` 的对应关系：Backpack → 背包槽；其余（弹挂，`EItemType.Equipment`/`Rig`）
                // → 战术背心槽。其他类型 Mcs 根本不会走容器分支（`LootData.IsEquipableContainer`）。
                var slot = itemType == EItemType.Backpack
                    ? equipment.GetSlot(EquipmentSlot.Backpack)
                    : equipment.GetSlot(EquipmentSlot.TacticalVest);

                return slot?.ContainedItem;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 容器模板挑选的统一实现：**随机**取一个"有格子装得下该物品"的模板，**按模板原本大小**。
        ///
        /// 候选池只按类别缓存一次（<see cref="_containerCandidates"/>），每次调用从池里随机取；
        /// 尺寸条件只有一条 —— "某个格子装得下要放进去的那件物品"（否则根本放不进去），
        /// **不再**按面积取最大、也**不再**要求"比护航现有的更大"（那是造出"稳赚容器"的老错，见公开方法的说明）。
        /// </summary>
        private static string PickContainerTemplateId(Item child, bool equipableOnly)
        {
            var cacheKey = equipableOnly ? "equip" : "fixed";
            if (!_containerCandidates.TryGetValue(cacheKey, out var pool))
            {
                pool = BuildContainerTemplatePool(equipableOnly);
                _containerCandidates[cacheKey] = pool;
            }

            // 只保留"这一个物品放得进去"的那些（尺寸条件每次不同，所以过滤放在缓存之后）
            var fitting = pool
                .Where(templateId => CanFitItem(templateId, child))
                .ToList();

            if (fitting.Count == 0)
            {
                McsBenchmarkLog.Warning($"模板表里找不到能装下 {child.Width}×{child.Height}（{child.TemplateId}）的"
                                      + $"{(equipableOnly ? "背包/弹挂" : "固定容器")}模板");
                return null;
            }

            return fitting[UnityEngine.Random.Range(0, fitting.Count)];
        }

        /// <summary>一次枚举出该类别的**全部**候选模板（不按尺寸筛选）—— 结果按类别缓存。</summary>
        private static List<string> BuildContainerTemplatePool(bool equipableOnly)
        {
            var pool = new List<string>();

            var itemFactory = Singleton<ItemFactory>.Instance;
            if (itemFactory == null)
            {
                return pool;
            }

            foreach (var templateId in itemFactory.ItemTemplates.Keys)
            {
                try
                {
                    var item = itemFactory.CreateItem(MongoID.Generate(), templateId.ToString(), null);
                    if (item == null || GetFirstGrid(item) == null)
                    {
                        continue;
                    }

                    var itemType = ItemViewFactory.GetItemType(item.GetType());
                    var matches = equipableOnly
                        ? itemType == EItemType.Backpack || itemType == EItemType.Rig
                        : itemType == EItemType.Container;

                    if (matches)
                    {
                        pool.Add(templateId.ToString());
                    }
                }
                catch (Exception)
                {
                    // 个别模板造不出来是正常的（缺依赖 / 特殊类型），跳过即可
                }
            }

            McsBenchmarkLog.Info($"{(equipableOnly ? "可装备容器（背包/弹挂）" : "固定容器")}候选模板共 {pool.Count} 个"
                               + "（随机取用、按模板原本大小）");
            return pool;
        }

        /// <summary>
        /// 该模板是否有**某个格子**既装得下这件物品、它的过滤器也收这件物品。
        ///
        /// ⚠️ 两道都要判：只比尺寸会挑到"尺寸够但**拒收这一类**"的容器
        ///（武器箱只收武器/配件、保险箱只收贵重品），于是放进去时 `FindFreeSpace` 直接返回 null，
        /// 表现成"4×2 的格子装不下 1×1 的东西"这种鬼话。
        /// </summary>
        private static bool CanFitItem(string templateId, Item child)
        {
            var containerItem = CreateItem(templateId);
            if (containerItem is not SearchableItem searchableItem)
            {
                return false;
            }

            foreach (var grid in searchableItem.Grids)
            {
                if (grid.GridWidth >= child.Width && grid.GridHeight >= child.Height
                    && grid.Filters.CheckItemFilter(child))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TrySetupItem(Item item, Vector3 position, bool logFailure = true)
        {
            try
            {
                var gameWorld = Singleton<GameWorld>.Instance;
                gameWorld.SetupItem(item, gameWorld.MainPlayer, position, Quaternion.identity);
                return true;
            }
            catch (Exception exception)
            {
                if (logFailure && !_quietSetupFailure)
                {
                    McsBenchmarkLog.Error($"落 {item.TemplateId} 到 {McsBenchmarkLog.FormatVector(position)} 时抛异常"
                                        + $"（多半是该 tpl 的预制体没进池）—— 完整堆栈：\n{exception}");
                }

                return false;
            }
        }

        /// <summary>
        /// 把一件物品的预制体丢进 raid 池。不池化的话 `CreateLootPrefab` 会退到 `InstantiateWithoutPool`，
        /// 取不到资源时 `CreateItem` 是**静默返回 null** 的，随后 `SetupItem` 里空引用 ——
        /// 日志里连 `Failed to create item` 都不会有，极难定位（实测踩过）。
        /// 只传 `item.Prefab` 对部分 tpl 不够，要把模板的全部资源（Prefab + UsePrefab）都带上。
        /// </summary>
        private static async Task<bool> TryEnsurePooledAsync(Item item)
        {
            if (item == null)
            {
                return false;
            }

            // 抽象 / 根模板**没有预制体**（`item.Prefab == null`）—— 它们本来就进不了池，
            // 而 `LoadBundlesAndCreatePools` 拿到含 null 的资源数组会直接空引用。
            // 探测时每个品类都会扫到这种模板，属于**预期内**的失败：静默返回 false，
            // 由调用方（`SetupItem`）最终裁决 —— 绝不能在这里打 Error
            //（实测一局刷出 20+ 条 `预制体入池失败` 的假报错，用户误以为战利品加载坏了）。
            if (item.Prefab == null)
            {
                return false;
            }

            try
            {
                var resources = new List<ResourceKey> { item.Prefab };
                foreach (var resourceKey in item.Template?.AllResources ?? Enumerable.Empty<ResourceKey>())
                {
                    if (resourceKey == null || resources.Any(existing => existing == resourceKey))
                    {
                        continue;
                    }

                    resources.Add(resourceKey);
                }

                await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(
                    ObjectsFactory.PoolsCategory.Raid,
                    ObjectsFactory.AssemblyType.Local,
                    resources.ToArray(),
                    JobYieldPriority.Immediate,
                    new Progress<InitLevelProgress>(),
                    default);

                return true;
            }
            catch (Exception exception)
            {
                // 入池失败本身不致命（`SetupItem` 会最终裁决），探测期更是家常便饭 ⇒ 只报 Warning，
                // 不进 Error（见上方"根模板没有预制体"的说明）。
                McsBenchmarkLog.Warning($"预制体入池失败（{item.TemplateId}）：{exception.Message}");
                return false;
            }
        }

        // ============================================================================================
        // 兼容旧调用
        // ============================================================================================

        /// <summary>
        /// 在指定坐标生成一件散落物，返回它的 `LootData`（取不到时返回 null）。
        /// 用协程调用时按本项目惯例：`var task = ...; while (!task.IsCompleted) { yield return null; }`。
        /// </summary>
        public static async Task<LootData> SpawnLootAsync(string templateId, Vector3 position)
        {
            var placed = await SpawnGroundInternalAsync(templateId, position, false);
            return placed?.Data;
        }

        /// <summary>
        /// 从**场上已有的散落物**里取一批模板 Id（按 `EItemType` 去重）。
        ///
        /// 为什么优先用它：这些物品本来就是随地图刷出来的，**它们的预制体一定已经在 raid 池里**；
        /// 而 `FindTemplateId` 是扫模板表随便挑的，那个 tpl 未必入过池 ——
        /// 实测就是栽在这里：4 件里 3 件因为预制体取不到而在 `SetupItem` 里空引用。
        /// </summary>
        public static List<string> FindWorldLootTemplateIds(int max)
        {
            var result = new List<string>();
            var seenItemTypes = new HashSet<EItemType>();

            var gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld?.LootList == null)
            {
                return result;
            }

            foreach (var killable in gameWorld.LootList)
            {
                if (killable is not LootItem lootItem)
                {
                    continue;
                }

                var item = lootItem.Item;
                if (item == null)
                {
                    continue;
                }

                if (!seenItemTypes.Add(ItemViewFactory.GetItemType(item.GetType())))
                {
                    continue;
                }

                if (!result.Contains(item.TemplateId.ToString()))
                {
                    result.Add(item.TemplateId.ToString());
                }

                if (result.Count >= max)
                {
                    break;
                }
            }

            McsBenchmarkLog.Info($"场上已有散落物可提供 {result.Count} 种模板（用作战利品候选）");
            return result;
        }

        /// <summary>
        /// 找一个属于指定 `EItemType` 的模板 Id。
        /// **不硬编码 tpl**：模板表里挑一个能造出目标类型的即可 —— 硬编码的 tpl 换个游戏版本就可能失效。
        /// <paramref name="predicate"/> 用于区分"同属一个 `EItemType` 但屏蔽项不同"的情况
        ///（`Headphone` 与 `TacticalVest` 都来自 `EItemType.Equipment`，只能靠具体物品类型区分）。
        /// </summary>
        public static string FindTemplateId(EItemType itemType, Func<Item, bool> predicate = null)
        {
            if (predicate == null && _templateIdByItemType.TryGetValue(itemType, out var cached))
            {
                return cached;
            }

            var itemFactory = Singleton<ItemFactory>.Instance;
            if (itemFactory == null)
            {
                return null;
            }

            foreach (var templateId in itemFactory.ItemTemplates.Keys)
            {
                try
                {
                    var item = itemFactory.CreateItem(MongoID.Generate(), templateId.ToString(), null);
                    if (item == null || ItemViewFactory.GetItemType(item.GetType()) != itemType)
                    {
                        continue;
                    }

                    if (predicate != null && !predicate(item))
                    {
                        continue;
                    }

                    // 容器类作为"地上的战利品"没有意义（会被 Mcs 当容器、走另一条分支），排除掉
                    if (GetFirstGrid(item) != null)
                    {
                        continue;
                    }

                    var id = templateId.ToString();
                    if (predicate == null)
                    {
                        _templateIdByItemType[itemType] = id;
                    }

                    return id;
                }
                catch (Exception)
                {
                    // 个别模板造不出来是正常的（缺依赖 / 特殊类型），跳过即可
                }
            }

            McsBenchmarkLog.Warning($"模板表里找不到 {itemType} 类型的物品，相关断言会被跳过");
            return null;
        }

        /// <summary>
        /// 找出属于该品类、**且真的能生成到世界里**的模板，返回 (模板 Id, 落地后的运行时价格)。
        ///
        /// 为什么必须"真的生成一次"来筛：模板表里每个品类都有一个**抽象/根模板** ——
        /// 没有预制体、没有价格。而"扫模板表挑第一个匹配"的写法（<see cref="FindTemplateId"/>）
        /// 必然挑到它们，实测代价是：
        ///   · `TryEnsurePooledAsync` 读 `item.Prefab` 时空引用；
        ///   · `SetupItem` 在 `ObjectsFactory.CreateCleanLootPrefab` 里空引用（`loot.round*.dropped` 全红）；
        ///   · 价格恒为 0（`ContainsBestPrice()` 对根模板给不出价）。
        /// 这里逐个**生成一次再立刻销毁**：能成的才算数。顺带把**落地后的价格**读出来 ——
        /// 物品进了世界、有了 owner 之后，Mcs 的 `LootData.Offer` 才是它真正用来比阈值的那个数。
        ///
        /// 探测期间不打印失败日志（见 <see cref="_quietSetupFailure"/>）。
        /// </summary>
        /// <param name="max">每个品类最多留几个（放置时按顺序当后手）。</param>
        public static async Task<List<(string TemplateId, long Price)>> ProbeSpawnableTemplates(
            EItemType itemType, Func<Item, bool> predicate, Vector3 probePosition, int max)
        {
            var result = new List<(string TemplateId, long Price)>();

            var itemFactory = Singleton<ItemFactory>.Instance;
            if (itemFactory == null)
            {
                return result;
            }

            _quietSetupFailure = true;
            try
            {
                foreach (var templateKey in itemFactory.ItemTemplates.Keys)
                {
                    if (result.Count >= max)
                    {
                        break;
                    }

                    try
                    {
                        var item = itemFactory.CreateItem(MongoID.Generate(), templateKey.ToString(), null);
                        if (item == null || ItemViewFactory.GetItemType(item.GetType()) != itemType)
                        {
                            continue;
                        }

                        if (predicate != null && !predicate(item))
                        {
                            continue;
                        }

                        // 带格子的（背包 / 弹挂 / 容器）不能当"普通散落物" —— 会被 Mcs 走另一条分支
                        if (GetFirstGrid(item) != null)
                        {
                            continue;
                        }

                        // ⚠️ **必须先入池再摆**：`SetupItem` 里对 `CreateLootPrefab` 的返回值没有判空，
                        // 该 tpl 的 bundle 还没进池时会直接空引用 —— 那会被误判成"这个模板不可生成"，
                        // 把**正常模板**踢掉（实测代价：大量本来能生成的战利品被漏掉）。
                        // ⚠️ **入池失败就不能再 `SetupItem`**：`SetupItem` 里对 `CreateLootPrefab` 的返回值没有判空，
                        // 根/抽象模板（`item.Prefab == null`）会一路走到 `ObjectsFactory.PopOrCreate(null ResourceKey)`，
                        // 抛 `ArgumentNullException: Value cannot be null. Parameter name: key`；
                        // 更糟的是它发生在**异步任务**里（`CreateItemAsync`），我们的 try/catch 抓不到，
                        // Unity 直接 `Debug.LogException` 刷日志（实测踩过）。
                        if (!await TryEnsurePooledAsync(item) || !TrySetupItem(item, probePosition, false))
                        {
                            continue;
                        }

                        var price = (item.GetData() as LootData)?.Offer?.Price ?? 0L;
                        result.Add((item.TemplateId.ToString(), price));

                        // 试完立刻销毁 —— 别在场上留东西（Mcs 每 10s 扫一圈，留着会被它盯上）
                        DestroyPlaced(new McsBenchmarkPlacedLoot
                        {
                            Item = item,
                            TemplateId = item.TemplateId.ToString(),
                            Position = probePosition,
                            Carrier = McsBenchmarkLootCarrier.Ground,
                        });
                    }
                    catch (Exception)
                    {
                        // 个别模板造不出来是正常的（缺依赖 / 特殊类型），跳过即可
                    }
                }
            }
            finally
            {
                _quietSetupFailure = false;
            }

            McsBenchmarkLog.Info($"品类探测（{itemType}）：找到 {result.Count} 个可生成模板"
                               + (result.Count == 0
                                   ? "（模板表里没有一个能真正生成到世界里）"
                                   : "：" + string.Join("，", result.Select(entry => $"{entry.TemplateId}@{entry.Price}"))));

            return result;
        }

        /// <summary>按模板 Id 造一件物品（不落地）—— 给"纯逻辑判定"类断言用，不用进战利品池。</summary>
        public static Item CreateItem(string templateId)
        {
            if (string.IsNullOrEmpty(templateId) || Singleton<ItemFactory>.Instance == null)
            {
                return null;
            }

            try
            {
                return Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), templateId, null);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>直接按 `EItemType` 生成一件散落物。</summary>
        public static Task<LootData> SpawnLootAsync(EItemType itemType, Vector3 position)
        {
            return SpawnLootAsync(FindTemplateId(itemType), position);
        }

        /// <summary>
        /// 在 <paramref name="around"/> 附近找一个**合法的撒点**：落在导航网格上、与参考点大致同层、
        /// 且从参考点算得出完整路径。
        ///
        /// 为什么必须做这一步：直接把"身边 + 方向 × 距离"交给 `GameWorld.SetupItem`，y 取的是参考点的 y，
        /// 可脚下可能是空的 / 墙里 / 另一层 —— 散落物就**悬在半空**，护航根本拾取不到
        ///（实测踩到：撒下去的物品一件也捡不起来）。规则与放置原语一致：
        /// `NavMesh.SamplePosition` → 同层 → `NavMesh.CalculatePath(PathComplete)`。
        ///
        /// 三级降级：由远到近三个距离档，每档先随机 12 次、再按 24 个固定角度扫一圈。
        /// </summary>
        public static bool TryResolveDropPosition(
            Vector3 around, float minDistance, float maxDistance, out Vector3 resolved, out string reason)
        {
            return TryResolveDropPosition(around, minDistance, maxDistance, null, out resolved, out reason);
        }

        /// <summary>
        /// 同上，但可以给一个**首选方向**（弧度）。
        ///
        /// 战利品测试用它把同一轮的几件按 360°/件数 **均分角度**绕老板摆开 ——
        /// 旧版每件各自随机，结果会挤在一起（实测两件只差 0.7m）或散到环的两端（相距 11~12m）。
        /// 首选方向试不通（那个方向没有合法落点）时自动退回随机 + 全向扫，不会因此失败。
        /// </summary>
        public static bool TryResolveDropPosition(
            Vector3 around, float minDistance, float maxDistance, float? preferredAngleRadians,
            out Vector3 resolved, out string reason)
        {
            resolved = around;
            reason = null;

            // ⭐ 贴网格会把落点挪走，所以**上限放在贴完之后复核**（旧实现只校验垂直差）。
            var maxFromAround = maxDistance + DropDistanceSlack;
            var distances = new[] { maxDistance, (minDistance + maxDistance) * 0.5f, Mathf.Max(0.5f, minDistance) };

            // ① 首选方向优先：**三个距离档都先试首选角度** —— 顺序很关键，必须整档试完再去随机，
            //    否则同一距离档的随机扫会先把"均分环"这个形状打乱。
            if (preferredAngleRadians.HasValue)
            {
                foreach (var distance in distances)
                {
                    foreach (var offsetDegrees in DropPreferredAngleOffsets)
                    {
                        var angle = preferredAngleRadians.Value + offsetDegrees * Mathf.Deg2Rad;
                        if (TryAcceptDropCandidate(around, distance, angle, maxFromAround, ref resolved, ref reason))
                        {
                            return true;
                        }
                    }
                }
            }

            // ② 首选方向整档都不成 → 随机 + 固定角度扫一圈（形状让位于"能放下"）
            foreach (var distance in distances)
            {
                for (var attempt = 0; attempt < DropRandomAttempts + DropSweepDirections; attempt++)
                {
                    float angle;
                    if (attempt < DropRandomAttempts)
                    {
                        angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                    }
                    else
                    {
                        angle = Mathf.PI * 2f * (attempt - DropRandomAttempts) / DropSweepDirections;
                    }

                    if (TryAcceptDropCandidate(around, distance, angle, maxFromAround, ref resolved, ref reason))
                    {
                        return true;
                    }
                }
            }

            if (string.IsNullOrEmpty(reason))
            {
                reason = "附近找不到既在导航网格上、又走得通的落点";
            }

            return false;
        }

        /// <summary>校验某个方向上的候选撒点：贴网格（小半径）→ 同层 → **距参考点不超上限**。通过则写入结果。</summary>
        private static bool TryAcceptDropCandidate(
            Vector3 around, float distance, float angleRadians, float maxFromAround,
            ref Vector3 resolved, ref string reason)
        {
            var candidate = around + new Vector3(Mathf.Cos(angleRadians), 0f, Mathf.Sin(angleRadians)) * distance;
            if (!McsBenchmarkPlacement.TryResolveOnNavMesh(
                    candidate, around, DropSnapRadius, out var snapped, out var snapReason))
            {
                reason = snapReason;
                return false;
            }

            var verticalDelta = Mathf.Abs(snapped.y - around.y);
            if (verticalDelta > DropMaxVerticalDelta)
            {
                reason = $"落点与参考点不同层（垂直差 {verticalDelta:F1}m）";
                return false;
            }

            // ⭐ 贴网格后的**水平距离**必须复核：只校验垂直差的话，落点会被贴到环外很远。
            var horizontalDistance = Vector2.Distance(
                new Vector2(snapped.x, snapped.z), new Vector2(around.x, around.z));
            if (horizontalDistance > maxFromAround)
            {
                reason = $"贴网格后落点距参考点 {horizontalDistance:F1}m（上限 {maxFromAround:F1}m），换方向重试";
                return false;
            }

            resolved = snapped;
            return true;
        }

        /// <summary>清掉本局生成过的东西（战局收尾用；散落物本身会随战局销毁，这里只清缓存）。</summary>
        public static void Reset()
        {
            _templateIdByItemType.Clear();
            _containerCandidates.Clear();

            // ⚠️ 保护名单也要清：跨战局留着会误保护同名 id 的**新**物品
            //（物品 id 是 `MongoID.Generate()` 生成的，理论上不重，但清了更干净）
            _protectedItemIds.Clear();
            _largestBackpackTemplateId = null;
            _largestBackpackGridArea = 0;
        }
    }

    /// <summary>给 <see cref="McsBenchmarkPlacedLoot"/> 挂容器引用用的链式小工具。</summary>
    internal static class McsBenchmarkPlacedLootExtensions
    {
        public static McsBenchmarkPlacedLoot WithBuiltContainer(this McsBenchmarkPlacedLoot placed, LootableContainer container)
        {
            placed.BuiltContainer = container;
            return placed;
        }

        public static McsBenchmarkPlacedLoot WithBorrowedContainer(this McsBenchmarkPlacedLoot placed, LootableContainer container)
        {
            placed.BorrowedContainer = container;
            return placed;
        }
    }
}
#endif
