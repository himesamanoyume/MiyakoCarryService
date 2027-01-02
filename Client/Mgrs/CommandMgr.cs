using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using UnityEngine;
using EFT;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Events;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Utils;
using System.Threading;
using System;
using System.Diagnostics;
using Diz.Utils;
using EFT.InventoryLogic;
using EFT.Quests;
using EFT.HealthSystem;
using Il2CppSystem.Linq;
using MiyakoCarryService.Client.Extensions.ToIl2Cpp;
using System.Text.Json;
using Il2CppInterop.Runtime.Injection;
using SPTushonka.Reflection.Il2Cpp;

namespace MiyakoCarryService.Client.Mgrs
{
    public class CommandMgr : BaseMgr
    {
        public CommandMgr(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        protected sealed override void OnMgrStart()
        {
            base.OnMgrStart();
            EventMgr.Subscribe<McsLeadPlayerExtractedEvent>(HandleMcsLeadPlayerExtracted, this);
            CommandUtils.RegisterCommandHandler(ECommandType.EscortWorld.ToString(), EscortToWorldPosCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.GoToPoint.ToString(), GoToPointCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.Teleport.ToString(), ForceTeleportCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.QuestProxyAction.ToString(), QuestProxyActionCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.LootProxyAction.ToString(), LootProxyActionCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.InteractionProxyAction.ToString(), InteractionProxyActionCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.Regroup.ToString(), RegroupCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.HoldPosition.ToString(), HoldPositionCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.OnYourOwn.ToString(), OnYourOwnCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.ReportAboutEnemy.ToString(), ReportAboutEnemyCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.ReportAboutSelf.ToString(), ReportAboutSelfCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.AimingBodyPart.ToString(), ChangeAimingBodyPartCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.DropTargetLoot.ToString(), DropTargetLootCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.ClearArea.ToString(), ClearAreaCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.OpenInventory.ToString(), OpenInventoryCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.GoToExfil.ToString(), GoToExfilCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.ChangeFormation.ToString(), ChangeFormationCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.StationaryWeaponProxyAction.ToString(), StationaryWeaponProxyActionCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.FollowMe.ToString(), FollowMeCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.EscortBtr.ToString(), EscortToBtrPosCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.ExcludeOrTakeOver.ToString(), ExcludeOrTakeOverCommandAction);
#if DEBUG
            CommandUtils.RegisterCommandHandler(ECommandType.DebugSpawnAI.ToString(), DebugSpawnAICommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.DebugTeleport.ToString(), DebugTeleportCommandAction);
            CommandUtils.RegisterCommandHandler(ECommandType.DebugInitAirdrop.ToString(), DebugInitAirdropCommandAction);
#endif
        }

        private McsMgr McsMgr => field ??= MgrAccessor.Get<McsMgr>();
        private LootDataMgr LootDataMgr => field ??= MgrAccessor.Get<LootDataMgr>();
        private FormationDataMgr FormationDataMgr => field ??= MgrAccessor.Get<FormationDataMgr>();

        public override void OnRaidStarted()
        {
            base.OnRaidStarted();
            CommandUtils.ClearGamePlayerOwner();
            CommandUtils.ClearMenuStack();
            CommandUtils.NavMeshCache();
        }

        public override void OnRaidEnded()
        {
            base.OnRaidEnded();
            CommandUtils.ClearGamePlayerOwner();
            CommandUtils.ClearMenuStack();
#if DEBUG
            KeyInput.ClearCommandBinding();
#endif
            CommandUtils.ClearNavMeshCache();
        }

        void Update()
        {
            if (!Gameloop.IsVaildGameWorld)
            {
                return;
            }

            if (KeyInput.CommandDown(MiyakoCarryServicePlugin.CommandHotKey.Value))
            {
                BuildMainCommandMenu();
            }
        }

        public Player[] GetMembers()
        {
            return McsMgr.GetAllMcsSquadMembersByMcsLeadId(Singleton<GameWorld>.Instance.MainPlayer.ProfileId).ToArray();
        }

        #region Menu  

        public virtual void BuildMainCommandMenu()
        {
            if (CommandUtils.GamePlayerOwner == null)
            {
                return;
            }

            CommandUtils.OpenRoot(BuildMainMenu);
        }

        public virtual void BuildMainMenu(McsCommandMenu menu)
        {
            var mcsBotPlayers = GetMembers();

            if (mcsBotPlayers.Length > 0)
            {
                menu.RegisterSubMenu(Locales.TEAMCOMMAND_NAME, Locales.TEAMCOMMAND_TARGETNAME, m => BuildTeamMenu(m, mcsBotPlayers, true), disabled: () => mcsBotPlayers.All(p => !p.HealthController.IsAlive));

                foreach (var mcsBotPlayer in mcsBotPlayers)
                {
                    menu.RegisterSubMenu(mcsBotPlayer.Profile.McsNickname, Locales.MEMBERCOMMAND_TARGETNAME, m => BuildMemberMenu(m, [mcsBotPlayer]), disabled: () => !mcsBotPlayer.HealthController.IsAlive);
                }
            }

#if DEBUG

            menu.RegisterSubMenu("Debug", "调试指令菜单", m => BuildDebugMenu(m, mcsBotPlayers));

#endif

            // 不打算对根菜单进行扩展
            // CommandUtils.Apply(EMenuId.Main.ToString(), menu, mcsBotPlayers);
        }

        public virtual List<VoiceMenuOption> GetVoiceProxyEscortOptions(Player[] members)
        {
            var options = new List<VoiceMenuOption>();
            if (members == null || members.Length == 0)
            {
                return options;
            }

            var menu = new McsCommandMenu();
            BuildProxyMenu(menu, members, false);
            BuildEscortMenu(menu, members, false);
            CollectVoiceOptions(menu, options);
            return options;
        }

        private void CollectVoiceOptions(McsCommandMenu menu, List<VoiceMenuOption> options)
        {
            foreach (var entry in menu.Entries)
            {
                if (entry.IsSubMenu)
                {
                    var sub = new McsCommandMenu();
                    entry.BuildSubMenu(sub);
                    CollectVoiceOptions(sub, options);
                }
                else if (IsVoiceOptionCommand(entry.CommandType) && !entry.Disabled)
                {
                    McsCommandContext ctx = null;
                    try
                    {
                        ctx = entry.Resolver?.Invoke();
                    }
                    catch
                    {
                        // 单个选项解析失败不阻塞其余选项
                    }
                    options.Add(new VoiceMenuOption
                    {
                        Name = entry.Name,
                        TargetName = entry.TargetName,
                        CommandType = entry.CommandType,
                        Position = ctx?.Position,
                        TargetId = ctx?.TargetId,
                    });
                }
            }
        }

        private static bool IsVoiceOptionCommand(string commandType)
        {
            return commandType is "InteractionProxyAction" or "QuestProxyAction"
                or "StationaryWeaponProxyAction" or "EscortWorld";
        }

        public virtual void BuildTeamMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            menu.RegisterCommand(Locales.TEAMREPORTABOUTENEMYCOMMAND_NAME, Locales.TEAMREPORTABOUTENEMYCOMMAND_TARGETNAME, ECommandType.ReportAboutEnemy.ToString(), mcsBotPlayers, shouldCheckExclude: false);
            menu.RegisterCommand(Locales.TEAMREPORTABOUTSELFCOMMAND_NAME, Locales.TEAMREPORTABOUTSELFCOMMAND_TARGETNAME, ECommandType.ReportAboutSelf.ToString(), mcsBotPlayers, shouldCheckExclude: false);
            menu.RegisterCommand(Locales.TEAMONYOUROWNCOMMAND_NAME, Locales.TEAMONYOUROWNCOMMAND_TARGETNAME, ECommandType.OnYourOwn.ToString(), mcsBotPlayers, shouldCheckExclude: isTeam);
            menu.RegisterCommand(Locales.TEAMREGROUPCOMMAND_NAME, Locales.TEAMREGROUPCOMMAND_TARGETNAME, ECommandType.Regroup.ToString(), mcsBotPlayers, shouldCheckExclude: isTeam);
            menu.RegisterCommand(Locales.TEAMFOLLOWMECOMMAND_NAME, Locales.TEAMFOLLOWMECOMMAND_TARGETNAME, ECommandType.FollowMe.ToString(), mcsBotPlayers, shouldCheckExclude: isTeam);
            menu.RegisterCommand(Locales.TEAMGOTOPOINTCOMMAND_NAME, Locales.TEAMGOTOPOINTCOMMAND_TARGETNAME, ECommandType.GoToPoint.ToString(), mcsBotPlayers, resolver: () => Physics.Raycast(Singleton<GameWorld>.Instance.MainPlayer.InteractionRay,
            out var hit, float.MaxValue, LayersMaskController.HighPolyWithTerrainMask)
            ? new McsCommandContext { Position = hit.point, ShouldCheckExclude = isTeam } : null, shouldCheckExclude: isTeam);
            menu.RegisterCommand(Locales.TEAMHOLDPOSITIONCOMMAND_NAME, Locales.TEAMHOLDPOSITIONCOMMAND_TARGETNAME, ECommandType.HoldPosition.ToString(), mcsBotPlayers, shouldCheckExclude: isTeam);
            menu.RegisterCommand(Locales.TEAMDROPTARGETLOOTCOMMAND_NAME, Locales.TEAMDROPTARGETLOOTCOMMAND_TARGETNAME, ECommandType.DropTargetLoot.ToString(), mcsBotPlayers, shouldCheckExclude: isTeam);
            menu.RegisterSubMenu(Locales.TEAMESCORTCOMMAND_NAME, Locales.TEAMESCORTCOMMAND_TARGETNAME, m => BuildEscortMenu(m, mcsBotPlayers, isTeam));
            menu.RegisterSubMenu(Locales.TEAMCHANGEAIMINGBODYPARTTYPECOMMAND_NAME, Locales.TEAMCHANGEAIMINGBODYPARTTYPECOMMAND_TARGETNAME, m => BuildAimingMenu(m, mcsBotPlayers, isTeam));
            menu.RegisterCommand(Locales.TEAMCLEARAREACOMMAND_NAME, Locales.TEAMCLEARAREACOMMAND_TARGETNAME, ECommandType.ClearArea.ToString(), mcsBotPlayers, resolver: () => Physics.Raycast(Singleton<GameWorld>.Instance.MainPlayer.InteractionRay, out var hit, float.MaxValue, LayersMaskController.HighPolyWithTerrainMask)
            ? new McsCommandContext { Position = hit.point, ShouldCheckExclude = isTeam } : null, shouldCheckExclude: isTeam);
            menu.RegisterSubMenu(Locales.CHANGEFORMATIONCOMMAND_NAME, Locales.CHANGEFORMATIONCOMMAND_TARGETNAME, m => BuildFormationMenu(m, [mcsBotPlayers.FirstOrDefault()], false));
            menu.RegisterCommand(Locales.TEAMFORCETELEPORTCOMMAND_NAME, Locales.TEAMFORCETELEPORTCOMMAND_TARGETNAME, ECommandType.Teleport.ToString(), mcsBotPlayers, shouldCheckExclude: isTeam);

            CommandUtils.Apply(EMenuId.Team.ToString(), menu, mcsBotPlayers);
        }

