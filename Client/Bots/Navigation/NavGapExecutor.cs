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
        private static readonly Dictionary<BotOwner, NavGapExecutor> _crossingBots = new Dictionary<BotOwner, NavGapExecutor>();
        private static readonly Dictionary<BotOwner, float> _recentHopEnds = new Dictionary<BotOwner, float>();
        private static readonly Dictionary<BotOwner, float> _recentAborts = new Dictionary<BotOwner, float>();
        private static readonly List<VaultBlacklistEntry> _vaultBlacklist = new List<VaultBlacklistEntry>();
        private static readonly Dictionary<BotOwner, RescueWatch> _rescueWatches = new Dictionary<BotOwner, RescueWatch>();

        private const float ABORT_GUARD_DURATION = 1.5f;
        private const float VAULT_BLACKLIST_RADIUS = 1.5f;
        private const float VAULT_BLACKLIST_DURATION = 60f;
        private float _settledSince;
        private float _nextProbe;
        private float _initialPose;
        private bool _initialProne;
        private bool _lowPass => _type is ENavGapType.Bridge or ENavGapType.Crouch or ENavGapType.Crawl;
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
        public bool IsCrossing { get; private set; }
        public float NextPlanCooldownUntil { get; private set; }
        public BotOwner BotOwner => _botOwner;
        public static bool RescueInProgress;
        public static bool McsVaultScope;
        public bool IsHoppingNow => _hopping;

        internal static bool ControlsMovement(BotOwner owner) => owner != null && _crossingBots.TryGetValue(owner, out var active)
            && (active._hopping || active._lowPass);

        public static bool IsHopping(BotOwner botOwner)
        {
            return botOwner != null && _crossingBots.TryGetValue(botOwner, out var executor) && executor._hopping;
        }

        internal static void ClearRaidState()
        {
            _crossingBots.Clear();
            _recentAborts.Clear();
            _recentHopEnds.Clear();
            _rescueWatches.Clear();
            _vaultBlacklist.Clear();
        }

        public static bool IsApproaching(BotOwner botOwner)
        {
            if (botOwner == null)
            {
                return false;
            }

            if (_crossingBots.TryGetValue(botOwner, out var executor))
            {
                return !executor._hopping;
            }

            return _recentAborts.TryGetValue(botOwner, out var abortedAt) && Time.time - abortedAt < ABORT_GUARD_DURATION;
        }

        public static bool EndedHopRecently(BotOwner botOwner)
        {
            return botOwner != null && _recentHopEnds.TryGetValue(botOwner, out var time) && Time.time - time < 3f;
        }

        public static bool IsHoppingPlayer(Transform root)
        {
            foreach (var executor in _crossingBots.Values)
            {
                if (executor._hopping && !executor._lowPass && root != null && executor._botOwner?.GetPlayer?.gameObject == root.gameObject)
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

        public static void OnMoverTick(BotOwner botOwner)
        {
            if (botOwner == null || !botOwner.IsMcsBotPlayer)
            {
                return;
            }

            if (botOwner.GetPlayer == null || botOwner.IsDead)
            {
                _crossingBots.Remove(botOwner);
                _rescueWatches.Remove(botOwner);
                return;
            }

            if (!_rescueWatches.TryGetValue(botOwner, out var watch))
            {
                watch = new RescueWatch();
                _rescueWatches[botOwner] = watch;
            }

            watch.Update(botOwner, botOwner.Position, _crossingBots.ContainsKey(botOwner));

            if (_crossingBots.TryGetValue(botOwner, out var executor))
            {
                executor.Tick(botOwner);
            }
        }

        public void Begin(NavGapInfo gap, BotOwner botOwner)
        {
            var sameGap = _hasGap && _botOwner == botOwner && Vector3.Distance(gap.NearPoint, _lastGapNear) <= 1f;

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
            _crossingBots[botOwner] = this;
        }

        private void Tick(BotOwner botOwner)
        {
            var pos = botOwner.Position;
            if (!_hopping && TrapAvoidanceMgr.Blocked(_edge, _destination))
            {
                NextPlanCooldownUntil = Time.time + 3f;
                Cancel();
                return;
            }
            if (_lowPass)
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

            if (ShouldFinish(botOwner))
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

            botOwner.Mover.GoToPointNoWay(_destination);
            botOwner.GoToSomePointData.Point = _destination;
            botOwner.GoToSomePointData._lastPosibleRecalc = Time.time;
            botOwner.GoToSomePointData._pointhRefreshed = false;

        }

        private bool Approach(BotOwner owner, Vector3 pos)
        {
            if (NavBridge.Arrived(pos, _edge, 0.32f)) return true;
            if (Time.time >= _nextPressTime)
            {
                _nextPressTime = Time.time + 0.6f;
                owner.GoToSomePointData.SetPoint(_edge);
                owner.GoToSomePointData.UpdateToGo(false, 0.8f);
            }
            return false;
        }

        private bool PreparePose(BotOwner owner, ENavGapType type)
        {
            var context = owner.GetPlayer.MovementContext;
            owner.Mover.Sprint(false);
            var prone = type == ENavGapType.Crawl;
            if (context.IsInPronePose != prone) owner.Mover.DoProne(prone);
            if (!prone) owner.SetPose(type == ENavGapType.Crouch ? 0f : 1f);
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
            if (Time.time < _nextPressTime) return;
            _nextPressTime = Time.time + 0.15f;
            owner.Mover.GoToPointNoWay(point);
        }

        private void FailPassage()
        {
            NextPlanCooldownUntil = Time.time + 3f;
            BlacklistVault(_edge, false);
            Cancel();
        }

        private void TickPassage(BotOwner owner, Vector3 pos)
        {
            if (Time.time - _startTime > 18f || TrapAvoidanceMgr.Blocked(_hopping ? pos : _edge, _destination))
            {
                FailPassage();
                return;
            }
            if (!_hopping)
            {
                if (!Approach(owner, pos)) return;
                owner.Mover.Stop();
                _hopping = true;
                _hopStartTime = Time.time;
                _nextPressTime = 0f;
            }
            var dir = _destination - _edge;
            dir.y = 0f;
            if (NavBridge.Arrived(pos, _destination, 0.35f) && Vector3.Dot(pos - _edge, dir) >= dir.sqrMagnitude * 0.8f
                && owner.GetPlayer.MovementContext.IsGrounded && NavGapDetector.CanStand(pos) && NavMesh.SamplePosition(pos, out _, 0.22f, -1))
            {
                owner.Mover.Stop();
                if (_settledSince == 0f) _settledSince = Time.time;
                if (Time.time - _settledSince >= 0.25f) FinishAndRelink(owner);
                return;
            }
            _settledSince = 0f;
            if (!PreparePose(owner, _type))
            {
                owner.Mover.Stop();
                if (Time.time - _hopStartTime > 3f) FailPassage();
                return;
            }
            if (Time.time >= _nextProbe)
            {
                _nextProbe = Time.time + 0.25f;
                if (!NavGapDetector.Corridor(pos, _destination, _type == ENavGapType.Bridge ? 1.75f : _type == ENavGapType.Crouch ? 1.25f : 0.7f))
                {
                    FailPassage();
                    return;
                }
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
                if (IsAcrossObstacle(pos))
                {
                    FinishAndRelink(botOwner);
                    return;
                }

                if (Time.time - _hopStartTime > 2.5f && IsPressed(pos) && !NavMesh.SamplePosition(pos, out _, 0.5f, -1))
                {
                    BlacklistVault(_face, true);
                    Cancel();
                    return;
                }

                return;
            }

            if (IsAcrossObstacle(pos))
            {
                FinishAndRelink(botOwner);
                return;
            }

            if (!_arrived)
            {
                var toEdge = _edge - pos;
                toEdge.y = 0f;

                var component = botOwner.GetPlayer.VaultingComponent as VaultingComponent;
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

            var vaultingComponent = botOwner.GetPlayer.VaultingComponent as VaultingComponent;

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

            _vaultTryCount++;
            bool tryResult;
            McsVaultScope = true;
            try
            {
                tryResult = botOwner.GetPlayer.VaultingComponent.TryVaulting();
            }
            finally
            {
                McsVaultScope = false;
            }

            if (tryResult)
            {
                botOwner.Mover.Stop();
                botOwner.GetPlayer.OnVaulting();
                _hopping = true;
                _hopStartTime = Time.time;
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
            botOwner.GoToSomePointData.SetPoint(pressTarget);
            botOwner.Mover.GoToPointNoWay(pressTarget);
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
                || TrapAvoidanceMgr.Blocked(pos, sample.position)) return;
            botOwner.Mover._lastGoodCastPoint = sample.position;
            botOwner.Mover._lastGoodCastPointTime = Time.time;
            NextPlanCooldownUntil = Time.time + 0.35f;
            Cancel();
        }

        private bool ShouldFinish(BotOwner botOwner)
        {
            var pos = botOwner.Position;
            return Mathf.Abs(pos.y - _destination.y) <= 0.2f && pos.McsSqrDistance(_destination) <= 2.25f
                && NavMesh.SamplePosition(pos, out _, 0.3f, -1);
        }

        public void Cancel()
        {
            if (!IsCrossing) return;
            if (_botOwner != null)
            {
                if (_hopping)
                {
                    _botOwner.Mover.Stop();
                    if (_lowPass && _botOwner.GetPlayer != null && NavGapDetector.CanStand(_botOwner.Position))
                    {
                        if (_botOwner.GetPlayer.MovementContext.IsInPronePose != _initialProne) _botOwner.Mover.DoProne(_initialProne);
                        _botOwner.SetPose(_initialPose);
                    }
                    _recentHopEnds[_botOwner] = Time.time;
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
            _obstacle = null;
            if (_botOwner != null)
            {
                _crossingBots.Remove(_botOwner);
            }
        }

        private void RecordAbort(BotOwner botOwner)
        {
            var now = Time.time;
            var stale = new List<BotOwner>();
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

            _recentAborts[botOwner] = now;
        }
    }
}
