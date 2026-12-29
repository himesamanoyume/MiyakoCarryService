#if DEBUG
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Model
{
    /// <summary>
    /// 一条"翻越标记" —— 就是 `[McsVaultHint]` 日志打印的那三行
    ///（谁成功翻过某扇窗时被 Mcs 自己记录下来的）。
    ///
    /// 这是 **Mcs 自带**的机制，不是基准造的：
    ///   · 记录：`VaultState` / `ClimbState` 的 Enter/Exit 补丁 → `PlayerVaultHintRecorder`
    ///     → `PlayerVaultHints`（水平 1.5m 内去重）；
    ///   · 使用：护航在 `McsBaseLayer.CheckForVaultableObstacle` 里**优先**查它 ——
    ///     `PlayerVaultHints.TryFind(BotOwner.Position, Mover.NormDirCurPoint, out hint, 3f)`，
    ///     命中就直接拿 `hint.Forward` 去 `ProbeVaultableObstacle`；
    ///     `NavGapDetector` 也会用它（搜索半径 10m）。
    ///
    /// ⇒ 基准只要在开测前把这条标记打上、并把护航放到 <see cref="StartPos"/> 上朝
    /// <see cref="Forward"/> 走，护航就会**主动选这扇窗翻**，不用再靠"随机撞进可翻范围"。
    /// 注意 `TryFind` 要求 bot 当前移动方向与 `Forward` 的点积 ≥0.5，所以下令方向必须对着窗。
    /// </summary>
    internal sealed class McsBenchmarkVaultMark
    {
        /// <summary>起翻位（人翻越前站的地方，也是在它附近护航才会想起这条标记）。</summary>
        public readonly Vector3 StartPos;

        /// <summary>落点（翻过去之后站的地方）。</summary>
        public readonly Vector3 EndPos;

        /// <summary>翻越朝向（`MovementContext.PlayerRealForward` 在起翻那一刻的值）。</summary>
        public readonly Vector3 Forward;

        public McsBenchmarkVaultMark(Vector3 startPos, Vector3 endPos, Vector3 forward)
        {
            StartPos = startPos;
            EndPos = endPos;
            Forward = forward;

            var flat = forward;
            flat.y = 0f;
            FlatForward = flat.sqrMagnitude < 0.0001f ? Vector3.forward : flat.normalized;
        }

        /// <summary>朝向的水平归一化版本（`TryFind` 只比水平方向）。</summary>
        public Vector3 FlatForward { get; }

        /// <summary>是否已填过真坐标（占位是 `Vector3.zero`）。</summary>
        public bool IsCalibrated => StartPos != Vector3.zero && Forward != Vector3.zero;

        /// <summary>
        /// "窗后目标点"：从**落点**沿翻越方向再走 <paramref name="distance"/> 米。
        ///
        /// 从落点起算的理由：落点是翻过去之后**真实站过**的地方，一定可行走；
        /// 距离拉到 8~12m 是为了让 `NavGapDetector.TryDetectVault` 最后那道闸门
        ///（"翻过去比绕路至少省 2m"）容易过 —— 目标点离窗越远，"绕路"相对"翻越"就越亏。
        /// </summary>
        public Vector3 ResolveTargetBeyond(float distance)
        {
            return EndPos + FlatForward * distance;
        }

        /// <summary>
        /// 把这条标记**反向**：交换起终点、朝向取反。
        ///
        /// 语义上等价 —— 窗户两个方向都能翻（`PlayerVaultHints` 只是一条"从哪、朝哪、能翻到哪"的记录，
        /// `McsBaseLayer.CheckForVaultableObstacle` 只用它的 `Forward` 去探障碍）。
        /// </summary>
        public McsBenchmarkVaultMark Reversed()
        {
            return new McsBenchmarkVaultMark(EndPos, StartPos, -Forward);
        }

        /// <summary>
        /// 让这条标记与"从 <paramref name="from"/> 走向 <paramref name="to"/>"同向：方向点积 &lt; 0 就返回
        /// <see cref="Reversed"/>，否则返回自身。
        ///
        /// 为什么必须做：`PlayerVaultHints.TryFind` 要求 bot 的**当前移动方向**与标记 `Forward`
        /// 的点积 ≥0.5，否则这条标记被**静默忽略**。
        /// 实测：手工标的"窗内 → 窗外"方向与当初录标记时人翻的方向**正好相反**
        ///（点积 -0.998 ⇒ 标记永远用不上；反过来是 +0.998）。窗户两向都能翻，反向是等价的。
        /// </summary>
        public McsBenchmarkVaultMark OrientedFrom(Vector3 from, Vector3 to)
        {
            var direction = to - from;
            direction.y = 0f;
            return Vector3.Dot(FlatForward, direction) >= 0f ? this : Reversed();
        }

        /// <summary>把这条标记打给所有护航（`PlayerVaultHints.Add` 自己会按水平 1.5m 去重）。</summary>
        public void Apply()
        {
            PlayerVaultHints.Add(new VaultHint
            {
                StartPos = StartPos,
                EndPos = EndPos,
                Forward = Forward,
            });
        }
    }
}
#endif