        public virtual void BuildMemberMenu(McsCommandMenu menu, Player[] mcsBotPlayers)
        {
            menu.RegisterCommand(Locales.EXCLUDEORTAKEOVERCOMMAND_NAME, Locales.EXCLUDEORTAKEOVERCOMMAND_TARGETNAME, ECommandType.ExcludeOrTakeOver.ToString(), mcsBotPlayers);
            menu.RegisterCommand(Locales.REPORTABOUTENEMYCOMMAND_NAME, Locales.REPORTABOUTENEMYCOMMAND_TARGETNAME, ECommandType.ReportAboutEnemy.ToString(), mcsBotPlayers);
            menu.RegisterCommand(Locales.REPORTABOUTSELFCOMMAND_NAME, Locales.REPORTABOUTSELFCOMMAND_TARGETNAME, ECommandType.ReportAboutSelf.ToString(), mcsBotPlayers);
            menu.RegisterCommand(Locales.ONYOUROWNCOMMAND_NAME, Locales.ONYOUROWNCOMMAND_TARGETNAME, ECommandType.OnYourOwn.ToString(), mcsBotPlayers);
            menu.RegisterCommand(Locales.REGROUPCOMMAND_NAME, Locales.REGROUPCOMMAND_TARGETNAME, ECommandType.Regroup.ToString(), mcsBotPlayers);
            menu.RegisterCommand(Locales.FOLLOWMECOMMAND_NAME, Locales.FOLLOWMECOMMAND_TARGETNAME, ECommandType.FollowMe.ToString(), mcsBotPlayers);
            menu.RegisterCommand(Locales.GOTOPOINTCOMMAND_NAME, Locales.GOTOPOINTCOMMAND_TARGETNAME, ECommandType.GoToPoint.ToString(), mcsBotPlayers, resolver: () => Physics.Raycast(Singleton<GameWorld>.Instance.MainPlayer.InteractionRay,
            out var hit, float.MaxValue, LayersMaskController.HighPolyWithTerrainMask)
            ? new McsCommandContext { Position = hit.point } : null);
            menu.RegisterCommand(Locales.HOLDPOSITIONCOMMAND_NAME, Locales.HOLDPOSITIONCOMMAND_TARGETNAME, ECommandType.HoldPosition.ToString(), mcsBotPlayers);
            menu.RegisterCommand(Locales.DROPTARGETLOOTCOMMAND_NAME, Locales.DROPTARGETLOOTCOMMAND_TARGETNAME, ECommandType.DropTargetLoot.ToString(), mcsBotPlayers);
            menu.RegisterCommand(Locales.OPENINVENTORYCOMMAND_NAME, Locales.OPENINVENTORYCOMMAND_TARGETNAME, ECommandType.OpenInventory.ToString(), mcsBotPlayers, isLocal: true, disabled: () => MiyakoCarryServicePlugin.McsPluginClientConfig.BalanceRestriction);
            menu.RegisterSubMenu(Locales.CHANGEAIMINGBODYPARTTYPECOMMAND_NAME, Locales.CHANGEAIMINGBODYPARTTYPECOMMAND_TARGETNAME, m => BuildAimingMenu(m, mcsBotPlayers, false));
            menu.RegisterSubMenu(Locales.ESCORTCOMMAND_NAME, Locales.ESCORTCOMMAND_TARGETNAME, m => BuildEscortMenu(m, mcsBotPlayers, false));
            menu.RegisterSubMenu(Locales.PROXYCOMMAND_NAME, Locales.PROXYCOMMAND_TARGETNAME, m => BuildProxyMenu(m, mcsBotPlayers, false));
            menu.RegisterCommand(Locales.CLEARAREACOMMAND_NAME, Locales.CLEARAREACOMMAND_TARGETNAME, ECommandType.ClearArea.ToString(), mcsBotPlayers, resolver: () => Physics.Raycast(Singleton<GameWorld>.Instance.MainPlayer.InteractionRay,
            out var hit, float.MaxValue, LayersMaskController.HighPolyWithTerrainMask)
            ? new McsCommandContext { Position = hit.point } : null);
            menu.RegisterCommand(Locales.FORCETELEPORTCOMMAND_NAME, Locales.FORCETELEPORTCOMMAND_TARGETNAME, ECommandType.Teleport.ToString(), mcsBotPlayers);

            CommandUtils.Apply(EMenuId.Member.ToString(), menu, mcsBotPlayers);
        }

#if DEBUG
        public virtual void BuildDebugMenu(McsCommandMenu menu, Player[] mcsBotPlayers)
        {
            menu.RegisterCommand("传送", "传送至指定地点", ECommandType.DebugTeleport.ToString(), mcsBotPlayers, isLocal: true, resolver: () => Physics.Raycast(Singleton<GameWorld>.Instance.MainPlayer.InteractionRay, out var hit, float.MaxValue, LayersMaskController.HighPolyWithTerrainMask) ? new McsCommandContext { Position = hit.point } : null);

            if (!Tools.IsHost)
            {
                return;
            }

            menu.RegisterCommand("生成AI", "指定地点生成一个AI敌人", ECommandType.DebugSpawnAI.ToString(), mcsBotPlayers, isLocal: true, disabled: () => mcsBotPlayers == null || mcsBotPlayers.Length == 0, resolver: () => Physics.Raycast(Singleton<GameWorld>.Instance.MainPlayer.InteractionRay, out var hit, float.MaxValue, LayersMaskController.HighPolyWithTerrainMask) ? new McsCommandContext { Position = hit.point } : null);
            menu.RegisterCommand("生成空投", "指定地点生成空投", ECommandType.DebugInitAirdrop.ToString(), mcsBotPlayers, isLocal: true, resolver: () => Physics.Raycast(Singleton<GameWorld>.Instance.MainPlayer.InteractionRay, out var hit, float.MaxValue, LayersMaskController.HighPolyWithTerrainMask) ? new McsCommandContext { Position = hit.point } : null);
        }
#endif

