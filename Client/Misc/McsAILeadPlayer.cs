
using System;
using Il2CppInterop.Runtime.Injection;
using System.Collections.Generic;
using EFT;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Misc
{
    public class McsAILeadPlayer : AIBossPlayer
    {
        static McsAILeadPlayer()
        {
            ClassInjector.RegisterTypeInIl2Cpp<McsAILeadPlayer>();
        }

        public McsBotPlayerConfig McsBotPlayerConfig
        {
            get
            {
                if (McsMgr.McsLeadPlayerConfigs.TryGetValue(McsLeadPlayer.ProfileId, out var mcsBotPlayerConfig))
                {
                    return mcsBotPlayerConfig;
                }
                else
                {
                    mcsBotPlayerConfig = new McsBotPlayerConfig
                    {
                        McsLeadPlayerId = McsLeadPlayer.ProfileId,
                        EnableLooting = MiyakoCarryServicePlugin.EnableLooting.Value,
                        PriceThreshold = MiyakoCarryServicePlugin.PriceThreshold.Value,
                        KeywordItemText = MiyakoCarryServicePlugin.KeywordItemText.Value,
                        LootingKeywordItem = MiyakoCarryServicePlugin.LootingKeywordItem.Value,
                        BlockItemType = (int)MiyakoCarryServicePlugin.BlockItemType.Value,
                        EnableKeepFormation = MiyakoCarryServicePlugin.EnableKeepFormation.Value,
                        FormationMatrix = MiyakoCarryServicePlugin.FormationMatrix.Value,
                        FormationSpacing = MiyakoCarryServicePlugin.FormationSpacing.Value,
                        FormationSequentialFill = MiyakoCarryServicePlugin.FormationSequentialFill.Value,
                        PhrasesSilent = MiyakoCarryServicePlugin.PhrasesSilent.Value,
                        EnableSubtitles = MiyakoCarryServicePlugin.EnableSubtitles.Value,
                    };
                    McsMgr.UpdateMcsBotPlayerConfig(mcsBotPlayerConfig.McsLeadPlayerId, mcsBotPlayerConfig);
                    return mcsBotPlayerConfig;
                }
            }
        }
        public Player McsLeadPlayer;
        internal readonly Vector3 SpawnPosition;
        public GamePlayerOwner GamePlayerOwner => McsLeadPlayer.GetGamePlayerOwner();

        public McsAILeadPlayer(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        public McsAILeadPlayer(Player player) : base(ClassInjector.DerivedConstructorPointer<McsAILeadPlayer>())
        {
            ClassInjector.DerivedConstructorBody(this);
            ClassInjector.InvokeBaseConstructor<AIBossPlayer>(this, player);
            McsLeadPlayer = player;
            SpawnPosition = player.Position;
        }

        public Vector3 ClearAreaCacheCenter;
        public float ClearAreaCacheTime;
        public List<Player> ClearAreaCacheMembers;
        public List<List<Vector3>> ClearAreaCacheSegments;
        public const float LEAD_THREAT_WINDOW = 3f;
        public Player LastLeadAttackerPlayer = null;
        public float LastLeadAttackerTime = -999f;
        public const float LEAD_AIMING_WINDOW = 2f;
        public Player LastLeadAimingEnemyPlayer = null;
        public float LastLeadAimingTime = -999f;
        public List<Player> LeadVisibleEnemies = new();
        public float LastLeadShotReportTime = -999f;
        public float NextEnemyCleanupTime = -999f;
        public float LastLeadReportTime = -999f;
        private static McsMgr McsMgr => field ??= MgrAccessor.Get<McsMgr>();
        private const float SQUAD_ATTACK_COOLDOWN = 10f;
        private readonly Dictionary<string, (BotOwner BotOwner, float StartTime)> _flankEnemies = new();
        private readonly Dictionary<string, (BotOwner BotOwner, float StartTime)> _rushEnemies = new();
        // 平民会继承小队敌对标记，只认可本局与本护航队实际交火的个人。
        internal readonly HashSet<string> HostileCivilianIds = new();

        internal bool CanAttackEnemy(BotOwner botOwner, EnemyInfo goalEnemy, bool flank)
        {
            var enemyId = goalEnemy.Person.ProfileId;
            var enemies = flank ? _flankEnemies : _rushEnemies;
            if (!enemies.TryGetValue(enemyId, out var attack))
            {
                return true;
            }

            var member = attack.BotOwner;
            if (member == null || member.IsDead || member.BotState != EBotState.Active
                || member.Memory?.GoalEnemy?.Person?.ProfileId != enemyId
                || Time.time - attack.StartTime >= SQUAD_ATTACK_COOLDOWN)
            {
                enemies.Remove(enemyId);
                return true;
            }
            return !flank && member.Pointer == botOwner.Pointer;
        }

        internal void RegisterAttackEnemy(BotOwner botOwner, EnemyInfo goalEnemy, bool flank)
        {
            var enemies = flank ? _flankEnemies : _rushEnemies;
            var enemyId = goalEnemy.Person.ProfileId;
            if (enemies.TryGetValue(enemyId, out var attack) && attack.BotOwner?.Pointer == botOwner.Pointer
                && Time.time - attack.StartTime < SQUAD_ATTACK_COOLDOWN)
            {
                return;
            }
            enemies[enemyId] = (botOwner, Time.time);
        }

        public bool IsLeadThreatEnemy(IPlayer enemy)
        {
            if (enemy == null)
            {
                return false;
            }

            var time = Time.time;
            if (LastLeadAttackerPlayer != null
                && enemy.ProfileId == LastLeadAttackerPlayer.ProfileId
                && time - LastLeadAttackerTime <= LEAD_THREAT_WINDOW)
            {
                return true;
            }

            if (LastLeadAimingEnemyPlayer != null
                && enemy.ProfileId == LastLeadAimingEnemyPlayer.ProfileId
                && time - LastLeadAimingTime <= LEAD_AIMING_WINDOW)
            {
                return true;
            }

            return false;
        }

        public Player GetLeadThreatEnemy()
        {
            if (LastLeadAttackerPlayer != null
                && LastLeadAttackerPlayer.HealthController != null
                && LastLeadAttackerPlayer.HealthController.IsAlive
                && Time.time - LastLeadAttackerTime <= LEAD_THREAT_WINDOW)
            {
                return LastLeadAttackerPlayer;
            }

            if (LastLeadAimingEnemyPlayer != null
                && LastLeadAimingEnemyPlayer.HealthController != null
                && LastLeadAimingEnemyPlayer.HealthController.IsAlive
                && Time.time - LastLeadAimingTime <= LEAD_AIMING_WINDOW)
            {
                return LastLeadAimingEnemyPlayer;
            }

            return null;
        }

        public void CleanupDeadEnemies()
        {
            // `HealthController` 可能是 **null**（对象已销毁 / 尚未初始化）—— 直接 `.IsAlive` 会 NRE。
            if (LastLeadAttackerPlayer != null
                && (LastLeadAttackerPlayer.HealthController == null || !LastLeadAttackerPlayer.HealthController.IsAlive))
            {
                LastLeadAttackerPlayer = null;
            }

            if (LastLeadAimingEnemyPlayer != null
                && (LastLeadAimingEnemyPlayer.HealthController == null || !LastLeadAimingEnemyPlayer.HealthController.IsAlive))
            {
                LastLeadAimingEnemyPlayer = null;
            }

            LeadVisibleEnemies.RemoveAll(enemy => enemy == null || enemy.HealthController == null || !enemy.HealthController.IsAlive);

            // 老板本身可能已经不存在了：基准测试会注册一个 **bot 假老板**，战局收尾 / 换局时它会被销毁，
            // 而登记可能还没被清掉。下面要用 `McsLeadPlayer.ProfileId` 去查护航，销毁后取不到就 NRE。
            var leadPlayer = McsLeadPlayer;
            if (leadPlayer == null)
            {
                return;
            }

            var mcsBotPlayers = McsMgr.GetAllMcsSquadMembersByMcsLeadId(leadPlayer.ProfileId);
            foreach (var mcsBotPlayer in mcsBotPlayers)
            {
                var botOwner = mcsBotPlayer?.BotOwner;
                if (botOwner == null || botOwner.EnemiesController == null)
                {
                    continue;
                }

                var deadEnemies = new List<IPlayer>();
                foreach (var kvp in botOwner.EnemiesController.EnemyInfos)
                {
                    if (kvp.Key == null || kvp.Value?.Person == null || kvp.Value.Person.HealthController == null || !kvp.Value.Person.HealthController.IsAlive)
                    {
                        deadEnemies.Add(kvp.Key);
                    }
                }

                foreach (var deadEnemy in deadEnemies)
                {
                    if (deadEnemy == null)
                    {
                        continue;
                    }

                    _flankEnemies.Remove(deadEnemy.ProfileId);
                    _rushEnemies.Remove(deadEnemy.ProfileId);
                    if (botOwner.Memory.GoalEnemy?.Person?.Pointer == deadEnemy.Pointer)
                    {
                        botOwner.Memory.GoalEnemy = null;
                    }

                    if (botOwner.EnemiesController.EnemyInfos.ContainsKey(deadEnemy))
                    {
                        botOwner.EnemiesController.Remove(deadEnemy);
                    }
                }
            }
        }

        public void MarkLeadAttacker(Player attacker)
        {
            if (attacker == null || Tools.IsForbiddenEnemy(attacker))
            {
                return;
            }

            LastLeadAttackerPlayer = attacker;
            LastLeadAttackerTime = Time.time;
        }

        public void MarkLeadAimingEnemy(Player aimingEnemy)
        {
            if (aimingEnemy == null || Tools.IsForbiddenEnemy(aimingEnemy))
            {
                return;
            }

            if (aimingEnemy.Profile?.Info?.Settings != null && Tools.IsNeutralBot(aimingEnemy.Profile.Info.Settings.Role))
            {
                return;
            }

            LastLeadAimingEnemyPlayer = aimingEnemy;
            LastLeadAimingTime = Time.time;
        }

        public bool IsLeadAttackerThreat(IPlayer enemy)
        {
            if (enemy == null || LastLeadAttackerPlayer == null)
            {
                return false;
            }

            return enemy.ProfileId == LastLeadAttackerPlayer.ProfileId
                && Time.time - LastLeadAttackerTime <= LEAD_THREAT_WINDOW;
        }

        public bool IsPassiveNeutralTarget(Player enemy)
        {
            if (enemy?.Profile?.Info?.Settings is not { } settings || !Tools.IsNeutralBot(settings.Role))
            {
                return false;
            }

            if (settings.Role == WildSpawnType.civilian)
            {
                return !HostileCivilianIds.Contains(enemy.ProfileId);
            }

            if (McsLeadPlayer?.BotsGroup != null && McsLeadPlayer.BotsGroup.IsEnemy(enemy))
            {
                return false;
            }

            return !IsLeadAttackerThreat(enemy);
        }

        internal sealed class HeardSources
        {
            private readonly (string Id, float Until, int Priority)[] _slots = new (string, float, int)[8];
            private int _priority;
            private float _hold;

            internal bool Accept(string id, float now, float distance, bool step)
            {
                if (string.IsNullOrEmpty(id) || !(distance >= 0f) || float.IsInfinity(distance))
                {
                    return false;
                }

                var priority = step ? distance <= 4f ? 3 : 1 : distance <= 4f ? 5 : distance <= 15f ? 4 : 2;
                if (now < _hold && priority <= _priority)
                {
                    return false;
                }

                var slot = 0;
                for (var i = 0; i < _slots.Length; i++)
                {
                    var old = _slots[i];
                    if (old.Id == id)
                    {
                        if (now < old.Until && priority <= old.Priority)
                        {
                            return false;
                        }

                        slot = i;
                        break;
                    }
                    if (old.Until < _slots[slot].Until)
                    {
                        slot = i;
                    }
                }
                _slots[slot] = (id, now + 3f, priority);
                _hold = now + 0.8f;
                _priority = priority;
                return true;
            }
        }

        internal readonly HeardSources Heard = new();

        public void CalcGoalEnemy(Player seenEnemy) => CalcGoalEnemy(seenEnemy, false);

        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
        internal void CalcGoalEnemy(Player seenEnemy, bool heardOnly)
        {
            if (!heardOnly)
            {
                CleanupDeadEnemies();
            }

            if (seenEnemy?.HealthController?.IsAlive != true || McsLeadPlayer?.BotsGroup == null)
            {
                return;
            }

            if (Tools.IsForbiddenEnemy(seenEnemy))
            {
                return;
            }

            if (IsPassiveNeutralTarget(seenEnemy))
            {
                return;
            }

            var mcsBotPlayers = McsMgr.GetAllMcsSquadMembersByMcsLeadId(McsLeadPlayer.ProfileId);
            var isLeadThreatEnemy = IsLeadThreatEnemy(seenEnemy);

            foreach (var mcsBotPlayer in mcsBotPlayers)
            {
                var botOwner = mcsBotPlayer.BotOwner;

                if (botOwner?.EnemiesController == null || botOwner.BotsGroup == null || botOwner.IsDead)
                {
                    continue;
                }

                if (!botOwner.EnemiesController.EnemyInfos.TryGetValue(seenEnemy, out var enemyInfo))
                {
                    if (heardOnly)
                    {
                        continue;
                    }

                    if (!McsLeadPlayer.BotsGroup.Enemies.ContainsKey(seenEnemy) && Tools.TryMakeRoomForEnemy(McsLeadPlayer.BotsGroup))
                    {
                        McsLeadPlayer.BotsGroup.AddEnemy(seenEnemy);
                    }
                    if (!botOwner.EnemiesController.EnemyInfos.TryGetValue(seenEnemy, out enemyInfo)
                        && !TryRegisterEnemyForFollower(botOwner, seenEnemy, out enemyInfo))
                    {
                        continue;
                    }
                }

                // 共享情报只负责登记敌人，个人视野交给护航自己的感知器更新。
                if (enemyInfo == null || !enemyInfo.IsVisible || enemyInfo.IgnoreUntilAggression || heardOnly && !botOwner.BotsGroup.IsEnemy(seenEnemy))
                {
                    continue;
                }

                var current = botOwner.Memory.GoalEnemy;
                var data = botOwner.GetMcsBotPlayerData();
                if (current?.Pointer != enemyInfo.Pointer && current is { IsVisible: true, CanShoot: true }
                    && current.Person?.HealthController?.IsAlive == true
                    && (data?.LastHitShooter?.ProfileId == current.Person.ProfileId && Time.time - data.LastHitTime <= 2f
                        || !enemyInfo.CanShoot))
                {
                    continue;
                }
                if (!isLeadThreatEnemy && ShouldKeepCurrentGoalEnemy(botOwner, enemyInfo))
                {
                    continue;
                }

                botOwner.Memory.GoalEnemy = enemyInfo;
                enemyInfo.PriorityIndex = 0;
            }
        }

        internal bool TryRegisterEnemyForFollower(BotOwner botOwner, Player seenEnemy, out EnemyInfo enemyInfo)
        {
            enemyInfo = null;

            if (botOwner?.EnemiesController == null || botOwner.BotsGroup == null)
            {
                return false;
            }

            if (!Tools.TryMakeRoomForEnemy(botOwner))
            {
                return false;
            }

            if (!botOwner.BotsGroup.Enemies.TryGetValue(seenEnemy, out var groupInfo))
            {
                groupInfo = new BotGroupEnemyInfo(seenEnemy, botOwner.BotsGroup);
            }

            enemyInfo = botOwner.EnemiesController.AddNew(botOwner.BotsGroup, seenEnemy, groupInfo);
            if (enemyInfo == null)
            {
                return false;
            }

            botOwner.EnemiesController.SetInfo(seenEnemy, enemyInfo);

            // 原生 BotMemory.AddEnemy 会订阅 DiedEvent 自动回收，这里自己注册的同理补上，
            // 否则这类敌人死后永远留在敌人表里，只增不减
            seenEnemy.HealthController.add_DiedEvent(new Action<EDamageType>((damageType) =>
            {
                if (botOwner?.EnemiesController == null || botOwner.Memory == null)
                {
                    return;
                }

                if (!botOwner.EnemiesController.EnemyInfos.ContainsKey(seenEnemy))
                {
                    return;
                }

                if (botOwner.Memory.GoalEnemy?.Person?.ProfileId == seenEnemy.ProfileId)
                {
                    botOwner.Memory.GoalEnemy = null;
                }

                botOwner.EnemiesController.Remove(seenEnemy);
            }));

            return true;
        }

        private bool ShouldKeepCurrentGoalEnemy(BotOwner botOwner, EnemyInfo reportedEnemy)
        {
            var currentGoalEnemy = botOwner.Memory.GoalEnemy;
            if (currentGoalEnemy == null || currentGoalEnemy.Pointer == reportedEnemy?.Pointer)
            {
                return false;
            }

            var currentPerson = currentGoalEnemy.Person;
            if (currentPerson == null || currentPerson.HealthController == null || !currentPerson.HealthController.IsAlive)
            {
                return false;
            }

            if (!currentGoalEnemy.IsVisible || !currentGoalEnemy.CanShoot)
            {
                return false;
            }

            return reportedEnemy.Distance > currentGoalEnemy.Distance * 0.75f;
        }

        public EnemyInfo GetClosestEnemy(List<EnemyInfo> enemiesInfos)
        {
            if (enemiesInfos.Count == 0)
            {
                return null;
            }

            EnemyInfo closestEnemy = null;

            var minDistance = Mathf.Infinity;
            foreach (var enemyInfo in enemiesInfos)
            {
                var distance = Position.McsSqrDistance(enemyInfo.CurrPosition);
                if (distance < minDistance)
                {
                    closestEnemy = enemyInfo;
                    minDistance = distance;
                }
            }

            return closestEnemy;
        }
    }
}
