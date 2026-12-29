#if DEBUG
using System.Collections;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 战斗类场景的**环境构件**：把"在场上形成某个战斗态势"的常用动作收在一处。
    ///
    /// ## 它解决什么
    ///
    /// 交战线（`McsBrainLayer` 的 `#region McsFightLayer`）里，**可见支**与**不可见支**
    /// 是两组完全不同的出口。而"敌人可不可见"这件事在基准里**必须被主动造出来**：
    ///   · 默认态势（靶子刷在老板附近 + 不还击）→ 敌人一直可见 → 只能走到可见支；
    ///   · 要走到不可见支（`HoldPositionCommand1/2`、`GoToPointCommand1/2`、`SuppressFire`…），
    ///     必须**把护航甩到背离敌人的那一侧、远到看不见它**。
    ///
    /// 这些动作在 `Combat.FightBranches` 里已经验证过一轮（2026-10-08：交战线覆盖率 1/37 → 8/37），
    /// 本类把它们提炼出来，让**下一个 region 的场景不用重抄一遍**。
    ///
    /// ## 判据的统一口径
    ///
    /// "敌人不可见"一律读 `GoalEnemy.IsVisible`，**不用距离猜** —— 多层结构里 20m 也可能被墙挡住，
    /// 而 60m 的开阔地也可能看得见。距离只是**手段**（分级搜索拿一个可落点），不是判据。
    /// </summary>
    internal static class McsBenchmarkCombatEnvironment
    {
        /// <summary>甩开时的距离候选（米），**从远到近依次试**。单发一个 45m 的点会被"贴网格 + 完整路径"两道闸门挡掉。</summary>
        private static readonly float[] BreakawayDistanceCandidates = { 45f, 35f, 25f, 18f };

        /// <summary>
        /// 甩开方向的角度扇开量（度）。正后方可能正好是墙/栏杆，**斜后方往往就通了**。
        /// </summary>
        private static readonly float[] BreakawayAngleOffsets = { 0f, 25f, -25f, 50f, -50f };

        /// <summary>贴导航网格的搜索半径（米）。比放置原语的 `SnapTolerance`（3m）宽 —— 这里要的是"够远"，不是"精确落在某点"。</summary>
        private const float LandingSnapRadius = 6f;

        private const float PollInterval = 0.25f;

        /// <summary>拿到目标敌人之后再多等几拍：从"有 GoalEnemy"到"真正选出可见交战那条出口"还要过一次决策。</summary>
        private const float EngageSettleSeconds = 2f;

        /// <summary>等"敌人真的从视野里消失"的上限（秒）。</summary>
        public const float EnemyInvisibleTimeoutSeconds = 5f;

        /// <summary>
        /// 等护航真的进入交战（拿到目标敌人），最多等 <paramref name="seconds"/> 秒。
        ///
        /// 不"死等固定秒数"：早交战就早结束。判定只看 `Memory.GoalEnemy`，**不要求"已经打到"** ——
        /// 交战的**结果**由 `Combat.EnemyEngagement` 负责，战斗类**分支**场景只关心决策走了哪条出口。
        /// </summary>
        public static IEnumerator WaitForFightEngagement(Player botPlayer, float seconds)
        {
            var deadline = Time.time + seconds;
            var waitInterval = new WaitForSeconds(PollInterval);

            while (Time.time < deadline)
            {
                if (GetGoalEnemy(botPlayer) != null)
                {
                    yield return new WaitForSeconds(EngageSettleSeconds);
                    yield break;
                }

                yield return waitInterval;
            }
        }

        /// <summary>本局第一名已登记的敌对靶子（取不到返回 null）。</summary>
        public static Player ResolveFirstEnemy()
        {
            var gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld == null)
            {
                return null;
            }

            foreach (var enemyId in McsBenchmarkEnvironment.SpawnedEnemyIds)
            {
                var enemyPlayer = gameWorld.GetEverExistedPlayerByID(enemyId);
                if (enemyPlayer != null)
                {
                    return enemyPlayer;
                }
            }

            return null;
        }

        /// <summary>
        /// 靶子是否还活着。
        ///
        /// ⚠️ 这是**一切战斗分支场景的前提**：靶子一死 ⇒ `Memory.GoalEnemy` 清空 ⇒ `fightActive` 塌掉
        /// ⇒ 整个 fight 区块都进不去（实测 2026-10-08：靶子活 0.25s 时，37 条出口只点亮了 1 条）。
        /// 它的守卫是 `McsBenchmarkEnemyHealthLock`（伤害钳制）。
        /// </summary>
        public static bool IsEnemyAlive(Player enemy)
        {
            var healthController = enemy?.ActiveHealthController;
            return healthController != null && healthController.IsAlive;
        }

        /// <summary>护航当前是否还看得见它的目标敌人（决定它走"可见支"还是"不可见支"）。</summary>
        public static bool IsEnemyVisible(Player botPlayer)
        {
            var goalEnemy = GetGoalEnemy(botPlayer);
            return goalEnemy != null && goalEnemy.IsVisible;
        }

        /// <summary>护航当前有没有目标敌人。</summary>
        public static bool HasGoalEnemy(Player botPlayer)
        {
            return GetGoalEnemy(botPlayer) != null;
        }

        /// <summary>护航还有没有子弹（`Mcs:ReloadInCover` 的前置是 `!haveBullets`，它决定了一批出口的可达性）。</summary>
        public static string DescribeAmmo(Player botPlayer)
        {
            var weaponManager = botPlayer?.AIData?.BotOwner?.WeaponManager;
            if (weaponManager == null)
            {
                return "<取不到武器管理器>";
            }

            return weaponManager.HaveBullets ? "有子弹" : "**没子弹**";
        }

        /// <summary>
        /// 从 <paramref name="from"/> 出发、**背离** <paramref name="awayFrom"/> 方向找一个可落点。
        ///
        /// **分级搜索**（2026-10-08 实测踩到）：只试一个 45m 的点会被"贴导航网格 + 从老板出发能算完整路径"
        /// 两道闸门直接挡掉（储备站是多层结构，45m 外几乎必然在别的层/墙后），而那时没有回退
        /// ⇒ 整个子场景被跳过。所以：距离从远到近 × 正后方再扇开几个角度，取第一个通过的。
        /// </summary>
        public static Vector3? TryResolveAwayFrom(Vector3 from, Vector3 awayFrom, out float usedDistance, out string reason)
        {
            usedDistance = 0f;
            reason = null;

            var direction = from - awayFrom;
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.01f)
            {
                direction = Vector3.forward;
            }

            direction = direction.normalized;

            foreach (var distance in BreakawayDistanceCandidates)
            {
                foreach (var angleOffset in BreakawayAngleOffsets)
                {
                    var rotated = Quaternion.AngleAxis(angleOffset, Vector3.up) * direction;
                    if (McsBenchmarkPlacement.TryResolveOnNavMesh(
                            from + rotated * distance, from, LandingSnapRadius, out var resolved, out var navReason))
                    {
                        usedDistance = distance;
                        return resolved;
                    }

                    reason = navReason;
                }
            }

            return null;
        }

        /// <summary>从 <paramref name="from"/> 出发、与"敌人方向"**垂直**（侧向）<paramref name="distance"/> 米的可落点。</summary>
        public static Vector3? ResolveSidePosition(Vector3 from, Vector3 enemyPosition, float distance)
        {
            var toEnemy = enemyPosition - from;
            toEnemy.y = 0f;
            if (toEnemy.sqrMagnitude < 0.01f)
            {
                toEnemy = Vector3.forward;
            }

            var side = Vector3.Cross(Vector3.up, toEnemy.normalized);
            return McsBenchmarkPlacement.TryResolveOnNavMesh(from + side * distance, from, out var resolved, out _)
                ? resolved
                : (Vector3?)null;
        }

        private static EnemyInfo GetGoalEnemy(Player player)
        {
            return player?.AIData?.BotOwner?.Memory?.GoalEnemy;
        }
    }
}
#endif
