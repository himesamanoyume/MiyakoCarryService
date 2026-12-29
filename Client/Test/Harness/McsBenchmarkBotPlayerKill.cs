#if DEBUG
using System;
using EFT;
using EFT.HealthSystem;
using MiyakoCarryService.Client.Extensibility;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 让一名护航**真的死掉** —— 只给"转移的死亡过滤"验证用
    ///（`TransitPointPatch1` 里 `IsAlive` 的两条分支：活的进转移队列、死的记进死亡名单）。
    ///
    /// 为什么不能直接打伤害：产线有两个**默认都开**的调试闸门
    ///（`McsBotPlayerNoDamage` 护航免伤 / `McsBotPlayerKeepAlive` 护航锁血），拦在
    /// `ApplyDamagePatch` 的 Prefix 上 —— 免伤把伤害改成 0、锁血把伤害压成"留 1 滴血"，
    /// 于是基准测试**永远杀不掉人**，那条链就完全测不到。
    ///
    /// 走**中性接缝**（`McsSubsystemBootstrap.SuppressMcsBotPlayerDamageGuard`）：
    /// 只在真正施加伤害的那一瞬间置真、`finally` 立刻还原；产线不设该接缝 ⇒ 行为完全不变。
    /// **不去改那两个配置项** —— `ConfigEntry.Value` 赋值会触发 cfg 落盘，会污染用户配置。
    /// 开关本身由 <see cref="McsBenchmarkDamageGuardSuppression"/> 持有（共享 + 可重入）——
    /// 它同时服务"造伤"（`McsBenchmarkBotPlayerHurt`），两处共用一份计数才不会互相踩。
    ///
    /// 伤害本身走产线同一条链：`ActiveHealthController.ApplyDamage` → `ChangeHealth` →
    /// 关键部位被打空 ⇒ `DestroyBodyPart` ⇒ 死亡（该触发的产线事件照常触发）。
    /// </summary>
    internal static class McsBenchmarkBotPlayerKill
    {
        /// <summary>一次施加的伤害量：足够打空任何部位。头没打死再补一发胸口。</summary>
        private const float LethalDamage = 100000f;

        public static bool TryKill(Player botPlayer, out string reason)
        {
            reason = null;

            var healthController = botPlayer?.ActiveHealthController;
            if (healthController == null)
            {
                reason = "这台护航没有 ActiveHealthController";
                return false;
            }

            if (!healthController.IsAlive)
            {
                reason = "这台护航本来就已死亡";
                return false;
            }

            McsBenchmarkDamageGuardSuppression.Begin();
            try
            {
                // `DamageHelper.UndefinedDamage` 是游戏自带的 `DamageInfo`（`Player == null`）：
                // 既不会被 `MUTUAL_IGNORE_FRIENDLY_FIRE` 那条分支拦掉，也不会触发
                // `ApplyDamagePatch` 里"友军误伤 / 惩罚 / 补偿"那条 Postfix 分支（它要求 attacker 非空）。
                healthController.ApplyDamage(EBodyPart.Head, LethalDamage, DamageHelper.UndefinedDamage);

                if (healthController.IsAlive)
                {
                    healthController.ApplyDamage(EBodyPart.Chest, LethalDamage, DamageHelper.UndefinedDamage);
                }
            }
            catch (Exception exception)
            {
                reason = exception.GetType().Name + "：" + exception.Message;
                return false;
            }
            finally
            {
                McsBenchmarkDamageGuardSuppression.End();
            }

            if (healthController.IsAlive)
            {
                reason = $"施加 {LethalDamage:F0} 点伤害后仍然存活（免伤/锁血闸门没被绕过？）";
                return false;
            }

            return true;
        }
    }
}
#endif
