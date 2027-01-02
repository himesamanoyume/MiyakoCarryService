using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Comfort.Common;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using EFT.HealthSystem;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.Vaulting;
using EFT.Vehicle;
using MiyakoCarryService.Client.Bots.Brain.Logics;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Extensions.ToIl2Cpp;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Bots.Brain.Layers
{
    public abstract class McsBaseLayer : CustomLayer
    {
        public McsBaseLayer(BotOwner botOwner, int priority) : base(botOwner, priority)
        {
            InitActionMap();
        }

        protected bool? _isMcsBotPlayer = null;
        public bool IsMcsBotPlayer => _isMcsBotPlayer ??= BotOwner.IsMcsBotPlayer;
        protected ConcurrentDictionary<Type, Func<bool>> _endActionMap;
        protected bool _haveCoverToShoot = false;
        protected float _nextHoldPositionTime = 0f;
        protected float _goToCoverTime = 0f;
        protected CustomNavigationPoint _currentNavigationPoint = null;
        protected float _nextPatrolTime = 0f;
        protected float _nextShootTime = 0f;
        protected float _nextWeaponSwitchTime = 0f;
        protected float _nextMeleeCheckTime = 0f;
        protected float _nextLootingCheckTime = 0f;
        protected float _nextVaultCheckTime = 0f;
        protected float _nextJumpCheckTime = float.MaxValue;
        protected float _nextUpdatePosTime = 0f;
        protected float _nextStimCheckTime = 0f;
        protected float _nextDeactivateCheckTime = 0f;
        protected float _nextFastOpenDoorCheckTime = 0f;
        protected Vector3? _currentMoveTarget = null;
        protected readonly NavBridge NavBridge = new NavBridge();
        protected Vector3? _lastTargetPos = Vector3.zero;
        protected Vector3[] _lastCalcCorners = null;
        protected bool _followingLead;
        protected int _currentMoveRetries = 0;
        protected int _currentDeactivateRetries = 0;
        protected float _nextAnimatorFixTime = 0f;
        protected string _cachedProxyTargetId;
        protected StationaryWeaponData _cachedStationaryWeaponData;
        protected float _scanPhase = 0f;
        protected float _nextRecalcGoalTime = 0f;
        private float _evaluatedHitTime = -999f;
        private float _nextBlockedGoalCheck;
        private EnemyInfo _decisionEnemy;
        private float _nextTurnCover;
        private float _lastLargeTurn = -999f;
        private float _lastAlternative = -999f;
        protected float _goToStationaryStuckTime = -999f;
        protected float _lastSqrToOperator = float.MaxValue;
        protected float _lastCanShootTime = -999f;
        protected int _isTurnRight = 1;
        protected string _holdGroundEnemyId = null;
        protected float _holdGroundStartTime = 0f;
        protected float _holdGroundDuration = 0f;
        protected float _lastSuppressTime = -999f;
        protected float _blockedFireStartTime;
        private float _combatMoveEndTime;
        private float _nextMoveOutTime;
        private float _nextFlankCheckTime;
        protected float _coverEnterTime = 0f;
        protected string _lastAcceptedGoalEnemyId = null;
        protected float _lastAcceptedGoalSetTime = -999f;
        protected float _nextRushJumpTime = 0f;
        protected bool _wasProxying = false;
        protected bool _wasEscorting = false;
        protected bool _wasClearingArea = false;
        private string _lastReportedContactEnemyId = null;
        private float _lastContactReportTime = -999f;
        private bool _wasFightActive = false;
        protected const float ARRIVE_DIST = 2.5f;
        protected const float LOOK_AROUND_TIME = 2f;
        protected const float LEAD_POSITION_CHANGE_THRESHOLD = 2f;
        protected const float TOO_FAR_FROM_LEAD_DISTANCE = 20f;
        protected const float TOO_CLOSE_FROM_LEAD_DISTANCE = 2f;
        protected const float VAULT_PROBE_BACKOFF = 0.75f;
        protected const float ENTER_COMMON_LOOTING_COODDOWN = 10f;
        protected const float NAV_CROSSING_RETRY_COOLDOWN = 3f;
        protected const float NAV_CROSSING_MIN_LIFETIME = 2f;
        protected const float WEAPON_SWITCH_COOLDOWN = 1f;
        protected const float SUPPRESS_COOLDOWN = 10f;
        protected const float SUPPRESS_DURATION = 6f;
        protected const float RUSH_NEAR_ENEMY_SQUARE_DIST = 15f * 15f;
        protected const float SHIFT_COVER_MIN_TIME = 6f;
        protected const float FAST_OPEN_DOOR_TRIGGER_DIST = 4.5f;
        protected const float FAST_OPEN_DOOR_WINDOW = 2.5f;
        protected const float MEDS_FINISH_TIMEOUT = 1.5f;
        protected float _medsFinishTime = 0f;

        public McsBotPlayerData McsBotPlayerData
        {
            get
            {
                return field ??= BotOwner.GetMcsBotPlayerData();
            }
        }

        public string Name
        {
            get
            {
                return field ??= GetType().Name;
            }
        }

        public override string GetName()
        {
            return Name;
        }

        protected SubtitlesMgr SubtitlesMgr => field ??= MgrAccessor.Get<SubtitlesMgr>();

        public override bool IsCurrentActionEnding()
        {
            Tools.GetReload(BotOwner)?.McsCheckReloadTime();
            if (McsBotPlayerData?.NeedRestoreLootWeapon == true)
            {
                McsBotPlayerData.TryRestoreLootWeapon();
            }
            if (NavBridge.HasDetour)
            {
                return EndDetour();
            }

            if (NavBridge.NeedsReplan || McsBotPlayerData?.MoveResetRequested == true)
            {
                return true;
            }

            if (NavBridge.IsApproaching && McsBotPlayerData != null && (CanShootNow() || IsApproachingThreat()))
            {
                NavBridge.Cancel();
                McsBotPlayerData.MoveResetRequested = true;
                if (CurrentAction?.Type == typeof(GoToLootTargetLogic))
                {
                    McsBotPlayerData.FinishLoot(false);
                }

                return true;
            }
            if (!NavBridge.IsCrossing && McsBotPlayerData?.IsTaskRunning != true && McsBotPlayerData?.ProxyDoor == null && McsBotPlayerData?.D2Deadline is not > 0f && McsBotPlayerData?.LabDeadline is not > 0f)
            {
                UpdateFastOpenDoor();
            }

            if (CurrentAction == null)
            {
                return true;
            }

            if (CurrentAction.Type != typeof(RunAwayGrenadeLogic) && BotOwner.BewareGrenade.McsShallRunAway())
            {
                if (NavBridge.IsCrossing)
                {
                    NavBridge.Cancel();
                }

                if (CurrentAction.Type == typeof(GoToLootTargetLogic))
                {
                    McsBotPlayerData?.FinishLoot(false);
                }

                return true;
            }

            if (NavBridge.IsCrossing)
            {
                return false;
            }

            var type = CurrentAction.Type;
            if ((type == typeof(GoToPointLogic) || type == typeof(RunToPointLogic) || type == typeof(EscortToPointByWayLogic)
                || type == typeof(GoToExcuteProxyActionLogic)) && McsBotPlayerData != null && _currentMoveTarget.HasValue
                && !CanShootNow() && !IsApproachingThreat() && NavBridge.TryOpenLeaf(BotOwner, McsBotPlayerData, _currentMoveTarget.Value))
            {
                RefreshStuckTimer();
                return false;
            }
            if ((type == typeof(GoToPointLogic) || type == typeof(RunToPointLogic) || type == typeof(EscortToPointByWayLogic)
                || type == typeof(GoToExcuteProxyActionLogic)) && McsBotPlayerData != null && _currentMoveTarget is Vector3 moving
                && !CanShootNow() && !IsApproachingThreat() && NavBridge.TrySlope(BotOwner, McsBotPlayerData, moving, _lastCalcCorners, out var slope))
            {
                _lastCalcCorners = slope;
                _currentMoveTarget = slope[^1];
                ApplyMovePoint();
                RefreshStuckTimer();
                return false;
            }
            if ((type == typeof(GoToPointLogic) || type == typeof(RunToPointLogic)
                || type == typeof(EscortToPointByWayLogic) || type == typeof(GoToExcuteProxyActionLogic))
                && CurrentAction.Reason is not ("Mcs:MoveOutFriend" or "Mcs:FlankForClearShot" or "Mcs:TurnCover")
                && CanShootNow() && BotOwner.Memory.GoalEnemy?.Pointer != _decisionEnemy?.Pointer)
            {
                _nextRecalcGoalTime = 0f;
                return true;
            }
            if (type == typeof(AttackMovingLogic) || type == typeof(CoverPeakLogic) || type == typeof(DogFightLogic)
                || type == typeof(BlindFireBlockedLogic) || type == typeof(SuppressFireLogic) || type == typeof(StandAndShootLogic)
                || type == typeof(RunToEnemyLogic) || type == typeof(GoToEnemyLogic) || type == typeof(HoldPositionLogic))
            {
                var goal = BotOwner.Memory.GoalEnemy;
                var now = Time.time;
                var hit = McsBotPlayerData?.LastHitTime ?? -999f;
                if (goal?.Pointer != _decisionEnemy?.Pointer || (goal == null && type != typeof(HoldPositionLogic))
                    || (goal != null && (goal.IgnoreUntilAggression || goal.Person?.HealthController?.IsAlive != true))
                    || (hit > _evaluatedHitTime && now - hit <= 2f)
                    || (goal != null && now >= _nextBlockedGoalCheck && HasClearAlternative(goal)))
                {
                    _nextRecalcGoalTime = 0f;
                    return true;
                }
            }
            return _endActionMap.TryGetValue(type, out var endFunc) ? endFunc() : true;
        }

        public void RegisterAction(Type logicType, Func<bool> func)
        {
            if (_endActionMap == null)
            {
                _endActionMap = new();
            }

            _endActionMap[logicType] = func;
        }

        public virtual void InitActionMap()
        {
            RegisterAction(typeof(GoToCoverPointLogic), EndGoToCoverPoint);
            RegisterAction(typeof(HealLogic), EndHeal);
            RegisterAction(typeof(StationaryHealLogic), EndHeal);
            RegisterAction(typeof(RunToCoverLogic), EndRunToCover);
            RegisterAction(typeof(SimplePatrolLogic), EndSimplePatrol);
            RegisterAction(typeof(HoldPositionLogic), EndHoldPosition);
            RegisterAction(typeof(GoToPointLogic), EndGoToPoint);
            RegisterAction(typeof(GoToProtectLogic), EndGoToProtect);
            RegisterAction(typeof(GoToEnemyLogic), EndGoToEnemy);
            RegisterAction(typeof(AttackMovingLogic), EndAttackMoving);
            RegisterAction(typeof(GoToLootTargetLogic), EndGoToLootTarget);
            RegisterAction(typeof(ShootFromPlaceLogic), EndShootFromPlace);
            RegisterAction(typeof(ShootFromCoverLogic), EndShootFromCover);
            RegisterAction(typeof(ShootToSmokeLogic), EndShootToSmoke);
            RegisterAction(typeof(ShootFromStationaryLogic), EndShootFromStationary);
            RegisterAction(typeof(RunToEnemyLogic), EndRunToEnemy);
            RegisterAction(typeof(GoToExfiltrationPointLogic), EndGoToExfiltrationPoint);
            RegisterAction(typeof(MeleeAttackLogic), EndMeleeAttack);
            RegisterAction(typeof(RunToPointLogic), EndGoToPoint);
            RegisterAction(typeof(EscortToPointByWayLogic), EndEscortToPointByWay);
            RegisterAction(typeof(FlashedLogic), EndFlashed);
            RegisterAction(typeof(DeactivateMineLogic), EndDeactivateMine);
            RegisterAction(typeof(RunAwayGrenadeLogic), EndRunAwayGrenade);
            RegisterAction(typeof(RunAwayArtilleryLogic), EndRunAwayArtillery);
            RegisterAction(typeof(RunAwayBTRLogic), EndRunAwayBTR);
            RegisterAction(typeof(GoToExcuteProxyActionLogic), EndGoToExcuteProxyAction);
            RegisterAction(typeof(DropTargetLootLogic), EndDropTargetLootLogic);
            RegisterAction(typeof(HealStimulatorsLogic), EndHealStimulators);
            RegisterAction(typeof(GoToBtrLogic), EndGoToBtr);
            RegisterAction(typeof(DogFightLogic), EndDogFight);
            RegisterAction(typeof(SuppressFireLogic), EndSuppressFire);
            RegisterAction(typeof(BlindFireBlockedLogic), EndBlindFireBlocked);
            RegisterAction(typeof(CoverPeakLogic), EndCoverPeak);
            RegisterAction(typeof(StandAndShootLogic), EndShootFromPlace);
        }

        protected bool IsApproachingThreat()
        {
            var time = Time.time;

            var mcsBotPlayerData = McsBotPlayerData;
            if (mcsBotPlayerData != null)
            {
                var lastHitShooter = mcsBotPlayerData.LastHitShooter;
                if (lastHitShooter != null
                    && lastHitShooter.HealthController != null
                    && lastHitShooter.HealthController.IsAlive
                    && time - mcsBotPlayerData.LastHitTime <= 2f)
                {
                    return true;
                }
            }

            var goalEnemy = BotOwner.Memory.GoalEnemy;

            if (goalEnemy?.Person?.HealthController?.IsAlive == true)
            {
                var enemyDistance = goalEnemy.Distance;
                if (enemyDistance < 10f)
                {
                    return true;
                }

                if (enemyDistance < 30f)
                {
                    if (goalEnemy.IsVisible)
                    {
                        return true;
                    }

                    BotOwner.EnemyLookData.DoCheck();
                    if (BotOwner.EnemyLookData.IsEnemyLookAtMeForPeriod(2f))
                    {
                        return true;
                    }
                }
            }

            if (mcsBotPlayerData?.McsAILeadPlayer?.GetLeadThreatEnemy() != null)
            {
                return true;
            }

            return false;
        }

        public virtual bool EndHeal()
        {
            return EndMedSequence();
        }

        public virtual bool EndHealStimulators()
        {
            return EndMedSequence();
        }

        private bool EndMedSequence()
        {
            var botOwner = BotOwner;
            var player = botOwner.GetPlayer;
            if (player?.HealthController == null)
            {
                _medsFinishTime = 0f;
                return true;
            }

            if (IsApproachingThreat() || BaseLogicLayer.CheckMedsToStop(botOwner))
            {
                _medsFinishTime = 0f;
                botOwner.McsStopMeds();
                return true;
            }

            if (player.HealthController.FindExistingEffect<IMedEffect>(EBodyPart.Common) != null)
            {
                _medsFinishTime = 0f;
                return false;
            }

            botOwner.McsStopMeds();

            var hands = player.HandsController;
            var medsController = hands == null ? null : hands.TryCast<Player.MedsController>();
            var emptyHandsController = hands == null ? null : hands.TryCast<Player.EmptyHandsController>();
            if (medsController != null)
            {

            }
            else if (hands == null || emptyHandsController != null)
            {
                botOwner.McsReturnWeapon();
            }
            else
            {
                _medsFinishTime = 0f;
                return true;
            }

            if (_medsFinishTime <= 0f)
            {
                _medsFinishTime = Time.time + MEDS_FINISH_TIMEOUT;
                return false;
            }

            if (Time.time < _medsFinishTime)
            {
                return false;
            }

            medsController?.CurrentOperation?.FastForward();
            _medsFinishTime = 0f;
            return true;
        }

        public virtual bool EndGoToBtr()
        {
            return true;
        }

        public virtual bool EndRunToCover()
        {
            var mcsLeadPlayerPos = BotOwner.GetMcsLeadPlayerPos(McsBotPlayerData);
            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            TryFindCover(mcsLeadPlayerPos);
            UpdateCoverToShoot();
            if (!BotOwner.Memory.IsInCover && !_haveCoverToShoot)
            {
                return true;
            }

            if (BotOwner.Memory.IsInCover)
            {
                return true;
            }

            if (!BotOwner.CanSprintPlayer)
            {
                return true;
            }

            if (IsDogFighting())
            {
                return true;
            }

            if (BotOwner.Memory.CurCustomCoverPoint != null && BotOwner.Memory.CurCustomCoverPoint.IsSpotted)
            {
                return true;
            }

            return false;
        }

        public virtual void TryFindCover(Vector3 mcsLeadPlayerPos)
        {
            if (_goToCoverTime < Time.time)
            {
                _goToCoverTime = Time.time + 1f;
                var coverSearchData = new CoverSearchData(mcsLeadPlayerPos, BotOwner.CoverSearchInfo, CoverShootType.hide, TOO_FAR_FROM_LEAD_DISTANCE, 0f, CoverSearchType.closerToSelectedPoint, null, new Il2CppSystem.Nullable<Vector3>(), new Il2CppSystem.Nullable<Vector3>(mcsLeadPlayerPos), ECheckSHootHide.shootAndHide, new CoverSearchDefenceData(0f), PointsArrayType.byShootType, true, new Il2CppSystem.Nullable<int>(), new Il2CppSystem.Nullable<int>(), "Default");
                _currentNavigationPoint = BotOwner.BotsGroup.CoverPointMaster.GetCoverPointMain(coverSearchData, true);
                if (_currentNavigationPoint != null)
                {
                    if (mcsLeadPlayerPos.McsSqrDistance(_currentNavigationPoint.Position) < TOO_FAR_FROM_LEAD_DISTANCE * TOO_FAR_FROM_LEAD_DISTANCE && !_currentNavigationPoint.IsSpotted)
                    {
                        BotOwner.Memory.IsInCover = true;
                        return;
                    }
                }
                BotOwner.Memory.IsInCover = false;
            }
        }

        public virtual void UpdateCoverToShoot()
        {
            if (McsBotPlayerData?.LeadPlayer == null)
            {
                return;
            }

            if (_nextHoldPositionTime < Time.time)
            {
                _nextHoldPositionTime = Time.time + 1f;
                Vector3 leadPos;

                if (McsBotPlayerData.LeadPlayer.HealthController == null)
                {
                    return;
                }

                if (McsBotPlayerData.LeadPlayer.HealthController.IsAlive)
                {
                    leadPos = McsBotPlayerData.LeadPlayer.Position;
                }
                else if (BotOwner.BotFollower.HaveBoss)
                {
                    leadPos = BotOwner.BotFollower.BossToFollow.Position;
                }
                else
                {
                    leadPos = BotOwner.Position;
                }
                _currentNavigationPoint = FollowerCheckData();
                if (_currentNavigationPoint != null && _currentNavigationPoint.IsFreeById(BotOwner.Id) && !_currentNavigationPoint.IsSpotted)
                {
                    var sqrMagnitude = leadPos.McsSqrDistance(_currentNavigationPoint.Position);
                    if (sqrMagnitude >= 75f * 75f)
                    {
                        _haveCoverToShoot = false;
                        return;
                    }
                    if (ProtectCareKill())
                    {
                        _haveCoverToShoot = _currentNavigationPoint.CanIShootToEnemy;
                    }
                    else
                    {
                        _haveCoverToShoot = true;
                    }
                    if (_haveCoverToShoot && (BotOwner.Memory.CurCustomCoverPoint == null || BotOwner.Memory.CurCustomCoverPoint.Id != _currentNavigationPoint.Id))
                    {
                        BotOwner.Memory.BotCurrentCoverInfo.Spotted();
                        BotOwner.Memory.BotCurrentCoverInfo.SetCover(_currentNavigationPoint, true);
                        return;
                    }
                }
                else
                {
                    _haveCoverToShoot = false;
                }
            }
        }

        public virtual bool WasHitRecently(float timeframe)
        {
            return (Time.time - BotOwner.Memory.LastTimeHit) < timeframe;
        }

        public virtual bool EndEatDrink()
        {
            return true;
        }

        public virtual bool EndGoToCoverPoint()
        {
            if (McsBotPlayerData == null)
            {
                return true;
            }

            var mcsLeadPlayerPos = BotOwner.GetMcsLeadPlayerPos(McsBotPlayerData);
            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            TryFindCover(mcsLeadPlayerPos);
            UpdateCoverToShoot();
            if (!BotOwner.Memory.IsInCover && !_haveCoverToShoot)
            {
                return true;
            }

            if (BotOwner.Memory.IsInCover)
            {
                return true;
            }

            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy != null && goalEnemy.IsVisible && goalEnemy.CanShoot)
            {
                return true;
            }

            return false;
        }

        public virtual bool EndSimplePatrol()
        {
            if (McsBotPlayerData == null)
            {
                return true;
            }

            if (ShouldEndPatrol())
            {
                return true;
            }

            if (BotOwner.PatrollingData.Way.PatrolType == PatrolType.reserved)
            {
                return true;
            }

            if (McsBotPlayerData.LeadPlayer != null && McsBotPlayerData.LeadPlayer.HealthController.IsAlive)
            {
                return true;
            }

            if (BotOwner.BotFollower.HaveBoss && !BotOwner.Boss.IamBoss)
            {
                return true;
            }

            return false;
        }

        private bool EndDetour()
        {
            var state = McsBotPlayerData;
            var looting = CurrentAction?.Type == typeof(GoToLootTargetLogic);
            var threat = CanShootNow() || IsApproachingThreat() || BotOwner.BewareGrenade.McsShallRunAway();
            var interrupted = threat || state == null || state.MoveResetRequested || !_currentMoveTarget.HasValue
                || (looting ? !state.IsLooting || state.IsTaskRunning : CurrentAction?.Type != typeof(GoToPointLogic));
            if (!interrupted && NavBridge.CanContinueDetour(_currentMoveTarget.Value))
            {
                UpdateFastOpenDoor();
                if (!BotOwner.GoToSomePointData.IsCome())
                {
                    return false;
                }

                if (NavBridge.FinishDetour(BotOwner.Position))
                {
                    RefreshStuckTimer();
                    BotOwner.GoToSomePointData.SetPoint(_currentMoveTarget.Value);
                    return false;
                }
            }
            if (threat && looting && state?.MoveResetRequested == false)
            {
                state.FinishLoot(false);
            }

            NavBridge.EndDetour(!interrupted);
            BotOwner.StopMove();
            BotOwner.GoToSomePointData.Point = Vector3.zero;
            _currentMoveTarget = null;
            _nextUpdatePosTime = 0f;
            _nextJumpCheckTime = float.MaxValue;
            return state?.IsTaskRunning != true || threat || state.MoveResetRequested;
        }

        public virtual bool EndGoToPoint()
        {
            if (CurrentAction?.Reason is "Mcs:MoveOutFriend" or "Mcs:FlankForClearShot" or "Mcs:TurnCover")
            {
                var goalEnemy = BotOwner.Memory.GoalEnemy;
                if (McsBotPlayerData == null || goalEnemy?.Pointer != _decisionEnemy?.Pointer || !IsValidEnemy(goalEnemy) || !goalEnemy.IsVisible || McsBotPlayerData.LastHitTime > _evaluatedHitTime
                    || (CurrentAction.Reason == "Mcs:TurnCover" && (BotOwner.Memory.IsInCover || TurnAngle(goalEnemy) < 35f && CanShootNow()))
                    || Time.time >= _combatMoveEndTime || BotOwner.GoToSomePointData.IsCome()
                    || (CurrentAction.Reason == "Mcs:FlankForClearShot" && CanShootNow()))
                {
                    BotOwner.StopMove();
                    BotOwner.GoToSomePointData.Point = Vector3.zero;
                    _currentMoveTarget = null;
                    _nextUpdatePosTime = 0f;
                    return true;
                }
                return false;
            }
            if (IsApproachingThreat())
            {
                return true;
            }

            if (McsBotPlayerData == null)
            {
                return true;
            }

            if (CurrentAction?.Reason == "Mcs:WoundedCover")
            {
                McsBotPlayerData.ReviewWounds(true);
                if (!McsBotPlayerData.UrgentWound || McsBotPlayerData.ReadyToTreatWound || McsBotPlayerData.LootingTarget != null || CanShootNow())
                {
                    BotOwner.StopMove();
                    _nextUpdatePosTime = 0f;
                    return true;
                }
            }
            if (BotOwner.GoToSomePointData.IsCome())
            {
                _nextUpdatePosTime = 0f;
                if (McsBotPlayerData.HasIntent(Intents.ShouldGoToPoint) && McsBotPlayerData.TargetPos is Vector3 requested && NavBridge.Arrived(BotOwner.Position, requested, 1f))
                {
                    McsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldHoldPosition);
                    BotOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.OnPosition
                    });
                }
                return true;
            }
            else
            {
                var mcsLeadPlayerPos = BotOwner.GetMcsLeadPlayerPos(McsBotPlayerData);
                if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
                {
                    CheckStuck();
                    if (NavBridge.HasDetour)
                    {
                        return false;
                    }
                }

                if (Time.time - BotOwner.Mover._lastTimePosChanged > 30f && BotOwner.Position.McsSqrDistance(mcsLeadPlayerPos) >= TOO_FAR_FROM_LEAD_DISTANCE * TOO_FAR_FROM_LEAD_DISTANCE)
                {
                    BotOwner.StopMove();
                    BotOwner.Mover.AllowTeleport();
                    NavBridge.Trace(BotOwner, "regroupTeleportFallback", BotOwner.Position, McsBotPlayerData.LeadPlayer.Position, true);
                    BotOwner.GetPlayer.Teleport(McsBotPlayerData.LeadPlayer.Position, true);
                    var playerPosition = McsBotPlayerData.Player.Position;
                    BotOwner.Mover._lastGoodCastPoint = BotOwner.Mover._prevSuccessLinkedFrom = BotOwner.Mover._prevLinkPos = BotOwner.Mover.PositionOnWayInner = playerPosition;
                    BotOwner.Mover._lastGoodCastPointTime = Time.time;
                    BotOwner.Mover._prevPosLinkedTime = 0f;
                    var deltaMove = playerPosition - BotOwner.Mover._prevSuccessLinkedFrom;
                    BotOwner.Mover.SetPlayerToNavMesh(playerPosition, deltaMove, out var _);
                    BotOwner.Mover.RecalcWay();
                    BotOwner.Mover.Pause = true;
                    UpdateLeadNearMoveTarget(mcsLeadPlayerPos, out float nextTime);
                    if (_currentMoveTarget.HasValue)
                    {
                        BotOwner.GoToSomePointData.SetPoint(_currentMoveTarget.Value);
                    }
                    return true;
                }

                if (Time.time - BotOwner.Mover._lastTimePosChanged > 6f)
                {
                    if (McsBotPlayerData.HasIntent(Intents.ShouldGoToPoint) && McsBotPlayerData.TargetPos is Vector3 requested && NavBridge.Arrived(BotOwner.Position, requested, 1f))
                    {
                        McsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldHoldPosition);
                        BotOwner.TalkMsg(new McsMsg
                        {
                            PhraseTrigger = EPhraseTrigger.OnPosition
                        });
                    }
                    return true;
                }
                return false;
            }
        }

        private async Task EndEscortHold()
        {
            var state = McsBotPlayerData;
            var version = state.IntentVersion;
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (state == McsBotPlayerData && state.IntentVersion == version)
            {
                state.RemoveIntent(Intents.ShouldHoldPosition);
            }
        }

        private bool StopTrainEscort(string reason)
        {
            NavBridge.Trace(BotOwner, reason, BotOwner.Position, McsBotPlayerData.TargetPos.Value, true);
            BotOwner.StopMove();
            McsBotPlayerData.RemoveIntent(Intents.ShouldEscort);
            McsBotPlayerData.TargetPos = null;
            McsBotPlayerData.MoveResetRequested = true;
            BotOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
            return true;
        }

        private bool WaitForTrain(ExfiltrationPoint train)
        {
            var state = McsBotPlayerData;
            BotOwner.StopMove();
            RefreshStuckTimer();
            if (CanShootNow())
            {
                return true;
            }

            if (state.TrainSearch == null && Time.time < state.NextTrainProbe)
            {
                return false;
            }

            state.NextTrainProbe = Time.time + 0.5f;
            var box = train.GetComponent<BoxCollider>();
            if (!ExfilData.WaitingOutside(BotOwner.GetPlayer, train, box) || !box.isTrigger || state.LeadPlayer == null
                || !train.InfiltrationMatch(state.LeadPlayer) || !ExfilData.Platform(BotOwner.GetPlayer.Location, box.bounds.center, out var platform)
                || !NavBridge.Arrived(platform, state.TargetPos.Value, 0.5f))
            {
                return StopTrainEscort("trainChanged");
            }

            if (!ExfilData.Boarding(train))
            {
                var remaining = ExfilData.TrainWindow(train);
                if (state.TrainArrivalFrame >= 0 || remaining <= 0f)
                {
                    return StopTrainEscort("trainWindowClosed");
                }

                if (state.TrainWaitUntil == 0f)
                {
                    state.TrainWaitUntil = Time.time + remaining;
                }

                return false;
            }
            if (state.TrainArrivalFrame < 0)
            {
                state.TrainArrivalFrame = Time.frameCount;
                state.TrainArrivalTime = Time.realtimeSinceStartup;
                state.TrainWaitUntil = Time.time + 30f;
            }
            if (!ExfilData.TrainProbeDue(state.TrainAttempts, Time.frameCount - state.TrainArrivalFrame,
                Time.realtimeSinceStartup - state.TrainArrivalTime))
            {
                return false;
            }

            if (state.TrainSearchFrame == Time.frameCount)
            {
                return false;
            }

            state.TrainSearchFrame = Time.frameCount;
            state.TrainSearch ??= ExfilData.TrainFloor(BotOwner, state, train, box);
            var more = state.TrainSearch.MoveNext();
            if (more && state.TrainSearch.Current == null)
            {
                return false;
            }

            var plan = more ? state.TrainSearch.Current : null;
            state.TrainSearch.Dispose();
            state.TrainSearch = null;
            state.TrainAttempts++;
            var detail = state.TrainDetail;
            if (plan != null)
            {
                if (!NavBridge.BeginTrain(BotOwner, state, plan))
                {
                    return StopTrainEscort("trainChanged");
                }

                NavBridge.Trace(BotOwner, $"trainAccepted type={plan.Type} jump={plan.TrainHop} attempt={state.TrainAttempts}", plan.NearPoint, plan.FarPoint, true);
                return false;
            }
            if (!state.TrainRetry || state.TrainAttempts >= 3)
            {
                return StopTrainEscort(detail);
            }

            NavBridge.Trace(BotOwner, $"trainRetry={state.TrainAttempts} {detail}", BotOwner.Position, state.TargetPos.Value, true);
            return false;
        }

        public virtual bool EndEscortToPointByWay()
        {
            if (IsApproachingThreat())
            {
                return true;
            }

            if (McsBotPlayerData == null)
            {
                return true;
            }

            var hasEscortToBtr = McsBotPlayerData.HasIntent(Intents.ShouldEscortToBtr);
            var hasEscort = McsBotPlayerData.HasIntent(Intents.ShouldEscort);

            if (!hasEscort && !hasEscortToBtr)
            {
                return true;
            }

            var btrController = Singleton<GameWorld>.Instance.BtrController;
            if ((hasEscort && !McsBotPlayerData.TargetPos.HasValue) || (hasEscortToBtr && !btrController.Initiated()))
            {
                return true;
            }

            Vector3? targetPos;
            if (hasEscort)
            {
                targetPos = McsBotPlayerData.TargetPos;
            }
            else
            {
                var side = btrController.BtrView.GetBtrSide(1);
                if (side == null)
                {
                    return true;
                }
                targetPos = side.GoInPoints().Item1;
            }

            if (hasEscort && McsBotPlayerData.EscortZone is TransitData transfer
                && (transfer.SurveyName != null && transfer.SurveyBox(BotOwner.GetPlayer.Location) == null
                || BotOwner.GetPlayer.ExfiltrationPoint is { } current
                && current.Settings?.Name is "Alpinist_light" or "ex_interchange_coop_basement"
                && !transfer.CanPass(BotOwner.GetPlayer, current, current.GetComponent<BoxCollider>())))
            {
                BotOwner.StopMove();
                McsBotPlayerData.RemoveIntent(Intents.ShouldEscort);
                McsBotPlayerData.TargetPos = null;
                McsBotPlayerData.MoveResetRequested = true;
                BotOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
                return true;
            }
            if (hasEscort && McsBotPlayerData.EscortZone is TransitData { IsPort: true } port && !port.Inside(targetPos.Value))
            {
                if (Time.time >= McsBotPlayerData.NextClearanceCheck)
                {
                    McsBotPlayerData.NextClearanceCheck = Time.time + 1f;
                    if (port.PortAccess(McsBotPlayerData.LeadPlayer) && port.TryFloor(BotOwner, null, out var landing))
                    {
                        BotOwner.StopMove();
                        McsBotPlayerData.TargetPos = landing;
                        McsBotPlayerData.EscortStop = null;
                        McsBotPlayerData.MoveResetRequested = true;
                        return true;
                    }
                }
                if (NavBridge.Arrived(BotOwner.Position, targetPos.Value, 0.65f))
                {
                    BotOwner.StopMove();
                    RefreshStuckTimer();
                    return CanShootNow();
                }
            }
            if (McsBotPlayerData.ClearanceStop is Vector3 stop)
            {
                if (Time.time >= McsBotPlayerData.NextClearanceCheck)
                {
                    McsBotPlayerData.NextClearanceCheck = Time.time + 1f;
                    var cleared = TrapAvoidanceMgr.Current?.HasClearance(BotOwner, McsBotPlayerData.EscortExit) == true;
                    if (cleared || TrapAvoidanceMgr.Blocked(stop, stop, BotOwner))
                    {
                        if (cleared && McsBotPlayerData.EscortZone is ExfilData exit && !exit.Inside(targetPos.Value))
                        {
                            if (exit.TryGroundFloor(BotOwner, out var floor) || exit.TryFloor(BotOwner, null, out floor))
                            {
                                McsBotPlayerData.TargetPos = floor;
                            }
                            else
                            {
                                McsBotPlayerData.RemoveIntent(Intents.ShouldEscort);
                                McsBotPlayerData.TargetPos = null;
                                BotOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
                            }
                        }
                        McsBotPlayerData.ClearanceStop = null;
                        McsBotPlayerData.MoveResetRequested = true;
                        return true;
                    }
                }
                if (NavBridge.Arrived(BotOwner.Position, stop, 0.65f))
                {
                    BotOwner.StopMove();
                    RefreshStuckTimer();
                    return CanShootNow();
                }
                if (BotOwner.GoToSomePointData.IsCome() || BotOwner.Mover._lastTimePosChanged + 6f < Time.time)
                {
                    _nextUpdatePosTime = 0f;
                    return true;
                }
                return false;
            }
            if (!CanShootNow() && BotOwner.Mover._lastTimePosChanged + 4f < Time.time && McsBotPlayerData.EscortZone != null
                && (!McsBotPlayerData.EscortStop.HasValue || !NavBridge.Arrived(BotOwner.Position, McsBotPlayerData.EscortStop.Value, 0.6f))
                && NavBridge.TryEscortStep(BotOwner, McsBotPlayerData, out var sideStep))
            {
                McsBotPlayerData.EscortStop = _currentMoveTarget = sideStep;
                McsBotPlayerData.NextEscortReview = Time.time + 0.5f;
                McsBotPlayerData.RetryEscortStop = false;
                _lastCalcCorners = [BotOwner.Position, sideStep];
                ApplyMovePoint();
                return false;
            }
            if (McsBotPlayerData.EscortStop is Vector3 wait && McsBotPlayerData.EscortZone is { } zone)
            {
                if (Time.time >= McsBotPlayerData.NextEscortReview)
                {
                    McsBotPlayerData.NextEscortReview = Time.time + 1f;
                    var arrived = NavBridge.Arrived(BotOwner.Position, wait, 0.6f);
                    var ready = zone.ReadyToFollow(McsBotPlayerData);
                    var clear = (ready || arrived) && (targetPos.Value - BotOwner.Position).sqrMagnitude <= 625f
                        && TriggerData.ClearLeg(BotOwner, BotOwner.Position, targetPos.Value,
                        McsBotPlayerData.EscortExit ?? string.Empty, 25f);
                    if (McsBotPlayerData.RetryEscortStop || !zone.Outside(wait, 2f) || TrapAvoidanceMgr.Blocked(wait, wait, BotOwner)
                        || !NavGapDetector.CanStand(wait) || !NavGapDetector.Supported(wait, out _)
                        || ready && clear || arrived && (!zone.Outside(BotOwner.Position, 2f) || !clear))
                    {
                        BotOwner.StopMove();
                        McsBotPlayerData.EscortStop = null;
                        McsBotPlayerData.RetryEscortStop = false;
                        McsBotPlayerData.MoveResetRequested = true;
                        return true;
                    }
                }
                if (NavBridge.Arrived(BotOwner.Position, wait, 0.6f))
                {
                    BotOwner.StopMove();
                    RefreshStuckTimer();
                    return CanShootNow();
                }
                if (BotOwner.GoToSomePointData.IsCome() || BotOwner.Mover._lastTimePosChanged + 6f < Time.time)
                {
                    _nextUpdatePosTime = 0f;
                    return true;
                }
                return false;
            }
            if (hasEscort && McsBotPlayerData.EscortExit == "EXFIL_Train")
            {
                var train = McsBotPlayerData.TrainExit;
                if (train == null || McsBotPlayerData.TrainWaitUntil > 0f && Time.time >= McsBotPlayerData.TrainWaitUntil
                    || BotOwner.GetPlayer.ExfiltrationPoint != null && BotOwner.GetPlayer.ExfiltrationPoint != train)
                {
                    return StopTrainEscort("trainUnavailable");
                }

                if (McsBotPlayerData.BoardingTrain)
                {
                    var plan = McsBotPlayerData.TrainPlan;
                    if (!plan.TrainSettled || plan.Train != train || !ExfilData.OnTrain(BotOwner.GetPlayer, plan))
                    {
                        return StopTrainEscort("trainInterrupted");
                    }
                }
                else if (NavBridge.Arrived(BotOwner.Position, targetPos.Value, 2f))
                {
                    return WaitForTrain(train);
                }
                else if (McsBotPlayerData.TrainArrivalFrame >= 0)
                {
                    return StopTrainEscort("leftPlatform");
                }
            }
            if (McsBotPlayerData.EscortZone is TransitData { SurveyName: not null } survey
                ? hasEscort && survey.SurveyArrived(McsBotPlayerData)
                : NavBridge.Arrived(BotOwner.Position, targetPos.Value, McsBotPlayerData.BoardingTrain ? 0.5f : 2f)
                && (McsBotPlayerData.EscortZone is TransitData transit && transit.IsCustomsBus(BotOwner.GetPlayer.Location)
                    ? transit.BusTrigger(BotOwner.GetPlayer.Location) is { } busBox && transit.ReadyToFollow(McsBotPlayerData)
                        && BotOwner.GetPlayer.MovementContext.IsGrounded && (transit.OnBusFloor(BotOwner, busBox, BotOwner.Position)
                            || TransitData.OnShoulder(BotOwner, busBox, targetPos.Value))
                    : McsBotPlayerData.EscortZone == null || McsBotPlayerData.EscortZone.Inside(BotOwner.Position))
                && (!ExfilData.LiftName(McsBotPlayerData.EscortExit) || McsBotPlayerData.EscortZone is ExfilData lift
                    && lift.ReadyToFollow(McsBotPlayerData) && ExfilData.InCabin(BotOwner.GetPlayer, lift.ExfiltrationPoint, lift.ExfiltrationPoint.GetComponent<BoxCollider>()))
                && (!ExfilData.CooperationExit(BotOwner.GetPlayer.Location, McsBotPlayerData.EscortExit)
                    || McsBotPlayerData.EscortZone is ExfilData coop && coop.CooperationEntered(McsBotPlayerData.LeadPlayer))
                && (!TrapAvoidanceMgr.FlareExit(BotOwner.GetPlayer.Location, McsBotPlayerData.EscortExit)
                    || McsBotPlayerData.EscortZone is ExfilData signal && signal.ExfiltrationPoint?.GetComponent<BoxCollider>() is { } box
                    && BotOwner.GetPlayer.MovementContext.IsGrounded && TriggerData.LiveContact(BotOwner.GetPlayer, box)
                    && signal.GroundExitReady(McsBotPlayerData, box, targetPos.Value)
                    && TrapAvoidanceMgr.Current?.HasClearance(BotOwner, McsBotPlayerData.EscortExit) == true)
                && (!McsBotPlayerData.BoardingTrain || McsBotPlayerData.TrainPlan.TrainSettled))
            {
                McsBotPlayerData.SetIntent([Intents.ShouldFollowMe, Intents.ShouldKeepFormation], Intents.ShouldHoldPosition);
                BotOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.OnPosition
                });
                EndEscortHold().McsHandleExceptions();
                return true;
            }
            else if (BotOwner.GoToSomePointData.IsCome())
            {
                return true;
            }
            else
            {
                var mcsLeadPlayerPos = BotOwner.GetMcsLeadPlayerPos(McsBotPlayerData);
                if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
                {
                    CheckStuck();
                }

                if (!TrapAvoidanceMgr.FlareExit(BotOwner.GetPlayer.Location, McsBotPlayerData.EscortExit)
                    && McsBotPlayerData.EscortZone is not TransitData { SurveyName: not null }
                    && NavBridge.GroundRoad(BotOwner.GetPlayer.Location, McsBotPlayerData.EscortExit) == null
                    && Time.time - BotOwner.Mover._lastTimePosChanged > 30f && BotOwner.Position.McsSqrDistance(mcsLeadPlayerPos) >= TOO_FAR_FROM_LEAD_DISTANCE * TOO_FAR_FROM_LEAD_DISTANCE)
                {
                    BotOwner.StopMove();
                    BotOwner.Mover.AllowTeleport();
                    NavBridge.Trace(BotOwner, "regroupTeleportFallback", BotOwner.Position, McsBotPlayerData.LeadPlayer.Position, true);
                    BotOwner.GetPlayer.Teleport(McsBotPlayerData.LeadPlayer.Position, true);
                    var playerPosition = McsBotPlayerData.Player.Position;
                    BotOwner.Mover._lastGoodCastPoint = BotOwner.Mover._prevSuccessLinkedFrom = BotOwner.Mover._prevLinkPos = BotOwner.Mover.PositionOnWayInner = playerPosition;
                    BotOwner.Mover._lastGoodCastPointTime = Time.time;
                    BotOwner.Mover._prevPosLinkedTime = 0f;
                    var deltaMove = playerPosition - BotOwner.Mover._prevSuccessLinkedFrom;
                    BotOwner.Mover.SetPlayerToNavMesh(playerPosition, deltaMove, out var _);
                    BotOwner.Mover.RecalcWay();
                    BotOwner.Mover.Pause = true;
                    BotOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.Regroup
                    });
                    UpdateLeadNearMoveTarget(mcsLeadPlayerPos, out float nextTime);
                    if (_currentMoveTarget.HasValue)
                    {
                        BotOwner.GoToSomePointData.SetPoint(_currentMoveTarget.Value);
                    }
                    return true;
                }

                if (Time.time - BotOwner.Mover._lastTimePosChanged >= 2f)
                {
                    return true;
                }

                return false;
            }
        }

        public virtual bool EndGoToProtect()
        {
            if (IsApproachingThreat())
            {
                return true;
            }

            if (McsBotPlayerData == null)
            {
                return true;
            }

            if (BotOwner.GoToSomePointData.IsCome())
            {
                return true;
            }
            else
            {
                var mcsLeadPlayerPos = BotOwner.GetMcsLeadPlayerPos(McsBotPlayerData);
                if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
                {
                    CheckStuck();
                }

                if (Time.time - BotOwner.Mover._lastTimePosChanged > 30f && BotOwner.Position.McsSqrDistance(mcsLeadPlayerPos) >= TOO_FAR_FROM_LEAD_DISTANCE * TOO_FAR_FROM_LEAD_DISTANCE)
                {
                    BotOwner.StopMove();
                    BotOwner.Mover.AllowTeleport();
                    NavBridge.Trace(BotOwner, "regroupTeleportFallback", BotOwner.Position, McsBotPlayerData.LeadPlayer.Position, true);
                    BotOwner.GetPlayer.Teleport(McsBotPlayerData.LeadPlayer.Position, true);
                    var playerPosition = McsBotPlayerData.Player.Position;
                    BotOwner.Mover._lastGoodCastPoint = BotOwner.Mover._prevSuccessLinkedFrom = BotOwner.Mover._prevLinkPos = BotOwner.Mover.PositionOnWayInner = playerPosition;
                    BotOwner.Mover._lastGoodCastPointTime = Time.time;
                    BotOwner.Mover._prevPosLinkedTime = 0f;
                    var deltaMove = playerPosition - BotOwner.Mover._prevSuccessLinkedFrom;
                    BotOwner.Mover.SetPlayerToNavMesh(playerPosition, deltaMove, out var _);
                    BotOwner.Mover.RecalcWay();
                    BotOwner.Mover.Pause = true;
                    BotOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.Regroup
                    });
                    UpdateLeadNearMoveTarget(mcsLeadPlayerPos, out float nextTime);
                    if (_currentMoveTarget.HasValue)
                    {
                        BotOwner.GoToSomePointData.SetPoint(_currentMoveTarget.Value);
                    }
                    return true;
                }

                if (Time.time - BotOwner.Mover._lastTimePosChanged > 6f)
                {
                    return true;
                }
                return false;
            }
        }

        public virtual bool EndAttackMoving()
        {
            if (!CanShootNow())
            {
                return true;
            }
            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }
            if (BotOwner.WeaponManager?.HaveBullets != true)
            {
                return true;
            }

            if (Time.time - BotOwner.ShootData.LastTriggerPressd > 9f)
            {
                return true;
            }
            if (BotOwner.DogFight.DogFightState > BotDogFightStatus.none)
            {
                return true;
            }
            if (BotOwner.Memory.IsInCover)
            {
                return true;
            }
            if (BotOwner.GoToSomePointData.IsCome())
            {
                return true;
            }
            return false;
        }

        protected bool CheckStuck()
        {
            var pos = BotOwner.Position;
            if (BotOwner.Mover._lastPos.McsSqrDistance(pos) > 2f * 2f)
            {
                BotOwner.Mover._lastPos = pos;
                BotOwner.Mover._lastTimePosChanged = Time.time;
                _nextJumpCheckTime = float.MaxValue;
                return false;
            }
            else
            {
                TrySolveStuck();
            }
            return true;
        }

        public virtual void TrySolveStuck()
        {
            if (NavBridge.IsCrossing || NavBridge.CheckingSlope || McsBotPlayerData?.IsTaskRunning == true || BotOwner.DoorOpener.Interacting || McsBotPlayerData?.FastOpenDoor != null)
            {
                return;
            }

            if (TryFastOpenNearestDoor())
            {
                return;
            }

            var time = Time.time;
            if (BotOwner.GetPlayer?.MovementContext?.IsGrounded != true || CanShootNow())
            {
                return;
            }
            if (_nextJumpCheckTime != float.MaxValue)
            {
                if (time >= _nextJumpCheckTime)
                {
                    TryJump();
                    _nextJumpCheckTime = float.MaxValue;
                    _nextVaultCheckTime = time + 3f;
                }
                return;
            }
            if (time < _nextVaultCheckTime)
            {
                return;
            }
            _nextVaultCheckTime = time + 1.5f;
            var type = CurrentAction?.Type;
            if (time - BotOwner.Mover._lastTimePosChanged >= 4f && _currentMoveTarget.HasValue
                && (type == typeof(GoToPointLogic) || type == typeof(GoToLootTargetLogic))
                && !IsApproachingThreat() && NavBridge.TryPlanDetour(BotOwner, _currentMoveTarget.Value, out var point))
            {
                BotOwner.GoToSomePointData.SetPoint(point);
                return;
            }
            if (!NavBridge.HasDetour && (!ShouldTryVault() || !TryVault()))
            {
                _nextJumpCheckTime = time + 1.5f;
            }
        }

        private bool TryFastOpenNearestDoor()
        {
            var mcsBotPlayerData = McsBotPlayerData;
            if (mcsBotPlayerData == null)
            {
                return false;
            }

            var nearestDoorLink = BotOwner.NearDoorData.GetNearestDoor();
            if (nearestDoorLink == null)
            {
                return false;
            }

            var door = nearestDoorLink.Door;
            if (door == null || door.DoorState != EDoorState.Shut)
            {
                return false;
            }

            var time = Time.time;
            if (mcsBotPlayerData.FastOpenDoorCooldowns.TryGetValue(door.Id, out var cooldownTime) && time < cooldownTime)
            {
                return false;
            }

            FastOpenDoor(door, time);
            return true;
        }

        public virtual bool EndHoldPosition()
        {
            if (CurrentAction?.Reason == "Mcs:ReactToHit")
            {
                return true;
            }

            if (CurrentAction?.Reason == "Mcs:WoundedHold")
            {
                var state = McsBotPlayerData;
                if (state?.LeadPlayer == null)
                {
                    return true;
                }

                state.ReviewWounds(true);
                return !state.UrgentWound || state.ReadyToTreatWound || state.LootingTarget != null || CanShootNow() || IsApproachingThreat()
                    || state.HasAnyIntent(Classification.TravelTaskIntents) || state.HasAnyIntent(Intents.ShouldFollowMe, Intents.ShouldClearArea, Intents.ShouldExfil)
                    || (BotOwner.Position - state.LeadPlayer.Position).sqrMagnitude > 16f;
            }
            if (_currentMoveRetries > 0 || NavBridge.CoolingDown)
            {
                return Time.time >= _nextUpdatePosTime || CanShootNow() || IsApproachingThreat();
            }

            if (McsBotPlayerData == null)
            {
                return true;
            }

            UpdateCoverToShoot();
            var mcsLeadPlayerPos = BotOwner.GetMcsLeadPlayerPos(McsBotPlayerData);
            if (BotOwner.Position.McsSqrDistance(mcsLeadPlayerPos) > TOO_FAR_FROM_LEAD_DISTANCE * TOO_FAR_FROM_LEAD_DISTANCE)
            {
                return true;
            }

            if (_haveCoverToShoot && ProtectWantKill() && ProtectCareKill())
            {
                return true;
            }

            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (!BotOwner.Memory.IsInCover)
            {
                return true;
            }
            if (goalEnemy == null)
            {
                if (CanSearchEnemy())
                {
                    return true;
                }
            }
            else
            {
                if (goalEnemy.IsVisible && goalEnemy.CanShoot)
                {
                    return true;
                }
                if (goalEnemy.IsVisible && goalEnemy.Distance < 100f)
                {
                    return true;
                }
            }
            return false;
        }

        public virtual bool CanSearchEnemy()
        {
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            return goalEnemy == null || !WasHitRecently(10f) && !goalEnemy.IsVisible && !goalEnemy.CanShoot && goalEnemy.CanISearch && BotOwner.Tactic.IsCurTactic(BotsGroup.BotCurrentTactic.Attack) && BotOwner.Memory.LastEnemyVisionOld(BotInternalSettingsController.Core.COVER_SECONDS_AFTER_LOSE_VISION);
        }

        public virtual bool ProtectCareKill()
        {
            // return (Time.time - GetEnemyLastSeenTime()) < 10f;
            return true;
        }

        public virtual bool ProtectWantKill()
        {
            // return (Time.time - BotOwner.BotsGroup.EnemyLastSeenTimeReal) < BotOwner.Settings.FileSettings.Mind.ATTACK_ENEMY_IF_PROTECT_DELTA_LAST_TIME_SEEN;
            return true;
        }

        public virtual float GetEnemyLastSeenTime()
        {
            if (BotOwner.Settings.FileSettings.Mind.PROTECT_TIME_REAL)
            {
                return BotOwner.BotsGroup.EnemyLastSeenTimeReal;
            }
            return BotOwner.BotsGroup.EnemyLastSeenTimeSence;
        }

        public virtual CustomNavigationPoint FollowerCheckData()
        {
            Vector3 leadPos;
            if (McsBotPlayerData?.LeadPlayer != null && McsBotPlayerData.LeadPlayer.HealthController.IsAlive)
            {
                leadPos = McsBotPlayerData.LeadPlayer.Position;
            }
            else if (BotOwner.BotFollower.HaveBoss)
            {
                leadPos = BotOwner.BotFollower.BossToFollow.Position;
            }
            else
            {
                leadPos = BotOwner.Position;
            }
            var shootPointClass = BotOwner.CurrentEnemyTargetPosition(true);
            var coverShootType = CoverShootType.shoot;
            if (shootPointClass == null)
            {
                coverShootType = CoverShootType.hide;
            }
            var coverSearchData = new CoverSearchData(leadPos, BotOwner.CoverSearchInfo, coverShootType, BotInternalSettingsController.Core.START_DIST_TO_COV, 0f, CoverSearchType.closerToSelectedPoint, shootPointClass, new Il2CppSystem.Nullable<Vector3>(), new Il2CppSystem.Nullable<Vector3>(leadPos), ECheckSHootHide.shootAndHide, new CoverSearchDefenceData(0f), PointsArrayType.byShootType, true, new Il2CppSystem.Nullable<int>(), new Il2CppSystem.Nullable<int>());
            return BotOwner.BotsGroup.CoverPointMaster.GetCoverPointMain(coverSearchData, true);
        }

        public virtual bool ShouldEndPatrol()
        {
            if (BotOwner.PeaceLook.HaveActions())
            {
                return true;
            }

            return false;
        }

        public virtual bool IsDogFighting()
        {
            return BotOwner.DogFight.DogFightState > BotDogFightStatus.none;
        }

        public virtual bool EndGoToLootTarget()
        {
            var state = McsBotPlayerData;
            if (state == null || !state.IsLooting || state.LootingTarget == null || state.MoveResetRequested)
            {
                if (NavBridge.IsApproaching)
                {
                    NavBridge.Cancel();
                }

                _currentMoveTarget = null;
                _nextLootingCheckTime = Time.time + 1f;
                _nextUpdatePosTime = 0f;
                return true;
            }

            if (CanShootNow() || IsApproachingThreat())
            {
                state.FinishLoot(false);
                _nextUpdatePosTime = 0f;
                return true;
            }
            if (!NavBridge.IsCrossing && !state.KeepLootAfterContact())
            {
                BotOwner.StopMove();
                _currentMoveTarget = null;
                _nextUpdatePosTime = 0f;
                return true;
            }
            if (state.IsTaskRunning || NavBridge.IsCrossing)
            {
                RefreshStuckTimer();
                return false;
            }
            if (BotOwner.GoToSomePointData.IsCome())
            {
                // Replan intermediate waypoints; leave the final interaction to Update().
                if (Time.time < _nextUpdatePosTime || !state.TryGetLootPosition(out var pos))
                {
                    return false;
                }

                var distance = Vector3.Distance(BotOwner.Position, pos);
                if (distance <= 3f)
                {
                    return false;
                }

                if (state.LootApproachStalled(BotOwner.Position, distance, Time.time, NavBridge.GetRemainingDistance(BotOwner, pos)))
                {
                    state.FinishLoot(true);
                    _currentMoveTarget = null;
                }
                return true;
            }
            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            return false;
        }

        protected bool TryApproachLoot(float time)
        {
            var state = McsBotPlayerData;
            if (state.IsTaskRunning)
            {
                return false;
            }

            if (state.TryGetLootPosition(out var position))
            {
                if (_lastTargetPos != position)
                {
                    _nextUpdatePosTime = 0f;
                }

                if (Vector3.Distance(BotOwner.Position, position) <= 3f)
                {
                    if (NavBridge.IsApproaching)
                    {
                        NavBridge.Cancel();
                    }

                    return true;
                }
                if (TryRefreshCommonTarget(position, time))
                {
                    ApplyMovePoint();
                    return true;
                }
                if (NavBridge.CoolingDown || _currentMoveRetries is > 0 and < 5)
                {
                    return false;
                }
            }
            if (NavBridge.IsApproaching)
            {
                NavBridge.Cancel();
            }

            _currentMoveTarget = null;
            state.FinishLoot(true);
            _currentMoveRetries = 0;
            _nextUpdatePosTime = 0f;
            return false;
        }

        public virtual bool ShouldShootImmediately()
        {
            try
            {
                var goalEnemy = BotOwner.Memory.GoalEnemy;
                var flag = ((goalEnemy != null && goalEnemy.Distance < BotOwner.Settings.FileSettings.Shoot.SHOOT_IMMEDIATELY_DIST) || BotOwner.BotsGroup.AnyBodyShootImmediately) && goalEnemy.CanShoot && Time.time - goalEnemy.AddTime < 5f;
                var isActive = BotOwner.WeaponManager.UnderbarrelLauncherController.IsActive;
                BotOwner.BotsGroup.AnyBodyShootImmediately = flag || isActive;
                return BotOwner.BotsGroup.AnyBodyShootImmediately;
            }
            catch
            {
                return false;
            }
        }

        public virtual bool IsShootFromCoverConditionAllFine()
        {
            if (!BotOwner.Memory.IsInCover)
            {
                return false;
            }
            if (!BotOwner.LookSensor.EnoughDistToShoot(out var flag))
            {
                return false;
            }
            if (!BotOwner.Memory.CurCustomCoverPoint.CanShootToTargetCast(BotOwner, BotOwner.Settings.FileSettings.Cover.DELTA_SEEN_FROM_COVE_LAST_POS))
            {
                return false;
            }
            if (BotOwner.WeaponManager.Stationary.ShallEndShootFromCurrent())
            {
                return false;
            }
            return true;
        }

        public virtual bool GetCrossPoint(EnemyInfo enemy)
        {
            var nearestDoor = BotOwner.NearDoorData.GetNearestDoor();
            if (nearestDoor == null)
            {
                return false;
            }
            var position = BotOwner.Transform.position;
            var currPosition = enemy.IsVisible ? enemy.CurrPosition : enemy.PersonalLastPos;
            var gclass = new SegmentPoints(position, currPosition);
            var vector = nearestDoor.SegmentOpen.b - nearestDoor.SegmentOpen.a;
            var vector2 = nearestDoor.SegmentOpen.a - vector * 0.1f;
            var vector3 = nearestDoor.SegmentOpen.b + vector * 0.1f;
            return Tools.HasCrossPoint(gclass.a, gclass.b, vector2, vector3);
        }

        public virtual bool CannotSeeEnemy(EnemyInfo info)
        {
            if (info == null)
            {
                return false;
            }
            var vector = info.EnemyLastPositionReal + Vector3.up * 1.6f;
            return !Physics.Linecast(BotOwner.WeaponRoot.position, vector, out var raycastHit, LayersMaskController.HighPolyWithTerrainMask);
        }

        public virtual bool CanShootNow()
        {
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            return goalEnemy != null && goalEnemy.CanShoot && goalEnemy.IsVisible;
        }

        public virtual bool ShootNow()
        {
            return BotOwner.Memory.GoalEnemy.CanShoot && BotOwner.Memory.GoalEnemy.IsVisible;
        }

        public virtual bool EndShootFromPlace()
        {
            if (!BotOwner.Memory.HaveEnemy)
            {
                return true;
            }
            if (BotOwner.DogFight.ShallStartCauseHavePlace())
            {
                return true;
            }
            if (!ShootNow())
            {
                return true;
            }
            if (WasHitRecently(5f))
            {
                return true;
            }
            if (_nextShootTime < Time.time)
            {
                _nextShootTime = Time.time + 3f;
                if (BotOwner.BotLay.CanShootPos(BotOwner.Memory.GoalEnemy, true, false))
                {
                    return true;
                }
            }
            return false;
        }

        public virtual bool EndShootFromCover()
        {
            if (!BotOwner.Memory.IsInCover)
            {
                return true;
            }

            if (!BotOwner.LookSensor.EnoughDistToShoot(out var enough))
            {
                return true;
            }
            if (!BotOwner.Memory.CurCustomCoverPoint.CanShootToTargetCast(BotOwner, BotOwner.Settings.FileSettings.Cover.DELTA_SEEN_FROM_COVE_LAST_POS))
            {
                return true;
            }
            if (BotOwner.WeaponManager.Stationary.ShallEndShootFromCurrent())
            {
                return true;
            }
            return false;
        }

        public virtual bool EndGoToEnemy()
        {
            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }
            if (BotOwner.DogFight.ShallStartCauseHavePlace())
            {
                return true;
            }
            if (IsEnemyPosLost())
            {
                return true;
            }
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (!(BotOwner.DogFight.DogFightState > BotDogFightStatus.none) && goalEnemy != null && (!goalEnemy.IsVisible || !goalEnemy.CanShoot))
            {
                return false;
            }
            return true;
        }

        public virtual bool IsEnemyPosLost()
        {
            if (BotOwner.Memory.GoalEnemy?.IsVisible == true)
            {
                return false;
            }

            if (Time.time - BotOwner.Memory.LastEnemyTimeSeen > 5f)
            {
                if (Time.time - BotOwner.Memory.LastEnemyTimeSeen > 10f && !IsApproachingThreat())
                {
                    BotOwner.Memory.GoalEnemy = null;
                }
                return true;
            }
            return false;
        }

        public virtual bool EndShootToSmoke()
        {
            if (!BotOwner.SmokeGrenade.ShallShoot())
            {
                return true;
            }
            return false;
        }

        public virtual bool EndRunToEnemy()
        {
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (McsBotPlayerData == null || !CanRushEnemy(goalEnemy) || CanShootNow()
                || McsBotPlayerData.HasAnyIntent(Classification.TravelTaskIntents))
            {
                return true;
            }

            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            if (BotOwner.DogFight.ShallStartCauseHavePlace())
            {
                return true;
            }
            return BotOwner.Mover.IsComeTo(BotOwner.Settings.FileSettings.Move.REACH_DIST, false, null);
        }

        public virtual bool EndShootFromStationary()
        {
            if (IsEnemyPosLost())
            {
                if (BotOwner.Medecine.FirstAid.Have2Do)
                {
                    return true;
                }
                if (BotOwner.Medecine.SurgicalKit.HaveWork)
                {
                    return true;
                }
            }
            var curLink = BotOwner.WeaponManager.Stationary.CurLink;
            if (curLink == null)
            {
                return true;
            }
            if (!curLink.HaveAmmo())
            {
                return true;
            }
            if (!curLink.IsFree(BotOwner.Id))
            {
                return true;
            }
            if (BotOwner.Memory.HaveEnemy && !BotOwner.WeaponManager.Stationary.IsEnemyAtSector(BotOwner.WeaponManager.Stationary.CurLink))
            {
                return true;
            }
            if (!BotOwner.Memory.HaveEnemy)
            {
                ScanSector(curLink);
            }
            return false;
        }

        public virtual bool EndGoToExfiltrationPoint()
        {
            if (IsApproachingThreat())
            {
                return true;
            }

            if (McsBotPlayerData == null)
            {
                return true;
            }

            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            if (Time.time - BotOwner.Mover._lastTimePosChanged > 30f)
            {
                BotOwner.StopMove();
                BotOwner.Mover.AllowTeleport();
                NavBridge.Trace(BotOwner, "exfilTeleportFallback", BotOwner.Position, BotOwner.PatrollingData.ExfiltrationData.CachedExfiltrationPoint.Position, true);
                BotOwner.GetPlayer.Teleport(BotOwner.PatrollingData.ExfiltrationData.CachedExfiltrationPoint.Position, true);
                var playerPosition = McsBotPlayerData.Player.Position;
                BotOwner.Mover._lastGoodCastPoint = BotOwner.Mover._prevSuccessLinkedFrom = BotOwner.Mover._prevLinkPos = BotOwner.Mover.PositionOnWayInner = playerPosition;
                BotOwner.Mover._lastGoodCastPointTime = Time.time;
                BotOwner.Mover._prevPosLinkedTime = 0f;
                var deltaMove = playerPosition - BotOwner.Mover._prevSuccessLinkedFrom;
                BotOwner.Mover.SetPlayerToNavMesh(playerPosition, deltaMove, out var _);
                BotOwner.Mover.RecalcWay();
                BotOwner.Mover.Pause = true;
                UpdateCommonMoveTarget(BotOwner.PatrollingData.ExfiltrationData.CachedExfiltrationPoint.Position, out float nextTime);
                if (_currentMoveTarget.HasValue)
                {
                    BotOwner.GoToSomePointData.SetPoint(_currentMoveTarget.Value);
                }
                return true;
            }
            return false;
        }

        public virtual bool IsWannaLeave()
        {
            if (BotOwner.Boss.IamBoss || BotOwner.BotFollower == null || BotOwner.BotFollower.BossToFollow == null)
            {
                return BotOwner.Exfiltration.WannaLeave();
            }
            IPlayer player = BotOwner.BotFollower.BossToFollow.Player();
            if (player != null && player.AIData != null && !(player.AIData.BotOwner == null) && player.AIData.BotOwner.Exfiltration != null)
            {
                return player.AIData.BotOwner.Exfiltration.WannaLeave();
            }
            return BotOwner.Exfiltration.WannaLeave();
        }

        public virtual bool EndMeleeAttack()
        {
            var weaponManager = BotOwner.WeaponManager;
            if (weaponManager == null)
            {
                return true;
            }

            var meleeData = weaponManager.Melee;
            if (meleeData == null)
            {
                return true;
            }

            var goalEnemy = BotOwner.Memory.GoalEnemy;

            if (goalEnemy == null)
            {
                return true;
            }

            if (meleeData.ShallEndRun)
            {
                return true;
            }

            if (weaponManager.HaveBullets)
            {
                return true;
            }

            if ((Time.time - goalEnemy.PersonalLastSeenTime) > 5f)
            {
                return true;
            }

            if (IsEnemyPosLost())
            {
                return true;
            }

            if (Tools.IsReloading(BotOwner))
            {
                return true;
            }

            if (!weaponManager.IsMelee)
            {
                return true;
            }

            return false;
        }

        public virtual EquipmentSlot CheckWeaponSwitch(bool forceRefresh = false)
        {
            var weaponManager = BotOwner.WeaponManager;
            if (weaponManager == null || weaponManager.Selector == null)
            {
                return EquipmentSlot.FirstPrimaryWeapon;
            }

            var currentSlot = weaponManager.Selector.EquipmentSlot;
            if (_nextWeaponSwitchTime > Time.time || IsWeaponBusy())
            {
                return currentSlot;
            }

            weaponManager.Selector.UpdateWeaponsList();
            var targetSlot = BotOwner.DetermineWeaponSlotByAmmo(currentSlot, out var total);
            if (targetSlot != currentSlot)
            {
                BotOwner.TryChangeWeaponSlot(targetSlot);
                _nextWeaponSwitchTime = Time.time + WEAPON_SWITCH_COOLDOWN;
            }
            else if (forceRefresh)
            {
                BotOwner.TryChangeWeaponSlot(currentSlot);
                _nextWeaponSwitchTime = Time.time + WEAPON_SWITCH_COOLDOWN;
            }

            return targetSlot;
        }

        public virtual bool ShouldUseMeleeAttack()
        {
            if (_nextMeleeCheckTime > Time.time)
            {
                return false;
            }

            var weaponManager = BotOwner.WeaponManager;
            if (weaponManager == null)
            {
                return false;
            }

            var targetSlot = CheckWeaponSwitch();
#if DEBUG
            // McsLogger.LogWarning($"目标武器类型: {targetSlot}");
#endif
            _nextMeleeCheckTime = Time.time + 0.5f;

            if (targetSlot == EquipmentSlot.Scabbard && weaponManager.IsMelee)
            {
                return true;
            }

            if (targetSlot == EquipmentSlot.Scabbard && !weaponManager.Selector.CanChangeToMeleeWeapons)
            {
                return false;
            }

            if (targetSlot == EquipmentSlot.Scabbard && !weaponManager.HaveBullets)
            {
                return true;
            }
            return false;
        }

        public virtual bool ShouldTryVault()
        {
            if (BotOwner.GetPlayer == null || BotOwner.GetPlayer.VaultingComponent == null || BotOwner.GetPlayer.VaultingGameplayRestrictions == null)
            {
                return false;
            }

            if (!BotOwner.Mover.HasPathAndNoComplete)
            {
                return false;
            }

            if (!BotOwner.GetPlayer.VaultingGameplayRestrictions.CanVaulting())
            {
                return false;
            }

            return true;
        }

        public virtual bool TryVault()
        {
            if (!CheckForVaultableObstacle(out var obstaclePoint))
            {
                return false;
            }

            if (BotOwner.GetPlayer.MovementContext.IsSprintEnabled)
            {
                BotOwner.Mover.Sprint(false);
            }

            VaultAim.FaceYaw(BotOwner, obstaclePoint - BotOwner.Position);

            var vaultingComponent = BotOwner.GetPlayer.VaultingComponent == null ? null : BotOwner.GetPlayer.VaultingComponent.TryCast<VaultingComponent>();
            vaultingComponent?.Tick();

            if (!VaultAim.TryAlign(BotOwner, vaultingComponent, obstaclePoint - BotOwner.Position)
                || vaultingComponent?.VaultingModelDebug?.ObstacleCalculatorModelDebug?.TargetCollider == null)
            {
                return false;
            }

            var tryResult = false;
            NavGapExecutor.McsVaultScope = true;
            try
            {
                tryResult = BotOwner.GetPlayer.VaultingComponent.TryVaulting();
            }
            finally
            {
                NavGapExecutor.McsVaultScope = false;
            }

            if (tryResult)
            {
                BotOwner.GetPlayer.OnVaulting();
                return true;
            }

            var toObstacle = obstaclePoint - BotOwner.Position;
            toObstacle.y = 0f;
            if (toObstacle.magnitude <= 0.8f)
            {
                NavGapExecutor.BlacklistVault(obstaclePoint, false);
            }

            return false;
        }

        public virtual void TryJump()
        {
            var movementContext = BotOwner.GetPlayer?.MovementContext;
            if (movementContext == null)
            {
                return;
            }

            movementContext.TryJump();
        }

        public virtual bool CheckForVaultableObstacle(out Vector3 obstaclePoint)
        {
            if (PlayerVaultHints.TryFind(BotOwner.Position, BotOwner.Mover.NormDirCurPoint, out var hint)
                && ProbeVaultableObstacle(hint.Forward, out obstaclePoint))
            {
                return true;
            }

            if (ProbeVaultableObstacle(BotOwner.GetPlayer.MovementContext.PlayerRealForward, out obstaclePoint))
            {
                return true;
            }

            if (ProbeVaultableObstacle(BotOwner.Mover.NormDirCurPoint, out obstaclePoint))
            {
                return true;
            }

            if (_currentMoveTarget.HasValue && ProbeVaultableObstacle(_currentMoveTarget.Value - BotOwner.Position, out obstaclePoint))
            {
                return true;
            }

            obstaclePoint = default;
            return false;
        }

        private bool ProbeVaultableObstacle(Vector3 axis, out Vector3 obstaclePoint)
        {
            obstaclePoint = default;
            axis.y = 0f;
            if (axis.sqrMagnitude < 0.01f)
            {
                return false;
            }
            axis.Normalize();

            var position = BotOwner.Position;
            var found = false;
            var nearest = float.MaxValue;

            for (var height = 0.5f; height <= 1.4f; height += 0.3f)
            {
                var origin = position + Vector3.up * height - axis * VAULT_PROBE_BACKOFF;
                if (!Physics.SphereCast(origin, 0.1f, axis, out var hit, VAULT_PROBE_BACKOFF + 1.5f, LayersMaskController.PlayerStaticCollisionsMask)
                    || hit.collider == null)
                {
                    continue;
                }

                if (hit.distance < VAULT_PROBE_BACKOFF)
                {
                    continue;
                }

                if (hit.normal.y > 0.7f)
                {
                    continue;
                }

                if (hit.distance < nearest)
                {
                    nearest = hit.distance;
                    obstaclePoint = hit.point;
                    found = true;
                }
            }

            if (!found || NavGapExecutor.IsVaultBlacklisted(obstaclePoint))
            {
                return false;
            }

            var maxHeight = Singleton<GlobalConfiguration>.Instance.VaultingSettings.MovesSettings.ClimbSettings.MoveRestrictions.MaxHeight;
            return NavGapDetector.CanCrossFace(obstaclePoint, axis, position.y, maxHeight);
        }

        public virtual void UpdateLeadNearMoveTarget(Vector3? leadPos, out float nextUpdateTime)
        {
            if (!leadPos.HasValue)
            {
                nextUpdateTime = 1f;
                return;
            }

            // 普通跟随只在队长已获原生入厢登记时接近同一主盒，不产生任何开关代理意图。
            if (_followingLead && BotOwner.GetPlayer.Location == "laboratory" && McsBotPlayerData.LeadPlayer?.ExfiltrationPoint is { } lift
                && ExfilData.LiftName(lift.Settings?.Name) && ExfilData.FollowCabin(McsBotPlayerData, lift))
            {
                nextUpdateTime = 0.5f;
                _lastTargetPos = leadPos;
                _currentMoveTarget = null;
                _lastCalcCorners = null;
                var box = lift.GetComponent<BoxCollider>();
                if (ExfilData.InCabin(BotOwner.GetPlayer, lift, box))
                {
                    BotOwner.StopMove();
                    return;
                }
                if (ExfilData.CabinSill(lift.Settings.Name, box.bounds.center, out _, out var inside)
                    && ExfilData.FloorInBox(box, inside, out var floor) && NavBridge.Arrived(floor, inside, 0.3f)
                    && CanGetPathToRun(BotOwner.Position, floor, McsBotPlayerData, out var approach))
                {
                    _currentMoveTarget = GetPointAlongPathAtDistance(approach, 15f);
                }

                return;
            }

            if (TryUpdateFormationMoveTarget(leadPos.Value, out nextUpdateTime))
            {
                return;
            }

            var sqrDistanceToLead = BotOwner.Position.McsSqrDistance(leadPos.Value);
            if (sqrDistanceToLead <= TOO_CLOSE_FROM_LEAD_DISTANCE * TOO_CLOSE_FROM_LEAD_DISTANCE)
            {
                var awayDir = BotOwner.Position - leadPos.Value;
                awayDir.y = 0f;
                if (awayDir.sqrMagnitude < 0.0001f)
                {
                    awayDir = BotOwner.Transform.forward;
                    awayDir.y = 0f;
                }
                awayDir.Normalize();

                var retreatTarget = leadPos.Value + awayDir * (TOO_CLOSE_FROM_LEAD_DISTANCE + 1f);
                if (Tools.BetterDestination(0.8f, retreatTarget, out var betterDestination) && NavBridge.Arrived(betterDestination, retreatTarget, 0.8f))
                {
                    retreatTarget = betterDestination;
                }

                _lastTargetPos = leadPos;
                if (!CanGetPathToRun(BotOwner.Position, retreatTarget, McsBotPlayerData, out var retreat))
                {
                    nextUpdateTime = 0.25f;
                    return;
                }
                _currentMoveTarget = retreat[^1];
                nextUpdateTime = 0.2f;
                return;
            }

            if (_followingLead && _currentMoveTarget.HasValue && _lastTargetPos is Vector3 last && !BotOwner.GoToSomePointData.IsCome()
                && last.McsSqrDistance(leadPos.Value) < LEAD_POSITION_CHANGE_THRESHOLD * LEAD_POSITION_CHANGE_THRESHOLD)
            {
                nextUpdateTime = 1f;
                return;
            }

            _lastTargetPos = leadPos;
            var nearPos = Tools.GetPosNearTarget(leadPos.Value, BotOwner);
            if (!nearPos.HasValue)
            {
                nextUpdateTime = 0.25f;
                return;
            }

            var groundPos = TryProjectToGround(nearPos.Value);

            if (!CanGetPathToRun(BotOwner.Position, groundPos, McsBotPlayerData, out Vector3[] corners))
            {
                nextUpdateTime = 0.25f;
                return;
            }

            var newMoveTarget = GetPointAlongPathAtDistance(corners, 15f);
            _currentMoveTarget = newMoveTarget;
            nextUpdateTime = 1f;
        }

        public virtual bool TryUpdateFormationMoveTarget(Vector3 leadPos, out float nextUpdateTime)
        {
            nextUpdateTime = 1f;

            var mcsBotPlayerConfig = McsBotPlayerData?.McsAILeadPlayer?.McsBotPlayerConfig;
            if (mcsBotPlayerConfig == null)
            {
                return false;
            }

            if (!mcsBotPlayerConfig.EnableKeepFormation)
            {
                return false;
            }

            var leadPlayer = McsBotPlayerData?.LeadPlayer;
            if (leadPlayer == null)
            {
                return false;
            }

            var botIndex = Tools.GetMcsBotPlayerIndex(BotOwner.ProfileId, mcsBotPlayerConfig.FormationSequentialFill);
            if (botIndex < 5)
            {
                return false;
            }

            var predictedPos = leadPos + leadPlayer.Velocity * 2;
            if (NavMesh.SamplePosition(predictedPos, out var hit, 1f, -1) && Mathf.Abs(hit.position.y - leadPos.y) <= 0.65f)
            {
                predictedPos = hit.position;
            }
            else
            {
                predictedPos = leadPos;
            }

            var target = Tools.ComputeTarget(leadPlayer, predictedPos, botIndex, Tools.ParseFormationMatrix(mcsBotPlayerConfig.FormationMatrix), mcsBotPlayerConfig.FormationSpacing);
            if (!target.HasValue)
            {
                return false;
            }

            var groundPos = TryProjectToGround(target.Value);
            _lastTargetPos = leadPos;

            if (!CanGetPathToRun(BotOwner.Position, groundPos, McsBotPlayerData, out Vector3[] corners))
            {
                nextUpdateTime = 0.25f;
                return true;
            }

            var newMoveTarget = GetPointAlongPathAtDistance(corners, 15f);
            _currentMoveTarget = newMoveTarget;
            nextUpdateTime = 0.2f;
            return true;
        }

        public virtual void UpdateEscortMoveTarget(Vector3? escortPos, out float nextUpdateTime)
        {
            _followingLead = false;
            if (McsBotPlayerData == null)
            {
                nextUpdateTime = 1f;
                return;
            }

            if (!escortPos.HasValue)
            {
                nextUpdateTime = 0.25f;
                return;
            }

            if (_lastTargetPos != escortPos)
            {
                _lastTargetPos = escortPos;
                _lastCalcCorners = null;
                _currentMoveRetries = 0;
                _currentMoveTarget = null;
            }

            var groundPos = BotOwner.Position;
            if (ExfilData.LiftName(McsBotPlayerData.EscortExit) && McsBotPlayerData.EscortZone is ExfilData lift
                && lift.ReadyToFollow(McsBotPlayerData) && ExfilData.InCabin(BotOwner.GetPlayer, lift.ExfiltrationPoint, lift.ExfiltrationPoint.GetComponent<BoxCollider>()))
            {
                _currentMoveTarget = groundPos;
                _lastCalcCorners = [groundPos];
                nextUpdateTime = 0.25f;
                return;
            }
            // 过水道后执行器会触发重新规划，先保留实际接触位置供 EndEscort 复核。
            if (McsBotPlayerData.EscortZone is TransitData { SurveyName: not null } survey && survey.SurveyArrived(McsBotPlayerData))
            {
                _currentMoveTarget = groundPos;
                _lastCalcCorners = [groundPos];
                nextUpdateTime = 0.25f;
                return;
            }
            // 登车只执行一次。动作已结束时先交给 EndEscort 核实，禁止普通寻路重新投影到车下。
            if (McsBotPlayerData.EscortExit == "EXFIL_Train" && (McsBotPlayerData.BoardingTrain || McsBotPlayerData.TrainExit == null
                || NavBridge.Arrived(groundPos, escortPos.Value, 2f)))
            {
                _currentMoveTarget = groundPos;
                _lastCalcCorners = [groundPos];
                nextUpdateTime = 0.5f;
                return;
            }
            McsBotPlayerData.ClearanceStop = null;
            if (TrapAvoidanceMgr.FlareExit(BotOwner.GetPlayer.Location, McsBotPlayerData.EscortExit)
                && TrapAvoidanceMgr.Current?.HasClearance(BotOwner, McsBotPlayerData.EscortExit) != true)
            {
                McsBotPlayerData.EscortStop = null;
                var stop = groundPos;
                if (TrapAvoidanceMgr.Current is { } traps && NavBridge.TryLeg(groundPos, escortPos.Value, out var original)
                    && traps.TryBoundary(BotOwner, original, out var boundary))
                {
                    stop = boundary;
                }
                else if (McsBotPlayerData.EscortZone is ExfilData waiting && McsBotPlayerData.HasIntent(Intents.ShouldEscort)
                    && !CanShootNow() && !IsApproachingThreat() && NavBridge.GroundEntry(BotOwner, waiting, groundPos, out var approach)
                    && waiting.Outside(approach[^1], 2f) && NavGapDetector.CanStand(approach[^1]))
                {
                    McsBotPlayerData.ClearanceStop = approach[^1];
                    _lastCalcCorners = approach;
                    _currentMoveTarget = GetPointAlongPathAtDistance(approach, 15f);
                    nextUpdateTime = 0.8f;
                    return;
                }
                McsBotPlayerData.ClearanceStop = stop;
                escortPos = stop;
            }
            else if (McsBotPlayerData.EscortZone is ExfilData or TransitData && McsBotPlayerData.EscortStop is Vector3 reserved
                && McsBotPlayerData.EscortZone.Outside(reserved, 2f) && !TrapAvoidanceMgr.Blocked(reserved, reserved, BotOwner))
            {
                escortPos = reserved;
            }
            else
            {
                McsBotPlayerData.EscortStop = null;
            }

            if ((McsBotPlayerData.ClearanceStop.HasValue || McsBotPlayerData.EscortStop.HasValue)
                && NavBridge.Arrived(groundPos, escortPos.Value, 0.35f))
            {
                BotOwner.StopMove();
                _lastCalcCorners = [groundPos];
                _currentMoveTarget = groundPos;
                nextUpdateTime = 1f;
                return;
            }
            if (!CanGetPathToRun(groundPos, escortPos.Value, McsBotPlayerData, out Vector3[] corners))
            {
                McsBotPlayerData.EscortStop = null;
                nextUpdateTime = McsBotPlayerData.EscortZone != null && _currentMoveRetries > 0
                    ? NavBridge.EscortRetryDelay(_currentMoveRetries) : 0.25f;
                return;
            }

            if (McsBotPlayerData.ClearanceStop == null && McsBotPlayerData.EscortZone is ExfilData or TransitData)
            {
                var zone = McsBotPlayerData.EscortZone;
                var entering = McsBotPlayerData.EscortStop == null && !zone.Inside(groundPos)
                    && (zone.Inside(corners[^1]) || zone.Crosses(corners));
                var blocked = entering && !NavBridge.IsCrossing && corners.Length > 1
                    && TrapAvoidanceMgr.Current?.ClearDetour(BotOwner, corners, McsBotPlayerData.EscortExit ?? string.Empty) == false;
                var signal = TrapAvoidanceMgr.FlareExit(BotOwner.GetPlayer.Location, McsBotPlayerData.EscortExit);
                if (entering && (blocked || (signal
                    ? zone is not ExfilData exit || exit.ExfiltrationPoint?.GetComponent<BoxCollider>() is not { } signalBox
                        || !exit.GroundExitReady(McsBotPlayerData, signalBox, escortPos.Value)
                    : !zone.ReadyToFollow(McsBotPlayerData))))
                {
                    // 长路线已分段连通时只走区外前缀，靠近后再从当前位置复核等候点。
                    if (!blocked && !NavBridge.IsCrossing && zone.CanAdvanceOutside(corners, 15f))
                    {
                        var step = GetPointAlongPathAtDistance(corners, 15f);
                        if (zone.Outside(step, 2f) && (escortPos.Value - step).sqrMagnitude > 625f)
                        {
                            McsBotPlayerData.EscortStop = _currentMoveTarget = step;
                            McsBotPlayerData.RetryEscortStop = false;
                            McsBotPlayerData.NextEscortReview = Time.time + 1f;
                            nextUpdateTime = 0.5f;
                            return;
                        }
                    }
                    // 若特殊动作直接落入触发区，等放行后重新规划，不能把跨越段当作步行路径。
                    var crossing = NavBridge.IsCrossing;
                    if (crossing)
                    {
                        NavBridge.Cancel();
                    }

                    McsBotPlayerData.RetryEscortStop = false;
                    if (crossing || !zone.Inside(corners[^1]) || !zone.TryWaitPoint(McsBotPlayerData, corners, out var wait))
                    {
                        // 暂无合适站位时留在安全地面，保留指令，限频重选。
                        if (TrapAvoidanceMgr.Blocked(groundPos, groundPos, BotOwner) || !NavGapDetector.Supported(groundPos, out _))
                        {
                            BotOwner.StopMove();
                            McsBotPlayerData.RemoveIntent(Intents.ShouldEscort);
                            McsBotPlayerData.TargetPos = _currentMoveTarget = null;
                            BotOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
                            nextUpdateTime = 0.5f;
                            return;
                        }
                        wait = groundPos;
                        McsBotPlayerData.RetryEscortStop = true;
                        McsBotPlayerData.NextEscortReview = Time.time + 3f;
                    }
                    McsBotPlayerData.EscortStop = wait;
                    if (NavBridge.Arrived(groundPos, wait, 0.35f))
                    {
                        corners = [groundPos];
                    }
                    else if (!NavBridge.TryLeg(groundPos, wait, out corners))
                    {
                        McsBotPlayerData.EscortStop = _currentMoveTarget = null;
                        nextUpdateTime = 0.5f;
                        return;
                    }
                    _lastCalcCorners = corners;
                }
                if (McsBotPlayerData.EscortStop.HasValue && (zone.Crosses(corners) || corners.Length > 1
                    && TrapAvoidanceMgr.Current?.ClearDetour(BotOwner, corners, string.Empty) == false))
                {
                    if (NavBridge.IsCrossing)
                    {
                        NavBridge.Cancel();
                    }

                    BotOwner.StopMove();
                    McsBotPlayerData.EscortStop = _currentMoveTarget = null;
                    _lastCalcCorners = null;
                    nextUpdateTime = 0.5f;
                    return;
                }
            }
            var newMoveTarget = GetPointAlongPathAtDistance(corners, 15f);
            _currentMoveTarget = newMoveTarget;
            nextUpdateTime = McsBotPlayerData.EscortZone is TransitData bus && bus.IsCustomsBus(BotOwner.GetPlayer.Location)
                && !NavBridge.IsCrossing ? 0.8f : 0.2f;
        }

        public virtual void UpdateCommonMoveTarget(Vector3? targetPos, out float nextUpdateTime)
        {
            _followingLead = false;
            if (McsBotPlayerData == null)
            {
                nextUpdateTime = 1f;
                return;
            }

            if (!targetPos.HasValue)
            {
                nextUpdateTime = 0.25f;
                return;
            }

            if (_lastTargetPos != targetPos)
            {
                _lastTargetPos = targetPos;
                _lastCalcCorners = null;
                _currentMoveRetries = 0;
                _currentMoveTarget = null;
            }

            var startGroundPos = BotOwner.Position;
            var targetGroundPos = (McsBotPlayerData.D2Switch != null || McsBotPlayerData.LabDevice != null) && McsBotPlayerData.TargetPos == targetPos
                ? targetPos.Value : TryProjectToGround(targetPos.Value);

            if (!CanGetPathToRun(startGroundPos, targetGroundPos, McsBotPlayerData, out Vector3[] corners))
            {
                nextUpdateTime = McsBotPlayerData.D2Switch != null && _currentMoveRetries > 0
                    ? NavBridge.EscortRetryDelay(_currentMoveRetries) : 0.25f;
                return;
            }

            var newMoveTarget = GetPointAlongPathAtDistance(corners, 30f);
            _currentMoveTarget = newMoveTarget;
            nextUpdateTime = 1f;
        }

        public virtual bool CanGetPathToRun(Vector3 startPos, Vector3 targetPos, McsBotPlayerData mcsBotPlayerData, out Vector3[] corners)
        {
            corners = null;
            if (NavBridge.IsCrossing && Time.time - NavBridge.CrossingSince >= NAV_CROSSING_MIN_LIFETIME
                && NavBridge.ShouldAbort(targetPos))
            {
                NavBridge.CancelFor(NAV_CROSSING_RETRY_COOLDOWN);
            }

            if (NavBridge.IsCrossing)
            {
                corners = NavBridge.Way;
                return true;
            }

            if (mcsBotPlayerData?.LabDevice != null && mcsBotPlayerData.TargetPos == targetPos
                && (mcsBotPlayerData.LabDeadline > 0f || NavBridge.Arrived(BotOwner.Position, targetPos, 0.35f)))
            {
                _lastCalcCorners = corners = [BotOwner.Position];
                _currentMoveRetries = 0;
                return true;
            }
            var path = new NavMeshPath();
            NavMesh.CalculatePath(startPos, targetPos, -1, path);
            var travel = !CanShootNow() && !IsApproachingThreat();
            var bus = !_followingLead && mcsBotPlayerData?.EscortStop == null && mcsBotPlayerData?.TargetPos == targetPos
                ? mcsBotPlayerData.EscortZone as TransitData : null;
            if (bus?.IsCustomsBus(BotOwner.GetPlayer.Location) != true)
            {
                bus = null;
            }

            var box = bus?.BusTrigger(BotOwner.GetPlayer.Location);
            if (box != null && bus.ReadyToFollow(mcsBotPlayerData) && BotOwner.GetPlayer.MovementContext.IsGrounded
                && (bus.OnBusFloor(BotOwner, box, startPos) || TransitData.OnShoulder(BotOwner, box, targetPos)))
            {
                mcsBotPlayerData.TargetPos = startPos;
                _lastCalcCorners = corners = [startPos];
                _currentMoveRetries = 0;
                return true;
            }
            var d2Target = mcsBotPlayerData?.D2Switch != null && mcsBotPlayerData.TargetPos == targetPos && !_followingLead;
            if (bus == null && travel && (_followingLead || mcsBotPlayerData?.TrainExit == null) && (d2Target ? mcsBotPlayerData.ProxyTargetId == SwitchData.D2Button
                && NavBridge.TryPanelGap(BotOwner, targetPos, path) : NavBridge.TryPlanStepDown(BotOwner, targetPos, path)))
            {
                _currentMoveRetries = 0;
                _lastCalcCorners = null;
                corners = NavBridge.Way;
                return true;
            }

            if (NavBridge.TryRoute(BotOwner, startPos, targetPos, path, travel, out corners, bus, box))
            {
                _currentMoveRetries = 0;
                _lastCalcCorners = NavBridge.IsCrossing ? null : corners;
                return true;
            }
            _lastCalcCorners = null;
            _currentMoveTarget = null;
            if (_followingLead || NavBridge.CoolingDown || !travel)
            {
                return false;
            }

            if (_lastTargetPos != mcsBotPlayerData.TargetPos && mcsBotPlayerData.LootingTarget == null)
            {
                return false;
            }

            if (++_currentMoveRetries < 5 || !mcsBotPlayerData.TargetPos.HasValue
                || mcsBotPlayerData.TargetPos != _lastTargetPos || mcsBotPlayerData.IsTaskRunning)
            {
                return false;
            }

            if (mcsBotPlayerData.HasIntent(Intents.ShouldClearArea))
            {
                mcsBotPlayerData.ClearAreaIndex++;
                _currentMoveRetries = 0;
            }
            else if (mcsBotPlayerData.HasAnyIntent(Intents.ShouldGoToPoint, Intents.ShouldEscort, Intents.ShouldEscortToBtr,
                Intents.ShouldInteractionProxyAction, Intents.ShouldQuestProxyAction, Intents.ShouldStationaryWeaponProxyAction))
            {
                NavBridge.ReportAbandoned(BotOwner, targetPos);
                mcsBotPlayerData.RemoveIntent(Intents.ShouldGoToPoint, Intents.ShouldEscort, Intents.ShouldEscortToBtr,
                    Intents.ShouldInteractionProxyAction, Intents.ShouldQuestProxyAction, Intents.ShouldStationaryWeaponProxyAction);
                mcsBotPlayerData.TargetPos = null;
                mcsBotPlayerData.ProxyTargetId = null;
                _currentMoveRetries = 0;
                BotOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.Negative });
            }
            return false;
        }

        protected void UpdateFastOpenDoor()
        {
            var time = Time.time;
            if (_nextFastOpenDoorCheckTime > time)
            {
                return;
            }
            _nextFastOpenDoorCheckTime = time + 0.25f;

            var mcsBotPlayerData = McsBotPlayerData;
            if (mcsBotPlayerData == null)
            {
                return;
            }

            if (mcsBotPlayerData.FastOpenDoor != null && time <= mcsBotPlayerData.FastOpenDoorEndTime)
            {
                return;
            }

            mcsBotPlayerData.TryFinishFastOpenDoor();

            var targetPoint = Tools.GetMoveTargetPoint(BotOwner);
            if (!targetPoint.HasValue || BotOwner.SqrDistHorizontal(targetPoint.Value) <= 0.01f)
            {
                return;
            }

            var doorLinks = BotOwner.NearDoorData.CurrentDoorLinks();
            if (doorLinks.Count == 0)
            {
                return;
            }

            var botPosition = BotOwner.Position;
            var sqrTriggerDist = FAST_OPEN_DOOR_TRIGGER_DIST * FAST_OPEN_DOOR_TRIGGER_DIST;
            for (var linkIndex = 0; linkIndex < doorLinks.Count; linkIndex++)
            {
                var doorLink = doorLinks[linkIndex];
                var door = doorLink?.Door;
                if (door == null || door.DoorState != EDoorState.Shut)
                {
                    continue;
                }

                if (botPosition.McsSqrDistance(doorLink.MidOpen) > sqrTriggerDist)
                {
                    continue;
                }

                if (mcsBotPlayerData.FastOpenDoorCooldowns.TryGetValue(door.Id, out var cooldownTime) && time < cooldownTime)
                {
                    continue;
                }

                if (!IsMoveDirectionCrossingDoorOpen(botPosition, targetPoint.Value, doorLink))
                {
                    continue;
                }

                FastOpenDoor(door, time);
                return;
            }
        }

        private bool IsMoveDirectionCrossingDoorOpen(Vector3 botPosition, Vector3 targetPoint, NavMeshDoorLink doorLink)
        {
            if (Mathf.Abs(botPosition.y - doorLink.MidOpen.y) > 3f)
            {
                return false;
            }

            var segmentOpen = doorLink.SegmentOpen;
            var openDir = segmentOpen.b - segmentOpen.a;
            var openA = segmentOpen.a - openDir * 0.1f;
            var openB = segmentOpen.b + openDir * 0.1f;

            return Tools.HasCrossPoint(botPosition, targetPoint, openA, openB);
        }

        private void FastOpenDoor(Door door, float time)
        {
            var player = BotOwner.GetPlayer;
            if (player == null || player.MovementContext.CanInteract != null)
            {
                return;
            }

            BotOwner.Mover.Sprint(false);
            if (!NavBridge.IsCrossing && !NavBridge.HasDetour && !IsApproachingThreat())
            {
                McsBotPlayerData.BeginDoorYield(door);
            }

            player.ExecuteInteraction(door, new InteractionResult(EInteractionType.Open));
            BotOwner.Mover.SprintPause(FAST_OPEN_DOOR_WINDOW);
            var mcsBotPlayerData = McsBotPlayerData;
            mcsBotPlayerData.FastOpenDoor = door;
            mcsBotPlayerData.FastOpenDoorEndTime = time + FAST_OPEN_DOOR_WINDOW;
            mcsBotPlayerData.FastOpenDoorCooldowns[door.Id] = time + 3.5f;
        }

        public virtual Vector3 GetPointAlongPathAtDistance(Vector3[] corners, float distance)
        {
            var accumulated = 0f;
            for (int i = 0; i < corners.Length - 1; i++)
            {
                var segLen = Vector3.Distance(corners[i], corners[i + 1]);
                if (accumulated + segLen >= distance)
                {
                    var t = (distance - accumulated) / segLen;
                    return Vector3.Lerp(corners[i], corners[i + 1], t);
                }
                accumulated += segLen;
            }
            return corners[corners.Length - 1];
        }

        public virtual Vector3 TryProjectToGround(Vector3 pos)
        {
            if (NavMesh.SamplePosition(pos, out var nearby, 0.4f, -1))
            {
                return nearby.position;
            }

            if (Physics.Raycast(pos + Vector3.up * 0.35f, Vector3.down, out var floor, 2.25f,
                LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore)
                && floor.normal.y >= 0.7f && NavMesh.SamplePosition(floor.point, out var hit, 0.6f, -1)
                && Mathf.Abs(hit.position.y - floor.point.y) <= 0.3f
                && (McsBotPlayerData?.HasIntent(Intents.ShouldGoToPoint) != true || NavBridge.Arrived(hit.position, pos, 0.9f)))
            {
                return hit.position;
            }

            return pos;
        }

        public virtual bool EndDeactivateMine()
        {
            if (IsApproachingThreat())
            {
                return true;
            }

            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            if (!BotOwner.BewarePlantedMine.CanDeactivate())
            {
                return true;
            }

            if (Time.time > _nextDeactivateCheckTime)
            {
                _currentDeactivateRetries += 1;
                _nextDeactivateCheckTime = Time.time + 1f;
            }

            if (_currentDeactivateRetries >= 15)
            {
                _currentDeactivateRetries = 0;
                return true;
            }
            return false;
        }

        public virtual bool EndRunAwayGrenade()
        {
            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            if (!BotOwner.BewareGrenade.McsShallRunAway())
            {
                return true;
            }

            if (BotOwner.Memory.IsInCover)
            {
                return true;
            }

            return false;
        }

        public virtual bool EndRunAwayArtillery()
        {
            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            if (!BotOwner.ArtilleryDangerPlace.ShallRunAway())
            {
                return true;
            }

            if (BotOwner.Memory.IsInCover)
            {
                return true;
            }

            return false;
        }

        public virtual bool EndRunAwayBTR()
        {
            if (BotOwner.Mover._lastTimePosChanged + 1f < Time.time)
            {
                CheckStuck();
            }

            if (!BotOwner.BewareBTR.ShallRunAway())
            {
                return true;
            }

            if (BotOwner.Memory.IsInCover)
            {
                return true;
            }

            return false;
        }

        public virtual bool EndFlashed()
        {
            if (!BotOwner.FlashGrenade.IsFlashed)
            {
                return true;
            }

            return false;
        }

        public virtual bool EndGoToExcuteProxyAction()
        {
            if (IsApproachingThreat())
            {
                return true;
            }

            if (McsBotPlayerData == null)
            {
                return true;
            }

            if (McsBotPlayerData.D2Switch != null && McsBotPlayerData.ProxyTargetId == SwitchData.D2Lever
                && _lastCalcCorners != null && Time.time >= _nextUpdatePosTime && NavBridge.D2Corner(BotOwner.Position, _lastCalcCorners))
            {
                return true;
            }

            if (!McsBotPlayerData.IsTaskRunning && BotOwner.GoToSomePointData.IsCome() && McsBotPlayerData.TargetPos.HasValue
                && (BotOwner.Position.McsSqrDistance(McsBotPlayerData.TargetPos.Value) > 9f || McsBotPlayerData.QuestZone?.Inside(BotOwner.Position) == false
                    || McsBotPlayerData.LabDevice != null && McsBotPlayerData.LabDeadline == 0f
                        && !NavBridge.Arrived(BotOwner.Position, McsBotPlayerData.TargetPos.Value, 0.6f)
                    || McsBotPlayerData.D2Switch != null && McsBotPlayerData.D2Deadline == 0f
                        && !NavBridge.Arrived(BotOwner.Position, McsBotPlayerData.TargetPos.Value, 0.6f)
                    || McsBotPlayerData.ProxyTargetId == NavBridge.PowerSwitchId && NavBridge.Arrived(McsBotPlayerData.TargetPos.Value, NavBridge.PowerSwitch, 0.5f)
                        && (!NavBridge.InPowerRoom(BotOwner.Position) || !NavBridge.Arrived(BotOwner.Position, McsBotPlayerData.TargetPos.Value, 0.65f))))
            {
                _nextUpdatePosTime = 0f;
                return true;
            }
            if (!McsBotPlayerData.HasAnyIntent(Intents.ShouldInteractionProxyAction, Intents.ShouldQuestProxyAction, Intents.ShouldStationaryWeaponProxyAction))
            {
                return true;
            }
            return false;
        }

        public virtual bool EndDropTargetLootLogic()
        {
            if (IsApproachingThreat())
            {
                return true;
            }

            if (McsBotPlayerData == null)
            {
                return true;
            }

            var haveItemsToDrop = BotOwner.ExternalItemsController.HaveItemsToDrop();
            if (!haveItemsToDrop)
            {
                McsBotPlayerData.RemoveIntent([Intents.ShouldDropTargetLoot]);
                _nextLootingCheckTime = Time.time + ENTER_COMMON_LOOTING_COODDOWN * 2;
                return true;
            }

            var mcsLeadPlayerPos = BotOwner.GetMcsLeadPlayerPos(McsBotPlayerData);
            var sqrDistance = BotOwner.Position.McsSqrDistance(mcsLeadPlayerPos);
            if (sqrDistance > 9f)
            {
                return true;
            }

            return false;
        }

        public void RefreshStuckTimer()
        {
            BotOwner.Mover._lastTimePosChanged = Time.time;
            _nextJumpCheckTime = float.MaxValue;
        }

        protected bool IsWeaponBusy()
        {
            var player = BotOwner.GetPlayer;
            return BotOwner.Medecine.Using || McsBotPlayerData?.IsTaskRunning == true || McsBotPlayerData?.NeedRestoreLootWeapon == true
                || Tools.IsReloading(BotOwner) || BotOwner.WeaponManager.Selector.IsChanging
                || BotOwner.WeaponManager.Grenades?.ThrowindNow == true || BotOwner.ShootData.Shooting
                || player?.ProcessStatus != Player.EProcessStatus.None || player.InventoryController.ActiveEvents.Count > 0;
        }

        public virtual bool CheckFirearmsAnimatorState()
        {
            var player = BotOwner.GetPlayer;
            if (BotOwner.WeaponManager.IsMelee || IsWeaponBusy())
            {
                return true;
            }

            var handsController = player.HandsController;
            var meds = handsController?.TryCast<Player.MedsController>();
            if (meds != null)
            {
                if (meds.CurrentOperation?.State == Player.EOperationState.Finished)
                {
                    BotOwner.McsReturnWeapon();
                }
                else if (_medsFinishTime <= 0f)
                {
                    _medsFinishTime = Time.time + MEDS_FINISH_TIMEOUT;
                }
                else if (Time.time >= _medsFinishTime)
                {
                    meds.CurrentOperation?.FastForward();
                }

                return true;
            }

            _medsFinishTime = 0f;

            BotOwner.WeaponManager.CheckWeaponReady();
            var time = Time.time;
            if (time < _nextAnimatorFixTime)
            {
                return true;
            }

            var firearmController = handsController?.TryCast<Player.FirearmController>();
            if (firearmController == null && handsController?.TryCast<Player.EmptyHandsController>() == null
                && handsController?.TryCast<Player.KnifeController>() == null)
            {
                return true;
            }

            var handsIdle = !handsController.IsAiming
                        && !handsController.IsInventoryOpen()
                        && !handsController.IsInInteractionStrictCheck()
                        && !handsController.IsHandsProcessing();
            if (!handsIdle)
            {
                return true;
            }

            if (firearmController?.FirearmsAnimator == null)
            {
                _nextAnimatorFixTime = time + 1;
                return BotOwner.WeaponManager.Selector.TryChangeToMain();
            }

            _nextAnimatorFixTime = time + 1;
            return true;
        }

        public virtual bool TryGetBtrFollowAction(float time, out Action action)
        {
            action = null;

            var btrController = Singleton<GameWorld>.Instance.BtrController;
            if (btrController == null || btrController.BtrVehicle == null || btrController.BtrView == null)
            {
                return false;
            }

            var leadPlayer = McsBotPlayerData.LeadPlayer;
            if (leadPlayer == null)
            {
                return false;
            }

            var btrVehicle = btrController.BtrVehicle;
            var selfPlayer = BotOwner.GetPlayer;
            var selfIsPassenger = btrVehicle.IsPassenger(selfPlayer, out var selfPassenger);
            var bossInBtr = leadPlayer.BtrState == EPlayerBtrState.Inside || leadPlayer.BtrState == EPlayerBtrState.GoIn;
            var bossOutBtr = leadPlayer.BtrState == EPlayerBtrState.Outside || leadPlayer.BtrState == EPlayerBtrState.GoOut;

            if (bossInBtr && !selfIsPassenger)
            {
                if (!TryFindFreeSeat(btrController, out byte sideId, out byte slotId, out Vector3 doorPos))
                {
                    return false;
                }

                McsBotPlayerData.BtrTargetSide = sideId;
                McsBotPlayerData.BtrTargetSlot = slotId;
                McsBotPlayerData.IsBtrLeaving = false;

                if (_nextUpdatePosTime < time)
                {
                    UpdateCommonMoveTarget(doorPos, out float nextTime);
                    _nextUpdatePosTime = time + nextTime;
                }

                if (_currentMoveTarget.HasValue)
                {
                    BotOwner.GoToSomePointData.SetPoint(_currentMoveTarget.Value);
                }

                action = new Action(typeof(GoToBtrLogic), "Mcs:GoToBtr");
                return true;
            }

            if (selfIsPassenger && !bossOutBtr)
            {
                McsBotPlayerData.IsBtrLeaving = false;
                action = new Action(typeof(HoldPositionLogic), "Mcs:BtrStay");
                return true;
            }

            if (selfIsPassenger && bossOutBtr)
            {
                McsBotPlayerData.IsBtrLeaving = true;
                McsBotPlayerData.BtrTargetSide = selfPassenger.SideId;
                McsBotPlayerData.BtrTargetSlot = selfPassenger.SlotId;
                action = new Action(typeof(GoToBtrLogic), "Mcs:LeaveBtr");
                return true;
            }
            return false;
        }

        public virtual bool TryFindFreeSeat(BtrController btrController, out byte sideId, out byte slotId, out Vector3 doorPos)
        {
            sideId = 0;
            slotId = 0;
            doorPos = Vector3.zero;

            for (byte s = 0; s <= 1; s++)
            {
                var side = btrController.BtrView.GetBtrSide(s);
                if (side == null)
                {
                    continue;
                }

                var info = side.SideInfo();
                for (byte slot = 0; slot < info.Length; slot++)
                {
                    if (info[slot])
                    {
                        sideId = s;
                        slotId = slot;
                        doorPos = side.GoInPoints().Item1;
                        return true;
                    }
                }
            }
            return false;
        }

        public virtual bool IsTargetPitchReachable(StationaryWeapon stationaryWeapon, Vector3 targetPos)
        {
            var origin = stationaryWeapon.OperatorPosition;
            var delta = targetPos - origin;

            var horizontal = new Vector3(delta.x, 0f, delta.z).magnitude;
            if (horizontal < 0.01f)
            {
                return false;
            }

            var requiredPitch = Mathf.Atan2(-delta.y, horizontal) * Mathf.Rad2Deg;
            var pitchLimit = stationaryWeapon.PitchLimit;
            var min = Mathf.Min(pitchLimit.x, pitchLimit.y);
            var max = Mathf.Max(pitchLimit.x, pitchLimit.y);

            return requiredPitch >= min - 2f && requiredPitch <= max + 2f;
        }

        public virtual void ScanSector(StationaryWeaponLink link)
        {
            var weapon = link.Weapon;
            if (weapon == null)
            {
                return;
            }

            var halfAngleDeg = Mathf.Acos(Mathf.Clamp(link.CosAngleBase, -1f, 1f)) * Mathf.Rad2Deg;

            _scanPhase += Time.deltaTime / 4f;
            var tri = Mathf.PingPong(_scanPhase, 1f);
            var yawDeg = Mathf.Lerp(-halfAngleDeg, halfAngleDeg, tri);

            var baseDir = link.InitialDir;
            baseDir.y = 0f;
            if (baseDir.sqrMagnitude < 0.001f)
            {
                return;
            }
            baseDir.Normalize();

            var dir = Quaternion.AngleAxis(yawDeg, Vector3.up) * baseDir;
            dir = Quaternion.AngleAxis(2f, Vector3.Cross(dir, Vector3.up)) * dir;
            var scanPoint = weapon.OperatorPosition + dir * 30f;
            BotOwner.AimingManager.CurrentAiming.SetTarget(new BotAimTarget(scanPoint, false, ELookObstacleType.None));
            BotOwner.AimingManager.NodeUpdate();
        }

        public virtual bool EndDogFight()
        {
            if (McsBotPlayerData?.HasAnyIntent(Intents.ShouldHoldPosition, Intents.ShouldFollowMe, Intents.ShouldKeepFormation) == true)
            {
                return true;
            }
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy == null || goalEnemy.Person == null || !goalEnemy.Person.HealthController.IsAlive)
            {
                return true;
            }

            return !CanShootNow() || !BotOwner.WeaponManager.HaveBullets
                || BotOwner.Position.McsSqrDistance(goalEnemy.Person.Position) > 20f * 20f;
        }

        public virtual bool EndSuppressFire()
        {
            var time = Time.time;
            return time - _lastSuppressTime >= SUPPRESS_DURATION || !CanSuppressEnemy(BotOwner.Memory.GoalEnemy, time);
        }

        protected bool CanSuppressEnemy(EnemyInfo enemyInfo, float time)
        {
            return IsValidEnemy(enemyInfo) && !enemyInfo.IsVisible && enemyInfo.HaveSeenPersonal
                && enemyInfo.PersonalLastSeenTime > 0f && time - enemyInfo.PersonalLastSeenTime < 15f
                && enemyInfo.PersonalLastPos != Vector3.zero && BotOwner.Position.McsSqrDistance(enemyInfo.PersonalLastPos) >= 5f * 5f
                && BotOwner.WeaponManager.HaveBullets && !BotOwner.WeaponManager.IsMelee
                && !Tools.IsReloading(BotOwner) && !BotOwner.WeaponManager.UnderbarrelLauncherController.IsActive
                && !McsBotPlayerData.HasAnyIntent(Intents.ShouldUseStationaryWeapon, Intents.ShouldFollowMe, Intents.ShouldGoToPoint);
        }

        public virtual bool EndBlindFireBlocked()
        {
            if (Time.time - _blockedFireStartTime >= 1.5f || Tools.IsReloading(BotOwner))
            {
                return true;
            }
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy == null || goalEnemy.Person == null)
            {
                return true;
            }

            if (!goalEnemy.IsVisible)
            {
                return true;
            }

            if (!BotOwner.WeaponManager.HaveBullets)
            {
                return true;
            }

            if (CanShootNow())
            {
                var closestFriend = BotOwner.Covers.GetClosestFriend(out var sqrDist);
                if (sqrDist >= 1f || closestFriend == null || closestFriend.Id > BotOwner.Id)
                {
                    return true;
                }
            }

            return false;
        }

        public virtual bool EndCoverPeak()
        {
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy == null || goalEnemy.Person == null || !goalEnemy.Person.HealthController.IsAlive)
            {
                return true;
            }

            if (!BotOwner.Memory.IsInCover || !BotOwner.WeaponManager.HaveBullets || Tools.IsReloading(BotOwner)
                || (!CanShootNow() && (!CanSuppressEnemy(goalEnemy, Time.time) || Time.time - goalEnemy.PersonalLastSeenTime > 5f)))
            {
                return true;
            }

            return false;
        }

        public virtual void UpdateHoldGroundTimer(EnemyInfo goalEnemy, float time)
        {
            var enemyId = goalEnemy.Person?.ProfileId;
            if (_holdGroundEnemyId != enemyId)
            {
                _holdGroundEnemyId = enemyId;
                _holdGroundStartTime = time;
                _holdGroundDuration = 4f * UnityEngine.Random.Range(0.66f, 1.5f);
            }
        }

        public virtual bool IsEnemyLookingAtMe(EnemyInfo goalEnemy)
        {
            var enemyBotOwner = goalEnemy.Person?.AIData?.BotOwner;
            if (enemyBotOwner != null && enemyBotOwner.BotState != EBotState.NonActive)
            {
                var enemyGoalEnemy = enemyBotOwner.Memory?.GoalEnemy;
                if (enemyGoalEnemy?.Person == null)
                {
                    return false;
                }
                return enemyGoalEnemy.Person.ProfileId == BotOwner.ProfileId;
            }
            return true;
        }

        internal static float ThreatCost(float distance, float angle, bool attacking) =>
            distance + Mathf.Clamp(angle, 0f, 180f) * 0.1f - (attacking ? 6f : 0f);

        private float TurnAngle(EnemyInfo enemy) => Vector3.Angle(BotOwner.GetPlayer.LookDirection,
            enemy.CurrPosition + Vector3.up * 1.1f - BotOwner.WeaponRoot.position);

        private bool ClearShot(EnemyInfo enemy)
        {
            if (enemy is not { IsVisible: true, CanShoot: true } || !IsValidEnemy(enemy))
            {
                return false;
            }

            var from = BotOwner.WeaponRoot.position;
            var to = enemy.GetPartToShoot();
            if (Physics.Linecast(from, to, LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }
            // 原生 CheckFriendlyFire 只排除当前目标，这里还在比较未切换的候选。
            var hit = BotOwner.ShootData.GetHittedPlayer(from, to);
            return hit == null || hit.Id == BotOwner.Id || hit.Id == enemy.Person.Id;
        }

        protected bool TryTurnCover(EnemyInfo target, Vector3 lead, float time)
        {
            if (NavBridge.IsCrossing || time < _nextTurnCover || time - _lastLargeTurn > 0.85f || BotOwner.Memory.IsInCover || !target.IsVisible
                || TurnAngle(target) < 90f || time - McsBotPlayerData.LastHitTime > 2f && !McsBotPlayerData.IsHeavySuppressed)
            {
                return false;
            }

            var exposed = false;
            foreach (var other in BotOwner.EnemiesController.EnemyInfos.Values)
            {
                if (other != null && other.Pointer != target.Pointer && other.IsVisible && IsValidEnemy(other) && IsEnemyLookingAtMe(other)
                    && Vector3.Angle(other.CurrPosition - BotOwner.Position, target.CurrPosition - BotOwner.Position) > 60f)
                {
                    exposed = true;
                    break;
                }
            }
            if (!exposed)
            {
                return false;
            }

            _nextTurnCover = time + 2f;
            if (!TryGetCombatCoverTarget(lead, out var cover) || !TriggerData.ClearLeg(BotOwner, BotOwner.Position, cover, string.Empty, 8f))
            {
                return false;
            }

            _combatMoveEndTime = time + 2f;
            BotOwner.ShootData.EndShoot();
            BotOwner.GoToSomePointData.SetPoint(cover);
            return true;
        }

        private bool HasClearAlternative(EnemyInfo current)
        {
            _nextBlockedGoalCheck = Time.time + 0.5f;
            if (Time.time - _lastAlternative < 0.6f || ClearShot(current))
            {
                return false;
            }

            foreach (var info in BotOwner.EnemiesController.EnemyInfos.Values)
            {
                if (info?.Pointer != current.Pointer && ClearShot(info))
                {
                    return true;
                }
            }
            return false;
        }

        private EnemyInfo GetRecentShooter(float time)
        {
            var shooter = McsBotPlayerData.LastHitShooter;
            if (shooter == null || time - McsBotPlayerData.LastHitTime > 2f || shooter.HealthController?.IsAlive != true || Tools.IsForbiddenEnemy(shooter))
            {
                return null;
            }

            var infos = BotOwner.EnemiesController.EnemyInfos;
            if (!infos.TryGetValue(shooter, out var info))
            {
                McsBotPlayerData.McsAILeadPlayer?.TryRegisterEnemyForFollower(BotOwner, shooter, out info);
            }
            if (info != null && info.IgnoreUntilAggression)
            {
                info.IgnoreUntilAggression = false;
            }
            return info;
        }

        protected static bool IsValidEnemy(EnemyInfo info)
        {
            var person = info?.Person;
            if (person?.HealthController?.IsAlive != true || info.IgnoreUntilAggression || Tools.IsForbiddenEnemy(person))
            {
                return false;
            }

            var bot = person.AIData?.BotOwner;
            return bot == null || (bot.Brain != null && bot.BotState != EBotState.NonActive);
        }

        protected void RefreshCombatGoal(float time, bool threat)
        {
            var current = BotOwner.Memory.GoalEnemy;
            var changed = current?.Pointer != _decisionEnemy?.Pointer;
            var hit = McsBotPlayerData.LastHitTime;
            if ((threat || changed || current != null || _wasFightActive || time - _lastCanShootTime <= 2f)
                && (changed || hit > _evaluatedHitTime || time >= _nextRecalcGoalTime))
            {
                _nextRecalcGoalTime = time + 0.1f;
                UpdateGoalEnemyWithHysteresis(time);
            }
            _evaluatedHitTime = hit;
            _decisionEnemy = BotOwner.Memory.GoalEnemy;
            _nextBlockedGoalCheck = time + 1f;
        }

        private EnemyInfo GetPriorityThreat(float time, EnemyInfo current, EnemyInfo candidate)
        {
            var shooter = GetRecentShooter(time);
            var threat = McsBotPlayerData.McsAILeadPlayer?.GetLeadThreatEnemy();
            EnemyInfo lead = null;
            if (threat != null)
            {
                BotOwner.EnemiesController.EnemyInfos.TryGetValue(threat, out lead);
            }

            if (!IsValidEnemy(lead))
            {
                lead = null;
            }

            if (!IsValidEnemy(shooter))
            {
                shooter = null;
            }

            if (ClearShot(shooter))
            {
                return shooter;
            }

            if (ClearShot(lead))
            {
                return lead;
            }

            if (ClearShot(current))
            {
                return null;
            }

            if (current != null && time - _lastAlternative < 0.6f && IsValidEnemy(current) && current.IsVisible)
            {
                return current;
            }

            EnemyInfo best = null;
            var minimum = float.PositiveInfinity;
            foreach (var info in BotOwner.EnemiesController.EnemyInfos.Values)
            {
                if (info?.Pointer == current?.Pointer || !ClearShot(info))
                {
                    continue;
                }

                var score = ThreatCost(info.Distance, TurnAngle(info), IsEnemyLookingAtMe(info));
                if (info.Pointer == candidate?.Pointer)
                {
                    score -= 2f;
                }

                if (score >= minimum)
                {
                    continue;
                }

                best = info;
                minimum = score;
            }
            if (best != null && current != null)
            {
                _lastAlternative = time;
            }

            return best ?? shooter ?? (lead?.IsVisible == true ? lead : null);
        }

        public virtual bool TrySelectNearestLeadVisibleEnemy(float time)
        {
            var mcsAILeadPlayer = McsBotPlayerData.McsAILeadPlayer;
            if (mcsAILeadPlayer == null)
            {
                return false;
            }

            var leadVisibleEnemies = mcsAILeadPlayer.LeadVisibleEnemies;
            if (leadVisibleEnemies == null || leadVisibleEnemies.Count == 0)
            {
                return false;
            }

            EnemyInfo nearestEnemyInfo = null;
            var minSqrDistance = float.MaxValue;
            foreach (var leadVisibleEnemy in leadVisibleEnemies)
            {
                if (leadVisibleEnemy == null || leadVisibleEnemy.HealthController?.IsAlive != true || Tools.IsForbiddenEnemy(leadVisibleEnemy))
                {
                    continue;
                }

                if (!BotOwner.EnemiesController.EnemyInfos.TryGetValue(leadVisibleEnemy, out var enemyInfo)
                    || !IsValidEnemy(enemyInfo) || !enemyInfo.IsVisible)
                {
                    continue;
                }

                var sqrDistance = BotOwner.Position.McsSqrDistance(leadVisibleEnemy.Position);
                if (sqrDistance < minSqrDistance)
                {
                    nearestEnemyInfo = enemyInfo;
                    minSqrDistance = sqrDistance;
                }
            }

            if (nearestEnemyInfo == null)
            {
                return false;
            }

            AcceptGoalEnemy(nearestEnemyInfo, time);
            return true;
        }

        public virtual bool IsLeadThreatEnemy(IPlayer enemyPerson)
        {
            var mcsAILeadPlayer = McsBotPlayerData?.McsAILeadPlayer;
            if (mcsAILeadPlayer == null || enemyPerson == null)
            {
                return false;
            }

            return mcsAILeadPlayer.IsLeadThreatEnemy(enemyPerson);
        }

        protected bool TryMoveOutFriend(BotOwner friend, EnemyInfo goalEnemy, float time)
        {
            if (time < _nextMoveOutTime || friend == null || friend.IsDead || friend.Id > BotOwner.Id
                || NavBridge.IsCrossing || BotOwner.Memory.IsInCover || BotOwner.DoorOpener.Interacting || BotOwner.Mover.CurrentState == EBotMoverState.NearDoor)
            {
                return false;
            }
            _nextMoveOutTime = time + 2f;
            var position = BotOwner.Position;
            var fromFriend = position - friend.Position;
            var direction = Vector3.Cross(Vector3.up, goalEnemy.CurrPosition - position);
            if (Vector3.Dot(direction, fromFriend) < 0f)
            {
                direction = -direction;
            }
            if (!(direction.sqrMagnitude > 0.0001f) || float.IsInfinity(direction.sqrMagnitude))
            {
                direction = new Vector3(fromFriend.x, 0f, fromFriend.z);
            }
            if (!(direction.sqrMagnitude > 0.0001f) || float.IsInfinity(direction.sqrMagnitude))
            {
                direction = BotOwner.Transform.forward;
            }
            direction.Normalize();

            for (var i = 0; i < 2; i++)
            {
                var offset = direction * (i == 0 ? 0.7f : -0.7f);
                if (!NavMesh.SamplePosition(position + offset, out var hit, 0.3f, NavMesh.AllAreas)
                    || hit.position.McsSqrDistance(friend.Position) <= fromFriend.sqrMagnitude
                    || hit.position.McsSqrDistance(position) < 0.4f * 0.4f
                    || hit.position.McsSqrDistance(McsBotPlayerData.LeadPlayer.Position) < 0.6f * 0.6f
                    || NavMesh.Raycast(position, hit.position, out _, NavMesh.AllAreas)
                    || !NavGapDetector.CanWalkToPoint(position, hit.position)
                    || !NavGapDetector.CanStand(hit.position))
                {
                    continue;
                }
                _combatMoveEndTime = time + 1.5f;
                BotOwner.ShootData.EndShoot();
                BotOwner.GoToSomePointData.SetPoint(hit.position);
                return true;
            }
            return false;
        }

        protected bool TryFlankEnemy(Vector3 leadPos, EnemyInfo goalEnemy, float time)
        {
            var lead = McsBotPlayerData.McsAILeadPlayer;
            if (time < _nextFlankCheckTime || NavBridge.IsCrossing || lead == null || !lead.CanAttackEnemy(BotOwner, goalEnemy, true))
            {
                return false;
            }
            _nextFlankCheckTime = time + 1f;
            if (!TryGetCombatCoverTarget(leadPos, out var position) || !AIUtility.CanShoot(position, goalEnemy))
            {
                return false;
            }
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(BotOwner.Position, position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            {
                return false;
            }
            _combatMoveEndTime = time + 5f;
            BotOwner.ShootData.EndShoot();
            BotOwner.GoToSomePointData.SetPoint(position);
            lead.RegisterAttackEnemy(BotOwner, goalEnemy, true);
            return true;
        }

        public virtual bool TryGetCombatCoverTarget(Vector3 mcsLeadPlayerPos, out Vector3 coverPos)
        {
            coverPos = Vector3.zero;
            CustomNavigationPoint coverPoint = null;

            if (_haveCoverToShoot && _currentNavigationPoint != null && _currentNavigationPoint.IsFreeById(BotOwner.Id) && !_currentNavigationPoint.IsSpotted)
            {
                coverPoint = _currentNavigationPoint;
            }
            else
            {
                TryFindCover(mcsLeadPlayerPos);
                if (_currentNavigationPoint != null && !_currentNavigationPoint.IsSpotted)
                {
                    coverPoint = _currentNavigationPoint;
                }
            }

            if (coverPoint == null)
            {
                return false;
            }

            if (BotOwner.Position.McsSqrDistance(coverPoint.Position) > (30f * 30f))
            {
                return false;
            }

            if (mcsLeadPlayerPos.McsSqrDistance(coverPoint.Position) > TOO_FAR_FROM_LEAD_DISTANCE * TOO_FAR_FROM_LEAD_DISTANCE)
            {
                return false;
            }

            if (BotOwner.Position.McsSqrDistance(coverPoint.Position) <= (1.5f * 1.5f))
            {
                return false;
            }

            coverPos = coverPoint.Position;
            return true;
        }

        public virtual void TrackCoverEnter(float time)
        {
            if (BotOwner.Memory.IsInCover)
            {
                if (_coverEnterTime <= 0f)
                {
                    _coverEnterTime = time;
                }
            }
            else
            {
                _coverEnterTime = 0f;
            }
        }

        public virtual void UpdateGoalEnemyWithHysteresis(float time)
        {
            var currentGoalEnemy = BotOwner.Memory.GoalEnemy;
            var currentGoalId = currentGoalEnemy?.Person?.ProfileId;
            if (currentGoalId != _lastAcceptedGoalEnemyId)
            {
                _lastAcceptedGoalEnemyId = currentGoalId;
                _lastAcceptedGoalSetTime = time;
            }

            if (BotOwner.Memory.DangerData.HaveCloseDanger)
            {
                BotOwner.Memory.GoalEnemy = null;
                return;
            }

            var candidateEnemy = BotOwner.EnemyChooser.FindDangerEnemy();
            if (!IsValidEnemy(candidateEnemy))
            {
                candidateEnemy = null;
            }

            var priority = GetPriorityThreat(time, currentGoalEnemy, candidateEnemy);
            if (priority != null)
            {
                AcceptGoalEnemy(priority, time);
                return;
            }
            if (candidateEnemy == null)
            {
                if (BotOwner.Memory.GoalEnemy == null && BotOwner.Memory.HaveGoal)
                {
                    BotOwner.Memory.GoalTarget.Clear();
                }

                if (currentGoalEnemy == null)
                {
                    TrySelectNearestLeadVisibleEnemy(time);
                }
                return;
            }

            if (currentGoalEnemy == null || currentGoalEnemy.Pointer == candidateEnemy.Pointer)
            {
                AcceptGoalEnemy(candidateEnemy, time);
                return;
            }

            var currentPerson = currentGoalEnemy.Person;
            var currentAlive = currentPerson != null && currentPerson.HealthController != null && currentPerson.HealthController.IsAlive;
            var currentStillViable = currentAlive && currentGoalEnemy.IsVisible && currentGoalEnemy.CanShoot;

            if (currentStillViable && IsLeadThreatEnemy(currentPerson) && !IsLeadThreatEnemy(candidateEnemy.Person))
            {
                return;
            }

            if (!currentStillViable)
            {
                AcceptGoalEnemy(candidateEnemy, time);
                return;
            }

            if (!ClearShot(candidateEnemy))
            {
                return;
            }

            if (IsLeadThreatEnemy(candidateEnemy.Person))
            {
                AcceptGoalEnemy(candidateEnemy, time);
                return;
            }

            if (currentPerson != null && currentPerson.ProfileId == _lastAcceptedGoalEnemyId && time - _lastAcceptedGoalSetTime < 2f)
            {
                return;
            }

            if (candidateEnemy.Distance <= currentGoalEnemy.Distance * 0.75f)
            {
                AcceptGoalEnemy(candidateEnemy, time);
                return;
            }

        }

        public virtual void AcceptGoalEnemy(EnemyInfo goalEnemy, float time)
        {
            // 目标选择链路的最后落点：即使有遗漏入口把禁敌角色送进来，也在这里挡掉
            if (goalEnemy?.Pointer == BotOwner.Memory.GoalEnemy?.Pointer || (goalEnemy != null && !IsValidEnemy(goalEnemy)))
            {
                return;
            }

            var previous = BotOwner.Memory.GoalEnemy;
            BotOwner.Memory.GoalEnemy = goalEnemy;
            if (BotOwner.Memory.GoalEnemy?.Pointer != goalEnemy?.Pointer)
            {
                return;
            }

            if (previous != null)
            {
                BotOwner.ShootData?.EndShoot();
#if DEBUG
                Extensibility.McsSubsystemBootstrap.OnRetarget?.Invoke(BotOwner, previous, goalEnemy);
#endif
                if (goalEnemy?.IsVisible == true)
                {
                    if (TurnAngle(goalEnemy) >= 100f)
                    {
                        _lastLargeTurn = time;
                    }

                    BotOwner.Steering.LookToPoint(goalEnemy.GetPartToShoot());
                }
            }
            _lastAcceptedGoalEnemyId = goalEnemy?.Person?.ProfileId;
            _lastAcceptedGoalSetTime = time;
        }

        private bool CanRushEnemy(EnemyInfo goalEnemy)
        {
            if (McsBotPlayerData.IsHeavySuppressed || !BotOwner.WeaponManager.HaveBullets || BotOwner.WeaponManager.IsMelee
                || Tools.IsReloading(BotOwner) || !IsValidEnemy(goalEnemy))
            {
                return false;
            }
            if (!goalEnemy.IsVisible && (!goalEnemy.HaveSeenPersonal || goalEnemy.PersonalLastSeenTime <= 0f
                || Time.time - goalEnemy.PersonalLastSeenTime > 5f || goalEnemy.PersonalLastPos == Vector3.zero))
            {
                return false;
            }

            if (McsBotPlayerData.HasAnyIntent(Intents.ShouldKeepFormation, Intents.ShouldUseStationaryWeapon, Intents.ShouldHoldPosition, Intents.ShouldFollowMe))
            {
                return false;
            }

            return McsBotPlayerData.McsAILeadPlayer?.CanAttackEnemy(BotOwner, goalEnemy, false) != false;
        }

        public virtual bool ShallRushEnemy(float enemyToLeadSqrDist, EnemyInfo goalEnemy, bool hasTravelTask, float botToEnemySqrDist = float.MaxValue)
        {
            if (hasTravelTask || !CanRushEnemy(goalEnemy))
            {
                return false;
            }
            if (enemyToLeadSqrDist <= 50f * 50f || botToEnemySqrDist <= RUSH_NEAR_ENEMY_SQUARE_DIST)
            {
                return true;
            }

            var enemyBotOwner = goalEnemy.Person?.AIData?.BotOwner;
            if (goalEnemy.IsVisible && enemyBotOwner != null && enemyBotOwner.BotState != EBotState.NonActive)
            {
                if (Tools.IsReloading(enemyBotOwner) || enemyBotOwner.Medecine?.Using == true)
                {
                    return true;
                }
            }

            return false;
        }

        public virtual void TryRushJump(EnemyInfo goalEnemy, float time)
        {
            if (goalEnemy?.Person == null)
            {
                return;
            }

            var botToEnemySqrDist = BotOwner.Position.McsSqrDistance(goalEnemy.Person.Position);
            if (botToEnemySqrDist < 1.5f * 1.5f || botToEnemySqrDist > 6f * 6f)
            {
                return;
            }

            if (time < _nextRushJumpTime)
            {
                return;
            }

            if (!MyExtensions.IsTrue100(35f))
            {
                return;
            }

            _nextRushJumpTime = time + 3f;
            BotOwner.GetPlayer?.MovementContext?.TryJump();
        }

        public virtual bool IsShotByEnemyRecently(EnemyInfo goalEnemy, float time)
        {
            var shooter = McsBotPlayerData.LastHitShooter;
            if (shooter == null || goalEnemy.Person == null)
            {
                return false;
            }
            return shooter.ProfileId == goalEnemy.Person.ProfileId && time - McsBotPlayerData.LastHitTime <= 6f;
        }

        public virtual bool TryRefreshCommonTarget(Vector3? targetPos, float time)
        {
            if (!targetPos.HasValue)
            {
                return false;
            }

            if (_followingLead || _lastTargetPos != targetPos || _nextUpdatePosTime <= time)
            {
                if (_followingLead)
                {
                    _currentMoveRetries = 0;
                }

                _followingLead = false;
                UpdateCommonMoveTarget(targetPos, out float nextTime);
                _nextUpdatePosTime = time + nextTime;
            }
            return _currentMoveTarget.HasValue;
        }

        public virtual bool TryRefreshEscortTarget(Vector3? escortPos, float time)
        {
            if (!escortPos.HasValue)
            {
                return false;
            }

            if (_followingLead || _lastTargetPos != escortPos || _nextUpdatePosTime <= time)
            {
                if (_followingLead)
                {
                    _currentMoveRetries = 0;
                }

                _followingLead = false;
                UpdateEscortMoveTarget(escortPos, out float nextTime);
                _nextUpdatePosTime = time + nextTime;
            }
            return _currentMoveTarget.HasValue;
        }

        public virtual bool TryRefreshLeadTarget(Vector3? leadPos, float time)
        {
            if (!_followingLead && (_currentMoveRetries > 0 || NavBridge.CoolingDown) && (McsBotPlayerData.HasAnyIntent(Classification.TravelTaskIntents)
                || McsBotPlayerData.HasIntent(Intents.ShouldClearArea) || McsBotPlayerData.LootingTarget != null))
            {
                return false;
            }

            if (!_followingLead || _nextUpdatePosTime <= time)
            {
                if (!_followingLead)
                {
                    _currentMoveTarget = null;
                    _lastCalcCorners = null;
                    _currentMoveRetries = 0;
                }
                _followingLead = true;
                UpdateLeadNearMoveTarget(leadPos, out float nextTime);
                _nextUpdatePosTime = time + nextTime;
            }
            return _currentMoveTarget.HasValue;
        }

        public virtual void ApplyMovePoint()
        {
            if (NavBridge.IsCrossing || NavBridge.HasDetour)
            {
                return;
            }

            if (_currentMoveTarget.HasValue)
            {
                BotOwner.GoToSomePointData.SetPoint(_currentMoveTarget.Value);
                NavBridge.ApplyRoute(BotOwner, _lastCalcCorners, _currentMoveTarget.Value);
            }
        }

        public virtual void FinishClearArea()
        {
            McsBotPlayerData.ClearAreaPoints = null;
            McsBotPlayerData.ClearAreaIndex = 0;
            McsBotPlayerData.ClearAreaLookAroundUntil = 0f;
            McsBotPlayerData.TargetPos = null;
            McsBotPlayerData.RemoveIntent(Intents.ShouldClearArea);
            BotOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Clear
            });
        }

        public virtual void ReportFirstContact(EnemyInfo goalEnemy, float time)
        {
            var enemyId = goalEnemy?.Person?.ProfileId;
            if (enemyId == null || enemyId == _lastReportedContactEnemyId)
            {
                return;
            }

            if (time - _lastContactReportTime < 3f)
            {
                return;
            }

            _lastReportedContactEnemyId = enemyId;
            _lastContactReportTime = time;
            BotOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.OnFirstContact,
                Position = goalEnemy.EnemyLastPosition
            });
        }

        public virtual void ReportFightState(bool fightActive, float time)
        {
            if (fightActive)
            {
                _wasFightActive = true;
                return;
            }

            if (!_wasFightActive)
            {
                return;
            }

            _wasFightActive = false;
            _lastReportedContactEnemyId = null;

            if (time - _lastContactReportTime < 0.5f)
            {
                return;
            }

            foreach (var member in BotOwner.BotsGroup._members)
            {
                if (member.Memory.HaveEnemy)
                {
                    return;
                }
            }

            BotOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = EPhraseTrigger.Clear
            });
        }

        public virtual void ReportTaskStart(ref bool wasActive, bool isActive, EPhraseTrigger phraseTrigger, string[] keys = null)
        {
            if (wasActive == isActive)
            {
                return;
            }

            wasActive = isActive;
            if (!isActive)
            {
                return;
            }

            BotOwner.TalkMsg(new McsMsg
            {
                PhraseTrigger = phraseTrigger,
                Keys = keys
            });
        }
    }
}
