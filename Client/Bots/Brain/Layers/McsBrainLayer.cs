using System;
using Comfort.Common;
using EFT;
using MiyakoCarryService.Client.Bots.Brain.Logics;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Layers
{
    public class McsBrainLayer : McsBaseLayer
    {
        public McsBrainLayer(BotOwner botOwner, int priority) : base(botOwner, priority)
        {

        }

        public override Action GetNextAction()
        {
            try
            {
                var time = Time.time;
                if (McsBotPlayerData != null && (NavBridge.NeedsReplan || McsBotPlayerData.MoveResetRequested || McsBotPlayerData.HasIntent(Intents.ShouldTeleport)))
                {
                    McsBotPlayerData.MoveResetRequested = false;
                    McsBotPlayerData.RemoveIntent(Intents.ShouldTeleport);
                    NavBridge.Cancel();
                    _currentMoveTarget = null;
                    _lastTargetPos = null;
                    _followingLead = false;
                    _lastCalcCorners = null;
                    _currentMoveRetries = 0;
                    _nextJumpCheckTime = float.MaxValue;
                    _nextVaultCheckTime = 0f;
                    _nextUpdatePosTime = 0f;
                }

                var mcsLeadPlayerPos = Vector3.zero;
                var sqrDistance = 0f;
                var tooClose = false;
                var needHeal = false;
                var goalEnemy = BotOwner.Memory.GoalEnemy;

                if (goalEnemy != null && !IsValidEnemy(goalEnemy))
                {
                    BotOwner.Memory.GoalEnemy = null;
                    if (goalEnemy.Person != null && (!goalEnemy.IgnoreUntilAggression || goalEnemy.Person.HealthController?.IsAlive == false)
                        && BotOwner.EnemiesController.EnemyInfos.ContainsKey(goalEnemy.Person))
                    {
                        BotOwner.EnemiesController.Remove(goalEnemy.Person);
                    }
                    goalEnemy = null;
                    _nextRecalcGoalTime = 0f;
                }

                #region McsAvoidDangerLayer

                var grenade = BotOwner.BewareGrenade.McsShallRunAway();
                if (grenade && BotOwner.BewareGrenade.GrenadeDangerPoint?.Grenade is { } danger && danger.TryCast<StunGrenade>() == null
                    && (BotOwner.FlashGrenade.IsFlashed || BotOwner.BotTurnAwayLight.IsActive))
                {
                    return new Action(typeof(RunAwayGrenadeLogic), "Mcs:RunAwayGrenade");
                }

                if (BotOwner.FlashGrenade.IsFlashed)
                {
                    return new Action(typeof(FlashedLogic), "Mcs:Flashed");
                }

                if (BotOwner.BotTurnAwayLight.IsActive)
                {
                    return new Action(typeof(HoldPositionLogic), "Mcs:TurnAwayLight");
                }

                if (BotOwner.ArtilleryDangerPlace.ShallRunAway())
                {
                    return new Action(typeof(RunAwayArtilleryLogic), "Mcs:RunAwayArtillery");
                }

                if (grenade)
                {
                    return new Action(typeof(RunAwayGrenadeLogic), "Mcs:RunAwayGrenade");
                }

                if (BotOwner.BewareBTR.ShallRunAway())
                {
                    return new Action(typeof(RunAwayBTRLogic), "Mcs:RunAwayBTR");
                }

                if (!BotOwner.Memory.HaveEnemy && BotOwner.SmokeGrenade.IsInSmoke)
                {
                    return new Action(typeof(GoToCoverPointLogic), "Mcs:PeaceSmoke");
                }

                if (!IsApproachingThreat() && BotOwner.BewarePlantedMine.CanDeactivate())
                {
                    return new Action(typeof(DeactivateMineLogic), "Mcs:DeactivateMine");
                }

                #endregion

                if (McsBotPlayerData == null)
                {
                    return new Action(typeof(HoldPositionLogic), "Mcs:LeadPosNull");
                }

                if (McsBotPlayerData.LeadPlayer == null)
                {
                    return new Action(typeof(HoldPositionLogic), "Mcs:LeadPlayerNull");
                }

                var hasTravelTask = McsBotPlayerData.HasAnyIntent(Classification.TravelTaskIntents);
                var isEnemyPosLost = IsEnemyPosLost();
                RefreshCombatGoal(time, IsApproachingThreat());
                goalEnemy = BotOwner.Memory.GoalEnemy;
                var canShootNow = CanShootNow();
                if (canShootNow)
                {
                    _lastCanShootTime = time;
                }

                var fightActive = (goalEnemy != null && time - _lastCanShootTime <= (hasTravelTask ? 2f : 15f)) || IsApproachingThreat();

                ReportFightState(fightActive, time);

                needHeal = (BotOwner.Medecine.FirstAid.Damaged && BotOwner.Medecine.FirstAid.HaveSmth2Use) || (BotOwner.Medecine.SurgicalKit.Damaged && BotOwner.Medecine.SurgicalKit.HaveSmth2Use);
                if (!fightActive && !McsBotPlayerData.IsTaskRunning && !NavBridge.IsCrossing)
                {
                    McsBotPlayerData.ReviewWounds(true);
                    if (!McsBotPlayerData.KeepLootAfterContact())
                    {
                        _currentMoveRetries = 0;
                        _currentMoveTarget = null;
                        _nextUpdatePosTime = 0f;
                    }
                    if (McsBotPlayerData.UrgentWound)
                    {
                        needHeal = McsBotPlayerData.ReadyToTreatWound;
                    }
                }
                mcsLeadPlayerPos = BotOwner.GetMcsLeadPlayerPos(McsBotPlayerData);
                sqrDistance = BotOwner.Position.McsSqrDistance(mcsLeadPlayerPos);
                tooClose = sqrDistance <= TOO_CLOSE_FROM_LEAD_DISTANCE * TOO_CLOSE_FROM_LEAD_DISTANCE;

                #region McsProxyLayer

                ReportTaskStart(
                    ref _wasProxying,
                    !fightActive
                        && McsBotPlayerData.LeadPlayer.HealthController.IsAlive
                        && (McsBotPlayerData.HasIntent(Intents.ShouldQuestProxyAction)
                            || McsBotPlayerData.HasIntent(Intents.ShouldLootProxyAction)
                            || McsBotPlayerData.HasIntent(Intents.ShouldInteractionProxyAction)
                            || McsBotPlayerData.HasIntent(Intents.ShouldStationaryWeaponProxyAction)),
                    EPhraseTrigger.Going,
                    BotOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null);

                if (!fightActive && McsBotPlayerData.LeadPlayer.HealthController.IsAlive)
                {
                    if (McsBotPlayerData.HasIntent(Intents.ShouldLootProxyAction) && TryApproachLoot(time))
                    {
                        return new Action(typeof(GoToLootTargetLogic), "Mcs:LootCommand");
                    }
                    if (McsBotPlayerData.HasIntent(Intents.ShouldQuestProxyAction)
                        || McsBotPlayerData.HasIntent(Intents.ShouldInteractionProxyAction)
                        || McsBotPlayerData.HasIntent(Intents.ShouldStationaryWeaponProxyAction))
                    {

                        if (McsBotPlayerData.HasIntent(Intents.ShouldHoldPosition))
                        {
                            return new Action(typeof(HoldPositionLogic), "Mcs:HoldPositionForProxyAction");
                        }

                        if (McsBotPlayerData.TargetPos.HasValue)
                        {
                            if (TryRefreshCommonTarget(McsBotPlayerData.TargetPos, time) && McsBotPlayerData.TargetPos.HasValue)
                            {
                                ApplyMovePoint();
                                if (needHeal)
                                {
                                    RefreshStuckTimer();
                                    return new Action(typeof(HealLogic), "Mcs:HealWhileProxy");
                                }
                                return new Action(typeof(GoToExcuteProxyActionLogic), "Mcs:GoToExcuteProxyAction");
                            }
                        }
                    }
                }

                #endregion
                #region McsEscortLayer

                ReportTaskStart(
                    ref _wasEscorting,
                    !fightActive
                        && McsBotPlayerData.LeadPlayer.HealthController.IsAlive
                        && ((McsBotPlayerData.HasIntent(Intents.ShouldEscort) && McsBotPlayerData.TargetPos.HasValue)
                            || McsBotPlayerData.HasIntent(Intents.ShouldEscortToBtr)),
                    EPhraseTrigger.FollowMe);

                if (!fightActive && McsBotPlayerData.LeadPlayer.HealthController.IsAlive)
                {
                    if (McsBotPlayerData.HasIntent(Intents.ShouldEscortToBtr))
                    {
                        var btrController = Singleton<GameWorld>.Instance.BtrController;
                        var side = btrController.BtrView.GetBtrSide(1);
                        if (side != null)
                        {
                            var doorPos = side.GoInPoints().Item1;
                            if (_nextUpdatePosTime < time)
                            {
                                McsBotPlayerData.TargetPos = doorPos;
                                UpdateEscortMoveTarget(McsBotPlayerData.TargetPos, out float nextTime);
                                _nextUpdatePosTime = time + nextTime;
                            }

                            if (_currentMoveTarget.HasValue)
                            {
                                ApplyMovePoint();
                                if (needHeal)
                                {
                                    RefreshStuckTimer();
                                    return new Action(typeof(HealLogic), "Mcs:HealWhileEscort1");
                                }
                                return new Action(typeof(EscortToPointByWayLogic), "Mcs:EscortToBtr");
                            }
                        }
                    }

                    if ((McsBotPlayerData.HasIntent(Intents.ShouldEscort) && McsBotPlayerData.TargetPos.HasValue)
                        || (McsBotPlayerData.HasIntent(Intents.ShouldEscortToBtr) && Singleton<GameWorld>.Instance.BtrController.BtrView.GetBtrSide(1) != null))
                    {
                        if (TryRefreshEscortTarget(McsBotPlayerData.TargetPos, time))
                        {
                            ApplyMovePoint();
                            if (needHeal)
                            {
                                RefreshStuckTimer();
                                return new Action(typeof(HealLogic), "Mcs:HealWhileEscort2");
                            }
                            return new Action(typeof(EscortToPointByWayLogic), "Mcs:EscortToPoint");
                        }
                    }
                }

                #endregion
                #region StationaryWeapon

                if (McsBotPlayerData.HasIntent(Intents.ShouldUseStationaryWeapon))
                {
                    var stationary = BotOwner.WeaponManager.Stationary;
                    if (_cachedProxyTargetId == null || _cachedStationaryWeaponData == null || McsBotPlayerData.ProxyTargetId != _cachedProxyTargetId)
                    {
                        _cachedProxyTargetId = McsBotPlayerData.ProxyTargetId;
                        _cachedStationaryWeaponData = Singleton<GameWorld>.Instance.FindInteractableObjectData(McsBotPlayerData.ProxyTargetId) as StationaryWeaponData;
                    }

                    var stationaryWeapon = _cachedStationaryWeaponData?.StationaryWeapon;
                    var stationaryWeaponLink = _cachedStationaryWeaponData?.StationaryWeaponLink;

                    if (_cachedProxyTargetId != null && stationaryWeapon != null && stationaryWeaponLink != null)
                    {
                        var operatorPos = stationaryWeapon.OperatorPosition;
                        var sqrToOperator = BotOwner.Position.McsSqrDistance(operatorPos);

                        if (needHeal && isEnemyPosLost)
                        {
                            if (stationary.CurLink != null && stationary.Taken)
                            {
                                stationary.DropCurWeapon(false, true);
                            }
                            RefreshStuckTimer();
                            return new Action(typeof(StationaryHealLogic), "Mcs:StationaryHealing");
                        }

                        if (stationary.CurLink == null)
                        {
                            stationary.SetTargetStationary(stationaryWeaponLink);
                        }

                        TryRefreshCommonTarget(operatorPos, time);

                        if (sqrToOperator >= 1.5f && _currentMoveTarget.HasValue)
                        {
                            if (sqrToOperator < _lastSqrToOperator - 0.5f)
                            {
                                _goToStationaryStuckTime = time;
                                _lastSqrToOperator = sqrToOperator;
                            }
                            else if (_goToStationaryStuckTime <= 0f || _goToStationaryStuckTime > time)
                            {
                                _goToStationaryStuckTime = time;
                                _lastSqrToOperator = sqrToOperator;
                            }

                            if (sqrToOperator < 9f && time - _goToStationaryStuckTime > 8f)
                            {
                                BotOwner.StopMove();
                                BotOwner.Mover.AllowTeleport();
                                BotOwner.GetPlayer.Teleport(operatorPos, true);
                                BotOwner.Mover._lastGoodCastPoint = BotOwner.Mover._prevSuccessLinkedFrom = BotOwner.Mover._prevLinkPos = BotOwner.Mover.PositionOnWayInner = operatorPos;
                                BotOwner.Mover._lastGoodCastPointTime = time;
                                BotOwner.Mover._prevPosLinkedTime = 0f;
                                var deltaMove = operatorPos - BotOwner.Mover._prevSuccessLinkedFrom;
                                BotOwner.Mover.SetPlayerToNavMesh(operatorPos, deltaMove, out var _);
                                BotOwner.Mover.RecalcWay();
                                BotOwner.Mover.Pause = true;

                                _goToStationaryStuckTime = time;
                                _lastSqrToOperator = float.MaxValue;
                                RefreshStuckTimer();

                                if (stationary.CurLink == null)
                                {
                                    stationary.SetTargetStationary(stationaryWeaponLink);
                                }
                                return new Action(typeof(GoToPointLogic), "Mcs:GoToStationaryPos1");
                            }

                            ApplyMovePoint();
                            return new Action(typeof(GoToPointLogic), "Mcs:GoToStationaryPos2");
                        }
                        else
                        {
                            _goToStationaryStuckTime = -999f;
                            _lastSqrToOperator = float.MaxValue;
                        }

                        var isEnemyAtSector = stationary.IsEnemyAtSector(stationary.CurLink);

                        if (stationaryWeaponLink.HaveAmmo() && (goalEnemy == null || (isEnemyAtSector && stationary.GetCurrentDecision().HasValue && stationary.GetCurrentDecision().Value == BotLogicDecision.shootFromStationary && goalEnemy.CanShoot && IsTargetPitchReachable(stationaryWeapon, goalEnemy.CurrPosition))))
                        {
                            BotOwner.ShootData.EndShoot();
                            return new Action(typeof(ShootFromStationaryLogic), "Mcs:UseStationaryWeapon");
                        }

                        if (goalEnemy == null)
                        {
                            ScanSector(stationaryWeaponLink);
                        }
                    }
                }
                else
                {
                    _goToStationaryStuckTime = -999f;
                    _lastSqrToOperator = float.MaxValue;
                }

                if (McsBotPlayerData.HasIntent(Intents.ShouldUseStationaryWeapon) && goalEnemy == null)
                {
                    return new Action(typeof(HoldPositionLogic), "Mcs:ScanSector");
                }

                #endregion
                #region McsFightLayer

                if (fightActive)
                {
                    if (goalEnemy == null)
                    {
                        return new Action(typeof(HoldPositionLogic), "Mcs:FightNoEnemy");
                    }

                    if (!goalEnemy.IsVisible && !goalEnemy.HaveSeenPersonal && IsShotByEnemyRecently(goalEnemy, time))
                    {
                        // Turn toward the impact source without chasing an unseen player's live position.
                        return new Action(typeof(HoldPositionLogic), "Mcs:ReactToHit");
                    }
                    if (goalEnemy.IsVisible || goalEnemy.HaveSeenPersonal)
                    {
                        ReportFirstContact(goalEnemy, time);
                    }

                    var haveBullets = BotOwner.WeaponManager.HaveBullets;
                    var enemyPosition = goalEnemy.IsVisible ? goalEnemy.CurrPosition : goalEnemy.PersonalLastPos;

                    TrackCoverEnter(time);

                    if (_coverEnterTime > 0f
                        && time - _coverEnterTime > SHIFT_COVER_MIN_TIME
                        && time - GetEnemyLastSeenTime() > 30f
                        && !McsBotPlayerData.HasAnyIntent(Intents.ShouldHoldPosition, Intents.ShouldFollowMe, Intents.ShouldKeepFormation))
                    {
                        if (TryGetCombatCoverTarget(mcsLeadPlayerPos, out var shiftCoverPos))
                        {
                            UpdateCommonMoveTarget(shiftCoverPos, out var shiftNextTime);
                            if (_currentMoveTarget.HasValue)
                            {
                                _coverEnterTime = 0f;
                                ApplyMovePoint();
                                return new Action(typeof(GoToPointLogic), "Mcs:ShiftCover");
                            }
                        }
                        else
                        {
                            _coverEnterTime = time - SHIFT_COVER_MIN_TIME + 5f;
                        }
                    }

                    if (haveBullets && !Tools.IsReloading(BotOwner)
                        && (canShootNow || (CanSuppressEnemy(goalEnemy, time) && time - goalEnemy.PersonalLastSeenTime <= 5f))
                        && IsShootFromCoverConditionAllFine())
                    {
                        return new Action(typeof(CoverPeakLogic), "Mcs:CoverPeak");
                    }

                    if ((goalEnemy.IsVisible || goalEnemy.HaveSeenPersonal) && BotOwner.NearDoorData.RecentlyClosedDoorCheckTime + 0.3f < time
                        && BotOwner.BotsGroup.EnemyLastSeenTimeReal + 7f >= time && GetCrossPoint(goalEnemy))
                    {
                        BotOwner.Memory.Spotted(false, new Il2CppSystem.Nullable<Vector3>(), new Il2CppSystem.Nullable<float>());
                    }

                    if (!CheckFirearmsAnimatorState())
                    {
                        BotOwner.TryResetHandsState();
                    }

                    if (ShouldUseMeleeAttack())
                    {
                        return new Action(typeof(MeleeAttackLogic), "Mcs:MeleeAttack");
                    }

                    if (!IsWeaponBusy() && (!haveBullets || (!goalEnemy.CanShoot && BotOwner.McsGetCurrentMagAmmoRatio() <= 0.3f)))
                    {
                        Tools.McsTryReload(BotOwner);
                    }

                    if (!IsWeaponBusy() && BotOwner.WeaponManager.UnderbarrelLauncherController.NeedToReload())
                    {
                        BotOwner.WeaponManager.UnderbarrelLauncherController.TryReload();
                    }

                    McsBotPlayerData.UpdateSuppressionDecay();

                    UpdateCoverToShoot();

                    if (!goalEnemy.IsVisible && goalEnemy.HaveSeenPersonal && BotOwner.SmokeGrenade.ShallShoot() && BotOwner.Position.McsSqrDistance(enemyPosition) <= 40f * 40f)
                    {
                        return new Action(typeof(ShootToSmokeLogic), "Mcs:SmokeGrenad");
                    }
                    else
                    {
                        var botToEnemySqrDist = BotOwner.Position.McsSqrDistance(enemyPosition);
                        var enemyToLeadSqrDist = mcsLeadPlayerPos.McsSqrDistance(enemyPosition);

                        var closestFriend = BotOwner.Covers.GetClosestFriend(out var sqrDist)?.TryCast<BotOwner>();
                        var safeFire = canShootNow && (sqrDist >= 1f || closestFriend == null || closestFriend.Id > BotOwner.Id);
                        var canMove = !hasTravelTask && !McsBotPlayerData.HasAnyIntent(Intents.ShouldHoldPosition,
                            Intents.ShouldFollowMe, Intents.ShouldKeepFormation, Intents.ShouldUseStationaryWeapon);
                        if (haveBullets && goalEnemy.IsVisible && canMove && closestFriend != null && sqrDist < 1.7f * 1.7f
                            && (!safeFire || sqrDist < 0.5f * 0.5f) && TryMoveOutFriend(closestFriend, goalEnemy, time))
                        {
                            return new Action(typeof(GoToPointLogic), "Mcs:MoveOutFriend");
                        }

                        if (canMove && TryTurnCover(goalEnemy, mcsLeadPlayerPos, time))
                        {
                            return new Action(typeof(GoToPointLogic), "Mcs:TurnCover");
                        }

                        if (haveBullets && safeFire && canMove && botToEnemySqrDist <= 15f * 15f)
                        {
                            return new Action(typeof(DogFightLogic), "Mcs:DogFight");
                        }

                        if (haveBullets && (safeFire || !goalEnemy.IsVisible))
                        {
                            if (goalEnemy.IsVisible)
                            {
                                UpdateHoldGroundTimer(goalEnemy, time);

                                if (botToEnemySqrDist <= (20f * 20f)
                                    && !McsBotPlayerData.IsHeavySuppressed
                                    && !McsBotPlayerData.HasAnyIntent(Intents.ShouldHoldPosition, Intents.ShouldFollowMe, Intents.ShouldKeepFormation)
                                    && !BotOwner.GoToSomePointData.IsCome())
                                {
                                    return new Action(typeof(AttackMovingLogic), "Mcs:AttackMovingClose");
                                }

                                var holdGroundExpired = IsEnemyLookingAtMe(goalEnemy) && time - _holdGroundStartTime >= _holdGroundDuration;
                                var heavySuppressed = McsBotPlayerData.IsHeavySuppressed;

                                if ((holdGroundExpired || heavySuppressed)
                                    && !McsBotPlayerData.HasAnyIntent(Intents.ShouldHoldPosition, Intents.ShouldFollowMe, Intents.ShouldKeepFormation)
                                    && TryGetCombatCoverTarget(mcsLeadPlayerPos, out var coverPos))
                                {
                                    UpdateCommonMoveTarget(coverPos, out var coverNextTime);
                                    if (_currentMoveTarget.HasValue)
                                    {
                                        ApplyMovePoint();
                                        return new Action(typeof(GoToPointLogic), heavySuppressed ? "Mcs:SuppressedSeekCover" : "Mcs:SeekCover");
                                    }
                                }

                                if (!BotOwner.GoToSomePointData.IsCome() && !McsBotPlayerData.HasAnyIntent(Intents.ShouldHoldPosition, Intents.ShouldFollowMe, Intents.ShouldKeepFormation))
                                {
                                    return new Action(typeof(AttackMovingLogic), "Mcs:AttackMoving");
                                }
                                else
                                {
                                    return new Action(typeof(StandAndShootLogic), "Mcs:StandAndShoot");
                                }
                            }
                            else
                            {
                                _holdGroundEnemyId = null;

                                var canRush = canMove && ShallRushEnemy(enemyToLeadSqrDist, goalEnemy, hasTravelTask, botToEnemySqrDist);
                                if (!hasTravelTask && time - _lastSuppressTime > SUPPRESS_COOLDOWN && CanSuppressEnemy(goalEnemy, time)
                                    && (!canRush || botToEnemySqrDist > RUSH_NEAR_ENEMY_SQUARE_DIST))
                                {
                                    _lastSuppressTime = time;
                                    return new Action(typeof(SuppressFireLogic), "Mcs:SuppressFire");
                                }

                                if (canRush && botToEnemySqrDist <= RUSH_NEAR_ENEMY_SQUARE_DIST)
                                {
                                    McsBotPlayerData.McsAILeadPlayer?.RegisterAttackEnemy(BotOwner, goalEnemy, false);
                                    return new Action(typeof(RunToEnemyLogic), "Mcs:RushEnemyNear");
                                }

                                if (canRush)
                                {
                                    McsBotPlayerData.McsAILeadPlayer?.RegisterAttackEnemy(BotOwner, goalEnemy, false);
                                    return new Action(typeof(RunToEnemyLogic), "Mcs:RushEnemy1");
                                }

                                if (McsBotPlayerData.HasIntent(Intents.ShouldGoToPoint))
                                {
                                    if (TryRefreshCommonTarget(McsBotPlayerData.TargetPos, time))
                                    {
                                        ApplyMovePoint();
                                        return new Action(typeof(GoToPointLogic), "Mcs:GoToPointCommand1");
                                    }
                                    else
                                    {
                                        return new Action(typeof(HoldPositionLogic), "Mcs:GoToLootTargetPosNotFound1");
                                    }
                                }

                                if (McsBotPlayerData.HasIntent(Intents.ShouldHoldPosition))
                                {
                                    if (needHeal && isEnemyPosLost)
                                    {
                                        RefreshStuckTimer();
                                        return new Action(typeof(HealLogic), "Mcs:FightHealing1");
                                    }
                                    return new Action(typeof(HoldPositionLogic), "Mcs:HoldPositionCommand1");
                                }

                                TryRefreshLeadTarget(mcsLeadPlayerPos, time);

                                if (needHeal && isEnemyPosLost)
                                {
                                    RefreshStuckTimer();
                                    ApplyMovePoint();
                                    return new Action(typeof(HealLogic), "Mcs:FightHealing2");
                                }

                                if (sqrDistance >= TOO_FAR_FROM_LEAD_DISTANCE * 1 || tooClose)
                                {
                                    if (_currentMoveTarget.HasValue)
                                    {
                                        ApplyMovePoint();
                                        return new Action(typeof(GoToPointLogic), tooClose ? "Mcs:TooClose1" : "Mcs:TooFar1");
                                    }
                                }
                                else
                                {
                                    if (_nextPatrolTime + 4f < time)
                                    {
                                        _nextPatrolTime = time + 4f;
                                        if (_currentMoveTarget.HasValue)
                                        {
                                            ApplyMovePoint();
                                            return new Action(typeof(GoToPointLogic), "Mcs:Partoling1");
                                        }
                                    }
                                    else
                                    {
                                        if (needHeal && isEnemyPosLost)
                                        {
                                            RefreshStuckTimer();
                                            return new Action(typeof(HealLogic), "Mcs:FightHealing3");
                                        }
                                    }
                                }
                            }
                        }
                        else if (goalEnemy.IsVisible && haveBullets && !McsBotPlayerData.HasIntent(Intents.ShouldUseStationaryWeapon))
                        {
                            if (closestFriend != null && sqrDist < 0.5f * 0.5f)
                            {
                                return new Action(typeof(HoldPositionLogic), "Mcs:MonitorBlockedLine");
                            }

                            if (canMove && !canShootNow && TryFlankEnemy(mcsLeadPlayerPos, goalEnemy, time))
                            {
                                return new Action(typeof(GoToPointLogic), "Mcs:FlankForClearShot");
                            }

                            if (canMove && !canShootNow && !McsBotPlayerData.IsHeavySuppressed
                                && goalEnemy.Person.AIData?.BotOwner is BotOwner enemyBot
                                && (Tools.IsReloading(enemyBot) || enemyBot.Medecine?.Using == true)
                                && ShallRushEnemy(enemyToLeadSqrDist, goalEnemy, hasTravelTask, botToEnemySqrDist))
                            {
                                McsBotPlayerData.McsAILeadPlayer?.RegisterAttackEnemy(BotOwner, goalEnemy, false);
                                TryRushJump(goalEnemy, time);
                                return new Action(typeof(RunToEnemyLogic), "Mcs:RushEnemy2");
                            }

                            _blockedFireStartTime = time;
                            return new Action(typeof(BlindFireBlockedLogic), "Mcs:BlindFireBlockedLine");
                        }
                        else
                        {
                            if (!haveBullets && TryGetCombatCoverTarget(mcsLeadPlayerPos, out var reloadCoverPos))
                            {
                                UpdateCommonMoveTarget(reloadCoverPos, out var reloadNextTime);
                                if (_currentMoveTarget.HasValue)
                                {
                                    ApplyMovePoint();
                                    return new Action(typeof(GoToPointLogic), "Mcs:ReloadInCover");
                                }
                            }

                            if (McsBotPlayerData.HasIntent(Intents.ShouldGoToPoint))
                            {
                                if (TryRefreshCommonTarget(McsBotPlayerData.TargetPos, time))
                                {
                                    ApplyMovePoint();
                                    return new Action(typeof(GoToPointLogic), "Mcs:GoToPointCommand2");
                                }
                                else
                                {
                                    return new Action(typeof(HoldPositionLogic), "Mcs:GoToLootTargetPosNotFound2");
                                }
                            }

                            if (McsBotPlayerData.HasIntent(Intents.ShouldHoldPosition))
                            {
                                if (needHeal && isEnemyPosLost)
                                {
                                    RefreshStuckTimer();
                                    return new Action(typeof(HealLogic), "Mcs:FightHealing4");
                                }
                                return new Action(typeof(HoldPositionLogic), "Mcs:HoldPositionCommand2");
                            }

                            TryRefreshLeadTarget(mcsLeadPlayerPos, time);

                            if (needHeal && isEnemyPosLost)
                            {
                                RefreshStuckTimer();
                                ApplyMovePoint();
                                return new Action(typeof(HealLogic), "Mcs:FightHealing5");
                            }

                            if (sqrDistance >= TOO_FAR_FROM_LEAD_DISTANCE * 1 || tooClose)
                            {
                                if (_currentMoveTarget.HasValue)
                                {
                                    ApplyMovePoint();
                                    return new Action(typeof(GoToPointLogic), tooClose ? "Mcs:TooClose2" : "Mcs:TooFar2");
                                }
                            }
                            else
                            {
                                if (_nextPatrolTime + 4f < time)
                                {
                                    _nextPatrolTime = time + 4f;
                                    if (_currentMoveTarget.HasValue)
                                    {
                                        ApplyMovePoint();
                                        return new Action(typeof(GoToPointLogic), "Mcs:Partoling2");
                                    }
                                }
                                else
                                {
                                    if (needHeal && isEnemyPosLost)
                                    {
                                        RefreshStuckTimer();
                                        return new Action(typeof(HealLogic), "Mcs:FightHealing6");
                                    }
                                }
                            }
                        }
                    }
                }

                #endregion
                #region McsExfiltrationLayer

                if (McsBotPlayerData.LeadPlayer == null || !McsBotPlayerData.LeadPlayer.HealthController.IsAlive || McsBotPlayerData.HasIntent(Intents.ShouldExfil))
                {
                    if (BotOwner.PatrollingData.ExfiltrationData.HaveActions())
                    {
                        return new Action(typeof(GoToExfiltrationPointLogic), "Mcs:GotoExit");
                    }
                }

                #endregion
                #region McsClearAreaLayer

                ReportTaskStart(
                    ref _wasClearingArea,
                    McsBotPlayerData.HasIntent(Intents.ShouldClearArea)
                        && McsBotPlayerData.ClearAreaPoints != null
                        && McsBotPlayerData.ClearAreaPoints.Count > 0,
                    EPhraseTrigger.Going,
                    BotOwner.Memory.HaveEnemy ? [Locales.ONFIGHT] : null);

                if (McsBotPlayerData.HasIntent(Intents.ShouldClearArea) && McsBotPlayerData.ClearAreaPoints != null && McsBotPlayerData.ClearAreaPoints.Count > 0)
                {
                    if (McsBotPlayerData.ClearAreaIndex >= McsBotPlayerData.ClearAreaPoints.Count)
                    {
                        FinishClearArea();
                        return new Action(typeof(HoldPositionLogic), "Mcs:ClearAreaDone1");
                    }

                    var targetPos = McsBotPlayerData.ClearAreaPoints[McsBotPlayerData.ClearAreaIndex];
                    McsBotPlayerData.TargetPos = targetPos;

                    var arrived = Navigation.NavBridge.Arrived(BotOwner.Position, targetPos, ARRIVE_DIST);
                    var stuck = BotOwner.Mover._lastTimePosChanged + 8f < time;

                    if (arrived || stuck)
                    {
                        if (arrived && LOOK_AROUND_TIME > 0f)
                        {
                            if (McsBotPlayerData.ClearAreaLookAroundUntil <= 0f && MyExtensions.IsTrue100(30f))
                            {
                                _isTurnRight = MyExtensions.RandomSing();
                                McsBotPlayerData.ClearAreaLookAroundUntil = time + LOOK_AROUND_TIME;
                                BotOwner.StopMove();
                            }

                            if (time < McsBotPlayerData.ClearAreaLookAroundUntil)
                            {
                                var yaw = time * 90f % 360f * _isTurnRight;
                                var dir = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                                BotOwner.Steering.LookToDirection(dir, 120f);
                                return new Action(typeof(HoldPositionLogic), "Mcs:ClearAreaLookAround");
                            }
                        }

                        McsBotPlayerData.ClearAreaLookAroundUntil = 0f;
                        McsBotPlayerData.ClearAreaIndex++;
                        BotOwner.Mover._lastTimePosChanged = time;

                        if (McsBotPlayerData.ClearAreaIndex >= McsBotPlayerData.ClearAreaPoints.Count)
                        {
                            FinishClearArea();
                            return new Action(typeof(HoldPositionLogic), "Mcs:ClearAreaDone2");
                        }

                        targetPos = McsBotPlayerData.ClearAreaPoints[McsBotPlayerData.ClearAreaIndex];
                        McsBotPlayerData.TargetPos = targetPos;
                    }

                    if (TryRefreshCommonTarget(McsBotPlayerData.TargetPos, time))
                    {
                        ApplyMovePoint();
                        return new Action(typeof(GoToPointLogic), "Mcs:ClearAreaGoToPoint");
                    }
                }

                #endregion
                #region McsCommonLayer

                if (McsBotPlayerData.HasIntent(Intents.ShouldDropTargetLoot) && BotOwner.ExternalItemsController.HaveItemsToDrop())
                {
                    if (TryRefreshLeadTarget(mcsLeadPlayerPos, time))
                    {
                        ApplyMovePoint();
                        return new Action(typeof(DropTargetLootLogic), "Mcs:DropTargetLootCommand");
                    }
                }

                if (McsBotPlayerData.HasIntent(Intents.ShouldGoToPoint))
                {
                    if (TryRefreshCommonTarget(McsBotPlayerData.TargetPos, time))
                    {
                        ApplyMovePoint();
                        return new Action(typeof(GoToPointLogic), "Mcs:GoToPointCommand3");
                    }
                }

                if (McsBotPlayerData.HasIntent(Intents.ShouldHoldPosition))
                {
                    if (needHeal)
                    {
                        RefreshStuckTimer();
                        return new Action(typeof(HealLogic), "Mcs:CommonHealing1");
                    }

                    return new Action(typeof(HoldPositionLogic), "Mcs:HoldPositionCommand3");
                }

                if (!McsBotPlayerData.UrgentWound && BotOwner.Medecine.Stimulators.HaveSmt && Time.time > _nextStimCheckTime)
                {
                    _nextStimCheckTime = Time.time + 30f;
                    return new Action(typeof(HealStimulatorsLogic), "Mcs:UseStim");
                }

                if (!CheckFirearmsAnimatorState())
                {
                    BotOwner.TryResetHandsState();
                }

                CheckWeaponSwitch();

                if (!IsWeaponBusy())
                {
                    var haveBullets = BotOwner.WeaponManager.HaveBullets;
                    if (!haveBullets || BotOwner.McsGetCurrentMagAmmoRatio() <= 0.3f)
                    {
                        Tools.McsTryReload(BotOwner);
                    }
                }

                if (needHeal)
                {
                    TryRefreshLeadTarget(mcsLeadPlayerPos, time);
                    RefreshStuckTimer();
                    ApplyMovePoint();
                    return new Action(typeof(HealLogic), "Mcs:CommonHealing2");
                }
                else if (TryGetBtrFollowAction(time, out var btrAction))
                {
                    return btrAction;
                }
                else if (!fightActive && !McsBotPlayerData.HasAnyIntent(Classification.TravelTaskIntents) && _nextLootingCheckTime < time && McsBotPlayerData.LootingTarget != null && McsBotPlayerData.McsAILeadPlayer != null && !McsBotPlayerData.HasIntent(Intents.ShouldFollowMe))
                {
                    var enableLooting = McsBotPlayerData.McsAILeadPlayer.McsBotPlayerConfig.EnableLooting;
                    var hasEmergencyLootNeed = McsBotPlayerData.HasEmergencyLootNeed();

                    if (!enableLooting && !hasEmergencyLootNeed)
                    {
                        McsBotPlayerData.IsLooting = false;
                    }
                    else if (TryApproachLoot(time))
                    {
                        return new Action(typeof(GoToLootTargetLogic), "Mcs:GoToLootTarget");
                    }
                }

                if (!fightActive && McsBotPlayerData.UrgentWound && !hasTravelTask && !McsBotPlayerData.IsTaskRunning
                    && McsBotPlayerData.LootingTarget == null && !McsBotPlayerData.HasAnyIntent(Intents.ShouldClearArea, Intents.ShouldExfil, Intents.ShouldFollowMe))
                {
                    if (sqrDistance <= 36f && !BotOwner.Memory.IsInCover && TryGetCombatCoverTarget(mcsLeadPlayerPos, out var shelter)
                        && (shelter - mcsLeadPlayerPos).sqrMagnitude <= 36f && TryRefreshCommonTarget(shelter, time))
                    {
                        ApplyMovePoint();
                        return new Action(typeof(GoToPointLogic), "Mcs:WoundedCover");
                    }
                    if (sqrDistance <= 16f && !tooClose)
                    {
                        return new Action(typeof(HoldPositionLogic), "Mcs:WoundedHold");
                    }
                }
                TryRefreshLeadTarget(mcsLeadPlayerPos, time);

                if (NavBridge.IsCrossing || sqrDistance >= TOO_FAR_FROM_LEAD_DISTANCE * 1 || tooClose)
                {
                    if (_currentMoveTarget.HasValue)
                    {
                        ApplyMovePoint();
                        return new Action(typeof(GoToPointLogic), tooClose ? "Mcs:TooClose3" : "Mcs:TooFar3");
                    }
                }
                else
                {
                    if (_nextPatrolTime < time)
                    {
                        _nextPatrolTime = time + 8f;
                        if (_currentMoveTarget.HasValue)
                        {
                            ApplyMovePoint();
                            return new Action(typeof(GoToPointLogic), "Mcs:Partoling3");
                        }
                    }
                }

                #endregion

                return new Action(typeof(HoldPositionLogic), "Mcs:Default");
            }
            catch (Exception e)
            {
                McsLogger.LogError(e);
                return new Action(typeof(HoldPositionLogic), "Mcs:Exception");
            }
        }

        public override bool IsActive()
        {
            if (!IsMcsBotPlayer)
            {
                return false;
            }

#if DEBUG
            if (!MiyakoCarryServicePlugin.EnableMcsLayer.Value)
            {
                return false;
            }
#endif

            var mcsBotPlayerData = BotOwner.GetMcsBotPlayerData();

            if (mcsBotPlayerData != null && mcsBotPlayerData.HasIntent(Intents.ShouldUseStationaryWeapon))
            {
                return true;
            }

            if (BotOwner.Memory.HaveEnemy)
            {
                var goalEnemy = BotOwner.Memory.GoalEnemy;
                var enemyExist = goalEnemy != null && goalEnemy.Person != null;
                if (BotOwner.Profile.Info.Settings.Role is WildSpawnType.bossZryachiy or WildSpawnType.followerZryachiy)
                {
                    if (enemyExist)
                    {
                        var bossLogic = BotOwner.Boss == null ? null : BotOwner.Boss.BossLogic;
                        var bossZryachiy = bossLogic == null ? null : bossLogic.TryCast<BossZryachiy>();
                        if (bossZryachiy != null)
                        {
                            bossZryachiy.AddEnemy(goalEnemy.Person);
                        }
                    }
                }
            }
            return true;
        }
    }
}
