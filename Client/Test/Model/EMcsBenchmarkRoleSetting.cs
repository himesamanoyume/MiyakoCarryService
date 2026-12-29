#if DEBUG
namespace MiyakoCarryService.Client.Test.Model
{
    /// <summary>
    /// 联机角色在配置管理器里的设定值。
    ///
    /// 为什么要玩家显式指定、而不能全自动：进图之前 `FikaBackendUtils.ClientType` 两台机器都还是
    /// `None`（主机要等 `CreateMatch`、副机要等 `JoinMatch` 才写入），所以"进图前自动判断我是主还是副"
    /// 在原理上不成立。进图之后才检测得出，那时已经来不及选进图路径了。
    /// </summary>
    internal enum EMcsBenchmarkRoleSetting
    {
        /// <summary>自动：有 Fika 且已经能读出 Host / Client 就照它，否则按单机。</summary>
        Auto,

        /// <summary>强制按联机主机跑。</summary>
        Host,

        /// <summary>强制按联机副机跑。</summary>
        Client,
    }
}
#endif
