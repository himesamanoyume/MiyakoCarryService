#if DEBUG
using MiyakoCarryService.Client.Test.Config;
using MiyakoCarryService.Client.Test.Model;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试的"本机视角会话信息"：我在这次测试里是什么角色、本机该起几个护航、对端预期有几个护航。
    ///
    /// 为什么要有这一层：联机时两台机器跑的是同一份程序集、同一个入口，所以每台机器都必须能
    /// 独立推导出"我该干什么"。所有推导集中在这里，测试项与 harness 只读这里的结论。
    ///
    /// 注意：这里只负责"描述与判定"，真正的护航生成在阶段 3（`McsBenchmarkEnvironment`）。
    /// </summary>
    internal static class McsBenchmarkSession
    {
        /// <summary>本机角色。配置为"自动"时按 Fika 的实际状态推断，推断不出就当单机。</summary>
        public static EMcsBenchmarkRole LocalRole
        {
            get
            {
                switch (McsBenchmarkConfig.RoleSetting)
                {
                    case EMcsBenchmarkRoleSetting.Host:
                        return EMcsBenchmarkRole.Host;
                    case EMcsBenchmarkRoleSetting.Client:
                        return EMcsBenchmarkRole.Client;
                }

                return FikaBenchmarkAdapter.TryGetLocalRole(out var detected) ? detected : EMcsBenchmarkRole.Solo;
            }
        }

        /// <summary>本机（本机玩家所在的这一侧）该起几个护航。</summary>
        public static int LocalBotPlayerCount => McsBenchmarkConfig.LocalBotPlayerCount;

        /// <summary>对端预期有几个护航（只用于描述与报告，本机不生成它们）。</summary>
        public static int RemoteBotPlayerCount => McsBenchmarkConfig.RemoteBotPlayerCount;

        /// <summary>本机这一侧是否要起护航。</summary>
        public static bool ShouldSpawnLocalBotPlayers => LocalBotPlayerCount > 0;

        /// <summary>把"谁那边有护航"换算成可以写进报告的分布枚举。</summary>
        public static EMcsBenchmarkPeerLayout BotPlayerDistribution
        {
            get
            {
                var localHasBotPlayers = LocalBotPlayerCount > 0;
                var remoteHasBotPlayers = RemoteBotPlayerCount > 0;

                // 单机时"本机"就是老板，归到 Host 一侧
                var isClientSide = LocalRole == EMcsBenchmarkRole.Client;

                var hostHasBotPlayers = isClientSide ? remoteHasBotPlayers : localHasBotPlayers;
                var clientHasBotPlayers = isClientSide ? localHasBotPlayers : remoteHasBotPlayers;

                if (hostHasBotPlayers && clientHasBotPlayers)
                {
                    return EMcsBenchmarkPeerLayout.Both;
                }

                if (hostHasBotPlayers)
                {
                    return EMcsBenchmarkPeerLayout.HostOnly;
                }

                if (clientHasBotPlayers)
                {
                    return EMcsBenchmarkPeerLayout.ClientOnly;
                }

                return EMcsBenchmarkPeerLayout.None;
            }
        }

        /// <summary>一行式描述，进图前与报告里都用它。</summary>
        public static string Describe()
        {
            return $"角色={LocalRole}，护航分布={BotPlayerDistribution}"
                 + $"（本机 {LocalBotPlayerCount} 名 / 对端 {RemoteBotPlayerCount} 名）";
        }
    }
}
#endif