        public virtual void BuildFormationMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            var formationDatas = FormationDataMgr.GetDatas<FormationData>();
            foreach (var formationData in formationDatas)
            {
                menu.RegisterCommand(
                    formationData.Name,
                    formationData.Name,
                    ECommandType.ChangeFormation.ToString(),
                    mcsBotPlayers,
                    isLocal: true,
                    resolver: () => new McsCommandContext
                    {
                        TargetId = formationData.Id,
                        ShouldCheckExclude = isTeam
                    },
                    shouldCheckExclude: isTeam
                );
            }
        }

        public virtual void BuildEscortMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            menu.RegisterSubMenu(
                isTeam ? Locales.TEAMQUESTESCORTCOMMAND_NAME : Locales.QUESTESCORTCOMMAND_NAME,
                isTeam ? Locales.TEAMQUESTESCORTCOMMAND_TARGETNAME : Locales.QUESTESCORTCOMMAND_TARGETNAME,
                m => BuildQuestEscortMenu(m, mcsBotPlayers, isTeam));

            menu.RegisterSubMenu(
                isTeam ? Locales.TEAMTRANSITESCORTCOMMAND_NAME : Locales.TRANSITESCORTCOMMAND_NAME,
                isTeam ? Locales.TEAMTRANSITESCORTCOMMAND_TARGETNAME : Locales.TRANSITESCORTCOMMAND_TARGETNAME,
                m => BuildWorldEscortMenu(m, mcsBotPlayers, Gameloop.GetDatas<TransitData, TransitDataMgr>(), isTeam));

            menu.RegisterSubMenu(
                isTeam ? Locales.TEAMEXFILESCORTCOMMAND_NAME : Locales.EXFILESCORTCOMMAND_NAME,
                isTeam ? Locales.TEAMEXFILESCORTCOMMAND_TARGETNAME : Locales.EXFILESCORTCOMMAND_TARGETNAME,
                m => BuildWorldEscortMenu(m, mcsBotPlayers, Gameloop.GetDatas<WorldData, ExfilDataMgr>(), isTeam));

            menu.RegisterSubMenu(
                isTeam ? Locales.TEAMSWITCHESCORTCOMMAND_NAME : Locales.SWITCHESCORTCOMMAND_NAME,
                isTeam ? Locales.TEAMSWITCHESCORTCOMMAND_TARGETNAME : Locales.SWITCHESCORTCOMMAND_TARGETNAME,
                m => BuildWorldEscortMenu(m, mcsBotPlayers, Gameloop.GetDatas<SwitchData, SwitchDataMgr>(), isTeam));

            menu.RegisterSubMenu(
                isTeam ? Locales.TEAMSTATIONARYWEAPONESCORTCOMMAND_NAME : Locales.STATIONARYWEAPONESCORTCOMMAND_NAME,
                isTeam ? Locales.TEAMSTATIONARYWEAPONESCORTCOMMAND_TARGETNAME : Locales.STATIONARYWEAPONESCORTCOMMAND_TARGETNAME,
                m => BuildWorldEscortMenu(m, mcsBotPlayers, Gameloop.GetDatas<StationaryWeaponData, StationaryWeaponDataMgr>(), isTeam));

            var btrController = Singleton<GameWorld>.Instance.BtrController;
            if (btrController != null && btrController.Initiated())
            {
                menu.RegisterCommand(
                    isTeam ? Locales.TEAMBTRESCORTCOMMAND_NAME : Locales.BTRESCORTCOMMAND_NAME,
                    isTeam ? Locales.TEAMBTRESCORTCOMMAND_TARGETNAME : Locales.BTRESCORTCOMMAND_TARGETNAME,
                    ECommandType.EscortBtr.ToString(), mcsBotPlayers, disabled: () => btrController.BtrVehicle.VehicleRouteState == EVehicleRouteState.OnDepot, shouldCheckExclude: isTeam);
            }
            else
            {
                menu.RegisterCommand(
                    isTeam ? Locales.TEAMBTRESCORTCOMMAND_NAME : Locales.BTRESCORTCOMMAND_NAME,
                    isTeam ? Locales.TEAMBTRESCORTCOMMAND_TARGETNAME : Locales.BTRESCORTCOMMAND_TARGETNAME,
                    ECommandType.EscortBtr.ToString(), mcsBotPlayers, disabled: () => true, shouldCheckExclude: isTeam);
            }

            menu.RegisterSubMenu(
                isTeam ? Locales.TEAMAIRDROPESCORTCOMMAND_NAME : Locales.AIRDROPESCORTCOMMAND_NAME,
                isTeam ? Locales.TEAMAIRDROPESCORTCOMMAND_TARGETNAME : Locales.AIRDROPESCORTCOMMAND_TARGETNAME,
                m => BuildAirdropEscortMenu(m, mcsBotPlayers, LootDataMgr.GetAirdrops(), isTeam));

