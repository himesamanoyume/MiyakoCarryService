using System;
using System.Collections.Generic;
#if DEBUG
using System.Threading.Tasks;
#endif
using MiyakoCarryService.Fika.Packets;
using MiyakoCarryService.Client.Mgrs;
using Fika.Core.Modding.Events;
using Fika.Core.Main.Utils;
using Comfort.Common;
using Fika.Core.Networking;
using Fika.Core.Main.Players;
using Fika.Core.Modding;
using EFT;
using Fika.Core.Networking.LiteNetLib;
using MiyakoCarryService.Client.Events;
#if DEBUG
using MiyakoCarryService.Client.Extensibility;
#endif
using MiyakoCarryService.Client;
using MiyakoCarryService.Fika.Patches;
using MiyakoCarryService.Client.Patches.Events;
using HarmonyLib;
using SPT.Reflection.Patching;
using MiyakoCarryService.Client.Api;
using BepInEx;

namespace MiyakoCarryService.Fika
{
    [BepInPlugin(McsFikaGUID, McsFikaName, MiyakoCarryServicePlugin.BepInExClientVersion)]
    [BepInProcess(MiyakoCarryServicePlugin.EFTapp)]
    [BepInDependency(MiyakoCarryServicePlugin.BigBrainGUID, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(MiyakoCarryServicePlugin.McsGUID, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(MiyakoCarryServicePlugin.FikaGUID, BepInDependency.DependencyFlags.HardDependency)]
    public sealed class MiyakoCarryServiceFika : BaseUnityPlugin
    {
        private SubtitlesMgr SubtitlesMgr => McsMgrApi.GetMgr<SubtitlesMgr>();
        private QuestDataMgr QuestDataMgr => McsMgrApi.GetMgr<QuestDataMgr>();
        private List<ModulePatch> _patches = new();
        public const string McsFikaGUID = "top.himesamanoyume.miyakocarryservice.fika";
#if DEBUG
        public const string McsFikaName = "姫様の夢 MiyakoCarryServiceFika DebugBuild";
#else
        public const string McsFikaName = "姫様の夢 MiyakoCarryServiceFika";
#endif

        void Start()
        {
            _patches.Add(new ExtractPatch());
            _patches.Add(new OnLoadingProfilePacketReceivedPatch());
            _patches.Add(new OnPeerConnectedPatch());
            _patches.Add(new FikaOnBeenKilledByAggressorPatch1());
            _patches.Add(new FikaOnBeenKilledByAggressorPatch2());
            _patches.Add(new SetupCorpseSyncPacketPatch());
            _patches.Add(new FikaBotVaultingSyncPatch());

            foreach (var patch in _patches)
            {
                patch.Enable();
            }

#if DEBUG
            McsSubsystemBootstrap.PrepareMultiplayerHostForBenchmarkRaid = PrepareHostForBenchmarkRaid;
            McsSubsystemBootstrap.IsMultiplayerHostReadyForBenchmarkRaid = IsFikaHostReady;
#endif

            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnFikaNetworkCreated);
            McsEventApi.Subscribe<SubtitlesMgrHandleFikaEvent>(SendTalkMsgPacket, this);
            McsEventApi.Subscribe<QuestProxyCommandCallbackHandleFikaEvent>(SendQuestProxyCommandCallbackPacket, this);
            McsEventApi.Subscribe<CommandMgrHandleFikaEvent>(SendCommandPacket, this);
            McsEventApi.Subscribe<ConfigEntrySettingChangedEvent>(SendMcsBotPlayerConfigPacket, this);
        }

#if DEBUG
        /// <summary>
        /// 基准测试进图前的准备：走 Fika 自己的开房流程，把 GroupId / ClientType = Host / RaidCode 等备好。
        ///
        /// 不做这一步的话，基准测试直接调 TarkovApplication.LocalGameMatching 会绕过 Fika 的开房流程，
        /// FikaBackendUtils.IsServer 仍为 false（ClientType == None），Fika 的
        /// TarkovApplication_LocalGamePreparer_Patch 就会走客户端分支去建 FikaClient，
        /// 而 FikaClient.Init() 会解引用从未赋值的 FikaBackendUtils.RemoteEndPoint 抛 NRE，
        /// 于是加载界面永远不消失。
        ///
        /// 备好之后 Fika 会走 Host 分支建 FikaServer，整个战局以 CoopGame 进入，
        /// 与用户平时单人玩 Fika 完全同路。
        /// </summary>
        private async Task<bool> PrepareHostForBenchmarkRaid(RaidSettings raidSettings)
        {
            try
            {
                var profile = FikaBackendUtils.Profile;
                if (profile == null)
                {
                    Logger.LogError("[McsBenchmark] 取不到 Fika 的本地档案，无法把 Fika 切成 Host");
                    return false;
                }

                Logger.LogInfo($"[McsBenchmark] Fika 准备前：ClientType={FikaBackendUtils.ClientType}, GroupId={FikaBackendUtils.GroupId}, IsServer={FikaBackendUtils.IsServer}");

                await FikaBackendUtils.CreateMatch(profile.ProfileId, FikaBackendUtils.PMCName, raidSettings);

                // CreateMatch 成功返回后立刻回读，确认状态真的写进去了
                Logger.LogInfo($"[McsBenchmark] Fika 准备后：ClientType={FikaBackendUtils.ClientType}, GroupId={FikaBackendUtils.GroupId}, IsServer={FikaBackendUtils.IsServer}");

                if (!IsFikaHostReady())
                {
                    Logger.LogError("[McsBenchmark] CreateMatch 之后 Fika 仍未处于 Host 状态，放弃本次进图");
                    return false;
                }

                Logger.LogInfo("[McsBenchmark] 已把 Fika 切到 Host 状态，基准战局将以 CoopGame 进入");
                return true;
            }
            catch (Exception exception)
            {
                Logger.LogError($"[McsBenchmark] 准备 Fika Host 状态失败：{exception}");
                return false;
            }
        }

        /// <summary>
        /// Fika 是否真的已经处于"我在开房"的状态 —— 也就是够不够进一场 CoopGame。
        /// 基准测试在进图前会问一次，不满足就中止，免得 Fika 又走客户端分支把加载界面卡死。
        /// </summary>
        private static bool IsFikaHostReady()
        {
            return FikaBackendUtils.IsServer && !string.IsNullOrEmpty(FikaBackendUtils.GroupId);
        }
#endif

        public void OnDestroy()
        {
#if DEBUG
            if (McsSubsystemBootstrap.PrepareMultiplayerHostForBenchmarkRaid == PrepareHostForBenchmarkRaid)
                McsSubsystemBootstrap.PrepareMultiplayerHostForBenchmarkRaid = null;
            if (McsSubsystemBootstrap.IsMultiplayerHostReadyForBenchmarkRaid == IsFikaHostReady)
                McsSubsystemBootstrap.IsMultiplayerHostReadyForBenchmarkRaid = null;
#endif
            foreach (var patch in _patches)
            {
                patch.Disable();
            }
            FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerCreatedEvent>(OnFikaNetworkCreated);
            McsEventApi.Unsubscribe<SubtitlesMgrHandleFikaEvent>(SendTalkMsgPacket);
            McsEventApi.Unsubscribe<CommandMgrHandleFikaEvent>(SendCommandPacket);
            McsEventApi.Unsubscribe<ConfigEntrySettingChangedEvent>(SendMcsBotPlayerConfigPacket);
            McsEventApi.Unsubscribe<QuestProxyCommandCallbackHandleFikaEvent>(SendQuestProxyCommandCallbackPacket);
        }

        public void OnFikaNetworkCreated(FikaNetworkManagerCreatedEvent fikaEvent)
        {
            fikaEvent.Manager.RegisterPacket<CommandPacket>(OnCommandPacketReceived);
            fikaEvent.Manager.RegisterPacket<TalkMsgPacket>(OnTalkPacketReceived);
            fikaEvent.Manager.RegisterPacket<McsBotPlayerConfigPacket>(OnMcsBotPlayerConfigPacketReceived);
            fikaEvent.Manager.RegisterPacket<QuestProxyCommandCallbackPacket>(OnQuestProxyCommandCallbackPacketReceived);

            // 用于主机同步护航信息至副机
            if (fikaEvent.Manager is FikaServer fikaServer && !FikaBackendUtils.IsHeadless)
            {
                var visualProfiles = (Dictionary<Profile, bool>)AccessTools.Field(typeof(FikaServer), "_visualProfiles").GetValue(fikaServer);

                foreach (var groupPlayerViewModelClass in MatchmakerAcceptScreenShowPatch.GroupPlayers)
                {
                    if (groupPlayerViewModelClass.Id == GameLoop.Instance.Session.Profile.Id)
                    {
                        continue;
                    }

                    try
                    {
                        var completeProfileDescriptorClass = new ProfileDescriptor
                        {
                            AccountId = groupPlayerViewModelClass.AccountId,
                            Id = groupPlayerViewModelClass.Id,
                            Info = new ProfileInfoDescriptor()
                            {
                                Level = groupPlayerViewModelClass.Info.Level,
                                Experience = ProfileInfo.GetExperience(groupPlayerViewModelClass.Info.Level),
                                PrestigeLevel = groupPlayerViewModelClass.Info.PrestigeLevel,
                                MemberCategory = groupPlayerViewModelClass.Info.MemberCategory,
                                SelectedMemberCategory = groupPlayerViewModelClass.Info.SelectedMemberCategory,
                                Nickname = groupPlayerViewModelClass.Info.Nickname,
                                Side = groupPlayerViewModelClass.Info.Side,
                                GameVersion = groupPlayerViewModelClass.Info.GameVersion,
                                HasCoopExtension = groupPlayerViewModelClass.Info.HasCoopExtension,
                                SavageLockTime = groupPlayerViewModelClass.Info.SavageLockTime,
                            },
                            Customization = groupPlayerViewModelClass.PlayerVisualRepresentation.Customization,
                            Health = new(),
                            InsuredItems = [],
                            Inventory = new()
                            {
                                Equipment = ItemBinarySerializer.SerializeItem(groupPlayerViewModelClass.PlayerVisualRepresentation.Equipment, FullySearchedSearchController.Instance)
                            },
                            TaskConditionCounters = [],
                            Encyclopedia = []
                        };

                        var profile = new Profile(completeProfileDescriptorClass);
                        visualProfiles.Add(profile, false);
                    }
                    catch
                    {

                    }

                }
            }
        }

        public void OnCommandPacketReceived(CommandPacket packet)
        {
            if (!FikaBackendUtils.IsServer)
            {
                return;
            }

            HandleCommandPacket(packet);
        }

        public void HandleCommandPacket(CommandPacket packet)
        {
            if (!FikaBackendUtils.IsServer)
            {
                return;
            }

            var fikaInstance = Singleton<IFikaNetworkManager>.Instance;

            fikaInstance.CoopHandler.Players.TryGetValue(packet.McsLeadPlayerNetId, out FikaPlayer mcsLeadPlayer);

            if (mcsLeadPlayer == null)
            {
                return;
            }

            if (fikaInstance.CoopHandler.Players.TryGetValue(packet.McsBotPlayerNetId, out FikaPlayer mcsBotPlayer))
            {
                if (!mcsBotPlayer.HealthController.IsAlive)
                {
                    return;
                }

                McsPacketApi.ExecuteCommand(packet.Payload, mcsLeadPlayer, mcsBotPlayer);
            }
        }

        public void OnTalkPacketReceived(TalkMsgPacket packet)
        {
            if (!FikaBackendUtils.IsClient)
            {
                return;
            }

            var fikaInstance = Singleton<IFikaNetworkManager>.Instance;
            fikaInstance.CoopHandler.Players.TryGetValue(packet.McsLeadPlayerNetId, out FikaPlayer mcsLeadPlayer);

            if (mcsLeadPlayer == null || !mcsLeadPlayer.IsYourPlayer)
            {
                return;
            }

            if (fikaInstance.CoopHandler.Players.TryGetValue(packet.McsBotPlayerNetId, out FikaPlayer mcsBotPlayer))
            {
                if (!mcsBotPlayer.HealthController.IsAlive)
                {
                    return;
                }

                SubtitlesMgr.ShowMsg(mcsLeadPlayer, mcsBotPlayer, McsPacketApi.DeserializeMsg(packet.Payload));
            }
        }

        public void OnQuestProxyCommandCallbackPacketReceived(QuestProxyCommandCallbackPacket packet)
        {
            if (!FikaBackendUtils.IsClient)
            {
                return;
            }

            var fikaInstance = Singleton<IFikaNetworkManager>.Instance;

            fikaInstance.CoopHandler.Players.TryGetValue(packet.McsLeadPlayerNetId, out FikaPlayer mcsLeadPlayer);

            if (mcsLeadPlayer == null || !mcsLeadPlayer.IsYourPlayer)
            {
                return;
            }

            if (fikaInstance.CoopHandler.Players.TryGetValue(packet.McsBotPlayerNetId, out FikaPlayer mcsBotPlayer))
            {
                if (!mcsBotPlayer.HealthController.IsAlive)
                {
                    return;
                }

                var targetId = McsPacketApi.DeserializeQuestProxy(packet.Payload);
                if (targetId == null)
                {
                    return;
                }

                var questData = QuestDataMgr.FindQuestData(targetId);
                if (questData != null)
                {
                    TasksExtensions.HandleExceptions(questData.ForceCompleteQuest(mcsBotPlayer));
                }
            }
        }

        public void OnMcsBotPlayerConfigPacketReceived(McsBotPlayerConfigPacket packet)
        {
            if (!FikaBackendUtils.IsServer)
            {
                return;
            }

            var fikaInstance = Singleton<IFikaNetworkManager>.Instance;
            fikaInstance.CoopHandler.Players.TryGetValue(packet.McsLeadPlayerNetId, out FikaPlayer mcsLeadPlayer);

            if (mcsLeadPlayer == null || mcsLeadPlayer.IsYourPlayer)
            {
                return;
            }

            McsPacketApi.ApplyBotPlayerConfig(mcsLeadPlayer.ProfileId, packet.Payload);
        }

        public void SendCommandPacket(CommandMgrHandleFikaEvent @event)
        {
            if (!FikaBackendUtils.IsClient)
            {
                return;
            }

            var mcsLeadPlayer = Singleton<GameWorld>.Instance.MainPlayer;
            if (mcsLeadPlayer is FikaPlayer fikaMcsLeadPlayer && @event.McsBotPlayer is FikaPlayer fikaMcsBotPlayer)
            {
                var packet = new CommandPacket
                {
                    Payload = McsPacketApi.SerializeCommand(@event),
                    McsLeadPlayerNetId = fikaMcsLeadPlayer.NetId,
                    McsBotPlayerNetId = fikaMcsBotPlayer.NetId
                };
                Singleton<IFikaNetworkManager>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
            }
        }

        public void SendTalkMsgPacket(SubtitlesMgrHandleFikaEvent @event)
        {
            if (!FikaBackendUtils.IsServer)
            {
                return;
            }

            var mcsLeadPlayer = Singleton<GameWorld>.Instance.GetEverExistedPlayerByID(@event.McsLeadPlayerId);
            var mcsBotPlayer = Singleton<GameWorld>.Instance.GetEverExistedPlayerByID(@event.McsBotPlayerId);
            if (mcsLeadPlayer == null || mcsBotPlayer == null)
            {
                return;
            }

            if (mcsLeadPlayer is FikaPlayer fikaMcsLeadPlayer && mcsBotPlayer is FikaPlayer fikaMcsBotPlayer)
            {
                var packet = new TalkMsgPacket
                {
                    Payload = McsPacketApi.SerializeMsg(@event.Msg),
                    McsLeadPlayerNetId = fikaMcsLeadPlayer.NetId,
                    McsBotPlayerNetId = fikaMcsBotPlayer.NetId
                };

                var netPeer = GetPeerByNetId(fikaMcsLeadPlayer.NetId);
                if (netPeer == null)
                {
                    Singleton<IFikaNetworkManager>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
                    return;
                }

                Singleton<IFikaNetworkManager>.Instance.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, netPeer);
            }
        }

        public void SendQuestProxyCommandCallbackPacket(QuestProxyCommandCallbackHandleFikaEvent @event)
        {
            if (!FikaBackendUtils.IsServer)
            {
                return;
            }

            var mcsLeadPlayer = Singleton<GameWorld>.Instance.GetEverExistedPlayerByID(@event.McsLeadPlayerId);
            var mcsBotPlayer = Singleton<GameWorld>.Instance.GetEverExistedPlayerByID(@event.McsBotPlayerId);
            if (mcsLeadPlayer == null || mcsBotPlayer == null)
            {
                return;
            }

            if (mcsLeadPlayer is FikaPlayer fikaMcsLeadPlayer && mcsBotPlayer is FikaPlayer fikaMcsBotPlayer)
            {
                var packet = new QuestProxyCommandCallbackPacket
                {
                    Payload = McsPacketApi.SerializeQuestProxy(@event.TargetId),
                    McsLeadPlayerNetId = fikaMcsLeadPlayer.NetId,
                    McsBotPlayerNetId = fikaMcsBotPlayer.NetId
                };

                var netPeer = GetPeerByNetId(fikaMcsLeadPlayer.NetId);
                if (netPeer == null)
                {
                    Singleton<IFikaNetworkManager>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered, true);
                    return;
                }

                Singleton<IFikaNetworkManager>.Instance.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, netPeer);
            }
        }

        public void SendMcsBotPlayerConfigPacket(ConfigEntrySettingChangedEvent @event)
        {
            if (!FikaBackendUtils.IsClient)
            {
                return;
            }

            var mcsLeadPlayer = Singleton<GameWorld>.Instance.GetEverExistedPlayerByID(@event.McsBotPlayerConfig.McsLeadPlayerId);
            if (mcsLeadPlayer == null)
            {
                return;
            }
            if (mcsLeadPlayer is FikaPlayer fikaMcsLeadPlayer)
            {
                var packet = new McsBotPlayerConfigPacket
                {
                    Payload = McsPacketApi.SerializeBotPlayerConfig(@event.McsBotPlayerConfig),
                    McsLeadPlayerNetId = fikaMcsLeadPlayer.NetId
                };
                Singleton<IFikaNetworkManager>.Instance.SendData(ref packet, DeliveryMethod.ReliableOrdered);
            }
        }

        private NetPeer GetPeerByNetId(int netId)
        {
            if (Singleton<IFikaNetworkManager>.Instance is not FikaServer server)
            {
                return null;
            }

            foreach (var peer in server.NetServer)
            {
                if (peer is NetPeer netPeer && netPeer.Player != null && netPeer.Player.NetId == netId)
                {
                    return netPeer;
                }
            }

            return null;
        }
    }
}
