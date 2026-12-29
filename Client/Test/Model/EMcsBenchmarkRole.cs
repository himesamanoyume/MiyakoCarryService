#if DEBUG
namespace MiyakoCarryService.Client.Test.Model
{
    /// <summary>
    /// 本机在这次基准测试里扮演的角色。
    ///
    /// 单机（Solo）是原有形态：自己强制进图，护航跟随自己。
    /// 联机（Fika）时两台机器跑同一份程序集，靠这个角色决定各自该做什么：
    /// 主机负责开房 + 强制进图，副机负责加入主机已经开好的战局。
    /// </summary>
    internal enum EMcsBenchmarkRole
    {
        /// <summary>纯单机（没有联机子系统，或玩家选定了单机）。</summary>
        Solo,

        /// <summary>联机主机（Fika Host）。</summary>
        Host,

        /// <summary>联机副机（Fika Client）。</summary>
        Client,
    }
}
#endif
