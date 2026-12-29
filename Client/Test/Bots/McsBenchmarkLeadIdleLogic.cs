#if DEBUG
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using MiyakoCarryService.Client.Bots.Brain.Logics;

namespace MiyakoCarryService.Client.Test.Bots
{
    /// <summary>
    /// 假老板的待命逻辑：**直接复用 Mcs 自己的 `HoldPositionLogic`** —— 它就是 Mcs 里"原地站住"的标准答案，
    /// Mcs 各层在需要待命时一律返回它（`McsEscortLayer` / `McsCommonLayer` / `McsFightLayer` /
    /// `McsProxyLayer` / `McsExfiltrationLayer` 的 Hold 分支，见 `McsEscortLayer.cs:41` 等）。
    ///
    /// 为什么不能自己写一个"什么都不做"的空转逻辑：
    ///   · `HoldPositionLogic` 内部是 `HoldPositionOverrideLogic`（Mcs）→ `HoldPosition`（EFT），
    ///     每帧执行 `Sprint(false, false)` + **`StopMove()`**（→ `BotOwner.Mover.Stop()`），
    ///     并维护 `Mover._lastPos` / `Mover._lastTimePosChanged`（喂给原版"卡住就重定位"的计时器）；
    ///   · 自己写的空转逻辑只管姿势、从不喊停，残留的路径/推力会把 bot 慢慢拖着走
    ///     —— 实测待命期仍以 0.7 m/s 漂移，正是"测试正式开始前老板还在走"的来源。
    ///
    /// `UpdateNodeByMain(data)` 传下去的 `CustomLayer.ActionData` 并不是 `ShootHoldResultParams`，
    /// 于是 `AICoreNode.UpdateNodeByMain` 里 `lastResultData as T` 得到 null ——
    /// 这与 Mcs 线上用法完全一致（Mcs 各层返回它时同样不带 Data），是已被生产验证的安全路径。
    ///
    /// 唯一新增的一行 `SetPose(1f)`：Mcs 把 `SIT_DOWN_WHEN_HOLDING` 设为 false（`GameLoop.cs:901`），
    /// 于是 `HoldPosition` 不会主动设姿势，`TargetPose` 会停在默认值 0（= 蹲）；而护航的姿势是
    /// **镜像老板**的（`GoToPointLogic.cs:44` / `EscortToPointByWayLogic.cs:46`：
    /// `UpdateToGo(false, leaderMovementContext.CharacterMovementSpeed, leaderMovementContext.PoseLevel)`），
    /// 老板一蹲整队就跟着蹲 —— 所以这里必须显式站直。
    ///   · `MovementContext.CalculatePoseLevelValues` 用 `Mathf.Lerp(0.6f, 0.8f, poseLevel)`
    ///     把身体高度从低插到高 ⇒ 1 = 站、0 = 蹲（趴是另一个独立布尔 `IsInPronePose`）；
    ///   · `Player.Pose`：Prone → Prone；否则 SmoothedPoseLevel >= 0.11 → Stand；否则 Duck。
    /// </summary>
    internal sealed class McsBenchmarkLeadIdleLogic : HoldPositionLogic
    {
        public McsBenchmarkLeadIdleLogic(BotOwner botOwner) : base(botOwner)
        {
        }

        public override void Update(CustomLayer.ActionData data)
        {
            // Mcs 的成熟实现：喊停 + 位置/卡住计时维护 + 看方向 / 换弹 / 姿势分支
            base.Update(data);

            // 唯一新增：待命时也要站着（护航会镜像老板的姿势）
            BotOwner.SetPose(1f);
        }
    }
}
#endif