            CommandUtils.Apply(EMenuId.Escort.ToString(), menu, mcsBotPlayers);
        }

        public virtual void BuildAirdropEscortMenu(McsCommandMenu menu, Player[] mcsBotPlayers, IEnumerable<LootData> lootDatas, bool isTeam)
        {
            var myPlayerPos = Singleton<GameWorld>.Instance.MainPlayer.Position;
            foreach (var lootData in lootDatas)
            {
                menu.RegisterCommand(
                    lootData.Item.Name.McsLocalized(),
                    string.Format(Locales.GETACTIONTARGETNAME_TARGETNAME.McsLocalized(), Mathf.RoundToInt(Vector3.Distance(myPlayerPos, lootData.RootTransform.position))),
                    ECommandType.EscortWorld.ToString(), mcsBotPlayers,
                    resolver: () => new McsCommandContext
                    {
                        Position = lootData.RootTransform.position,
                        ShouldCheckExclude = isTeam
                    }, shouldCheckExclude: isTeam);
            }
        }

        public virtual void BuildWorldEscortMenu(McsCommandMenu menu, Player[] mcsBotPlayers, IEnumerable<WorldData> worldDatas, bool isTeam)
        {
            var myPlayerPos = Singleton<GameWorld>.Instance.MainPlayer.Position;
            foreach (var worldData in worldDatas)
            {
                menu.RegisterCommand(
                    worldData.GetActionName(),
                    worldData.GetActionTargetName(myPlayerPos),
                    ECommandType.EscortWorld.ToString(), mcsBotPlayers,
                    disabled: worldData.IsDisabled,
                    resolver: () => new McsCommandContext
                    {
                        Position = worldData.GetPos(),
                        TargetId = worldData switch
                        {
                            ExfilData exit => exit.ExfiltrationPoint.Settings.Name,
                            TransitData transit => transit.TransitPoint.parameters.name,
                            QuestData quest => quest.Id(),
                            _ => null
                        },
                        ShouldCheckExclude = isTeam
                    }, shouldCheckExclude: isTeam);
            }

            CommandUtils.Apply(EMenuId.WorldEscort.ToString(), menu, mcsBotPlayers);
        }

        private static string GetQuestDisplayName(QuestStatusData questStatusData)
        {
            if (questStatusData == null)
            {
                return null;
            }

            var runtimeName = ResolveLocalized(GetQuestRuntimeName(questStatusData));
            if (!string.IsNullOrEmpty(runtimeName))
            {
                return runtimeName;
            }

            var templateName = ResolveLocalized(questStatusData.Template?.Name);
            if (!string.IsNullOrEmpty(templateName))
            {
                return templateName;
            }

            var idName = ResolveLocalized($"{questStatusData.Id} name");
            if (!string.IsNullOrEmpty(idName))
            {
                return idName;
            }

            return questStatusData.Id;
        }

        private static string GetQuestRuntimeName(QuestStatusData questStatusData)
        {
            try
            {
                var quest = questStatusData.Quest;
                return quest == null ? null : quest.Name;
            }
            catch
            {
                return null;
            }
        }

        private static string ResolveLocalized(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            try
            {
                if (LocalizationManager.Instance.TryGetLocalization(value, MiyakoCarryServicePlugin.DefaultLang, out var localized))
                {
                    return string.IsNullOrEmpty(localized) ? null : localized;
                }
            }
            catch
            {
            }

            return value;
        }

        public virtual void BuildQuestEscortMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            var questDataMgr = MgrAccessor.Get<QuestDataMgr>();
            if (questDataMgr == null)
            {
                return;
            }

            foreach ((var questDataClass, var questDatas) in questDataMgr.GetQuestDataByGroup())
            {
                menu.RegisterSubMenu(GetQuestDisplayName(questDataClass), Locales.SUBQUESTESCORTCOMMAND_TARGETNAME, m => BuildWorldEscortMenu(m, mcsBotPlayers, questDatas.Cast<WorldData>(), isTeam));
            }
            CommandUtils.Apply(EMenuId.QuestEscort.ToString(), menu, mcsBotPlayers);
        }

        public virtual void BuildAimingMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            foreach (var bodyPartType in Classification.AimingBodyPartTypes)
            {
                var name = Tools.GetBodyPartTypeLocales(bodyPartType).McsLocalized();
                menu.RegisterCommand(name, name, ECommandType.AimingBodyPart.ToString(), mcsBotPlayers, resolver: () => new McsCommandContext
                {
                    AimingBodyPartType = bodyPartType,
                    ShouldCheckExclude = isTeam
                }, shouldCheckExclude: isTeam);
            }

            CommandUtils.Apply(EMenuId.Aiming.ToString(), menu, mcsBotPlayers);
        }

        public virtual void BuildProxyMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            menu.RegisterSubMenu(Locales.QUESTPROXYCOMMAND_NAME, Locales.QUESTPROXYCOMMAND_TARGETNAME, m => BuildQuestProxyMenu(m, mcsBotPlayers, isTeam));
            menu.RegisterSubMenu(Locales.SWITCHPROXYCOMMAND_NAME, Locales.SWITCHPROXYCOMMAND_TARGETNAME, m => BuildSwitchProxyMenu(m, mcsBotPlayers, isTeam));
            menu.RegisterSubMenu(Locales.STATIONARYWEAPONPROXYCOMMAND_NAME, Locales.STATIONARYWEAPONPROXYCOMMAND_TARGETNAME, m => BuildStationaryWeaponProxyMenu(m, mcsBotPlayers, isTeam));

            CommandUtils.Apply(EMenuId.Proxy.ToString(), menu, mcsBotPlayers);
        }

        public virtual void BuildQuestProxyMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            var questDataMgr = MgrAccessor.Get<QuestDataMgr>();
            if (questDataMgr == null)
            {
                return;
            }

            foreach ((var questDataClass, var questDatas) in questDataMgr.GetQuestDataByGroup())
            {
                menu.RegisterSubMenu(GetQuestDisplayName(questDataClass), Locales.SUBQUESTPROXYCOMMAND_TARGETNAME, m => BuildSubQuestProxyMenu(m, mcsBotPlayers, questDatas, isTeam));
            }
            CommandUtils.Apply(EMenuId.QuestProxy.ToString(), menu, mcsBotPlayers);
        }

        public virtual void BuildSubQuestProxyMenu(McsCommandMenu menu, Player[] mcsBotPlayers, List<QuestData> questDatas, bool isTeam)
        {
            var myPlayerPos = Singleton<GameWorld>.Instance.MainPlayer.Position;
            foreach (var questData in questDatas)
            {
                menu.RegisterCommand(
                    questData.GetActionName(),
                    questData.GetActionTargetName(myPlayerPos),
                    ECommandType.QuestProxyAction.ToString(), mcsBotPlayers,
                    disabled: questData.IsProxyActionDisabled,
                    resolver: () => new McsCommandContext
                    {
                        Position = questData.GetPos(),
                        TargetId = questData.Id(),
                        ShouldCheckExclude = isTeam
                    },
                    shouldCheckExclude: isTeam);
            }
            // 展示内容为任务列表，不进行扩展
        }

        public virtual void BuildSwitchProxyMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            var myPlayerPos = Singleton<GameWorld>.Instance.MainPlayer.Position;
            foreach (var switchData in Gameloop.GetDatas<SwitchData, SwitchDataMgr>())
            {
                if (isTeam && Singleton<GameWorld>.Instance.MainPlayer.Location == "laboratory" && SwitchData.FloorButton(switchData.Switch?.Id))
                {
                    continue;
                }

                if (!isTeam && switchData.Switch?.ContextMenuTip == "EXFIL_button_elevator"
                    && switchData.LabLink(Singleton<GameWorld>.Instance.MainPlayer.Location, out _, out var call) && call != null)
                {
                    menu.RegisterCommand($"{switchData.GetActionName()} → {call.ContextMenuTip.McsLocalized()}",
                        switchData.GetActionTargetName(myPlayerPos), ECommandType.InteractionProxyAction.ToString(), mcsBotPlayers,
                        disabled: () => !switchData.LabReady(Singleton<GameWorld>.Instance.MainPlayer, true, out _),
                        resolver: () => new McsCommandContext
                        {
                            TargetId = switchData.Id(),
                            Extensions = { [SwitchData.LiftCommand] = new McsValue { Type = EMcsValueType.Bool, BoolValue = true } }
                        });
                }
                if (!isTeam && switchData.Id() == SwitchData.D2Lever && Singleton<GameWorld>.Instance.MainPlayer.Location == "RezervBase")
                {
                    menu.RegisterCommand($"{switchData.GetActionName()} → {Locales.D2GATESWITCH.McsLocalized()}",
                        switchData.GetActionTargetName(myPlayerPos), ECommandType.InteractionProxyAction.ToString(), mcsBotPlayers,
                        disabled: () => !switchData.D2Ready("RezervBase", true, out _),
                        resolver: () => new McsCommandContext
                        {
                            TargetId = SwitchData.D2Lever,
                            Extensions = { [SwitchData.D2Command] = new McsValue { Type = EMcsValueType.Bool, BoolValue = true } }
                        });
                }
                menu.RegisterCommand(
                    switchData.GetActionName(),
                    switchData.GetActionTargetName(myPlayerPos),
                    ECommandType.InteractionProxyAction.ToString(), mcsBotPlayers,
                    disabled: switchData.IsProxyActionDisabled,
                    resolver: () => new McsCommandContext
                    {
                        Position = switchData.GetPos(),
                        TargetId = switchData.Id(),
                        ShouldCheckExclude = isTeam
                    },
                    shouldCheckExclude: isTeam);
            }
            // 展示内容为开关列表，不进行扩展
        }

        public virtual void BuildStationaryWeaponProxyMenu(McsCommandMenu menu, Player[] mcsBotPlayers, bool isTeam)
        {
            var myPlayerPos = Singleton<GameWorld>.Instance.MainPlayer.Position;
            foreach (var stationaryWeaponData in Gameloop.GetDatas<StationaryWeaponData, StationaryWeaponDataMgr>())
            {
                menu.RegisterCommand(
                    stationaryWeaponData.GetActionName(),
                    stationaryWeaponData.GetActionTargetName(myPlayerPos),
                    ECommandType.StationaryWeaponProxyAction.ToString(), mcsBotPlayers,
                    disabled: stationaryWeaponData.IsProxyActionDisabled,
                    resolver: () => new McsCommandContext
                    {
                        Position = stationaryWeaponData.GetPos(),
                        TargetId = stationaryWeaponData.Id(),
                        ShouldCheckExclude = isTeam
                    },
                    shouldCheckExclude: isTeam);
            }
            // 展示内容为开关列表，不进行扩展
        }

        #endregion

        #region Action

