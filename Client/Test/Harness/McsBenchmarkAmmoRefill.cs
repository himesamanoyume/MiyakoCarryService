#if DEBUG
using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using MiyakoCarryService.Client.Extensions;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 环境原语：把一台单位的**枪械弹药补满**（三个武器槽的当前弹匣 + 口袋里可达的备用弹匣）。
    ///
    /// ## 它解决什么（2026-10-08 实测定性的**跨项污染**）
    ///
    /// 「靶子锁血」（`McsBenchmarkEnemyHealthLock`）让靶子打不死 ⇒ 前一项 `Combat.EnemyEngagement`
    /// 会对两名不死的靶子倾泻 60+ 发、把护航打空 ⇒ 紧接着跑的 `Combat.FightBranches` 从**空枪**起步：
    ///
    ///   · 武器选择器判定"没弹" ⇒ 转刀鞘 ⇒ `ShouldUseMeleeAttack` 的第三条
    ///     （`Scabbard + !HaveBullets`）恒真且**不看距离** ⇒ `Mcs:MeleeAttack` 抢掉
    ///     「可见交战族」的全部出口（实测 A 窗口 0/7）；
    ///   · `fightActive` 的 15s 维持窗口依赖 `_lastCanShootTime`（"最后能射击"的时间），
    ///     空枪时不刷新 ⇒ 敌人一失去视野，整个战斗区块都进不去（实测 B 窗口 0/27）。
    ///
    /// 所以每个战斗类测试项**开跑前补一次弹**：起点状态与"刚进战局"等价，不再依赖前序测试项。
    ///
    /// ## 为什么动 `Cartridges` 栈
    ///
    /// `Magazine.Count` 是只读的（`=> this.Cartridges.Count`，即 `StackSlot` 里各物品
    /// `StackObjectsCount` 之和）⇒ 补弹只能往 `Cartridges` 里塞。
    /// `StackSlot.Add(item, simulate: false)` 是公开 API，成立条件只有三条：
    /// ① 该物品不在栈里；② 过滤器兼容；③ **整栈放得下**（`GetMaxAddCount == item.StackObjectsCount`）。
    /// 因此新弹药条目按"剩余空间"精确造（`StackObjectsCount = MaxCount - Count`）⇒ 条件③必成立；
    /// 已有弹药的情况更简单 —— 把栈顶那枚直接加 `space` 发，总量精确落回弹匣上限。
    ///
    /// ## 边界（都是刻意为之）
    ///
    /// · 弹药模板：优先沿用弹匣里已有的型号；空匣则遍历**该弹匣自己的弹药过滤器**，
    ///   逐个尝试生成（来源就是弹匣本身 ⇒ 兼容性检查必过）；
    /// · 只补"有弹匣的枪"（`GetCurrentMagazine() == null` 的内置弹仓枪械跳过）；
    /// · 不碰枪膛（`ChamberAmmoCount`）—— 拉栓 / 上膛由引擎自己的装填流程处理；
    /// · 单个弹匣失败只记进统计、不拖垮其他弹匣；最终判据与生产侧
    ///   `DetermineWeaponSlotByAmmo` 同源（任何一槽"有弹或有备弹"即达标）。
    /// </summary>
    internal static class McsBenchmarkAmmoRefill
    {
        /// <summary>三个武器槽 —— 与 `DetermineWeaponSlotByAmmo` 的评估顺序一致。</summary>
        private static readonly EquipmentSlot[] WeaponSlots =
        {
            EquipmentSlot.FirstPrimaryWeapon,
            EquipmentSlot.SecondPrimaryWeapon,
            EquipmentSlot.Holster,
        };

        /// <summary>
        /// 把一台单位的弹药补满。返回是否有**任一武器槽可用**（判据与生产侧同源）；
        /// <paramref name="reason"/> 总是填统计/失败信息，供 evidence 直接使用。
        /// </summary>
        public static bool TryRefill(Player player, out string reason)
        {
            reason = null;

            var botOwner = player?.AIData?.BotOwner;
            var inventoryController = player?.InventoryController;
            if (botOwner == null || inventoryController == null)
            {
                reason = "这台单位没有 BotOwner / InventoryController";
                return false;
            }

            var issues = new List<string>();
            var filledMagazines = 0;
            var addedRounds = 0;

            foreach (var magazine in CollectMagazines(inventoryController))
            {
                if (magazine == null)
                {
                    continue;
                }

                try
                {
                    if (TryFillMagazine(magazine, out var loaded, out var issue))
                    {
                        if (loaded > 0)
                        {
                            filledMagazines++;
                            addedRounds += loaded;
                        }
                    }
                    else
                    {
                        issues.Add(issue);
                    }
                }
                catch (Exception exception)
                {
                    issues.Add(exception.GetType().Name + "：" + exception.Message);
                }
            }

            var weaponReady = false;
            foreach (var slot in WeaponSlots)
            {
                if (botOwner.HasAmmoOrBackupAmmo(slot, out _))
                {
                    weaponReady = true;
                    break;
                }
            }

            reason = $"已补 {filledMagazines} 个弹匣 / {addedRounds} 发"
                     + (issues.Count == 0 ? string.Empty : "；问题：" + string.Join("；", issues))
                     + (weaponReady ? "；武器可用（有弹或有备弹）" : "；**仍没有任何武器可用**");
            return weaponReady;
        }

        /// <summary>收集要补的弹匣：口袋里可达的备用弹匣 + 三个武器槽的当前弹匣。</summary>
        private static List<Magazine> CollectMagazines(InventoryController inventoryController)
        {
            var magazines = new List<Magazine>();

            // 先收"可达物品"那一步、再补武器槽里的 —— 这样无论
            // `GetReachableItemsOfTypeNonAlloc` 是追加还是先清空，武器里的弹匣都不会丢。
            inventoryController.GetReachableItemsOfTypeNonAlloc(magazines, null);

            var equipment = inventoryController.Inventory?.Equipment;
            if (equipment != null)
            {
                foreach (var slot in WeaponSlots)
                {
                    if (equipment.HasWeaponInSlot(slot)
                        && equipment.GetSlot(slot).ContainedItem is Weapon weapon)
                    {
                        var magazine = weapon.GetCurrentMagazine();
                        if (magazine != null)
                        {
                            magazines.Add(magazine);
                        }
                    }
                }
            }

            return magazines;
        }

        /// <summary>把一个弹匣补到上限。<paramref name="loaded"/> 是实际补进的发数（已满时为 0）。</summary>
        private static bool TryFillMagazine(Magazine magazine, out int loaded, out string issue)
        {
            loaded = 0;
            issue = null;

            var space = magazine.MaxCount - magazine.Count;
            if (space <= 0)
            {
                return true;
            }

            // 已有部分弹药：把栈顶（最后压进去的那枚）直接加满 —— 总数量精确落回弹匣上限。
            if (magazine.Cartridges.Last is Ammo lastAmmo)
            {
                lastAmmo.StackObjectsCount += space;
                loaded = space;
                return true;
            }

            // 空弹匣：按"剩余空间"造一枚新弹药塞进去 —— 数量精确等于空位 ⇒ `Add` 的条件③必成立。
            foreach (var ammoTemplateId in EnumerateCompatAmmoTemplates(magazine))
            {
                var ammo = McsBenchmarkLoot.CreateItem(ammoTemplateId) as Ammo;
                if (ammo == null)
                {
                    continue;
                }

                ammo.StackObjectsCount = space;

                var result = magazine.Cartridges.Add(ammo, false);
                if (result.Succeeded)
                {
                    loaded = space;
                    return true;
                }

                issue = $"模板 {ammoTemplateId} 装入弹匣失败：{result.Error}";
            }

            if (issue == null)
            {
                issue = "取不到该弹匣可用的弹药模板（过滤器为空？）";
            }

            return false;
        }

        /// <summary>
        /// 该弹匣的弹药过滤器里的**全部候选模板 id**（去重）。
        /// 其中的条目未必都能生成出 `Ammo`（过滤器里可能混有类型 id），由调用方逐个尝试。
        /// </summary>
        private static IEnumerable<string> EnumerateCompatAmmoTemplates(Magazine magazine)
        {
            var filters = magazine.Cartridges.Filters;
            if (filters == null)
            {
                yield break;
            }

            var seen = new HashSet<string>();
            foreach (var filter in filters)
            {
                var acceptable = filter?.Filter;
                if (acceptable == null)
                {
                    continue;
                }

                foreach (var templateId in acceptable)
                {
                    var id = templateId.ToString();
                    if (seen.Add(id))
                    {
                        yield return id;
                    }
                }
            }
        }
    }
}
#endif
