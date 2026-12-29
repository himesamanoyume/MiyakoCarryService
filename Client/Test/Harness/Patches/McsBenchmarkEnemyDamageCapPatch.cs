#if DEBUG
using System.Reflection;
using EFT;
using EFT.HealthSystem;
using EFT.Ballistics;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 把打在**基准靶子**身上的伤害钳到"打不死" —— 见 <see cref="McsBenchmarkEnemyHealthLock"/> 的类注释
    ///（靶子被秒杀 ⇒ `fightActive` 塌掉 ⇒ 交战线整块不可达）。
    ///
    /// 只改一个参数（`ref float damage`）、只在"登记过的靶子"上生效，
    /// 且收尾 `DespawnEnemies` 期间整体豁免。产线零影响（Debug-only，`Client\Test\**` 在 Release 被剔除）。
    ///
    /// ⚠️ 目标方法与产线 `ApplyDamagePatch` **同一个**（`ActiveHealthController.ApplyDamage`）——
    /// 两个补丁各挂各的 Prefix，互不干扰：产线那道只处理"真玩家误伤 Mcs 护航"，本补丁只处理"基准靶子"，
    /// 两者的目标集合**不重叠**。参数签名沿用产线写法
    ///（`Player ___Player` 是 `ActiveHealthController` 的字段，产线 `ApplyDamagePatch.Prefix` 就取它）。
    ///
    /// 装不上（找不到方法 / apply 失败）时由 `McsBenchmarkBootstrap.EnableDiagnosticPatch` 打一条 Warning 继续 ——
    /// 最坏结果就是回到"靶子被秒杀"的老样子，交战线场景会自己把这件事写在 `fightbranches.enemyAlive` 里，不会静默。
    /// </summary>
    internal sealed class McsBenchmarkEnemyDamageCapPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.ApplyDamage));
        }

        [PatchPrefix]
        private static void Prefix(Player ___Player, ref float damage)
        {
            damage = McsBenchmarkEnemyHealthLock.ClampDamage(___Player, damage);
        }

        // 4.1 ApplyDamage 的返回值是结算前后的总生命差，忽略被原生规则抵消的攻击。
        [PatchPostfix]
        private static void Postfix(Player ___Player, DamageInfo damageInfo, float __result)
        {
            if (McsBenchmarkEnvironment.LiveCombat && __result > 0f && ___Player != null
                && McsBenchmarkEnvironment.IsSpawnedBotPlayer(___Player.ProfileId)
                && damageInfo.Player?.iPlayer is { } attacker && McsBenchmarkEnvironment.IsSpawnedEnemy(attacker.ProfileId))
                McsBenchmarkObservation.LiveDamage += __result;
        }
    }
}
#endif