#if DEBUG

        public virtual void DebugSpawnAICommandAction(McsCommandContext ctx)
        {
            AsyncWorker.RunInMainTread(new Action(async () =>
            {
                var pos = ctx.Position.Value;
                var botGame = Singleton<IBotGame>.Instance;
                var botsController = botGame?.BotsController;
                var botSpawner = botsController?.BotSpawner;
                var botCreator = botSpawner?._botCreator;
                if (botCreator == null)
                {
                    return;
                }

                // 随机敌方：这里用 pmcBEAR + normal 难度，可自行替换  
                var side = EPlayerSide.Usec;
                var wildSpawnType = WildSpawnType.pmcUSEC;
                var botDifficulty = BotDifficulty.normal;

                var botSpawnParams = new BotSpawnParams
                {
                    ShallBeGroup = new ShallBeGroupParams(false, false, 1),
                    Id_spawn = "McsDebugEnemy"
                };

                var botProfileDataClass = new GetProfileDataParams(side, wildSpawnType, botDifficulty, 1, botSpawnParams);

                var botCreationDataClass = await BotCreationData.Create(botProfileDataClass, botCreator, 0, botSpawner);
                if (botCreationDataClass == null)
                {
                    return;
                }

                var cloneProfile = ctx.McsBotPlayer.Profile.Clone();
                cloneProfile.Id = MongoID.Generate();
                cloneProfile.Info.GroupId = "McsDebug";
                cloneProfile.Info.Settings.BotDifficulty = BotDifficulty.easy;
                cloneProfile.AccountId = MyExtensions.RandomInclude(30560334, 33560336).ToString();
                botCreationDataClass.AddProfile(cloneProfile);

                var closestGroupPoint = botsController.CoversData.GetClosest(pos);
                botCreationDataClass.AddPosition(pos, closestGroupPoint.CorePointInGame.Id);
                var closestZone = botSpawner.GetClosestZone(pos, out _);

                var groupAction = new Func<BotOwner, BotZone, BotSpawnBossAndGroupParams, BotsGroup>((botOwner, botZone, groupParams) =>
                {
                    var botsGroup = new BotsGroup(closestZone, botGame, botOwner, botSpawner._deadBodiesController, false);
                    botSpawner.Groups.AddNoKey(botsGroup, botZone);
                    botOwner.BotsGroup = botsGroup;
                    botsGroup.AddMember(botOwner, false);
                    return botsGroup;
                });

                var onActivate = new Action<BotOwner>(botOwner =>
                {
                    var stopWatch = new Stopwatch().ToIl2Cpp();
                    stopWatch.Start();
                    botSpawner.ActivateBotCallback(botOwner, botCreationDataClass, null, botCreationDataClass.SpawnParams.ShallBeGroup != null, stopWatch);
                    ctx.McsBotPlayer.BotOwner.BotsGroup.AddEnemy(botOwner.GetPlayer);
                    var mcsBotPlayers = McsMgr.GetAllAliveMcsBotPlayer();
                    foreach (var mcsBotPlayer in mcsBotPlayers)
                    {

                    }
                });

                botSpawner._inSpawnProcess += 1;
                var cancellationToken = new CancellationToken().ToIl2Cpp();
                await botCreator.ActivateBot(
                    botCreationDataClass.Profiles[0],
                    new PositionNote(pos, botCreationDataClass.GetPosition().CorePointId, true),
                    closestZone, new BotSpawnBossAndGroupParams(), groupAction, onActivate, cancellationToken);
            }));
        }

        public virtual void DebugTeleportCommandAction(McsCommandContext ctx)
        {
            Singleton<GameWorld>.Instance.MainPlayer.Teleport(ctx.Position.Value);
        }

        public virtual void DebugInitAirdropCommandAction(McsCommandContext ctx)
        {
            Singleton<GameWorld>.Instance.InitAirdrop(Classification.AirdropIds.McsRandom(), true, ctx.Position.HasValue ? ctx.Position.Value : Singleton<GameWorld>.Instance.MainPlayer.Position);
        }

