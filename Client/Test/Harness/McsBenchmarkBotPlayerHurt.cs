#if DEBUG
using System;
using EFT;
using EFT.HealthSystem;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 环境原语：给**护航自己**造一份"非致死但需要治疗"的伤。
    ///
    /// ## 它解锁什么
    ///
    /// `McsBrainLayer.cs:113` 的 `needHeal` 是 **12 条决策出口的共同前置**：
    /// ```
    /// needHeal = (Medecine.FirstAid.Damaged     &amp;&amp; Medecine.FirstAid.HaveSmth2Use)
    ///         || (Medecine.SurgicalKit.Damaged &amp;&amp; Medecine.SurgicalKit.HaveSmth2Use)
    /// ```
    /// 覆盖：`FightHealing1..6`（6）+ `CommonHealing1/2`（2）+ `StationaryHealing`（1）
    /// + `HealWhileProxy`（1）+ `HealWhileEscort1/2`（2）。
    ///
    /// 而基准里靶子挂的是"完全不还击"被动层（B 方案）⇒ 护航**永远不掉血** ⇒ `needHeal` 恒 false
    /// ⇒ 这 12 条出口**一条都到不了**。要覆盖它们，就必须能主动造伤 —— 这就是本原语存在的唯一理由。
    ///
    /// ## 打多少：由引擎的判据反推，不是拍脑袋
    ///
    /// `BotFirstAid.FindDamagedPart`（`BotFirstAid.cs:331`）把 `Damaged` 置真的条件是：
    /// ```
    /// Normalized &lt; FileSettings.Mind.PART_PERCENT_TO_HEAL   // 默认 0.65（BotGlobalsMindSettings.cs:240）
    /// &amp;&amp; Normalized &gt; min_percent                        // 0.05（BotFirstAid.min_percent）
    /// ```
    /// 所以**目标是把某个部位的血量归一到 0.25** —— 落在 (0.05, 0.65) 区间正中，留足两端余量。
    /// 伤害量按"当前归一值 − 0.25"换算成绝对量，而不是写死一个数值：
    /// 写死的数值会因为不同档案的部位上限不同（腿 60 / 胸 85）而时灵时不灵。
    ///
    /// ## 三条安全护栏
    ///
    /// 1. **拒绝致命部位**（头 / 胸 / 腹）—— 那两个部位打空会直接死，而本原语要的是"受伤"不是"打死"；
    /// 2. **不越过 0.25** —— 部位本来就更低时伤害量为 0（幂等：重复调用不会把它打成残废）；
    /// 3. **走中性接缝**（<see cref="McsBenchmarkDamageGuardSuppression"/>）—— 否则产线的
    ///    「护航免伤 / 护航锁血」会把这一发伤害吃掉，表现为"造伤成功但一点血没掉"。
    ///
    /// ## `Damaged` 是**缓存值**，造完伤必须主动刷新
    ///
    /// `Damaged` 由 `FirstAid.FindDamagedPart()` 重算，而它的自然刷新只有两条路 ——
    /// 本原语两条都够不着（2026-10-08 实测：造伤成功、血量确实掉了，但 `Damaged` 在 8s 轮询窗里恒为 False）：
    ///
    ///   ① `BotMemory.cs:993` 的**被击事件**：要求伤害信息带非空 `Player` 等条件，
    ///      而这里用的是 `DamageHelper.UndefinedDamage`（`Player == null`），走不到那条线；
    ///   ② `BotMedecine.UpdatePeriod` 的 **20s** 周期刷新：慢于调用方的轮询窗。
    ///
    /// 所以 `TryHurt` 在成功造伤后会**直接调公开的 `Medecine.GetDamaged()`**
    ///（→ `FirstAid.FindDamagedPart()`，按**当前血量**重算），立等可取；
    /// 调用方只需正常轮询 <see cref="IsHealReady"/>。
    /// ⚠️ 它一样受前置约束：`FindDamagedPart` 开头有一句 `if (CurUsingMeds == null) return;`
    /// —— **护航身上得真的有可用的药**（`HaveSmth2Use == false` 时怎么刷都不会 Damaged）。
    /// 条件不成立时用 <see cref="DescribeHealReadiness"/> 摊四个标志位、
    /// 用 <see cref="DescribeHealHint"/> 拿针对性提示，别猜。
    /// </summary>
    internal static class McsBenchmarkBotPlayerHurt
    {
        /// <summary>
        /// 造伤后希望把目标部位归一到的血量比例。取 0.25：
        /// 必须 `< PART_PERCENT_TO_HEAL (0.65)` 且 `> min_percent (0.05)`，0.25 落在区间正中。
        /// </summary>
        private const float TargetNormalizedHealth = 0.25f;

        /// <summary>
        /// 给一名单位造成**非致死**伤害，把 <paramref name="bodyPart"/> 的血量归一到
        /// <see cref="TargetNormalizedHealth"/> 附近。成功返回 true。
        ///
        /// 默认打**左腿**：它不在致命部位之列，而且腿部受伤正好落在"急救包能治"的范围里
        ///（头/胸打伤会死，手臂打伤对移动没有影响、反而不容易触发后续观察）。
        /// </summary>
        public static bool TryHurt(Player botPlayer, out string reason)
        {
            return TryHurt(botPlayer, EBodyPart.LeftLeg, out reason);
        }

        /// <inheritdoc cref="TryHurt(Player, out string)"/>
        public static bool TryHurt(Player botPlayer, EBodyPart bodyPart, out string reason)
        {
            reason = null;

            var healthController = botPlayer?.ActiveHealthController;
            if (healthController == null)
            {
                reason = "这台单位没有 ActiveHealthController";
                return false;
            }

            // `needHeal` 的前置在 `Medecine` 上 ⇒ 刷新 `Damaged` 也要用它，先统一把关。
            var botOwner = botPlayer.AIData?.BotOwner;
            if (botOwner == null)
            {
                reason = "这台单位没有 BotOwner —— `needHeal` 的前置（Medecine）无从谈起";
                return false;
            }

            if (!healthController.IsAlive)
            {
                reason = "这台单位已经死亡";
                return false;
            }

            if (IsLethalBodyPart(bodyPart))
            {
                reason = $"{bodyPart} 是致命部位 —— 本原语要的是\"受伤\"不是\"打死\"，拒绝在此造伤";
                return false;
            }

            var before = healthController.GetBodyPartHealth(bodyPart, false);
            if (before.Maximum <= 0f)
            {
                reason = $"{bodyPart} 的血量上限读不到（{before.Maximum:F1}）";
                return false;
            }

            var damage = Mathf.Max(0f, (before.Normalized - TargetNormalizedHealth) * before.Maximum);
            if (damage <= 0f)
            {
                // 幂等：本来就已经低于目标值 ⇒ 不需要再打。
                // ⚠️ 仍要**主动刷新一次** `Damaged`（见类注释「缓存值」一节）——
                // 否则"血量早就够低"和"第一次打到这里"两条路径的行为会不一致。
                return TryForceRefreshDamaged(botOwner, out reason);
            }

            McsBenchmarkDamageGuardSuppression.Begin();
            try
            {
                // 与 `McsBenchmarkBotPlayerKill` 同一条链、同一种 `DamageInfo`：
                // `DamageHelper.UndefinedDamage` 的 `Player` 是空，不触发"友军误伤 / 惩罚 / 补偿"那几条 Postfix。
                healthController.ApplyDamage(bodyPart, damage, DamageHelper.UndefinedDamage);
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

            if (!healthController.IsAlive)
            {
                reason = $"本来只想造伤，但 {damage:F1} 点伤害把单位打死了 —— 检查部位上限与目标归一值";
                return false;
            }

            var after = healthController.GetBodyPartHealth(bodyPart, false);
            if (after.Current >= before.Current - 0.01f)
            {
                reason = $"造伤没生效：{bodyPart} {before.Current:F1} → {after.Current:F1}"
                       + "（免伤/锁血闸门没被绕过？检查 `SuppressMcsBotPlayerDamageGuard` 的接线）";
                return false;
            }

            // —— 最后一步：主动让引擎重算 `Damaged` ——
            // `Damaged` 是缓存值，上面那两条自然刷新路径都到不了这里（见类注释），
            // 不刷的话调用方轮询 `IsHealReady` 永远是 False。
            if (!TryForceRefreshDamaged(botOwner, out var refreshReason))
            {
                reason = "造伤成功，但" + refreshReason;
                return false;
            }

            return true;
        }

        /// <summary>
        /// 生产里 `needHeal` 的镜像（`McsBrainLayer.cs:113`）。
        ///
        /// ⚠️ 这里是**故意重复**一遍那个表达式：它是本原语的"条件造出来了吗"的判据，
        /// 必须能被单独观察（否则"造了伤但分支没亮"就没法归因）。生产侧改公式时这里要同步。
        /// </summary>
        public static bool IsHealReady(BotOwner botOwner)
        {
            var medecine = botOwner?.Medecine;
            if (medecine == null)
            {
                return false;
            }

            var firstAid = medecine.FirstAid;
            var surgicalKit = medecine.SurgicalKit;

            return (firstAid != null && firstAid.Damaged && firstAid.HaveSmth2Use)
                || (surgicalKit != null && surgicalKit.Damaged && surgicalKit.HaveSmth2Use);
        }

        /// <summary>
        /// 把 `needHeal` 的四个标志位原样摊成一行 —— 条件不成立时靠它归因，而不是猜"是不是药不对"。
        ///
        /// 最常见的失败长相：`FirstAid[Damaged=True HaveSmth2Use=False]`（药没有/不可用）
        /// 或 `FirstAid[Damaged=False HaveSmth2Use=True]`（部位还没被引擎刷成 Damaged，或没打到 0.65 以下）。
        /// </summary>
        public static string DescribeHealReadiness(BotOwner botOwner)
        {
            var medecine = botOwner?.Medecine;
            if (medecine == null)
            {
                return "取不到 Medecine";
            }

            var firstAid = medecine.FirstAid;
            var surgicalKit = medecine.SurgicalKit;

            return $"FirstAid[Damaged={Describe(firstAid?.Damaged)} HaveSmth2Use={Describe(firstAid?.HaveSmth2Use)}]"
                 + $" SurgicalKit[Damaged={Describe(surgicalKit?.Damaged)} HaveSmth2Use={Describe(surgicalKit?.HaveSmth2Use)}]"
                 + $" ⇒ needHeal={IsHealReady(botOwner)}";
        }

        /// <summary>
        /// 条件不成立时，按**四个标志位的实际取值**给一句针对性的排查提示。
        ///
        /// （上一版 evidence 写死了一句"最可能是护航身上没有可用药（`HaveSmth2Use=False`）"——
        /// 实测那次四个标志位是 `Damaged=False HaveSmth2Use=True`，提示与它自己打出的数据自相矛盾。已修。）
        /// </summary>
        public static string DescribeHealHint(BotOwner botOwner)
        {
            var medecine = botOwner?.Medecine;
            if (medecine == null)
            {
                return " —— 取不到 Medecine";
            }

            var firstAid = medecine.FirstAid;
            var surgicalKit = medecine.SurgicalKit;

            var firstAidHasMeds = firstAid != null && firstAid.HaveSmth2Use;
            var surgicalHasMeds = surgicalKit != null && surgicalKit.HaveSmth2Use;
            if (!firstAidHasMeds && !surgicalHasMeds)
            {
                return " —— 护航身上**没有可用药**（两个 `HaveSmth2Use` 都是 False）";
            }

            var firstAidDamaged = firstAid != null && firstAid.Damaged;
            var surgicalDamaged = surgicalKit != null && surgicalKit.Damaged;
            if (!firstAidDamaged && !surgicalDamaged)
            {
                return " —— 有药、但引擎**没把伤识别为 `Damaged`**（`TryHurt` 已主动调 "
                     + "`Medecine.GetDamaged()` 强制重算过；仍 False 就查：伤的部位是否在 "
                     + "`FirstAid.parts` 内、归一值是否落在 `(0.05, 0.65)`、药是否真的可用）";
            }

            return " —— 有药也有伤，但仍不满足 `needHeal`（按四个标志位逐项核对）";
        }

        /// <summary>
        /// 让引擎**立刻重算** `Damaged`（缓存值）—— `Medecine.GetDamaged()` →
        /// `FirstAid.FindDamagedPart()` + `SurgicalKit.GetDamage()`。
        ///
        /// ⚠️ 别删这一步（2026-10-08 实测）：自然刷新路径（被击事件 / 20s 周期）对本原语
        /// 用的 `UndefinedDamage`（`Player == null`）不生效，删了之后 `Damaged` 会在轮询窗里恒为 False。
        /// </summary>
        private static bool TryForceRefreshDamaged(BotOwner botOwner, out string reason)
        {
            reason = null;

            try
            {
                botOwner.Medecine.GetDamaged();
                return true;
            }
            catch (Exception exception)
            {
                reason = "强制刷新 `Damaged` 抛异常：" + exception.GetType().Name + "：" + exception.Message;
                return false;
            }
        }

        /// <summary>
        /// 把伤治好（收尾还原）。
        ///
        /// 为什么必须还原：腿部受伤会让护航**跛行**，而本原语是被"治疗族场景"按需调的 ——
        /// 不治好的话，后面依赖移动/走位的测试项会从一个带移动惩罚的状态开始，白白引入噪声。
        /// 走引擎自带的 `RestoreFullHealth()`（加一条满血恢复效果），不动任何产线字段。
        /// </summary>
        public static bool RestoreFull(Player botPlayer, out string reason)
        {
            reason = null;

            var healthController = botPlayer?.ActiveHealthController;
            if (healthController == null)
            {
                reason = "这台单位没有 ActiveHealthController";
                return false;
            }

            if (!healthController.IsAlive)
            {
                reason = "这台单位已经死亡，无需治疗";
                return false;
            }

            try
            {
                healthController.RestoreFullHealth();
                return true;
            }
            catch (Exception exception)
            {
                reason = exception.GetType().Name + "：" + exception.Message;
                return false;
            }
        }

        /// <summary>打空就会立刻致死的部位 —— 造伤原语永远不碰它们。</summary>
        private static bool IsLethalBodyPart(EBodyPart bodyPart)
        {
            return bodyPart == EBodyPart.Head
                || bodyPart == EBodyPart.Chest
                || bodyPart == EBodyPart.Stomach;
        }

        private static string Describe(bool? value)
        {
            return value.HasValue ? value.Value.ToString() : "<取不到>";
        }
    }
}
#endif
