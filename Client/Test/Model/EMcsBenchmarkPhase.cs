#if DEBUG
using System;
using System.ComponentModel;

namespace MiyakoCarryService.Client.Test.Model
{
    /// <summary>
    /// 基准测试的执行相位。
    /// FirstRound = 转移前（首轮进图），Transfer = 转移后。
    /// </summary>
    [Flags]
    public enum EMcsBenchmarkPhase
    {
        [Description("无")]
        None = 0,

        [Description("首轮测试")]
        FirstRound = 1,

        [Description("转移测试")]
        Transfer = 2,
    }
}
#endif
