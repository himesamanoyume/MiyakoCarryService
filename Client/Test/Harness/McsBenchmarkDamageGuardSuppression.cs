#if DEBUG
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 产线「护航免伤 / 护航锁血」两道调试闸门的**中性接缝开关**（可重入）。
    ///
    /// 产线 `ApplyDamagePatch` 的 Prefix 上挂着两个**默认都开**的调试闸门
    ///（`McsBotPlayerNoDamage` 把伤害改成 0 / `McsBotPlayerKeepAlive` 把伤害压成"留 1 滴血"），
    /// 它们只拦 `McsMgr.IsMcsBotPlayer` 的目标 ⇒ 基准测试想给护航**真的造成伤害**，
    /// 就必须在施加伤害的那一瞬间把闸门关掉（`McsSubsystemBootstrap.SuppressMcsBotPlayerDamageGuard`）。
    ///
    /// 为什么从 `McsBenchmarkBotPlayerKill` 里搬出来（2026-10-08）：
    /// 原先那个私有 bool 只服务"打死一名护航"一个用途；现在多了"给护航造伤（非致死）"（`McsBenchmarkBotPlayerHurt`），
    /// 两处各存一份开关会出现"A 开着、B 以为自己没开"的坑。改成共享 + **可重入计数**，
    /// 嵌套调用（例如造伤里再调一次别的施伤动作）不会提前把闸门放开。
    ///
    /// **不去改那两个配置项** —— `ConfigEntry.Value` 赋值会触发 cfg 落盘，会污染用户配置。
    /// 产线不设该接缝 ⇒ 行为完全不变。
    /// </summary>
    internal static class McsBenchmarkDamageGuardSuppression
    {
        private static int _depth;

        /// <summary>接缝的取值来源：只有"正在施加基准自己的伤害"这一瞬间为真。</summary>
        public static bool IsSuppressing => _depth > 0;

        /// <summary>进入豁免区（可嵌套）。</summary>
        public static void Begin()
        {
            _depth++;
        }

        /// <summary>离开豁免区。用 `try/finally` 配对，别让它漏到下一项。</summary>
        public static void End()
        {
            _depth = Mathf.Max(0, _depth - 1);
        }

        /// <summary>跨局/重载时强制归零（有异常漏掉 `End` 时兜底）。</summary>
        public static void Reset()
        {
            _depth = 0;
        }
    }
}
#endif
