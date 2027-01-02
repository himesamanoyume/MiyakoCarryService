

using System;
using System.Collections;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.UI.Screens;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using Il2CppInterop.Runtime.Injection;

namespace MiyakoCarryService.Client.Mgrs
{
    public class PlayerDataMgr : ItemDataMgr
    {
        public PlayerDataMgr(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        private List<McsBotPlayerData> _visibleDatas = new();
        private int _guiFontSize;

        public List<McsBotPlayerData> GetMcsBotPlayerDatas()
        {
            var result = new List<McsBotPlayerData>();
            foreach (var baseData in _datas)
            {
                if (baseData is McsBotPlayerData mcsBotPlayerData)
                {
                    result.Add(mcsBotPlayerData);
                }
            }
            return result;
        }

        private BrainMgr BrainMgr => field ??= MgrAccessor.Get<BrainMgr>();

        protected override void OnMgrStart()
        {
            base.OnMgrStart();
            MiyakoCarryServicePlugin.DebugTextSize.SettingChanged += OnDebugTextSizeChanged;
        }

        public override void OnRaidStarted()
        {
            base.OnRaidStarted();
            StartCoroutine(ReloadDataLoop(1f, LoadItemData<PlayerData>).McsSafe());
            StartCoroutine(RecordAgentInfo(1f).McsSafe());
            StartCoroutine(UpdateItemData(1f).McsSafe());
            StartCoroutine(RefreshMcsBotPlayersInterestingLoop(10f).McsSafe());
            StartCoroutine(CheckMcsLeadPlayerSeenEnemiesLoop(1f).McsSafe());
            StartCoroutine(CheckFastOpenDoorLoop(1f).McsSafe());
            _guiFontSize = MiyakoCarryServicePlugin.DebugTextSize.Value;
            _visibleDatas.Clear();
            StartCoroutine(ReloadDataVisibleLoop(1f).McsSafe());
            StartCoroutine(UpdateDataLoop().McsSafe());
            var mcsBotPlayerDatas = GetMcsBotPlayerDatas();
            foreach (var mcsBotPlayerData in mcsBotPlayerDatas)
            {
                mcsBotPlayerData.Player.AIData.BotOwner.Memory.GoalTarget.Clear();
                mcsBotPlayerData.Player.AIData.BotOwner.Memory.GoalEnemy = null;
            }
        }

        public IEnumerator RecordAgentInfo(float time)
        {
            var waitTime = new WaitForSeconds(time);
            while (true)
            {
                yield return waitTime;
                if (Gameloop.IsVaildGameWorld)
                {
                    try
                    {
                        var mcsBotPlayerDatas = GetMcsBotPlayerDatas();
                        foreach (var mcsBotPlayerData in mcsBotPlayerDatas)
                        {
                            var brain = mcsBotPlayerData.BotOwner?.Brain;
                            var baseBrain = brain?.BaseBrain;
                            if (baseBrain == null)
                            {
                                continue;
                            }

                            if (!LayerUtils.IsMcsBotPlayerInjected(mcsBotPlayerData.BotOwner))
                            {
                                BrainMgr.InjectLayers(baseBrain);
                            }

                            if (!MiyakoCarryServicePlugin.LogBuffer.EnsureCurrentRaid(Singleton<GameWorld>.Instance.GetInstanceID()))
                            {
                                continue;
                            }

                            MiyakoCarryServicePlugin.LogBuffer.AddUsedBrain(baseBrain.ShortName());
                            MiyakoCarryServicePlugin.LogBuffer.AddUsedLayer(brain.ActiveLayerName());
                            MiyakoCarryServicePlugin.LogBuffer.AddUsedReason(brain.GetActiveNodeReason());
                        }
                    }
                    catch
                    {

                    }
                }
            }
        }

        private IEnumerator RefreshMcsBotPlayersInterestingLoop(float time)
        {
            var waitTime = new WaitForSeconds(time);
            var publicTime = new WaitForSeconds(.2f);
            while (true)
            {
                yield return waitTime;
                if (Gameloop.IsVaildGameWorld)
                {
                    var mcsBotPlayerDatas = GetMcsBotPlayerDatas();
                    var closeRootItemDataDict = new Dictionary<McsBotPlayerData, List<ItemData>>();
                    foreach (var mcsBotPlayerData in mcsBotPlayerDatas)
                    {
                        if (mcsBotPlayerData.RootTransform == null || mcsBotPlayerData.Player?.HealthController?.IsAlive != true)
                        {
                            mcsBotPlayerData.IsLooting = false;
                            continue;
                        }
                        if (mcsBotPlayerData.IsTaskRunning)
                        {
                            continue;
                        }

                        if (mcsBotPlayerData.LootingTarget != null)
                        {
                            if (mcsBotPlayerData.TryGetLootPosition(out _))
                            {
                                continue;
                            }

                            mcsBotPlayerData.FinishLoot(true);
                        }

                        closeRootItemDataDict[mcsBotPlayerData] = Tools.GetRangeOwnerItemData(mcsBotPlayerData.RootTransform.position, 30f);
                    }

                    var totalRootItemCount = 0;
                    foreach (var list in closeRootItemDataDict.Values)
                    {
                        totalRootItemCount += list.Count;
                    }

                    var totalRootItemDatas = new List<ItemData>();
                    foreach (var list in closeRootItemDataDict.Values)
                    {
                        totalRootItemDatas.AddRange(list);
                    }

                    var batchSize = Mathf.Clamp(Mathf.CeilToInt(totalRootItemCount / 10f), 100, 2000);
                    var itemBatches = new List<List<ItemData>>();

                    for (int i = 0; i < totalRootItemCount; i += batchSize)
                    {
                        int endIndex = Math.Min(i + batchSize, totalRootItemCount);
                        itemBatches.Add(totalRootItemDatas.GetRange(i, endIndex - i));
                    }

                    var mcsAILeadPlayers = McsMgr.GetAllMcsAILeadPlayer();
                    foreach (var _batch in itemBatches)
                    {
                        foreach (var rootItemData in _batch)
                        {
                            foreach (var mcsAILeadPlayer in mcsAILeadPlayers)
                            {
                                rootItemData.RefreshInteresting(mcsAILeadPlayer, false);
                            }
                        }
                        yield return publicTime;
                    }

                    foreach (var keyValuePair in closeRootItemDataDict)
                    {
                        var mcsBotPlayerData = keyValuePair.Key;
                        var closeRootItemDatas = keyValuePair.Value;

                        var closeAllLootData = new List<ItemData>();
                        foreach (var closeRootItem in closeRootItemDatas)
                        {
                            if (closeRootItem.ItemsInContainer != null)
                            {
                                closeAllLootData.AddRange(closeRootItem.ItemsInContainer);
                            }
                        }

                        mcsBotPlayerData.SetLootingTarget(closeAllLootData);
                        yield return publicTime;
                    }
                }
            }
        }

        /// <summary>上面那条巡检的报错限流：上一次打印的时间、累计次数，以及两条日志之间至少间隔多久。</summary>
        private float _lastSeenEnemiesErrorLogTime = -999f;
        private int _seenEnemiesErrorCount;
        private const float SeenEnemiesErrorLogInterval = 10f;

        private IEnumerator CheckMcsLeadPlayerSeenEnemiesLoop(float time)
        {
            var waitTime = new WaitForSeconds(time);
            var publicTime = new WaitForSeconds(.2f);
            while (true)
            {
                yield return waitTime;
                if (!Gameloop.IsVaildGameWorld)
                {
                    yield return null;
                    continue;
                }

                foreach (var mcsAILeadPlayer in McsMgr.GetAllMcsAILeadPlayer())
                {
                    // ⚠️ 这个协程**每秒**跑一次：任何一次漏网的空引用都会被 Unity 每秒打一条，
                    // 表现成"疯狂刷屏"（用户 2026-10-05 明确要求"用一种更合理的方式"）。
                    // 所以这里整体兜住异常 + **日志限流**。
                    // 注意：`yield` 不能写在带 catch 的 try 里，所以循环体抽成了下面那个普通方法。
                    try
                    {
                        CheckLeadVisibleEnemies(mcsAILeadPlayer);
                    }
                    catch (Exception exception)
                    {
                        _seenEnemiesErrorCount++;
                        if (Time.time - _lastSeenEnemiesErrorLogTime >= SeenEnemiesErrorLogInterval)
                        {
                            _lastSeenEnemiesErrorLogTime = Time.time;
                            McsLogger.LogWarning($"[巡检] 老板可见敌人检查出错（累计 {_seenEnemiesErrorCount} 次，"
                                               + $"这里每 {SeenEnemiesErrorLogInterval:F0}s 最多打一条）：{exception}");
                        }
                    }

                    yield return publicTime;
                }
            }
        }

        /// <summary>
        /// `CheckMcsLeadPlayerSeenEnemiesLoop` 的**循环体**（不含 `yield`，所以能整体包在 try/catch 里）。
        /// </summary>
        private void CheckLeadVisibleEnemies(MiyakoCarryService.Client.Misc.McsAILeadPlayer mcsAILeadPlayer)
        {
            if (mcsAILeadPlayer == null)
            {
                return;
            }

            // ⚠️ **判空必须放在 `CleanupDeadEnemies()` 之前**。基准测试会注册一个 **bot 假老板**，
            // 战局收尾 / 换局时它会被销毁，而登记可能还没被清掉 —— `Player()` 返回的就是已销毁对象
            //（只有 Unity 的 == null 认得出它）。而 `CleanupDeadEnemies()` 内部会解引用
            // `McsLeadPlayer.ProfileId` 与敌人的 `HealthController`，放在判空后面才安全
            //（旧代码把判空写在它后面，这正是"只有基准会踩、还每秒刷屏"的那条 NRE）。
            var leadPlayer = mcsAILeadPlayer.Player()?.TryCast<Player>();
            if (leadPlayer == null)
            {
                return;
            }

            if (Time.time >= mcsAILeadPlayer.NextEnemyCleanupTime)
            {
                mcsAILeadPlayer.NextEnemyCleanupTime = Time.time + 3f;
                mcsAILeadPlayer.CleanupDeadEnemies();
            }

            var leadPlayerPos = leadPlayer.Position + Vector3.up * 1.6f;
            var playerDatas = GetDatas<PlayerData>();

            var leadVisibleEnemies = mcsAILeadPlayer.LeadVisibleEnemies;
            if (leadVisibleEnemies == null)
            {
                return;
            }

            leadVisibleEnemies.Clear();

            Player reportTarget = null;
            var reportSqrDistance = float.MaxValue;

            Player aimingTarget = null;
            var aimingSqrDistance = float.MaxValue;

            foreach (var playerData in playerDatas)
            {
                if (playerData == null)
                {
                    continue;
                }

                var target = playerData.Player;

                if (target == null || target.HealthController == null || !target.HealthController.IsAlive)
                {
                    continue;
                }

                if (!target.IsAI)
                {
                    continue;
                }

                if (McsMgr.IsMcsBotPlayer(target.ProfileId))
                {
                    continue;
                }

                var targetBotOwner = target.AIData?.BotOwner;
                if (targetBotOwner != null && targetBotOwner.BotState != EBotState.NonActive)
                {
                    var targetGoalEnemy = targetBotOwner.Memory?.GoalEnemy;
                    if (targetGoalEnemy?.Person != null
                        && targetGoalEnemy.Person.ProfileId == leadPlayer.ProfileId
                        && (targetGoalEnemy.IsVisible || targetGoalEnemy.CanShoot || targetBotOwner.ShootData?.Shooting == true))
                    {
                        var aimSqrDistance = target.Position.McsSqrDistance(leadPlayer.Position);
                        if (aimSqrDistance < 300f * 300f && aimSqrDistance < aimingSqrDistance)
                        {
                            aimingTarget = target;
                            aimingSqrDistance = aimSqrDistance;
                        }
                    }
                }

                if (leadPlayer.Side == EPlayerSide.Savage && target.Side == EPlayerSide.Savage
                    && (leadPlayer.BotsGroup == null || !leadPlayer.BotsGroup.IsEnemy(target)))
                {
                    continue;
                }

                var sqrDistance = target.Position.McsSqrDistance(leadPlayer.Position);
                if (sqrDistance >= 150f * 150f)
                {
                    continue;
                }

                var dirToTarget = target.Position - leadPlayer.Position;
                var angle = Vector3.Angle(leadPlayer.LookDirection, dirToTarget);
                if (angle > 45f)
                {
                    continue;
                }

                var blocked = Physics.Linecast(
                    leadPlayerPos,
                    target.Position + Vector3.up * 1.6f,
                    out var raycastHit,
                    LayersMaskController.HighPolyWithTerrainMask
                );

                if (blocked)
                {
                    continue;
                }

                leadVisibleEnemies.Add(target);

                if (sqrDistance < reportSqrDistance)
                {
                    reportTarget = target;
                    reportSqrDistance = sqrDistance;
                }
            }

            if (leadVisibleEnemies.Count > 1)
            {
                leadVisibleEnemies.Sort((a, b) => a.Position.McsSqrDistance(leadPlayer.Position).CompareTo(b.Position.McsSqrDistance(leadPlayer.Position)));
            }

            if (reportTarget != null)
            {
                mcsAILeadPlayer.CalcGoalEnemy(reportTarget);
            }

            if (aimingTarget != null)
            {
                mcsAILeadPlayer.MarkLeadAimingEnemy(aimingTarget);
                mcsAILeadPlayer.CalcGoalEnemy(aimingTarget);
            }
        }

        private IEnumerator CheckFastOpenDoorLoop(float time)
        {
            var waitTime = new WaitForSeconds(time);
            while (true)
            {
                yield return waitTime;
                if (!Gameloop.IsVaildGameWorld)
                {
                    yield return null;
                    continue;
                }

                var now = Time.time;
                var mcsBotPlayerDatas = GetMcsBotPlayerDatas();
                foreach (var mcsBotPlayerData in mcsBotPlayerDatas)
                {
                    if (mcsBotPlayerData == null)
                    {
                        continue;
                    }

                    mcsBotPlayerData.TryFinishFastOpenDoor();

                    if (mcsBotPlayerData.FastOpenDoorCooldowns.Count > 16)
                    {
                        var expiredDoorIds = new List<string>();
                        foreach (var kvp in mcsBotPlayerData.FastOpenDoorCooldowns)
                        {
                            if (kvp.Value < now)
                            {
                                expiredDoorIds.Add(kvp.Key);
                            }
                        }
                        foreach (var expiredDoorId in expiredDoorIds)
                        {
                            mcsBotPlayerData.FastOpenDoorCooldowns.Remove(expiredDoorId);
                        }
                    }
                }
            }
        }

        public override void OnRaidEnded()
        {
            foreach (var state in GetMcsBotPlayerDatas())
            {
                state.IsLooting = false;
            }

            base.OnRaidEnded();
            _visibleDatas.Clear();
        }

        public override void OnMgrDestroy()
        {
            base.OnMgrDestroy();
            MiyakoCarryServicePlugin.DebugTextSize.SettingChanged -= OnDebugTextSizeChanged;
        }

        private void OnDebugTextSizeChanged(object sender, EventArgs e)
        {
            if (Draw.GuiCommonStyle == null)
            {
                return;
            }

            Draw.GuiCommonStyle.fontSize = MiyakoCarryServicePlugin.DebugTextSize.Value;
            foreach (var mcsBotPlayerData in _visibleDatas)
            {
                mcsBotPlayerData.SyncFontSize();
            }
        }

        private IEnumerator ReloadDataVisibleLoop(float time)
        {
            var waitTime = new WaitForSeconds(time);
            while (true)
            {
                yield return waitTime;

                if (!Gameloop.IsVaildGameWorld)
                {
                    yield return null;
                    continue;
                }

                var mcsBotPlayerDatas = GetMcsBotPlayerDatas();
                var visibleDatas = new List<McsBotPlayerData>(mcsBotPlayerDatas.Count);

                foreach (var mcsBotPlayerData in mcsBotPlayerDatas)
                {
                    if (mcsBotPlayerData == null)
                    {
                        continue;
                    }

                    var player = mcsBotPlayerData.Player;
                    if (player == null)
                    {
                        mcsBotPlayerData.IsVisible = false;
                        continue;
                    }

                    if (!player.HealthController.IsAlive)
                    {
                        mcsBotPlayerData.IsVisible = false;
                        continue;
                    }

                    if (player.Transform == null)
                    {
                        mcsBotPlayerData.IsVisible = false;
                        continue;
                    }

                    mcsBotPlayerData.Distance = Mathf.RoundToInt(player.Distance);
                    var distance = mcsBotPlayerData.Distance;

                    if (distance <= 50 || mcsBotPlayerData.IsInCameraView())
                    {
                        mcsBotPlayerData.IsVisible = true;
                    }
                    else
                    {
                        mcsBotPlayerData.IsVisible = false;
                        continue;
                    }

                    if (Tools.IsInvalidCamera())
                    {
                        mcsBotPlayerData.IsVisible = false;
                        continue;
                    }

                    mcsBotPlayerData.UpdateBaseInfo();
                    visibleDatas.Add(mcsBotPlayerData);
                }

                _visibleDatas = visibleDatas;
            }
        }

        private IEnumerator UpdateDataLoop()
        {
            while (true)
            {
                yield return null;
                if (Gameloop.IsVaildGameWorld)
                {
                    foreach (var mcsBotPlayerData in _visibleDatas)
                    {
                        mcsBotPlayerData.UpdateData();
                    }
                }
            }
        }

        private void OnGUI()
        {
            Draw.EnterOnGUI();

            try
            {
                OnGUIDraw();
            }
            finally
            {
                Draw.ExitOnGUI();
            }
        }

        private void OnGUIDraw()
        {
            if (!Draw.TryCreateGuiStyle())
            {
                return;
            }

            Draw.GuiCommonStyle.fontSize = _guiFontSize;

            if (Event.current != null && Event.current.type != EventType.Repaint)
            {
                return;
            }

            if (!MiyakoCarryServicePlugin.DrawDebugInfo.Value)
            {
                return;
            }

            if (!Gameloop.IsVaildGameWorld)
            {
                return;
            }

            var screenManager = EftScreenManager.Instance;
            if (screenManager == null)
            {
                return;
            }

            var isCursorLocked = Cursor.lockState is CursorLockMode.Locked or CursorLockMode.Confined;
            if (!screenManager.CheckCurrentScreen(EEftScreenType.BattleUI) || !isCursorLocked)
            {
                return;
            }

            if (_visibleDatas.Count == 0)
            {
                return;
            }

            foreach (var mcsBotPlayerData in _visibleDatas)
            {
                if (mcsBotPlayerData == null)
                {
                    continue;
                }

                if (mcsBotPlayerData.BottomScreenPos.x == -10000 && mcsBotPlayerData.BottomScreenPos.y == -10000)
                {
                    continue;
                }

                mcsBotPlayerData.Color = Draw.Green.Rgb;
                mcsBotPlayerData.EnsureGuiStyleForDraw();

                if (mcsBotPlayerData.GUIStyle == null)
                {
                    continue;
                }

                GUI.Label(mcsBotPlayerData.Rect, mcsBotPlayerData.Info, mcsBotPlayerData.GUIStyle);
            }
        }
    }
}
