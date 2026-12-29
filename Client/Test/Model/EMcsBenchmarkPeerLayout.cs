#if DEBUG
namespace MiyakoCarryService.Client.Test.Model
{
    /// <summary>
    /// 一场基准测试里"护航分布在谁那边"。这是为联机测试新增的维度，单机时等价于 HostOnly / None。
    ///
    /// 三种联机形态（用户指定的测试目标）：
    ///   · HostOnly   —— 主机有护航，副机没有；
    ///   · ClientOnly —— 副机有护航，主机没有；
    ///   · Both       —— 双方都有护航。
    /// 两台机器各自用自己的「联机角色」+「本机护航数量」+「对端护航数量（预期）」描述同一场测试，
    /// 由 <see cref="Harness.McsBenchmarkSession"/> 换算成这个枚举写进报告，便于跨机核对。
    /// </summary>
    internal enum EMcsBenchmarkPeerLayout
    {
        /// <summary>双方都没有护航（只测环境）。</summary>
        None,

        /// <summary>只有主机有护航。</summary>
        HostOnly,

        /// <summary>只有副机有护航。</summary>
        ClientOnly,

        /// <summary>双方都有护航。</summary>
        Both,
    }
}
#endif
