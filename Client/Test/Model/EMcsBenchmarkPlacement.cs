#if DEBUG
namespace MiyakoCarryService.Client.Test.Model
{
    /// <summary>
    /// 测试单位的位置变更策略。
    ///
    /// 判据是"被测对象是过程还是结果"：
    ///   · 被测对象是**过程本身**（跟随、寻路、边缘行走、翻越、卡住自救、NavMesh 中继…）
    ///     → <see cref="RealMove"/>，绝不传送，否则什么都没测到；
    ///   · 被测对象是**到达后的状态或动作**（固定武器、代理任务点、战利品点、可交互物件…）
    ///     → <see cref="TeleportThenApproach"/>，传送到目标附近后让 AI 自己走完最后一段：
    ///     既省掉横穿地图的时间，又能测到"到位后有没有正确进入状态"。
    ///
    /// 策略由测试项在代码里声明 —— 它是测试设计的一部分，不是运行参数，所以不做成配置项。
    /// </summary>
    internal enum EMcsBenchmarkPlacement
    {
        /// <summary>单位必须真实移动过去。</summary>
        RealMove,

        /// <summary>传送到目标附近（默认 15~20m），剩下那段让 AI 自己走。落点带随机偏移。</summary>
        TeleportThenApproach,

        /// <summary>
        /// 传送到锚点**精确坐标**，不加任何随机偏移。
        /// 用于"起点本身就是被测条件"的场景：跨缺口（窗 / 高台阶的前后沿）与直接行走类 ——
        /// 传歪了测的就不是这个点，判据（有没有翻越 / 有没有走下沿）会失去意义。
        /// 仍做一次小半径贴网格（免得悬空 / 卡进几何体），但**只贴一次、不降级成随机**。
        /// </summary>
        ExactAnchor,
    }
}
#endif
