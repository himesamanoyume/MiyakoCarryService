#if DEBUG
using System;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Extensibility;
using MiyakoCarryService.Client.Test.Harness.Patches;
using MiyakoCarryService.Client.Test.Model;
using MiyakoCarryService.Client.Utils;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试与 Fika 之间的适配层：**用反射直接驱动 Fika**，而不是依赖 Mcs 的 Fika 子工程把接缝填上。
    ///
    /// 实机日志显示 `Himesamanoyume.MiyakoCarryServiceFika` 的补丁从未被启用
    /// （整份日志里找不到 `Enabled patch ExtractPatch`），也就是那个插件的 Start() 没跑起来、
    /// 接缝一直是 null，于是 Fika 又走了客户端分支把加载界面卡死。
    ///
    /// 所以这里退一步：基准测试在真正要进图前，自己用反射把接缝补上。
    /// 只有在接缝仍为 null 时才补 —— 将来 Fika 子工程能正常接上时，这里不会覆盖它。
    ///
    /// 本文件只在 Debug 构建里存在（Release 通过 csproj 的 Compile Remove 整目录剔除）。
    /// </summary>
    internal static class FikaBenchmarkAdapter
    {
        private const string FikaBackendUtilsTypeName = "Fika.Core.Main.Utils.FikaBackendUtils";
        private const string FikaPluginTypeName = "MiyakoCarryService.Fika.MiyakoCarryServiceFika";

        private static bool _isEnsured;
        private static bool? _fikaInstalled;

        private static FikaAutoStartRaidPatch _autoStartRaidPatch;

        private static Type _fikaBackendUtils;
        private static MethodInfo _createMatch;
        private static MethodInfo _profileGetter;
        private static MethodInfo _pmcNameGetter;
        private static MethodInfo _clientTypeGetter;
        private static MethodInfo _groupIdGetter;
        private static MethodInfo _isServerGetter;

        /// <summary>Fika 是否在场（`FikaBackendUtils` 类型能否找到）。读角色前必须先 <see cref="EnsureWired"/>。</summary>
        public static bool IsFikaPresent => _fikaBackendUtils != null;

        /// <summary>
        /// **Fika 装没装**（自给自足，不依赖任何前置调用；结果缓存）。
        ///
        /// ⚠️ **不要用 `MiyakoCarryServicePlugin.FikaInstalled`** —— 那个属性的取值是**反的**
        /// （`MiyakoCarryServiceClient.cs:120` 写的是 `FikaInstalled = !CheckPlugin([FikaGUID])`，
        /// 实际含义是"Fika **未**安装"）。这里直接看 `FikaBackendUtils` 类型在不在。
        ///
        /// 用途：基准的**进图（跳过 Fika 的「开始战局」）与出图（按 Fika 的撤离语义收尾）**
        /// 都按这个判定走不同实现，不再提供配置项（用户 2026-10-05 要求）。
        /// </summary>
        public static bool IsFikaInstalled
        {
            get
            {
                if (_fikaInstalled.HasValue)
                {
                    return _fikaInstalled.Value;
                }

                EnsureWired();
                _fikaInstalled = _fikaBackendUtils != null;
                return _fikaInstalled.Value;
            }
        }

        /// <summary>
        /// 推断本机在联机里是主机还是副机。
        ///
        /// ⚠️ 只在"已经确定过身份"之后才有意义：进图前 `ClientType` 两台机器都还是 `None`
        /// （主机要等 `CreateMatch`、副机要等 `JoinMatch` 才写入），这时返回 false 是正常的 ——
        /// 所以联机测试必须用配置项显式指定角色（见 `EMcsBenchmarkRoleSetting`）。
        /// </summary>
        public static bool TryGetLocalRole(out EMcsBenchmarkRole role)
        {
            role = EMcsBenchmarkRole.Solo;
            EnsureWired();

            if (_fikaBackendUtils == null || _clientTypeGetter == null || _isServerGetter == null)
            {
                return false;
            }

            try
            {
                if ((bool)_isServerGetter.Invoke(null, null))
                {
                    role = EMcsBenchmarkRole.Host;
                    return true;
                }

                var clientType = _clientTypeGetter.Invoke(null, null);
                if (clientType != null && string.Equals(clientType.ToString(), "Client", StringComparison.Ordinal))
                {
                    role = EMcsBenchmarkRole.Client;
                    return true;
                }

                return false;
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"读取 Fika 角色失败：{exception}");
                return false;
            }
        }

        public static void EnsureWired()
        {
            if (_isEnsured)
            {
                return;
            }

            _isEnsured = true;

            // 不依赖 MiyakoCarryServicePlugin.FikaInstalled（它的取值是反的），直接看类型在不在
            _fikaBackendUtils = AccessTools.TypeByName(FikaBackendUtilsTypeName);
            if (_fikaBackendUtils == null)
            {
                McsBenchmarkLog.Info("未找到 Fika，基准战局将以纯本地 LocalGame 进入");
                return;
            }

            McsBenchmarkLog.Info($"Fika 子工程装配已加载：{AccessTools.TypeByName(FikaPluginTypeName) != null}");

            EnsureAutoStartRaidPatch();

            _createMatch = AccessTools.Method(_fikaBackendUtils, "CreateMatch");
            _profileGetter = AccessTools.PropertyGetter(_fikaBackendUtils, "Profile");
            _pmcNameGetter = AccessTools.PropertyGetter(_fikaBackendUtils, "PMCName");
            _clientTypeGetter = AccessTools.PropertyGetter(_fikaBackendUtils, "ClientType");
            _groupIdGetter = AccessTools.PropertyGetter(_fikaBackendUtils, "GroupId");
            _isServerGetter = AccessTools.PropertyGetter(_fikaBackendUtils, "IsServer");

            if (_createMatch == null || _profileGetter == null || _pmcNameGetter == null
                || _clientTypeGetter == null || _groupIdGetter == null || _isServerGetter == null)
            {
                McsBenchmarkLog.Error("Fika 的 CreateMatch / Profile / PMCName / ClientType / GroupId / IsServer 接口对不上，无法自动切 Host");
                return;
            }

            if (McsSubsystemBootstrap.PrepareMultiplayerHostForBenchmarkRaid == null)
            {
                McsSubsystemBootstrap.PrepareMultiplayerHostForBenchmarkRaid = PrepareHostAsync;
                McsBenchmarkLog.Info("已用反射补上 Fika 准备接缝");
            }

            if (McsSubsystemBootstrap.IsMultiplayerHostReadyForBenchmarkRaid == null)
            {
                McsSubsystemBootstrap.IsMultiplayerHostReadyForBenchmarkRaid = IsFikaHostReady;
                McsBenchmarkLog.Info("已用反射补上 Fika 就绪断言接缝");
            }
        }

        /// <summary>
        /// 启用「自动跳过开始战局」补丁。
        ///
        /// Fika 主机进图到 85% 时会停下等人点「开始战局」，基准测试必须全自动，
        /// 所以在这里（Fika 已确认存在之后）把那个补丁装上。
        /// </summary>
        private static void EnsureAutoStartRaidPatch()
        {
            if (_autoStartRaidPatch != null)
            {
                return;
            }

            try
            {
                _autoStartRaidPatch = new FikaAutoStartRaidPatch();
                _autoStartRaidPatch.Enable();

                McsBenchmarkLog.Info("已启用「自动跳过开始战局」（Fika 主机进图后自动开局）");
            }
            catch (Exception exception)
            {
                _autoStartRaidPatch = null;
                McsBenchmarkLog.Error($"启用「自动跳过开始战局」失败，进图后需要手动点开始：{exception}");
            }
        }

        /// <summary>
        /// 走 Fika 自己的开房流程把状态切成 Host。
        /// 反射调用不会做隐式转换，所以 profileId 必须显式 ToString()。
        /// </summary>
        private static async Task<bool> PrepareHostAsync(RaidSettings raidSettings)
        {
            try
            {
                var profile = (Profile)_profileGetter.Invoke(null, null);
                if (profile == null)
                {
                    McsBenchmarkLog.Error("取不到 Fika 的本地档案，无法把 Fika 切成 Host");
                    return false;
                }

                var pmcName = (string)_pmcNameGetter.Invoke(null, null);

                McsBenchmarkLog.Info($"Fika 准备前：{DescribeFikaState()}");

                var createMatchTask = (Task)_createMatch.Invoke(null, new object[] { profile.ProfileId.ToString(), pmcName, raidSettings });
                await createMatchTask;

                McsBenchmarkLog.Info($"Fika 准备后：{DescribeFikaState()}");

                if (!IsFikaHostReady())
                {
                    McsBenchmarkLog.Error("CreateMatch 之后 Fika 仍未处于 Host 状态，放弃本次进图");
                    return false;
                }

                McsBenchmarkLog.Info("已把 Fika 切到 Host 状态，基准战局将以 CoopGame 进入");
                return true;
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"准备 Fika Host 状态失败：{exception}");
                return false;
            }
        }

        /// <summary>Fika 是否真的已经处于"我在开房"的状态 —— 也就是够不够进一场 CoopGame。</summary>
        private static bool IsFikaHostReady()
        {
            try
            {
                var isServer = (bool)_isServerGetter.Invoke(null, null);
                var groupId = (string)_groupIdGetter.Invoke(null, null);
                return isServer && !string.IsNullOrEmpty(groupId);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"读取 Fika 状态失败：{exception}");
                return false;
            }
        }

        /// <summary>本机是否已经以副机身份加入了某场 Fika 战局（`ClientType == Client` 且有 GroupId）。</summary>
        public static bool IsJoinedAsClient()
        {
            EnsureWired();

            if (_fikaBackendUtils == null || _clientTypeGetter == null || _groupIdGetter == null)
            {
                return false;
            }

            try
            {
                var clientType = _clientTypeGetter.Invoke(null, null);
                var groupId = (string)_groupIdGetter.Invoke(null, null);
                var isClient = clientType != null && string.Equals(clientType.ToString(), "Client", StringComparison.Ordinal);
                return isClient && !string.IsNullOrEmpty(groupId);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"读取 Fika 副机状态失败：{exception}");
                return false;
            }
        }

        private static string DescribeFikaState()
        {
            try
            {
                var clientType = _clientTypeGetter.Invoke(null, null);
                var groupId = (string)_groupIdGetter.Invoke(null, null);
                var isServer = (bool)_isServerGetter.Invoke(null, null);
                return $"ClientType={clientType}, GroupId={groupId}, IsServer={isServer}";
            }
            catch (Exception exception)
            {
                return $"<读取失败 {exception.Message}>";
            }
        }
    }
}
#endif
