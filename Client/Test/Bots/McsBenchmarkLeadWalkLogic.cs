#if DEBUG
using DrakiaXYZ.BigBrain.Brains;
using EFT;

namespace MiyakoCarryService.Client.Test.Bots
{
    /// <summary>
    /// 假老板的"走到某点"逻辑：与 Mcs 的 `GoToPointLogic` **完全同款** —— 它本身只是一个薄壳，
    /// 真正的移动交给 EFT 原版的 `GoToSomePoint` 节点（`GoToPointLogic.cs:14` 也是这么 new 出来的）。
    ///
    /// `GoToSomePoint.UpdateNodeByBrain`（EFT `GoToSomePoint.cs:11-20`）每帧做三件事：
    ///   ① `DoorOpen(true)` —— 沿途开门，室内图不靠它就会被门挡住；
    ///   ② 若 action 带了点则 `GoToSomePointData.SetPoint(data.Point)`；
    ///   ③ `GoToSomePointData.UpdateToGo(FileSettings.Move.CAN_SPRINT_GO_TO_SOME_POINT, 1f, 1f)`
    ///      —— 速度/姿势/冲刺全部按原版设置来，不要再自己写 0.8 这种"像人在走"的魔数。
    /// 目标点由层在 `GetNextAction()` 里先 `SetPoint(...)` 设好（Mcs 每个层都是这个写法，
    /// 见 `McsEscortLayer.cs:63` / `McsCommonLayer.cs:72` / `McsFightLayer.cs:288`）。
    ///
    /// 为什么不直接把 Mcs 的 `GoToPointLogic` 拿来用：它每帧读 `BotOwner.GetMcsBotPlayerData()`，
    /// 假老板不是护航、没有那份数据，只会掉进它"数据缺失"的兜底分支（无条件 `Sprint(true, false)`），
    /// 拿不到我们要的目标点。所以这里只照搬它对 EFT 节点的复用方式，不重复实现移动。
    /// </summary>
    internal sealed class McsBenchmarkLeadWalkLogic : CustomLogic
    {
        private readonly GoToSomePoint _baseLogic;

        public McsBenchmarkLeadWalkLogic(BotOwner botOwner) : base(botOwner)
        {
            _baseLogic = new GoToSomePoint(botOwner);
        }

        public override void Update(CustomLayer.ActionData data)
        {
            _baseLogic.UpdateNodeByMain(data);
        }
    }
}
#endif
