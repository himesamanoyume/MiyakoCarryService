#if DEBUG
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 让基准刷出来的**敌对靶子**活得够久 —— 只服务于交战线（战斗）分支场景。
    ///
    /// ## 为什么必须要它（2026-10-08 实测）
    ///
    /// `run-20261008-072704` 那一局：靶子在老板 12.7m 处生成，护航一次决策就选了 `Mcs:DogFight`，
    /// **0.25 秒后靶子就被打死了**（`LogOutput.log:5078` 打出 `触发 OnPlayerDeadEvent`）。
    /// 靶子一死 ⇒ `Memory.GoalEnemy` 清空 ⇒ `fightActive` 塌掉（
    /// `fightActive = (goalEnemy != null 且 time - _lastCanShootTime &lt;= 15f) 或 IsApproachingThreat()`）
    /// ⇒ 之后**每一个决策都落到 Common 层**（`Default` / `Partoling3` / `GoToPointCommand3` …）。
    /// 结果是交战线 37 条出口里**只点亮了 `Mcs:DogFight` 一条**，其余全部因为"压根进不去"而报"未触发"。
    ///
    /// ## 做法：**只钳制单发伤害，不真免伤**
    ///
    /// 每次命中最多进 <see cref="DamageCapPerHit"/> 点伤害。
    ///   · 靶子**照样掉血** ⇒ `Combat.EnemyEngagement` 的 `engagedCombat`（读各部位血量）判据不受影响，
    ///     而且它本来就该绿 —— 靶子不再被秒杀，"挨过打"这件事反而更稳定；
    ///   · 靶子**打不死** ⇒ `GoalEnemy` 一直挂着 ⇒ `fightActive` 一直成立 ⇒ 交战线整块可达；
    ///   · 顺带修掉既有遗留项：「靶子被秒杀导致 `enemy.passive` 退化」。
    ///
    /// ## 中性接缝（与 `McsBenchmarkBotPlayerKill` 同款）
    ///
    /// 收尾 `DespawnEnemies` 要用致死伤害把它们清掉，那一瞬间必须**关掉钳制**
    ///（`BeginDespawnExemption` / `EndDespawnExemption`，调用方 `try/finally` 配对）。
    /// 产线不设任何开关 ⇒ 行为完全不变；本类整体只在 `Client/Test/**`（Release 被 csproj 剔除）。
    ///
    /// ## 为什么按 ProfileId 登记
    ///
    /// 补丁的 Prefix 拿得到 `___Player`（`ActiveHealthController` 的 `Player` 字段，
    /// 产线 `ApplyDamagePatch` 用的就是它）⇒ 按 ProfileId 判定最直观，
    /// 也就不会误伤护航、老板或地图上的野生 bot。
    /// </summary>
    internal static class McsBenchmarkEnemyHealthLock
    {
        /// <summary>单发伤害上限。取 1 点：靶子（scav 约 400 总血）能扛住数百发，而"挨打"依然可观测。</summary>
        private const float DamageCapPerHit = 1f;

        private static readonly HashSet<string> _lockedEnemyIds = new();

        private static bool _isDespawnExemptionActive;

        /// <summary>收尾豁免是否生效（`DespawnEnemies` 期间为真）。</summary>
        public static bool IsDespawnExemptionActive => _isDespawnExemptionActive;

        /// <summary>把一名靶子登记为"伤害钳制"。生成时调。</summary>
        public static void Lock(Player enemy)
        {
            if (enemy != null)
            {
                _lockedEnemyIds.Add(enemy.ProfileId.ToString());
            }
        }

        /// <summary>
        /// 钳制一发伤害。**非登记靶子 / 收尾豁免期 / 非正伤害（治疗）一律原样返回**。
        /// 由 <see cref="Patches.McsBenchmarkEnemyDamageCapPatch"/> 的 Prefix 调用。
        /// </summary>
        public static float ClampDamage(Player victim, float damage)
        {
            if (_isDespawnExemptionActive || damage <= 0f || victim == null)
            {
                return damage;
            }

            return _lockedEnemyIds.Contains(victim.ProfileId.ToString())
                ? Mathf.Min(damage, DamageCapPerHit)
                : damage;
        }

        /// <summary>收尾前开豁免：`DespawnEnemies` 的致死伤害必须原样生效，否则谁也收不掉。</summary>
        public static void BeginDespawnExemption()
        {
            _isDespawnExemptionActive = true;
        }

        /// <summary>收尾后关豁免（用 `try/finally` 配对，别让它漏到下一项）。</summary>
        public static void EndDespawnExemption()
        {
            _isDespawnExemptionActive = false;
        }

        /// <summary>清掉全部跨局状态。战局开始 / 收尾时都要调。</summary>
        public static void Clear()
        {
            _lockedEnemyIds.Clear();
            _isDespawnExemptionActive = false;
        }
    }
}
#endif
