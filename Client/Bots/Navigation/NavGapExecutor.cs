using System;
using System.Collections.Generic;
using EFT;
using EFT.Vaulting;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Bots.Navigation
{
    public class NavGapExecutor
    {
        private static readonly Dictionary<IntPtr, NavGapExecutor> _crossingBots = new Dictionary<IntPtr, NavGapExecutor>();
        private static readonly Dictionary<IntPtr, float> _recentHopEnds = new Dictionary<IntPtr, float>();
        private static readonly Dictionary<IntPtr, float> _recentAborts = new Dictionary<IntPtr, float>();
        private static readonly List<VaultBlacklistEntry> _vaultBlacklist = new List<VaultBlacklistEntry>();
        private static readonly Dictionary<IntPtr, RescueWatch> _rescueWatches = new Dictionary<IntPtr, RescueWatch>();

        public static void Clear()
        {
            _crossingBots.Clear();
            _recentHopEnds.Clear();
            _recentAborts.Clear();
            _vaultBlacklist.Clear();
            _rescueWatches.Clear();
            _sequence = 0;
            RescueInProgress = false;
            McsVaultScope = false;
        }

        private const float ABORT_GUARD_DURATION = 1.5f;
        private const float VAULT_BLACKLIST_RADIUS = 1.5f;
        private const float VAULT_BLACKLIST_DURATION = 60f;
        private static long _sequence;
        private long _order;
        private float _lastTick;
        private float _queuedAt;
        private bool _waiting;
        private NavGapInfo _transit;
        private NavGapInfo _train;
        private NavGapInfo _cabin;
        private NavGapInfo _bus;
        private NavGapInfo _groundRoute;
        private NavGapInfo _returnRoute;
        private ENavPassage _passage;
        private Collider _sill;
        private Collider _lastProbe;
        private EVaultingStrategy _lastStrategy;
        private int _probeFrame;
        private Vector3[] _approach;
        private int _stage;
        internal bool FailedOffice
        {
            get; private set;
        }
        private float _settledSince;
        private float _nextProbe;
        private float _initialPose;
        private bool _initialProne;
        private bool LowPass => _type is ENavGapType.Bridge or ENavGapType.Crouch or ENavGapType.Crawl;
        private Vector3 _edge;
        private Vector3 _destination;
        private Collider _obstacle;
        private Vector3 _face;
        private BotOwner _botOwner;
        private float _startTime;
        private bool _hopping;
        private ENavGapType _type;
        private bool _arrived;
        private int _vaultTryCount;
        private float _nextVaultTryTime;
        private float _hopStartTime;
        private float _arrivedTime;
        private Vector3 _lastGapNear;
        private bool _hasGap;
        private Vector3 _pressAnchor;
        private float _pressAnchorTime;
        private float _nextPressTime;
        public bool IsCrossing
        {
            get; private set;
        }
        public float NextPlanCooldownUntil
        {
            get; private set;
        }

        public void SetNextPlanCooldown(float seconds)
        {
            NextPlanCooldownUntil = Time.time + seconds;
        }
        public BotOwner BotOwner => _botOwner;
        public static bool RescueInProgress;
        public static bool McsVaultScope;
        public bool IsHoppingNow => _hopping;

        internal static bool ControlsMovement(BotOwner owner) => owner != null && _crossingBots.TryGetValue(owner.Pointer, out var active)
            && (active._waiting || active._hopping || active._bus != null || active._train != null || active.LowPass || active._passage != ENavPassage.None);

        public static bool IsHopping(BotOwner botOwner)
        {
            return botOwner != null && _crossingBots.TryGetValue(botOwner.Pointer, out var executor) && executor._hopping;
        }

        public static bool IsApproaching(BotOwner botOwner)
        {
            if (botOwner == null)
            {
                return false;
            }

            if (_crossingBots.TryGetValue(botOwner.Pointer, out var executor))
            {
                return !executor._hopping;
            }

            return _recentAborts.TryGetValue(botOwner.Pointer, out var abortedAt) && Time.time - abortedAt < ABORT_GUARD_DURATION;
        }

        public static bool EndedHopRecently(BotOwner botOwner)
        {
            return botOwner != null && _recentHopEnds.TryGetValue(botOwner.Pointer, out var time) && Time.time - time < 3f;
        }

        public static bool IsHoppingPlayer(Transform root)
        {
            foreach (var executor in _crossingBots.Values)
            {
                if (executor._hopping && !executor.LowPass && executor._passage == ENavPassage.None && root != null && executor._botOwner?.GetPlayer?.gameObject == root.gameObject)
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsVaultBlacklisted(Vector3 pos)
        {
            _vaultBlacklist.RemoveAll(e => e.Until > 0f && Time.time >= e.Until);
            foreach (var entry in _vaultBlacklist)
            {
                if (entry.Until > 0f && entry.Pos.McsSqrDistance(pos) <= VAULT_BLACKLIST_RADIUS * VAULT_BLACKLIST_RADIUS)
                {
                    return true;
                }
            }

            return false;
        }

        public static void BlacklistVault(Vector3 pos, bool immediate)
        {
            _vaultBlacklist.RemoveAll(e => e.Until > 0f && Time.time >= e.Until);
            for (var i = 0; i < _vaultBlacklist.Count; i++)
            {
                if (_vaultBlacklist[i].Pos.McsSqrDistance(pos) <= VAULT_BLACKLIST_RADIUS * VAULT_BLACKLIST_RADIUS)
                {
                    var entry = _vaultBlacklist[i];
                    entry.Fails++;
                    if (immediate || entry.Fails >= 3)
                    {
                        entry.Until = Time.time + VAULT_BLACKLIST_DURATION;
                    }

                    _vaultBlacklist[i] = entry;
                    return;
                }
            }

            _vaultBlacklist.Add(new VaultBlacklistEntry
            {
                Pos = pos,
                Until = immediate ? Time.time + VAULT_BLACKLIST_DURATION : 0f,
                Fails = 1,
            });
        }

#if DEBUG
        /// <summary>
        /// 清掉某个位置附近的翻越黑名单条目。
        ///
        /// 用途：黑名单是 **60 秒**、半径 1.5m，而 `TickVault` 失败走的是
        /// <see cref="BlacklistVault"/> 的 `immediate = true` ⇒ **一次失败就封禁 60 秒**。
        /// 对正常战局这是必要的（别在一个翻不过去的地方反复撞），但对"专门测这一扇窗"的
        /// 基准测试来说等于把该项永久判死 —— 测前清一次，才能让它有机会重试。
        /// </summary>
        public static void ClearVaultBlacklist(Vector3 pos, float radius)
        {
            if (_vaultBlacklist.Count == 0)
            {
                return;
            }

            _vaultBlacklist.RemoveAll(entry => entry.Pos.McsSqrDistance(pos) <= radius * radius);
        }
#endif

        public static void OnMoverTick(BotOwner botOwner)
        {
            if (botOwner == null || !botOwner.IsMcsBotPlayer)
            {
                return;
            }

            if (botOwner.GetPlayer == null || botOwner.IsDead)
            {
                _crossingBots.Remove(botOwner.Pointer);
                _rescueWatches.Remove(botOwner.Pointer);
                _recentAborts.Remove(botOwner.Pointer);
                _recentHopEnds.Remove(botOwner.Pointer);
                return;
            }

            PlayerVaultHintRecorder.Observe(botOwner.GetMcsBotPlayerData()?.LeadPlayer);
            if (!_rescueWatches.TryGetValue(botOwner.Pointer, out var watch))
            {
                watch = new RescueWatch();
                _rescueWatches[botOwner.Pointer] = watch;
            }

            watch.Update(botOwner, botOwner.Position, _crossingBots.ContainsKey(botOwner.Pointer));

            if (_crossingBots.TryGetValue(botOwner.Pointer, out var executor))
            {
                executor.Tick(botOwner);
            }
        }

        public void Begin(NavGapInfo gap, BotOwner botOwner)
        {
            var sameGap = _hasGap && _botOwner?.Pointer == botOwner.Pointer && Vector3.Distance(gap.NearPoint, _lastGapNear) <= 1f;

            _order = ++_sequence;
            _lastTick = _queuedAt = Time.time;
            _waiting = false;
            _transit = gap.Steps == null ? null : gap;
            _train = ReferenceEquals(gap.Train, null) ? null : gap;
            _cabin = gap.Cabin == null ? null : gap;
            _groundRoute = gap.GroundExit == null ? null : gap;
            _returnRoute = gap.ReturnReference == null ? null : gap;
            _bus = _groundRoute == null && _cabin == null && _train == null && gap.Steps == null && gap.Trigger != null ? gap : null;
            _passage = gap.Passage;
            _stage = 0;
            _sill = gap.Sill;
            _lastProbe = null;
            _probeFrame = -1;
            _approach = gap.Way;
            _settledSince = _nextProbe = 0f;
            _initialPose = botOwner.GetPlayer.MovementContext.PoseLevel;
            _initialProne = botOwner.GetPlayer.MovementContext.IsInPronePose;
            _lastGapNear = gap.NearPoint;
            _hasGap = true;
            _edge = gap.NearPoint;
            _destination = gap.FarPoint;
            _obstacle = gap.Obstacle;
            _face = gap.ObstacleFace ?? gap.NearPoint;
            _type = gap.Type;
            _botOwner = botOwner;
            _startTime = Time.time;
            _hopping = false;
            _arrived = false;
            if (!sameGap)
            {
                _vaultTryCount = 0;
            }

            _nextVaultTryTime = 0f;
            _pressAnchor = botOwner.Position;
            _pressAnchorTime = Time.time;
            _arrivedTime = 0f;
            _nextPressTime = 0f;
            IsCrossing = true;
            _crossingBots[botOwner.Pointer] = this;
        }

        internal static bool SamePassage(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            return (a - c).sqrMagnitude <= 2.25f || (b - d).sqrMagnitude <= 2.25f
                || (a - d).sqrMagnitude <= 2.25f && (b - c).sqrMagnitude <= 2.25f;
        }

        private bool WaitForTurn()
        {
            foreach (var other in _crossingBots.Values)
            {
                if (other == this || other._botOwner == null || other._botOwner.IsDead || other._botOwner.GetPlayer == null
                    || Time.time - other._lastTick > 2f || !SamePassage(_edge, _destination, other._edge, other._destination))
                {
                    continue;
                }

                if (other._hopping || other._order < _order)
                {
                    return true;
                }
            }
            return false;
        }

        private void Tick(BotOwner botOwner)
        {
            var pos = botOwner.Position;
            _lastTick = Time.time;
            if (_train != null)
            {
                var state = botOwner.GetMcsBotPlayerData();
                if (state?.TrainPlan != _train || state.TrainExit != _train.Train || state.TargetPos != _destination
                    || Time.time >= state.TrainWaitUntil || !Datas.ExfilData.TrainValid(_train)
                    || botOwner.GetPlayer.ExfiltrationPoint != null && botOwner.GetPlayer.ExfiltrationPoint != _train.Train
                    || TrapAvoidanceMgr.Current == null || TrapAvoidanceMgr.Blocked(_edge, _destination, botOwner))
                {
                    Cancel();
                    return;
                }
            }
            if (_cabin != null)
            {
                var state = botOwner.GetMcsBotPlayerData();
                var exit = _cabin.Cabin;
                if (state == null || state.IntentVersion != _cabin.IntentVersion || !Datas.SwitchData.Called(exit)
                    || TrapAvoidanceMgr.Current == null || _cabin.Trigger == null || !_cabin.Trigger.enabled || !_cabin.Trigger.gameObject.activeInHierarchy || exit.GetComponent<BoxCollider>() != _cabin.Trigger
                    || state.MoveResetRequested || !_cabin.LeavingCabin && !Datas.ExfilData.MayBoard(state, exit)
                    || botOwner.GetPlayer.ExfiltrationPoint != null && botOwner.GetPlayer.ExfiltrationPoint != exit)
                {
                    Cancel();
                    return;
                }
            }
            if (_groundRoute != null && !_hopping && (botOwner.GetMcsBotPlayerData() is not { } pending
                || pending.IntentVersion != _groundRoute.IntentVersion || pending.MoveResetRequested || pending.TargetPos != _destination
                || pending.EscortZone != _groundRoute.GroundExit || _groundRoute.Trigger == null || !_groundRoute.Trigger.enabled))
            {
                Cancel();
                return;
            }
            if (!_hopping && WaitForTurn())
            {
                if (!_waiting)
                {
                    botOwner.Mover.Stop();
                }

                _waiting = true;
                botOwner.Mover._lastTimePosChanged = Time.time;
                if (Time.time - _queuedAt > 45f)
                {
                    NextPlanCooldownUntil = Time.time + 1f;
                    Cancel();
                }
                return;
            }
            if (_waiting)
            {
                _waiting = false;
                _startTime = Time.time;
                if (IsVaultBlacklisted(_edge) || IsVaultBlacklisted(_face))
                {
                    Cancel();
                    return;
                }
            }
            if (_train != null && TickTrain(botOwner, pos))
            {
                return;
            }

            if (_groundRoute != null)
            {
                TickGroundExit(botOwner, pos);
                return;
            }
            if (_bus != null)
            {
                var state = botOwner.GetMcsBotPlayerData();
                if (state?.EscortZone is not Datas.TransitData bus || _bus.Trigger == null || bus.BusTrigger(botOwner.GetPlayer.Location) != _bus.Trigger
                    || (_bus.Shoulder ? !Datas.TriggerData.BodyContact(botOwner.GetPlayer, _bus.Trigger, _destination) : !bus.Inside(_destination))
                    || (!_hopping || LowPass) && !bus.ReadyToFollow(state)
                    || TrapAvoidanceMgr.Blocked(pos, _destination, botOwner))
                {
                    Cancel();
                    return;
                }
                if (_hopping && NavBridge.Arrived(pos, _destination, 0.45f) && botOwner.GetPlayer.MovementContext.IsGrounded
                    && (_bus.Shoulder ? Datas.TransitData.OnShoulder(botOwner, _bus.Trigger, _destination) : bus.OnBusFloor(botOwner, _bus.Trigger, pos)))
                {
                    botOwner.Mover.Stop();
                    if (_settledSince == 0f)
                    {
                        _settledSince = Time.time;
                    }

                    if (Time.time - _settledSince >= 0.25f)
                    {
#if DEBUG
                        Extensibility.McsSubsystemBootstrap.OnNavLanded?.Invoke(botOwner, _type, _edge, pos);
#endif
                        Cancel();
                    }
                    return;
                }
                _settledSince = 0f;
                if (!_hopping && _type == ENavGapType.StepUp && !_arrived && !NavBridge.Arrived(pos, _edge, 0.32f))
                {
                    if (Time.time - _startTime > 10f)
                    {
                        FailPassage();
                    }
                    else
                    {
                        Approach(botOwner, pos);
                    }

                    return;
                }
            }
            if (_transit != null)
            {
                TickTransit(botOwner, pos);
                return;
            }
            if (!_hopping && TrapAvoidanceMgr.Blocked(_edge, _destination, _botOwner))
            {
                NextPlanCooldownUntil = Time.time + 3f;
                Cancel();
                return;
            }
            if (_passage != ENavPassage.None)
            {
                TickExit(botOwner, pos);
                return;
            }
            if (LowPass)
            {
                TickPassage(botOwner, pos);
                return;
            }
            if (_type is ENavGapType.Vault or ENavGapType.StepUp)
            {
                TickVault(botOwner, pos);
                return;
            }

            if (Time.time - _startTime > 10f)
            {
                NextPlanCooldownUntil = Time.time + 8f;
                Cancel();
                return;
            }

            if (_hopping && ShouldFinish(botOwner))
            {
                FinishAndRelink(botOwner);
                return;
            }

            if (!_hopping)
            {
                botOwner.GoToSomePointData.SetPoint(_edge);

                var toEdge = _edge - pos;
                toEdge.y = 0f;
                if (toEdge.magnitude <= 0.8f && Mathf.Abs(_edge.y - pos.y) < 0.5f)
                {
                    _hopping = true;
                    _hopStartTime = Time.time;
                    botOwner.GoToSomePointData.Point = _destination;
                }

                return;
            }

            if (TrapAvoidanceMgr.Blocked(pos, _destination, _botOwner))
            {
                FailPassage();
                return;
            }
            botOwner.Mover.GoToPointNoWay(new Il2CppSystem.Nullable<Vector3>(_destination));
            botOwner.GoToSomePointData.Point = _destination;
            botOwner.GoToSomePointData._lastPosibleRecalc = Time.time;
            botOwner.GoToSomePointData._pointhRefreshed = false;

        }

        // 列车落地不依赖烘焙网格。只有同一车厢实际登记并站稳，才允许上报到位。
        private bool TickTrain(BotOwner owner, Vector3 pos)
        {
            var direct = _type == ENavGapType.None;
            if (_train.TrainHop && _stage == 2)
            {
                if (!owner.GetPlayer.MovementContext.IsGrounded)
                {
                    _stage = 3;
                }
                else if (Time.time - _hopStartTime > 0.6f)
                {
                    Cancel();
                    return true;
                }
            }
            if ((direct || _hopping && (!_train.TrainHop || _stage == 3)) && NavBridge.Arrived(pos, _destination, 0.5f) && owner.GetPlayer.MovementContext.IsGrounded
                && Datas.ExfilData.OnTrain(owner.GetPlayer, _train))
            {
                owner.Mover.Stop();
                if (_settledSince == 0f)
                {
                    _settledSince = Time.time;
                }

                if (Time.time - _settledSince >= 0.25f)
                {
                    _train.TrainSettled = true;
#if DEBUG
                    if (!direct)
                    {
                        Extensibility.McsSubsystemBootstrap.OnNavLanded?.Invoke(owner, _type, _edge, pos);
                    }
#endif
                    Cancel();
                }
                return true;
            }
            _settledSince = 0f;
            if (Time.time - _startTime > 30f || _hopping && TrapAvoidanceMgr.Blocked(pos, _destination, owner))
            {
                Cancel();
                return true;
            }
            if (direct || !_hopping && !_arrived && _stage == 0)
            {
                if (_approach != null && (!NavBridge.Arrived(pos, _approach[0], 0.45f)
                    || TrapAvoidanceMgr.Current.FirstBarrier(owner, pos, _approach, out _)
                    || !TrapAvoidanceMgr.Current.ClearDetour(owner, _approach, "EXFIL_Train")))
                {
                    Cancel();
                    return true;
                }
                if (!Approach(owner, pos))
                {
                    return true;
                }

                if (direct)
                {
                    owner.Mover.Stop();
                    return true;
                }
                if (!owner.GetPlayer.MovementContext.IsGrounded && Time.time - _startTime < 30f)
                {
                    return true;
                }

                if (!TrainReady(owner, pos))
                {
                    Cancel();
                    return true;
                }
                _stage = 1;
                _startTime = Time.time;
            }
            return false;
        }

        private bool TrainReady(BotOwner owner, Vector3 pos) => owner.GetPlayer.MovementContext.IsGrounded
            && NavBridge.Arrived(pos, _edge, 0.45f) && NavGapDetector.Supported(pos, out var edge)
            && NavBridge.Arrived(edge, pos, 0.3f) && Datas.ExfilData.TrainEntry(owner, _train, edge);

        private bool Approach(BotOwner owner, Vector3 pos)
        {
            if (NavBridge.Arrived(pos, _edge, _train != null && _type != ENavGapType.None ? 0.16f : 0.32f))
            {
                return true;
            }

            if (Time.time >= _nextPressTime && (_approach != null || owner.Mover.ActualPathController?.CurPath == null))
            {
                _nextPressTime = Time.time + 0.6f;
                owner.GoToSomePointData.SetPoint(_edge);
                if (_approach != null)
                {
                    NavBridge.ApplyRoute(owner, _approach, _edge, _train == null ? 0.22f : 0.1f);
                }

                _approach = null;
                owner.GoToSomePointData.UpdateToGo(false, 0.8f);
            }
            owner.SetTargetMoveSpeed(0.8f);
            owner.Steering.LookToMovingDirection();
            return false;
        }

        private bool PreparePose(BotOwner owner, ENavGapType type)
        {
            var context = owner.GetPlayer.MovementContext;
            owner.Mover.Sprint(false);
            var prone = type == ENavGapType.Crawl;
            if (context.IsInPronePose != prone)
            {
                owner.Mover.DoProne(prone);
            }

            if (!prone)
            {
                owner.SetPose(type == ENavGapType.Crouch ? 0f : 1f);
            }

            owner.SetTargetMoveSpeed(prone ? 0.5f : 0.7f);
            return context.IsInPronePose == prone && (prone ? context.CharacterController.height <= 0.7f
                : type == ENavGapType.Crouch ? context.PoseLevel <= 0.15f && context.CharacterController.height <= 1.25f
                : context.PoseLevel >= 0.8f);
        }

        private void Direct(BotOwner owner, Vector3 point)
        {
            owner.Steering.LookToPoint(point + Vector3.up);
            owner.GoToSomePointData.Point = point;
            owner.GoToSomePointData._pointhRefreshed = false;
            owner.GoToSomePointData._lastPosibleRecalc = Time.time;
            if (Time.time < _nextPressTime)
            {
                return;
            }

            _nextPressTime = Time.time + 0.15f;
            owner.Mover.GoToPointNoWay(new Il2CppSystem.Nullable<Vector3>(point));
        }

        private void FailPassage()
        {
            NextPlanCooldownUntil = Time.time + 3f;
            if (_passage == ENavPassage.Office)
            {
                FailedOffice = true;
            }

            BlacklistVault(_edge, false);
            Cancel();
        }

        internal static int DescentStep(int step, float height, float distance)
        {
            if (height <= -9f)
            {
                return 5;
            }

            if (height < -7.5f || step >= 4)
            {
                return 4;
            }

            return distance < 0.3f ? step + 1 : step;
        }

        // 地面段按实际落地逐点推进，和单次跨越的完成条件不同。
        private void TickGroundExit(BotOwner owner, Vector3 pos)
        {
            var state = owner.GetMcsBotPlayerData();
            var now = Time.time;
            var road = _groundRoute.Way;
            var exit = _groundRoute.GroundExit;
            var trigger = _groundRoute.Trigger;
            var player = owner.GetPlayer;
            if (state == null || state.IntentVersion != _groundRoute.IntentVersion || state.MoveResetRequested || state.TargetPos != _destination
                || state.EscortZone != exit || state.LeadPlayer?.HealthController?.IsAlive != true || player.HealthController?.IsAlive != true
                || state.EscortStop != null || state.ClearanceStop != null || !state.HasIntent(Intents.ShouldEscort)
                || owner.Memory.GoalEnemy is { IsVisible: true } || TrapAvoidanceMgr.Current is not { } trapAvoidanceMgr || trigger == null
                || !trigger.enabled || !trigger.isTrigger || !trigger.gameObject.activeInHierarchy
                || now - _startTime > 90f || TrapAvoidanceMgr.Blocked(pos, road[_stage + 1], owner))
            {
                Cancel();
                return;
            }
            if (!_hopping)
            {
                if (!NavBridge.Arrived(pos, _edge, 0.85f) || !player.MovementContext.IsGrounded)
                {
                    Cancel();
                    return;
                }
                owner.Mover.Stop();
                _hopping = true;
                _pressAnchorTime = now;
            }
            var target = road[_stage + 1];
            if (now >= _nextProbe)
            {
                _nextProbe = now + 0.15f;
                if (!exit.GroundExitReady(state, trigger, _destination)
                    || TrapAvoidanceMgr.FlareExit(player.Location, state.EscortExit) && !trapAvoidanceMgr.HasClearance(owner, state.EscortExit)
                    || !exit.TryGroundFloor(owner, out var floor) || !NavBridge.Arrived(floor, _destination, 0.36f)
                    || !trapAvoidanceMgr.ClearDetour(owner, [pos, target], state.EscortExit)
                    || !NavGapDetector.Corridor(pos, target, 1.8f, owner, true))
                {
                    NextPlanCooldownUntil = now + 2f;
                    Cancel();
                    return;
                }
            }
            if (player.MovementContext.IsGrounded && NavBridge.Arrived(pos, target, 0.35f))
            {
                if (_stage + 1 == road.Length - 1)
                {
                    // 普通拐角容差可能让护航提前停在盒外，仍需复核实际接触。
                    if (!exit.Inside(pos) && (pos - target).sqrMagnitude > 0.000001f && now - _pressAnchorTime <= 3f)
                    {
                        if (PreparePose(owner, ENavGapType.Bridge))
                        {
                            owner.SetTargetMoveSpeed(0.3f);
                            Direct(owner, target);
                        }
                        return;
                    }
                    owner.Mover.Stop();
                    if (Datas.TriggerData.LiveContact(player, trigger) && exit.Inside(pos))
                    {
                        Cancel();
                    }
                    else if (now - _pressAnchorTime > 3f)
                    {
                        NextPlanCooldownUntil = now + 2f;
                        Cancel();
                    }
                    return;
                }
                _stage++;
                _nextProbe = _nextPressTime = 0f;
                _pressAnchor = pos;
                _pressAnchorTime = now;
                return;
            }
            if (Vector3.Distance(pos, target) + 0.25f < Vector3.Distance(_pressAnchor, target))
            {
                _pressAnchor = pos;
                _pressAnchorTime = now;
            }
            if (now - _pressAnchorTime > 3f || !NavBridge.OnSegment(road[_stage], target, pos, 0.6f))
            {
                NextPlanCooldownUntil = now + 2f;
                Cancel();
                return;
            }
            if (PreparePose(owner, ENavGapType.Bridge))
            {
                Direct(owner, target);
            }
        }

        private void TickTransit(BotOwner owner, Vector3 pos)
        {
            var state = owner.GetMcsBotPlayerData();
            var leaving = _passage == ENavPassage.SewerReturn;
            var data = _transit.Transit;
            if (state == null || state.IntentVersion != _transit.IntentVersion || state.MoveResetRequested || data == null
                || _transit.Door == null || !_transit.Door.isActiveAndEnabled || _transit.Door.DoorState != EFT.Interactive.EDoorState.Open
                || _transit.Trigger == null || data.SurveyBox(owner.GetPlayer.Location, leaving) != _transit.Trigger
                || !leaving && (state.EscortZone != null && state.EscortZone != data || _passage == ENavPassage.Sewer && !data.Touching(state.LeadPlayer))
                || TrapAvoidanceMgr.Current == null || Time.time - _startTime > 60f)
            {
                Cancel();
                return;
            }
            if (!leaving && data.Touching(owner.GetPlayer))
            {
                Cancel();
                return;
            }
            if (!_hopping)
            {
                if (!Approach(owner, pos))
                {
                    return;
                }

                _hopping = true;
                _hopStartTime = Time.time;
                _nextPressTime = 0f;
                owner.Mover.Stop();
            }
            if (Time.time - _hopStartTime > 30f)
            {
                FailPassage();
                return;
            }
            if (!owner.GetPlayer.MovementContext.IsGrounded)
            {
                return;
            }

            var steps = _transit.Steps;
            var descent = _passage == ENavPassage.Descent;
            if (descent)
            {
                if (_stage < steps.Length)
                {
                    _stage = DescentStep(_stage, pos.y, Vector3.ProjectOnPlane(steps[_stage] - pos, Vector3.up).magnitude);
                }

                if (_stage >= steps.Length)
                {
                    if ((pos - steps[^1]).sqrMagnitude < 2.25f && NavGapDetector.Supported(pos, out _))
                    {
                        FinishAndRelink(owner);
                    }

                    return;
                }
            }
            else if (_passage == ENavPassage.SewerReturn)
            {
                if (pos.z >= -24.55f)
                {
                    _stage = 1;
                }

                if (_stage == 1 && NavBridge.Arrived(pos, _destination, 0.35f))
                {
                    FinishAndRelink(owner);
                    return;
                }
            }
            else
            {
                if (pos.x < -25.6f)
                {
                    _stage = 1;
                }
            }
            var point = steps[_stage];
            var probe = pos + Vector3.ClampMagnitude(Vector3.ProjectOnPlane(point - pos, Vector3.up), 0.65f);
            if (TrapAvoidanceMgr.Blocked(pos, point, _botOwner) || Physics.Linecast(pos + Vector3.up, probe + Vector3.up,
                LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore)
                || (descent ? !NavGapDetector.Supported(point, out _) : !NavGapDetector.Supported(probe, out _)))
            {
                FailPassage();
                return;
            }
            if (PreparePose(owner, ENavGapType.Bridge))
            {
                Direct(owner, descent ? point : probe);
            }
        }

        private void TickExit(BotOwner owner, Vector3 pos)
        {
            if (Time.time - _startTime > 32f || _hopping && Time.time - _hopStartTime > 14f)
            {
                FailPassage();
                return;
            }
            var player = owner.GetPlayer;
            var context = player.MovementContext;
            if (!_hopping)
            {
                if (!Approach(owner, pos))
                {
                    return;
                }

                owner.Mover.Stop();
                _hopping = true;
                _hopStartTime = Time.time;
                _nextPressTime = 0f;
            }
            if (NavGapDetector.Beyond(_passage, pos) && context.IsGrounded && NavGapDetector.CanStand(pos)
                && (_passage == ENavPassage.Cistern || (_passage == ENavPassage.Bedroom ? _stage == 3 : _stage > 0))
                && NavMesh.SamplePosition(pos, out var ground, 0.3f, -1)
                && (NavBridge.Arrived(ground.position, _destination, 0.45f) || NavBridge.TryLeg(ground.position, _destination, out _)))
            {
                owner.Mover.Stop();
                if (!PreparePose(owner, ENavGapType.Bridge))
                {
                    return;
                }

                if (_settledSince == 0f)
                {
                    _settledSince = Time.time;
                }

                if (Time.time - _settledSince >= 0.25f)
                {
                    FinishAndRelink(owner);
                }

                return;
            }
            _settledSince = 0f;
            if (!context.IsGrounded)
            {
                return;
            }

            var point = _destination;
            var pose = ENavGapType.Crouch;
            switch (_passage)
            {
                case ENavPassage.Cistern:
                    point = new Vector3(Mathf.Min(pos.x + 0.65f, _destination.x), pos.y,
                        Mathf.Lerp(15.94f, 15.69f, Mathf.InverseLerp(-2.7f, -1.45f, pos.x)));
                    if (Time.time >= _nextProbe)
                    {
                        _nextProbe = Time.time + 0.2f;
                        if (!NavGapDetector.Corridor(pos, point, 1.25f, owner))
                        {
                            FailPassage();
                            return;
                        }
                    }
                    break;
                case ENavPassage.Bedroom:
                    if (_stage == 0)
                    {
                        if (!PreparePose(owner, ENavGapType.Bridge))
                        {
                            return;
                        }

                        if (TrapAvoidanceMgr.Blocked(pos, NavGapDetector.Bed, _botOwner))
                        {
                            FailPassage();
                            return;
                        }
                        VaultAim.FaceYaw(owner, NavGapDetector.Bed - pos);
                        Direct(owner, NavGapDetector.Bed);
                        context.TryJump();
                        _stage = 1;
                        return;
                    }
                    if (_stage == 1 && pos.y > 5.35f && (pos - NavGapDetector.Bed).sqrMagnitude < 0.85f * 0.85f)
                    {
                        _stage = 2;
                    }

                    if (_stage == 2 && pos.y > 4.9f && (pos - NavGapDetector.Sill).sqrMagnitude < 0.6f * 0.6f)
                    {
                        _stage = 3;
                    }

                    if (_stage == 1)
                    {
                        point = NavGapDetector.Bed;
                        pose = ENavGapType.Bridge;
                    }
                    else if (_stage == 2)
                    {
                        point = NavGapDetector.Sill;
                    }
                    else if (NavGapDetector.CanStand(pos))
                    {
                        pose = ENavGapType.Bridge;
                    }

                    break;
                default:
                    var crate = _passage == ENavPassage.Crate;
                    if (_stage == 0)
                    {
                        if (!PreparePose(owner, ENavGapType.Bridge))
                        {
                            return;
                        }

                        var aim = crate ? NavGapDetector.Crate : _destination;
                        if (TrapAvoidanceMgr.Blocked(pos, aim, _botOwner))
                        {
                            FailPassage();
                            return;
                        }
                        VaultAim.FaceYaw(owner, aim - pos);
                        Direct(owner, aim);
                        if (Time.time < _nextVaultTryTime)
                        {
                            return;
                        }

                        var component = player.VaultingComponent?.TryCast<VaultingComponent>();
                        if (component == null || !VaultAim.TryAlign(owner, component, aim - pos) || _probeFrame == Time.frameCount)
                        {
                            return;
                        }

                        component.Tick();
                        var strategy = component.GetVaultingStrategy();
                        var obstacle = component.VaultingModelDebug?.ObstacleCalculatorModelDebug;
                        var hit = obstacle?.TargetCollider;
                        var stable = hit != null && hit == _lastProbe && _lastStrategy == strategy && Time.frameCount - _probeFrame <= 3;
                        _lastProbe = hit;
                        _lastStrategy = strategy;
                        _probeFrame = Time.frameCount;
                        if (!stable || strategy == EVaultingStrategy.None || obstacle.DistanceToMainObstacle > 0.5f
                            || player.VaultingGameplayRestrictions?.CanVaulting() != true || !player.IsForwardInputDirection)
                        {
                            return;
                        }

                        if (!crate && (strategy == EVaultingStrategy.Climb || !WindowClear(hit, component.MaxWeightPointPosition))
                            || crate && hit != _obstacle)
                        {
                            FailPassage();
                            return;
                        }
                        _nextVaultTryTime = Time.time + 0.3f;
                        if (++_vaultTryCount > 3)
                        {
                            FailPassage();
                            return;
                        }
                        if (!StartVault(owner))
                        {
                            return;
                        }

                        _stage = 1;
                        return;
                    }
                    if (Time.time - _hopStartTime < 0.35f)
                    {
                        return;
                    }

                    if (crate && _stage == 1)
                    {
                        if (pos.y < 4.94f || pos.z > 50.25f || pos.x < 11.4f)
                        {
                            return;
                        }

                        if ((pos - NavGapDetector.Window).sqrMagnitude > 0.06f)
                        {
                            point = NavGapDetector.Window;
                        }
                        else
                        {
                            _stage = 2;
                        }
                    }
                    break;
            }
            if (TrapAvoidanceMgr.Blocked(pos, point, _botOwner))
            {
                FailPassage();
                return;
            }
            if (!PreparePose(owner, pose))
            {
                owner.Mover.Stop();
                return;
            }
            Direct(owner, point);
        }

        private bool WindowClear(Collider selected, Vector3 point)
        {
            if (_obstacle == null || !NavGapDetector.Supported(_destination, out _) || !NavGapDetector.CanStand(_destination))
            {
                return false;
            }

            var axis = Vector3.ProjectOnPlane(_destination - _edge, Vector3.up).normalized;
            if (!Physics.Raycast(_face - axis * 0.35f, axis, out var face, 0.45f, LayersMaskController.PlayerStaticCollisionsMask,
                QueryTriggerInteraction.Ignore) || face.collider != _obstacle || (face.point - _face).sqrMagnitude > 0.0025f)
            {
                return false;
            }

            if (selected == _obstacle)
            {
                return true;
            }

            return selected == _sill && point.x is >= 14.16f and <= 14.55f && point.y is >= 1.94f and <= 2.04f
                && point.z is >= 44.47f and <= 44.65f && Physics.Raycast(point + Vector3.up * 0.2f, Vector3.down, out var top,
                    0.3f, LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore)
                && top.collider == selected && top.normal.y >= 0.75f && (top.point - point).sqrMagnitude <= 0.0025f;
        }

        private bool StartVault(BotOwner owner)
        {
            McsVaultScope = true;
            try
            {
                if (!owner.GetPlayer.VaultingComponent.TryVaulting())
                {
                    return false;
                }
            }
            finally
            {
                McsVaultScope = false;
            }
            owner.Mover.Stop();
            owner.GetPlayer.OnVaulting();
            _hopping = true;
            _hopStartTime = Time.time;
            return true;
        }

        private void TickPassage(BotOwner owner, Vector3 pos)
        {
            if (_returnRoute != null)
            {
                var state = owner.GetMcsBotPlayerData();
                if (state == null || state.MoveResetRequested || state.IntentVersion != _returnRoute.IntentVersion
                    || owner.GetPlayer.ExfiltrationPoint != null || owner.Memory.GoalEnemy is { IsVisible: true }
                    || _returnRoute.ReturnReference == null || TrapAvoidanceMgr.Current is not { } guard
                    || (owner.GetPlayer.Location == "Woods" ? NavBridge.OutskirtsBox(owner) : guard.BasementBox()) != _returnRoute.ReturnReference
                    || !_hopping && !NavBridge.Arrived(pos, _edge, 0.32f))
                {
                    Cancel();
                    return;
                }
                if (!_hopping && Time.time - _startTime < 0.3f)
                {
                    owner.Mover.Stop();
                    return;
                }
                if (Time.time >= _nextProbe && (!guard.ClearDetour(owner, [pos, _destination], string.Empty)
                    || !NavGapDetector.Corridor(_destination, pos, 1.75f, owner)))
                {
                    FailPassage();
                    return;
                }
            }
            if (Time.time - _startTime > 18f || TrapAvoidanceMgr.Blocked(_hopping ? pos : _edge, _destination, _botOwner))
            {
                FailPassage();
                return;
            }
            if (!_hopping)
            {
                if (!Approach(owner, pos))
                {
                    return;
                }

                if (_bus?.Shoulder == true && (!owner.GetPlayer.MovementContext.IsGrounded
                    || !Datas.TransitData.ShoulderWalk(owner, _bus.Trigger, pos, _destination)))
                {
                    FailPassage();
                    return;
                }
                owner.Mover.Stop();
                _hopping = true;
                _hopStartTime = Time.time;
                _nextPressTime = 0f;
            }
            var dir = _destination - _edge;
            dir.y = 0f;
            if (_train == null && _bus == null && NavBridge.Arrived(pos, _destination, 0.35f) && Vector3.Dot(pos - _edge, dir) >= dir.sqrMagnitude * 0.8f
                && (_cabin == null || (_cabin.LeavingCabin ? !Datas.TriggerData.LiveContact(owner.GetPlayer, _cabin.Trigger)
                    : Datas.ExfilData.InCabin(owner.GetPlayer, _cabin.Cabin, _cabin.Trigger)))
                && owner.GetPlayer.MovementContext.IsGrounded && NavGapDetector.CanStand(pos) && NavMesh.SamplePosition(pos, out _, 0.22f, -1))
            {
                owner.Mover.Stop();
                if (_settledSince == 0f)
                {
                    _settledSince = Time.time;
                }

                if (Time.time - _settledSince >= 0.25f)
                {
                    FinishAndRelink(owner);
                }

                return;
            }
            _settledSince = 0f;
            if (!PreparePose(owner, _type))
            {
                owner.Mover.Stop();
                if (Time.time - _hopStartTime > 3f)
                {
                    FailPassage();
                }

                return;
            }
            if (_train != null && !_train.TrainHop && _type == ENavGapType.Bridge && _stage == 1
                && Time.time - _hopStartTime > 0.65f && IsPressed(pos) && NavBridge.Arrived(pos, _edge, 0.16f)
                && owner.GetPlayer.MovementContext.IsGrounded && NavGapDetector.Supported(pos, out var foot)
                && NavBridge.Arrived(foot, pos, 0.3f) && NavGapDetector.TrainJump(owner, foot, _destination))
            {
                _train.TrainHop = true;
            }

            if (_train?.TrainHop == true)
            {
                if (_stage == 1)
                {
                    var player = owner.GetPlayer;
                    if (!player.MovementContext.CanJump || player.Physical?.CanJump != true || !NavBridge.Arrived(pos, _edge, 0.16f) || !TrainReady(owner, pos))
                    {
                        Cancel();
                        return;
                    }
                    _stage = 2;
                    _hopStartTime = Time.time;
                    Direct(owner, _destination);
                    player.MovementContext.TryJump();
                    return;
                }
                if (Time.time - _hopStartTime > 2.5f)
                {
                    Cancel();
                    return;
                }
            }
            else if (Time.time >= _nextProbe)
            {
                _nextProbe = Time.time + 0.25f;
                if (_train != null ? !NavGapDetector.Supported(_edge, out var step) || !Datas.ExfilData.TrainEntry(owner, _train, step)
                    || (pos - _edge).sqrMagnitude > 9f
                    : !NavGapDetector.Corridor(pos, _destination, _type == ENavGapType.Bridge ? 1.75f : _type == ENavGapType.Crouch ? 1.25f : 0.7f, owner)
                    && (_bus == null || _bus.Shoulder || !NavGapDetector.BusSteps(owner, pos, _destination)))
                {
                    FailPassage();
                    return;
                }
            }
            if (_bus?.Shoulder == true)
            {
                owner.SetTargetMoveSpeed(0.3f);
            }

            Direct(owner, _destination);
        }

        private void TickVault(BotOwner botOwner, Vector3 pos)
        {
            if (Time.time - _startTime > 12f)
            {
                BlacklistVault(_face, true);
                Cancel();
                return;
            }
            if (_hopping)
            {
                if (_train == null && _bus == null && IsAcrossObstacle(pos))
                {
                    FinishAndRelink(botOwner);
                    return;
                }

                if (_train == null && Time.time - _hopStartTime > 2.5f && IsPressed(pos) && !NavMesh.SamplePosition(pos, out _, 0.5f, -1))
                {
                    BlacklistVault(_face, true);
                    Cancel();
                    return;
                }

                return;
            }

            if (_train == null && _bus == null && IsAcrossObstacle(pos))
            {
                FinishAndRelink(botOwner);
                return;
            }

            if (!_arrived)
            {
                var toEdge = _edge - pos;
                toEdge.y = 0f;

                var vaultingInterface = botOwner.GetPlayer.VaultingComponent;
                var component = vaultingInterface == null ? null : vaultingInterface.TryCast<VaultingComponent>();
                component?.Tick();
                var obstacle = component?.VaultingModelDebug?.ObstacleCalculatorModelDebug;
                var hasObstacle = _obstacle != null && obstacle?.TargetCollider == _obstacle;

                if (toEdge.magnitude <= 2.5f)
                {
                    PressInto(botOwner);
                }
                else
                {
                    botOwner.GoToSomePointData.SetPoint(_edge);
                }

                if (toEdge.magnitude <= 1.2f && Mathf.Abs(pos.y - _edge.y) <= 0.5f
                    && ((hasObstacle && obstacle.DistanceToMainObstacle <= 0.45f) || IsPressed(pos)))
                {
                    _arrived = true;
                    _arrivedTime = Time.time;
                    _nextVaultTryTime = Time.time + 0.2f;
                    return;
                }

                if (Time.time - _startTime > 8f)
                {
                    BlacklistVault(_face, false);
                    NextPlanCooldownUntil = Time.time + 8f;
                    Cancel();
                }

                return;
            }

            var faceDir = _destination - _edge;
            faceDir.y = 0f;
            if (faceDir.sqrMagnitude > 0.001f)
            {
                faceDir.Normalize();
                botOwner.Steering.LookToPoint(_edge + faceDir * 2f);
            }

            if (botOwner.GetPlayer.MovementContext.IsSprintEnabled)
            {
                botOwner.Mover.Sprint(false);
            }

            var vaultingComponentInterface = botOwner.GetPlayer.VaultingComponent;
            var vaultingComponent = vaultingComponentInterface == null ? null : vaultingComponentInterface.TryCast<VaultingComponent>();

            if (Time.time < _nextVaultTryTime)
            {
                PressInto(botOwner);
                return;
            }

            if (vaultingComponent != null
                && (vaultingComponent._vaultingContext.IsAnimatorInTransitionState(0) || vaultingComponent._vaultingContext.PlayerAnimatorIsJumpSetted())
                && Time.time - _arrivedTime < 2.5f)
            {
                PressInto(botOwner);
                return;
            }

            VaultAim.FaceYaw(botOwner, faceDir);
            vaultingComponent?.Tick();

            if (_bus != null && (!NavGapDetector.BusClear(botOwner, _edge, _destination, false, out var currentFace, out _)
                || currentFace.collider != _obstacle || (currentFace.point - _face).sqrMagnitude > 0.01f
                || vaultingComponent?.GetVaultingStrategy() != EVaultingStrategy.Climb))
            {
                FailPassage();
                return;
            }
            if (_obstacle == null || NavGapExecutor.IsVaultBlacklisted(_face)
                || !VaultAim.TryAlign(botOwner, vaultingComponent, faceDir)
                || vaultingComponent?.VaultingModelDebug?.ObstacleCalculatorModelDebug?.TargetCollider != _obstacle
                || !NavGapDetector.CanStand(_destination))
            {
                BlacklistVault(_face, false);
                NextPlanCooldownUntil = Time.time + 8f;
                Cancel();
                return;
            }

            if (_train != null && (!TrainReady(botOwner, pos) || vaultingComponent.GetVaultingStrategy() != EVaultingStrategy.Climb
                || botOwner.GetPlayer.VaultingGameplayRestrictions?.CanVaulting() != true || !botOwner.GetPlayer.IsForwardInputDirection))
            {
                Cancel();
                return;
            }
            _vaultTryCount++;
            if (StartVault(botOwner))
            {
                return;
            }

            if (_vaultTryCount >= 2)
            {
                BlacklistVault(_face, true);
                Cancel();
            }
            else
            {
                _nextVaultTryTime = Time.time + 0.8f;
            }
        }

        private void PressInto(BotOwner botOwner)
        {
            if (Time.time < _nextPressTime)
            {
                return;
            }

            _nextPressTime = Time.time + 0.25f;

            var direction = _destination - _edge;
            direction.y = 0f;
            if (direction.sqrMagnitude > 0.001f)
            {
                direction.Normalize();
            }

            var pressTarget = _edge + direction;
            if (TrapAvoidanceMgr.Blocked(botOwner.Position, pressTarget, _botOwner))
            {
                FailPassage();
                return;
            }
            botOwner.GoToSomePointData.SetPoint(pressTarget);
            botOwner.Mover.GoToPointNoWay(new Il2CppSystem.Nullable<Vector3>(pressTarget));
        }

        private bool IsPressed(Vector3 pos)
        {
            if (pos.McsSqrDistance(_pressAnchor) > 0.05f * 0.05f)
            {
                _pressAnchor = pos;
                _pressAnchorTime = Time.time;
                return false;
            }

            return Time.time - _pressAnchorTime > 0.4f;
        }

        private bool IsAcrossObstacle(Vector3 pos)
        {
            var dir = _destination - _edge;
            dir.y = 0f;
            var total = dir.magnitude;
            if (total < 0.01f)
            {
                return false;
            }

            return Mathf.Abs(pos.y - _destination.y) < 0.55f && (pos - _destination).sqrMagnitude <= 2.25f
                && Vector3.Dot(pos - _face, dir / total) > 0.1f
                && Vector3.Dot(pos - _edge, dir / total) > total * 0.6f && NavMesh.SamplePosition(pos, out _, 0.3f, -1);
        }

        private void FinishAndRelink(BotOwner botOwner)
        {
            var pos = botOwner.Position;
            if (!botOwner.GetPlayer.MovementContext.IsGrounded || !NavMesh.SamplePosition(pos, out var sample, 0.3f, -1)
                || TrapAvoidanceMgr.Blocked(pos, sample.position, _botOwner))
            {
                return;
            }
#if DEBUG
            if (_hopping)
            {
                Extensibility.McsSubsystemBootstrap.OnNavLanded?.Invoke(botOwner, _type, _edge, pos);
            }
#endif
            if (_cabin == null && _returnRoute == null && _passage == ENavPassage.None && _hopping && _type != ENavGapType.StepDown)
            {
                PlayerVaultHints.Add(new VaultHint
                {
                    StartPos = _edge,
                    EndPos = sample.position,
                    Forward = (sample.position - _edge).normalized,
                    Type = _type,
                    Expires = Time.time + 90f
                });
            }

            botOwner.Mover._lastGoodCastPoint = sample.position;
            botOwner.Mover._lastGoodCastPointTime = Time.time;
            NextPlanCooldownUntil = Time.time + 0.35f;
            Cancel();
        }

        private bool ShouldFinish(BotOwner botOwner)
        {
            var pos = botOwner.Position;
            return Mathf.Abs(pos.y - _destination.y) <= 0.2f && pos.McsSqrDistance(_destination) <= 2.25f
                && pos.y < _edge.y - 0.2f && Vector3.Dot(pos - _edge, _destination - _edge) > 0f
                && NavMesh.SamplePosition(pos, out _, 0.3f, -1);
        }

        public void Cancel()
        {
            if (!IsCrossing)
            {
                return;
            }

            if (_botOwner != null)
            {
                if (_hopping)
                {
                    _botOwner.Mover.Stop();
                    if ((LowPass || _passage != ENavPassage.None) && _botOwner.GetPlayer != null && NavGapDetector.CanStand(_botOwner.Position))
                    {
                        if (_botOwner.GetPlayer.MovementContext.IsInPronePose != _initialProne)
                        {
                            _botOwner.Mover.DoProne(_initialProne);
                        }

                        _botOwner.SetPose(_initialPose);
                    }
                    _recentHopEnds[_botOwner.Pointer] = Time.time;
                }
                else
                {
                    _botOwner.Mover.Stop();
                    RecordAbort(_botOwner);
                }
            }

            IsCrossing = false;
            _hopping = false;
            _arrived = false;
            _cabin = _train = _bus = _transit = _groundRoute = _returnRoute = null;
            _obstacle = _sill = null;
            _lastProbe = null;
            _approach = null;
            if (_botOwner != null)
            {
                _crossingBots.Remove(_botOwner.Pointer);
            }
        }

        private void RecordAbort(BotOwner botOwner)
        {
            var now = Time.time;
            var stale = new List<IntPtr>();
            foreach (var pair in _recentAborts)
            {
                if (now - pair.Value >= ABORT_GUARD_DURATION)
                {
                    stale.Add(pair.Key);
                }
            }

            foreach (var owner in stale)
            {
                _recentAborts.Remove(owner);
            }

            _recentAborts[botOwner.Pointer] = now;
        }
    }
}