#endif

        public virtual void ChangeFormationCommandAction(McsCommandContext ctx)
        {
            FormationDataMgr.ApplyFormationData(ctx.TargetId);
            var mcsBotPlayers = McsMgr.GetAllAliveMcsSquadMembersByMcsLeadId(ctx.McsLeadPlayer.ProfileId);
            foreach (var mcsBotPlayer in mcsBotPlayers)
            {
                var botOwner = mcsBotPlayer.AIData.BotOwner;
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Roger
                });
            }
        }

        public virtual void OpenInventoryCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var gameWorld = Singleton<GameWorld>.Instance;
            var itemOwners = gameWorld.ItemOwners;
            foreach (var itemOwner in itemOwners)
            {
                var rootItem = itemOwner.Key.RootItem;
                if (!rootItem.IsPlayerInventory)
                {
                    continue;
                }

                var profileId = rootItem.Owner?.ID;
                if (string.IsNullOrEmpty(profileId))
                {
                    continue;
                }

                var traderControllerClass = rootItem.Owner == null ? null : rootItem.Owner.TryCast<ItemController>();
                if (mcsBotPlayer.ProfileId == profileId && traderControllerClass != null)
                {
                    var inventoryActionClass = new CG_GetAvailableInteractionState1
                    {
                        owner = CommandUtils.GamePlayerOwner,
                        rootItem = rootItem,
                        lootItemOwner = traderControllerClass
                    };
                    inventoryActionClass._GetAvailableInteractionState_b__8();
                }
            }
        }

        public virtual void QuestProxyActionCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.StopMove();
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldQuestProxyAction);
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.ProxyTargetId = ctx.TargetId;
                var quest = MgrAccessor.Get<QuestDataMgr>().FindQuestData(ctx.TargetId);
                if (quest != null && quest.TryFloor(botOwner, ctx.Position, out var floor))
                {
                    mcsBotPlayerData.QuestZone = quest;
                    ctx.Position = floor;
                }
                else if (quest != null || !ctx.Position.HasValue || ctx.Position.Value == Vector3.zero)
                {
                    mcsBotPlayerData.RemoveIntent(Intents.ShouldQuestProxyAction);
                    mcsBotPlayerData.ProxyTargetId = null;
                    mcsBotPlayerData.TargetPos = null;
                    botOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
                    return;
                }
                mcsBotPlayerData.TargetPos = ctx.Position;
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Going,
                    Keys = mcsBotPlayerData.BotOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
            }
        }

        public virtual void EscortToWorldPosCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            if (botOwner.Memory.HaveEnemy)
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Negative,
                    Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
            }
            else
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.FollowMe
                });
            }
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.StopMove();
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldEscort);
                if (!string.IsNullOrEmpty(ctx.TargetId))
                {
                    var exit = Gameloop.GetDatas<ExfilData, ExfilDataMgr>().FirstOrDefault(x => x.ExfiltrationPoint?.Settings.Name == ctx.TargetId);
                    mcsBotPlayerData.EscortExit = exit?.ExfiltrationPoint.Settings.Name;
                    if (ctx.TargetId != "EXFIL_Train")
                    {
                        TriggerData zone = exit;
                        zone ??= Gameloop.GetDatas<TransitData, TransitDataMgr>().FirstOrDefault(x => x.TransitPoint?.parameters.name == ctx.TargetId);
                        zone ??= MgrAccessor.Get<QuestDataMgr>().FindQuestData(ctx.TargetId);
                        if (zone == null || zone.IsDisabled())
                        {
                            ctx.Position = null;
                        }
                        else if (mcsBotPlayer.Location == "bigmap" && ctx.TargetId == "tr_customs_shoreline")
                        {
                            ctx.Position = zone is TransitData bus && bus.TryBusFloor(botOwner, out var landing) ? landing : null;
                            mcsBotPlayerData.EscortZone = zone;
                        }
                        else if (mcsBotPlayer.Location == "laboratory" && exit != null && ExfilData.LiftName(ctx.TargetId))
                        {
                            var lift = exit.ExfiltrationPoint;
                            if (SwitchData.Called(lift) && lift.GetComponent<BoxCollider>() is { enabled: true, isTrigger: true } box
                                && ExfilData.CabinSill(ctx.TargetId, box.bounds.center, out _, out var inside)
                                && ExfilData.FloorInBox(box, inside, out var cabin) && Bots.Navigation.NavBridge.Arrived(inside, cabin, 0.3f))
                            {
                                ctx.Position = cabin;
                                mcsBotPlayerData.EscortZone = zone;
                            }
                            else
                            {
                                ctx.Position = null;
                            }
                        }
                        else if (zone is TransitData { SurveyName: not null } special && special.SurveyBox(mcsBotPlayer.Location) == null)
                        {
                            ctx.Position = null;
                        }
                        else if (zone is TransitData { IsPort: true } port && !port.PortAccess(mcsBotPlayerData.LeadPlayer))
                        {
                            ctx.Position = port.PortWait(botOwner, out var wait) ? wait : null;
                            mcsBotPlayerData.EscortZone = port;
                        }
                        else if (zone is ExfilData signal && TrapAvoidanceMgr.FlareExit(mcsBotPlayer.Location, ctx.TargetId) && signal.TryGroundFloor(botOwner, out var end))
                        {
                            ctx.Position = end;
                            mcsBotPlayerData.EscortZone = signal;
                        }
                        else if (zone.TryFloor(botOwner, ctx.Position, out var actual))
                        {
                            ctx.Position = actual;
                            mcsBotPlayerData.EscortZone = zone;
                        }
                        else if (zone is ExfilData ground && ground.TryGroundFloor(botOwner, out var fallback))
                        {
                            ctx.Position = fallback;
                            mcsBotPlayerData.EscortZone = ground;
                        }
                        else if (zone is ExfilData && TrapAvoidanceMgr.FlareExit(mcsBotPlayer.Location, ctx.TargetId)
                            && TrapAvoidanceMgr.Current?.HasClearance(botOwner, ctx.TargetId) != true)
                        {
                            // 保留出口身份，未拿到可用地面时只允许在安全位置等待。
                            mcsBotPlayerData.EscortZone = zone;
                            ctx.Position = botOwner.Position;
                        }
                        else if (zone is TransitData { SurveyName: "SHO_TRANSIT_43" or "FAC_TRANSIT_14" } passage)
                        {
                            ctx.Position = passage.SurveyBox(mcsBotPlayer.Location)?.bounds.center;
                            mcsBotPlayerData.EscortZone = zone;
                        }
                        else
                        {
                            ctx.Position = null;
                        }
                    }
                }
                if (ctx.TargetId == "EXFIL_Train")
                {
                    foreach (var data in Gameloop.GetDatas<ExfilData, ExfilDataMgr>())
                    {
                        var exit = data.ExfiltrationPoint;
                        if (exit != null && exit.Settings.Name == ctx.TargetId && exit.GetComponent<BoxCollider>() is { } box
                            && ExfilData.Platform(mcsBotPlayer.Location, box.bounds.center, out var platform))
                        {
                            if (!NavGapDetector.Supported(platform, out var ground) || !NavGapDetector.CanStand(ground)
                                || TrapAvoidanceMgr.Blocked(ground, ground, botOwner))
                            {
                                break;
                            }

                            ctx.Position = ground;
                            mcsBotPlayerData.TrainExit = exit;
                            break;
                        }
                    }
                    if (mcsBotPlayerData.TrainExit == null)
                    {
                        mcsBotPlayerData.RemoveIntent(Intents.ShouldEscort);
                        mcsBotPlayerData.TargetPos = null;
                        mcsBotPlayerData.MoveResetRequested = true;
                        botOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
                        return;
                    }
                }
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.TargetPos = ctx.Position;
                if (!ctx.Position.HasValue || ctx.Position.Value == Vector3.zero)
                {
                    mcsBotPlayerData.RemoveIntent(Intents.ShouldEscort);
                    mcsBotPlayerData.TargetPos = null;
                    botOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
                }
            }
        }

        public virtual void ReportAboutEnemyCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            if (botOwner.Memory.HaveEnemy)
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.OnFirstContact,
                    Position = botOwner.Memory.GoalEnemy.EnemyLastPosition
                });
            }
            else
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Clear
                });
            }
        }

        public virtual void ReportAboutSelfCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            var health = botOwner.HealthController.GetBodyPartHealth(EBodyPart.Common);
            var key1 = $"{(int)health.Current}/{health.Maximum}";
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            var key2 = mcsBotPlayerData != null && mcsBotPlayerData.CollectCurrentWeaponAmmoAndMagCount(out var total, out _)
                ? total.ToString()
                : "0";
            var allActiveEffects = botOwner.HealthController.GetAllActiveEffects();
            var healthStates = new List<HealthState>();
            foreach (var activeEffect in allActiveEffects)
            {
                if (Classification.EffectTypeFilter.Contains(activeEffect.Type.ToManaged()))
                {
                    continue;
                }

                var effectType = HealthHelper.EffectName(activeEffect);
                if (string.IsNullOrEmpty(effectType))
                {
                    continue;
                }

                healthStates.Add(new HealthState
                {
                    BodyPart = activeEffect.BodyPart.ToString(),
                    EffectType = effectType
                });
            }
            var key3 = JsonSerializer.Serialize(healthStates, new JsonSerializerOptions() { IncludeFields = true });
            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Mine,
                Keys = [key1, key2, key3]
            });
        }

        public void ChangeAimingBodyPartCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.AimingBodyPartType = ctx.AimingBodyPartType;
            }
            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Roger
            });
        }

        public void OnYourOwnCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            botOwner.WeaponManager.Stationary.DropCurWeapon(false, true);
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.SetIntent([Intents.ShouldKeepFormation]);
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.TargetPos = null;
                mcsBotPlayerData.ProxyTargetId = null;
            }
            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Roger
            });
        }

        public virtual void RegroupCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            botOwner.WeaponManager.Stationary.DropCurWeapon(false, true);
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.SetIntent([Intents.ShouldKeepFormation, Intents.ShouldFollowMe]);
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.TargetPos = null;
                mcsBotPlayerData.ProxyTargetId = null;
            }
            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Regroup
            });
        }

        public virtual void FollowMeCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            botOwner.WeaponManager.Stationary.DropCurWeapon(false, true);
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.SetIntent([Intents.ShouldKeepFormation], Intents.ShouldFollowMe);
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.TargetPos = null;
                mcsBotPlayerData.ProxyTargetId = null;
            }
            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Roger
            });
        }

        public virtual void EscortToBtrPosCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            if (botOwner.Memory.HaveEnemy)
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Negative,
                    Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
            }
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.StopMove();
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldEscortToBtr);
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.TargetPos = null;
                mcsBotPlayerData.ProxyTargetId = null;
            }
        }

        public virtual void ExcludeOrTakeOverCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.IsExcluded = !mcsBotPlayerData.IsExcluded;
                if (mcsBotPlayerData.IsExcluded)
                {
                    botOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.PhraseNone,
                        Keys = [Locales.EXCLUDED]
                    });
                }
                else
                {
                    botOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.PhraseNone,
                        Keys = [Locales.TAKENOVER]
                    });
                }
            }
        }

        public virtual void GoToPointCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            var pos = ctx.Position;
            if (!pos.HasValue)
            {
                return;
            }

            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Going,
                Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
            });

            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldGoToPoint);
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.TargetPos = pos.Value;
                mcsBotPlayerData.ProxyTargetId = null;
            }
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.StopMove();
        }

        public virtual void HoldPositionCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            botOwner.StopMove();
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldHoldPosition);
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.TargetPos = null;
                mcsBotPlayerData.ProxyTargetId = null;
            }
            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.HoldPosition
            });
        }

        public virtual void DropTargetLootCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            if (botOwner.ExternalItemsController.HaveItemsToDrop())
            {
                botOwner.StopMove();
                var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
                if (mcsBotPlayerData != null)
                {
                    mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldDropTargetLoot);
                    mcsBotPlayerData.MoveResetRequested = true;
                    mcsBotPlayerData.IsLooting = false;
                    mcsBotPlayerData.TargetPos = null;
                    mcsBotPlayerData.ProxyTargetId = null;
                }
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Going,
                    Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
            }
            else
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Negative,
                    Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
            }
        }

        public virtual void ForceTeleportCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            var stationary = botOwner.WeaponManager?.Stationary;
            if (stationary != null && stationary.CurLink != null && stationary.Taken)
            {
                stationary.DropCurWeapon(false, true);
            }
            botOwner.StopMove();
            botOwner.Mover.AllowTeleport();
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.SetIntent([Intents.ShouldKeepFormation], Intents.ShouldTeleport);
                mcsBotPlayerData.MoveResetRequested = true;
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.TargetPos = null;
                mcsBotPlayerData.ProxyTargetId = null;
                mcsBotPlayer.Teleport(mcsBotPlayerData.LeadPlayer.Position, true);
            }
            var playerPosition = mcsBotPlayer.Position;
            botOwner.Mover._lastGoodCastPoint = botOwner.Mover._prevSuccessLinkedFrom = botOwner.Mover._prevLinkPos = botOwner.Mover.PositionOnWayInner = playerPosition;
            botOwner.Mover.SetPlayerToNavMesh(playerPosition, playerPosition, out var _);
            botOwner.GoToSomePointData.SetPoint(playerPosition);
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.TryResetHandsState();
            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Roger
            });

            botOwner.Memory.GoalTarget.Clear();
            botOwner.Memory.GoalEnemy = null;
        }

        public virtual void InteractionProxyActionCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            if (botOwner.Memory.HaveEnemy)
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Negative,
                    Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
            }
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.StopMove();
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldInteractionProxyAction);
                mcsBotPlayerData.MoveResetRequested = true;
                var interactableObjectData = Singleton<GameWorld>.Instance.FindInteractableObjectData(ctx.TargetId);
                var stance = Vector3.zero;
                var linked = ctx.Extensions != null && ctx.Extensions.TryGetValue(SwitchData.D2Command, out var option)
                    && option is { Type: EMcsValueType.Bool, BoolValue: true };
                var lift = ctx.Extensions != null && ctx.Extensions.TryGetValue(SwitchData.LiftCommand, out var liftOption)
                    && liftOption is { Type: EMcsValueType.Bool, BoolValue: true };
                var lab = SwitchData.LabExit(mcsBotPlayer.Location, ctx.TargetId) != null;
                EFT.Interactive.Switch call = null;
                var d2 = mcsBotPlayer.Location == "RezervBase" && ctx.TargetId is SwitchData.D2Lever or SwitchData.D2Button;
                EFT.Interactive.Switch next = null;
                var power = mcsBotPlayer.Location == "RezervBase" && ctx.TargetId == Bots.Navigation.NavBridge.PowerSwitchId;
                if (interactableObjectData == null || interactableObjectData is DoorData candidate && !candidate.TryApproach(botOwner, out stance)
                    || SwitchData.LabRelay(mcsBotPlayer.Location, ctx.TargetId)
                    || mcsBotPlayer.Location == "laboratory" && SwitchData.FloorButton(ctx.TargetId)
                        && (ctx.ShouldCheckExclude || interactableObjectData is not SwitchData { CabinButton: true })
                    || lift && (!lab || ctx.ShouldCheckExclude || linked)
                    || lab && (interactableObjectData is not SwitchData labDevice || !labDevice.LabReady(mcsBotPlayerData.LeadPlayer, lift, out call)
                        || !labDevice.LabStance(botOwner, out stance))
                    || linked && (!d2 || ctx.TargetId != SwitchData.D2Lever || ctx.ShouldCheckExclude)
                    || d2 && (interactableObjectData is not SwitchData device || !device.D2Ready(mcsBotPlayer.Location, linked, out next)
                        || !device.D2Stance(out stance) || TrapAvoidanceMgr.Blocked(stance, stance, botOwner))
                    || power && (interactableObjectData is not SwitchData button || !button.PowerStance(mcsBotPlayer.Location, out stance)
                        || TrapAvoidanceMgr.Blocked(stance, stance, botOwner)))
                {
                    mcsBotPlayerData.RemoveIntent(Intents.ShouldInteractionProxyAction);
                    mcsBotPlayerData.TargetPos = null;
                    mcsBotPlayerData.ProxyTargetId = null;
                    botOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
                    return;
                }
                if (interactableObjectData != null)
                {
                    mcsBotPlayerData.ProxyTargetId = interactableObjectData.Id();
                    if (interactableObjectData is DoorData door)
                    {
                        mcsBotPlayerData.ProxyDoor = door;
                        mcsBotPlayerData.TargetPos = stance;
                    }
                    else if (lab)
                    {
                        mcsBotPlayerData.LabDevice = (SwitchData)interactableObjectData;
                        mcsBotPlayerData.LabCall = lift ? call : null;
                        mcsBotPlayerData.TargetPos = stance;
                    }
                    else if (d2)
                    {
                        mcsBotPlayerData.D2Switch = (SwitchData)interactableObjectData;
                        mcsBotPlayerData.D2Next = next;
                        mcsBotPlayerData.TargetPos = stance;
                    }
                    else if (power)
                    {
                        mcsBotPlayerData.TargetPos = stance;
                    }
                    else if (mcsBotPlayer.Location == "laboratory" && interactableObjectData is SwitchData { CabinButton: true } cabin)
                    {
                        if (!cabin.CabinFloor(botOwner.Position, out var floor))
                        {
                            mcsBotPlayerData.RemoveIntent(Intents.ShouldInteractionProxyAction);
                            mcsBotPlayerData.ProxyTargetId = null;
                            mcsBotPlayerData.TargetPos = null;
                            botOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
                            return;
                        }
                        mcsBotPlayerData.LabDevice = cabin;
                        mcsBotPlayerData.TargetPos = floor;
                    }
                    else
                    {
                        mcsBotPlayerData.TargetPos = interactableObjectData.GetPos();
                    }

                    botOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.Going,
                        Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                    });
                }
            }
        }

        public virtual void LootProxyActionCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (botOwner.Memory.HaveEnemy)
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Negative,
                    Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
                return;
            }
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.StopMove();

            if (mcsBotPlayerData == null)
            {
                return;
            }

            var lootData = LootDataMgr.FindLootData(ctx.TargetId);
            mcsBotPlayerData.IsLooting = false;
            mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldLootProxyAction);
            mcsBotPlayerData.MoveResetRequested = true;
            if (mcsBotPlayerData.TryReserveLoot(lootData))
            {
                mcsBotPlayerData.ProxyTargetId = lootData.Item.Id;
                mcsBotPlayerData.TargetPos = lootData.RootTransform.position;
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Going,
                    Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
            }
            else
            {
                botOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.Negative,
                    Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                });
                mcsBotPlayerData.RemoveIntent(Intents.ShouldLootProxyAction);
                mcsBotPlayerData.ProxyTargetId = null;
                mcsBotPlayerData.TargetPos = null;
            }
        }

        public virtual void HandleMcsLeadPlayerExtracted(McsLeadPlayerExtractedEvent @event)
        {
            var mcsBotPlayers = McsMgr.GetAllAliveMcsSquadMembersByMcsLeadId(@event.McsLeadPlayerId);
            foreach (var mcsBotPlayer in mcsBotPlayers)
            {
                CommandUtils.Dispatch(
                    ECommandType.GoToExfil.ToString(),
                    [mcsBotPlayer],
                    null
                );
            }
        }

        public virtual void GoToExfilCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer?.AIData?.BotOwner;
            if (botOwner == null)
            {
                return;
            }

            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData == null)
            {
                return;
            }

            mcsBotPlayerData.IsLooting = false;
            mcsBotPlayerData.SetIntent([Intents.ShouldKeepFormation], Intents.ShouldExfil);
            mcsBotPlayerData.MoveResetRequested = true;
        }

        public virtual void ClearAreaCommandAction(McsCommandContext ctx)
        {
            if (!ctx.Position.HasValue)
            {
                return;
            }

            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer?.AIData?.BotOwner;
            if (botOwner == null)
            {
                return;
            }

            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData == null)
            {
                return;
            }
            var center = ctx.Position.Value;
            var leadId = ctx.McsLeadPlayer.ProfileId;
            var mcsAILeadPlayer = mcsBotPlayerData.McsAILeadPlayer;
            if (mcsAILeadPlayer == null)
            {
                return;
            }

            List<Player> members;
            List<List<Vector3>> segments;

            if (mcsAILeadPlayer.ClearAreaCacheCenter == center
                && Time.time - mcsAILeadPlayer.ClearAreaCacheTime < 1f
                && mcsAILeadPlayer.ClearAreaCacheMembers != null
                && mcsAILeadPlayer.ClearAreaCacheSegments != null)
            {
                members = mcsAILeadPlayer.ClearAreaCacheMembers;
                segments = mcsAILeadPlayer.ClearAreaCacheSegments;
            }
            else
            {
                members = MgrAccessor.Get<McsMgr>()
                    .GetAllAliveMcsSquadMembersByMcsLeadId(leadId)
                    .Where(p => p != null).OrderBy(p => p.ProfileId).ToList();

                if (members.Count == 0)
                {
                    return;
                }

                var startFrom = members[0].Position;
                var fullRoute = CommandUtils.GenerateClearAreaWaypoints(center, 30f, startFrom);
                if (fullRoute.Count == 0)
                {
                    return;
                }

                segments = CommandUtils.SplitRoute(fullRoute, members.Count);

                mcsAILeadPlayer.ClearAreaCacheCenter = center;
                mcsAILeadPlayer.ClearAreaCacheTime = Time.time;
                mcsAILeadPlayer.ClearAreaCacheMembers = members;
                mcsAILeadPlayer.ClearAreaCacheSegments = segments;
            }

            var total = members.Count;
            var index = members.FindIndex(p => p.ProfileId == ctx.McsBotPlayer.ProfileId);
            if (total == 0 || index < 0)
            {
                return;
            }

            var seg = new List<Vector3>(segments[index]);
            if (seg.Count == 0)
            {
                return;
            }

            if (seg[seg.Count - 1].McsSqrDistance(botOwner.Position) < seg[0].McsSqrDistance(botOwner.Position))
            {
                seg.Reverse();
            }

            botOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Going,
                Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
            });
            mcsBotPlayerData.IsLooting = false;
            mcsBotPlayerData.ClearAreaPoints = seg;
            mcsBotPlayerData.ClearAreaIndex = 0;
            mcsBotPlayerData.ClearAreaLookAroundUntil = 0f;
            mcsBotPlayerData.TargetPos = seg[0];
            mcsBotPlayerData.ProxyTargetId = null;
            mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldClearArea);
            mcsBotPlayerData.MoveResetRequested = true;
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.StopMove();
        }

        public virtual void StationaryWeaponProxyActionCommandAction(McsCommandContext ctx)
        {
            var mcsBotPlayer = ctx.McsBotPlayer;
            var botOwner = mcsBotPlayer.AIData.BotOwner;
            botOwner.Mover._lastTimePosChanged = Time.time;
            botOwner.StopMove();
            var mcsBotPlayerData = botOwner.GetMcsBotPlayerData();
            if (mcsBotPlayerData != null)
            {
                mcsBotPlayerData.IsLooting = false;
                mcsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldStationaryWeaponProxyAction);
                mcsBotPlayerData.MoveResetRequested = true;
                var interactableObjectData = Singleton<GameWorld>.Instance.FindInteractableObjectData(ctx.TargetId);
                if (interactableObjectData != null)
                {
                    mcsBotPlayerData.ProxyTargetId = interactableObjectData.Id();
                    mcsBotPlayerData.TargetPos = interactableObjectData.GetPos();
                    botOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.Going,
                        Keys = botOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null
                    });
                }
            }
        }

        #endregion
    }
}
