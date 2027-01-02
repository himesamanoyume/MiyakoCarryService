

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.Interactive;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Mgrs;
using UnityEngine.AI;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Misc;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using SPTushonka.Reflection.Il2Cpp;

namespace MiyakoCarryService.Client.Datas
{
    public class McsBotPlayerData : PlayerData
    {
        private BotOwner _botOwnerRef;
        public BotOwner BotOwner => _botOwnerRef;
        private Player _leadPlayeRef;
        public Player LeadPlayer => _leadPlayeRef;
        public GamePlayerOwner LeadPlayerGamePlayerOwner => McsAILeadPlayer.GamePlayerOwner;
        private McsAILeadPlayer _mcsAILeadPlayerRef;
        public McsAILeadPlayer McsAILeadPlayer => _mcsAILeadPlayerRef;
        public BodyPartType AimingBodyPartType = BodyPartType.head;
        public int CarryServiceLevel
        {
            get
            {
                if (field <= 0)
                {
                    var player = Player;
                    if (player == null)
                    {
                        return 5;
                    }

                    field = BotSettingUtils.GetCarryServiceLevel(player.Profile.Info.Level);
                }

                return field;
            }
            set => field = value;
        }

        internal string EscortExit;
        internal TriggerData EscortZone;
        internal Vector3? EscortStop;
        internal float NextEscortReview;
        internal float BrakeUntil;
        internal float WalkUntil;
        internal float LastBump = float.NegativeInfinity;
        internal float NextFloorCheck;
        internal bool RetryEscortStop;
        internal TriggerData QuestZone;
        internal Vector3? ClearanceStop;
        internal float NextClearanceCheck;
        internal ExfiltrationPoint TrainExit;
        internal Models.NavGapInfo TrainPlan;
        internal bool BoardingTrain => TrainPlan != null;
        internal int TrainArrivalFrame = -1;
        internal float TrainArrivalTime;
        internal int TrainAttempts;
        internal IEnumerator<Models.NavGapInfo> TrainSearch;
        internal bool TrainRetry;
        internal int TrainSearchFrame = -1;
        internal string TrainDetail;
        internal float TrainWaitUntil;
        internal float NextTrainProbe;

        private void ClearTrain()
        {
            TrainSearch?.Dispose();
            TrainSearch = null;
            TrainDetail = null;
            TrainRetry = false;
            TrainSearchFrame = -1;
            TrainExit = null;
            TrainPlan = null;
            TrainArrivalFrame = -1;
            TrainAttempts = 0;
            TrainArrivalTime = TrainWaitUntil = NextTrainProbe = 0f;
        }

        public Vector3? TargetPos = null;
        internal Vector3 ActivationPosition;
        public bool MoveResetRequested = false;
        public string ProxyTargetId = null;
        internal DoorData ProxyDoor;
        internal SwitchData LabDevice;
        internal Switch LabCall;
        internal ExfiltrationPoint LabPoint;
        internal float LabDeadline, LabFaceUntil;

        private void ClearLab()
        {
            LabDevice = null;
            LabCall = null;
            LabPoint = null;
            LabDeadline = LabFaceUntil = 0f;
        }

        internal SwitchData D2Switch;
        internal Switch D2Next;
        internal ExfiltrationPoint D2Submitted;
        internal float D2Deadline, D2Review;
        internal int DoorAttempts;
        internal float DoorDeadline;
        internal bool ClearingGate;
        public LootData LootingTarget = null;
        private Transform _reservedLootRoot;
        private float _bestLootDistance;
        private float _bestLootPathDistance;
        private Vector3 _lootProgressAnchor;
        private float _lootMovementTime;
        private float _lootProgressTime;
        private CancellationTokenSource _lootInteraction;
        public bool NeedRestoreLootWeapon
        {
            get; private set;
        }
        private int _restoreLootWeaponRetries;
        private float _nextRestoreLootWeaponTime;
        private float _restoreLootWeaponEndTime;

        internal bool TryReserveLoot(LootData target)
        {
            var root = target?.RootTransform;
            if (LootingTarget != null || root == null || target.Item == null || target.Offer == null || target.LootProps == null
                || LootDataMgr.IsLockedLootingTarget(target) || LootDataMgr.IsLockedLootingTargetRootTransform(root))
            {
                return false;
            }

            LootDataMgr.LockLootItemToTarget(target);
            LootDataMgr.LockLootingTargetRootTransform(root);
            _reservedLootRoot = root;
            LootingTarget = target;
            _bestLootDistance = float.PositiveInfinity;
            _bestLootPathDistance = float.PositiveInfinity;
            return true;
        }

        internal bool TryGetLootPosition(out Vector3 position)
        {
            position = default;
            var target = LootingTarget;
            if (_reservedLootRoot == null || target == null || target.RootTransform != _reservedLootRoot || target.Offer == null
                || target.LootProps == null || !LootDataMgr.IsLockedLootingTarget(target)
                || !LootDataMgr.IsLockedLootingTargetRootTransform(_reservedLootRoot))
            {
                return false;
            }

            position = _reservedLootRoot.position;
            return true;
        }

        internal bool LootApproachStalled(Vector3 position, float distance, float now, float remaining)
        {
            if (float.IsPositiveInfinity(_bestLootDistance) || (position - _lootProgressAnchor).sqrMagnitude >= 1f)
            {
                _lootProgressAnchor = position;
                _lootMovementTime = now;
            }
            if (distance < _bestLootDistance - 0.5f)
            {
                _bestLootDistance = distance;
                _bestLootPathDistance = Mathf.Min(_bestLootPathDistance, remaining);
                _lootProgressTime = now;
            }
            else if (remaining > 0f && remaining < _bestLootPathDistance - 2f)
            {
                _bestLootPathDistance = remaining;
                _lootProgressTime = now;
            }
            return now - _lootMovementTime >= 12f || now - _lootProgressTime >= 30f;
        }

        internal void FinishLoot(bool cooldown)
        {
            try
            {
                if (cooldown && LootingTarget?.LootProps != null && McsAILeadPlayer != null && BotOwner != null
                    && LootingTarget.LootProps.TryGetValue(McsAILeadPlayer, out var prop))
                {
                    prop.SetLootCooldown(BotOwner);
                }
            }
            finally
            {
                IsLooting = false;
            }
        }

        internal CancellationTokenSource BeginLootInteraction()
        {
            NeedRestoreLootWeapon |= Player?.HandsController?.TryCast<Player.FirearmController>() != null;
            IsTaskRunning = true;
            return _lootInteraction = new CancellationTokenSource();
        }

        internal void EndLootInteraction(CancellationTokenSource interaction)
        {
            if (_lootInteraction != interaction)
            {
                return;
            }

            _lootInteraction = null;
            _nextWoundCheck = _nextEmergencyNeedCheckTime = 0f;
            IsTaskRunning = false;
            _restoreLootWeaponRetries = 0;
            _nextRestoreLootWeaponTime = Time.time;
            _restoreLootWeaponEndTime = Time.time + 15f;
            if (!interaction.IsCancellationRequested)
            {
                FinishLoot(true);
            }
        }

        public void TryRestoreLootWeapon()
        {
            var time = Time.time;
            if (!NeedRestoreLootWeapon || IsTaskRunning)
            {
                return;
            }
            var player = Player;
            if (player?.HandsController?.TryCast<Player.FirearmController>() != null || player?.HandsController?.TryCast<Player.MedsController>() != null)
            {
                NeedRestoreLootWeapon = false;
                return;
            }
            if (time < _nextRestoreLootWeaponTime)
            {
                return;
            }

            _nextRestoreLootWeaponTime = time + 0.5f;
            var botOwner = BotOwner;
            if (player == null || botOwner == null || botOwner.IsDead || botOwner.WeaponManager.IsMelee
                || time >= _restoreLootWeaponEndTime || _restoreLootWeaponRetries >= 3)
            {
                NeedRestoreLootWeapon = false;
                return;
            }

            var selector = botOwner.WeaponManager.Selector;
            if (selector == null || selector.IsChanging || botOwner.Medecine.Using || Tools.IsReloading(botOwner)
                || botOwner.WeaponManager.Grenades?.ThrowindNow == true || botOwner.ShootData.Shooting
                || player.ProcessStatus != Player.EProcessStatus.None || player.InventoryController.ActiveEvents.Count > 0)
            {
                return;
            }
            var hands = player.HandsController;
            if ((hands?.TryCast<Player.EmptyHandsController>() == null && hands?.TryCast<Player.KnifeController>() == null)
                || hands.IsInInteractionStrictCheck() || hands.IsHandsProcessing() || hands.IsInventoryOpen())
            {
                return;
            }
            _restoreLootWeaponRetries++;
            _nextRestoreLootWeaponTime = time + 5f;
            selector.UpdateWeaponsList();
            botOwner.McsReturnWeapon();
        }
        public List<Vector3> ClearAreaPoints = null;
        public int ClearAreaIndex = 0;
        public float ClearAreaLookAroundUntil = 0f;
        public bool IsLooting
        {
            get => field;
            set
            {
                field = value;
                if (!field && LootingTarget != null)
                {
                    _lootInteraction?.Cancel();
                    LootDataMgr.UnlockLootingTarget(LootingTarget);
                    LootDataMgr.UnlockLootingTargetRootTransform(_reservedLootRoot);
                    _reservedLootRoot = null;
                    LootingTarget = null;
                    if (HasIntent(Intents.ShouldLootProxyAction))
                    {
                        ProxyTargetId = null;
                        TargetPos = null;
                        RemoveIntent(Intents.ShouldLootProxyAction);
                    }
                }
            }
        }
        public bool IsTaskRunning = false;
        private HashSet<string> _intents = new();
        private HashSet<LootData> _vanishingCurseLootItems = new();
        private const float EMERGENCY_NEED_CHECK_INTERVAL = 5f;
        private const float AMMO_SUFFICIENT_MULTIPLIER = 3f;
        private const int DEFAULT_MAG_CAPACITY = 30;
        private const int REQUIRED_MAG_COUNT = 3;
        private float _nextEmergencyNeedCheckTime = 0f;
        private float _nextWoundCheck;
        private bool _refreshFirstAid;
        private float _nextWoundReport;
        private float _nextMedicalPathCheck;
        private Meds _woundMed;
        private float _lastHealth;
        private float _losingHealthUntil;
        private EDamageEffectType? _bleeding;
        private EBodyPart _woundPart;
        private readonly Il2CppSystem.Collections.Generic.List<Meds> _availableMeds = new();
        internal bool UrgentWound
        {
            get; private set;
        }
        internal bool CanTreatWound
        {
            get; private set;
        }
        internal bool ReadyToTreatWound => BotOwner.Medecine.Using || CanTreatWound && BotOwner.Medecine.FirstAid.Damaged;
        private ELootNeedType _cachedEmergencyLootNeed = ELootNeedType.None;
        private HashSet<EDamageEffectType> _missingMedEffects = new();
        private string _enemyVelocityKey = null;
        private Vector3 _enemyVelocityPosition = Vector3.zero;
        private float _enemyVelocityTime = 0f;
        private Vector3 _enemyVelocity = Vector3.zero;

        public Vector3 GetEstimatedEnemyVelocity(EnemyInfo enemyInfo)
        {
            var person = enemyInfo?.Person;
            if (person == null)
            {
                return Vector3.zero;
            }

            var key = person.ProfileId;
            var position = enemyInfo.CurrPosition;
            var now = Time.time;

            if (key != _enemyVelocityKey)
            {
                _enemyVelocityKey = key;
                _enemyVelocityPosition = position;
                _enemyVelocityTime = now;
                _enemyVelocity = Vector3.zero;
                return Vector3.zero;
            }

            var deltaTime = now - _enemyVelocityTime;
            if (deltaTime < 0.05f)
            {
                return _enemyVelocity;
            }

            _enemyVelocity = (position - _enemyVelocityPosition) / deltaTime;
            _enemyVelocityPosition = position;
            _enemyVelocityTime = now;
            return _enemyVelocity;
        }

        public bool IsBtrLeaving = false;
        public byte BtrTargetSide = 0;
        public byte BtrTargetSlot = 0;
        public bool IsExcluded = false;
        private Door _yieldDoor;
        private Vector3 _doorOrigin, _doorBack, _doorSide;
        private float _doorStart, _doorAngle, _doorArc, _retreat, _doorProbe;
        private bool _toward, _sliding, _movedAside;

        internal void BeginDoorYield(Door door)
        {
            _yieldDoor = null;
            if (door == null || door.TryCast<KeycardDoor>() != null || door.transform.parent == null || door.CollisionColliders == null
                || Player.ExfiltrationPoint != null || BotOwner.Memory.HaveEnemy || ClearingGate || TrainExit != null)
            {
                return;
            }

            var hinge = door.transform.position;
            var leaf = Vector3.zero;
            foreach (var solid in door.CollisionColliders)
            {
                if (solid == null || !solid.enabled || solid.isTrigger || !solid.gameObject.activeInHierarchy
                    || solid.bounds.size.y < 1.2f || solid.GetComponentInParent<Door>() != door)
                {
                    continue;
                }

                var ray = Vector3.ProjectOnPlane(solid.bounds.center - hinge, Vector3.up);
                if (ray.sqrMagnitude > leaf.sqrMagnitude)
                {
                    leaf = ray;
                }
            }
            _doorAngle = door.CurrentAngle;
            _doorArc = Mathf.DeltaAngle(_doorAngle, door.GetAngle(EDoorState.Open));
            var sample = DoorData.SwingSample(_doorArc);
            if (sample == 0f)
            {
                return;
            }

            _doorOrigin = BotOwner.Position;
            _doorSide = leaf.normalized;
            var rotated = door.GetDoorRotation(sample) * _doorSide;
            if (Mathf.Abs(rotated.y) > 0.1f)
            {
                return;
            }

            var offset = Vector3.ProjectOnPlane(_doorOrigin - hinge, Vector3.up);
            var normal = Vector3.Cross(Vector3.up, _doorSide);
            var sign = Vector3.Dot(offset, normal);
            var sweep = sign * Vector3.Dot(normal, rotated);
            _retreat = DoorData.Retreat(leaf.magnitude * 2f, offset.magnitude, sweep);
            if (_retreat <= 0f)
            {
                return;
            }

            _toward = sweep > 0f;
            _doorBack = sign > 0f ? normal : -normal;
            _sliding = _movedAside = false;
            _doorStart = _doorProbe = Time.time;
            _yieldDoor = door;
        }

        // 只在原生开门动画中让开门扇。实际开门后重新计算原任务，侧移本身不代表过门成功。
        internal bool YieldToDoor()
        {
            var door = _yieldDoor;
            if (door == null)
            {
                return false;
            }

            var now = Time.time;
            var elapsed = now - _doorStart;
            var at = BotOwner.Position;
            var delta = at - _doorOrigin;
            if (!door.isActiveAndEnabled || elapsed > 4.5f || BotOwner.Memory.HaveEnemy || IsTaskRunning || MoveResetRequested
                || FastOpenDoor != door && ProxyDoor?.Door != door || Player.ExfiltrationPoint != null || Player.MovementContext.IsInPronePose
                || !Player.MovementContext.IsGrounded || BotOwner.BewareGrenade.McsShallRunAway() || Mathf.Abs(delta.y) > 0.3f || delta.sqrMagnitude >= 4f
                || door.DoorState != EDoorState.Interacting && !(door.DoorState == EDoorState.Shut && elapsed < 0.45f))
            {
                _yieldDoor = null;
                if (_movedAside)
                {
                    BotOwner.Mover.Stop();
                    if (ProxyDoor == null)
                    {
                        MoveResetRequested = true;
                    }
                }
                return false;
            }
            if (door.DoorState != EDoorState.Interacting || now < _doorProbe)
            {
                return true;
            }

            _doorProbe = now + 0.1f;
            if (Player.MovementContext.IsSprintEnabled)
            {
                BotOwner.Mover.Sprint(false);
            }

            var back = Vector3.Dot(delta, _doorBack);
            var across = Vector3.Dot(delta, _doorSide);
            var progress = Mathf.Clamp01(Mathf.DeltaAngle(_doorAngle, door.CurrentAngle) / _doorArc);
            if (back >= _retreat - 0.12f)
            {
                _sliding = true;
            }

            if (across >= 0.58f || _sliding && progress >= 0.85f)
            {
                BotOwner.Mover.Stop();
                return true;
            }
            bool Step(Vector3 direction)
            {
                var end = at + direction * 0.42f;
                if (TrapAvoidanceMgr.Current is not { } traps || !NavMesh.SamplePosition(end, out var mesh, 0.16f, -1)
                    || NavMesh.Raycast(at, mesh.position, out _, -1) || !NavGapDetector.Corridor(at, mesh.position, 1.75f, BotOwner)
                    || !traps.ClearDetour(BotOwner, [at, mesh.position], string.Empty) || EscortZone?.Crosses([at, mesh.position]) == true)
                {
                    return false;
                }

                BotOwner.SetTargetMoveSpeed(_sliding ? 0.35f : 0.52f);
                BotOwner.Mover.GoToPointNoWay(mesh.position);
                _movedAside = true;
                return true;
            }
            if (Step(_sliding ? _doorSide : _doorBack))
            {
                return true;
            }

            if (!_sliding && DoorData.CanSlide(_toward, back, across, elapsed))
            {
                _sliding = true;
                if (Step(_doorSide))
                {
                    return true;
                }
            }
            BotOwner.Mover.Stop();
            _movedAside = true;
            return true;
        }

        public Door FastOpenDoor = null;
        public float FastOpenDoorEndTime = 0f;
        public Dictionary<string, float> FastOpenDoorCooldowns = new();
        public float LastHitTime = -999f;
        public Player LastHitShooter = null;
        public Vector3 LastHitDirection;
        public float LastShotAtTime = -999f;
        public float SuppressionNumber = 0f;
        public bool IsHeavySuppressed => SuppressionNumber >= 3f;
        private const float SUPPRESSION_MAX = 6f;
        private float _lastSuppressionDecayTime = 0f;

        public void TryFinishFastOpenDoor()
        {
            var fastOpenDoor = FastOpenDoor;
            if (fastOpenDoor == null)
            {
                return;
            }

            if (Time.time <= FastOpenDoorEndTime && fastOpenDoor)
            {
                return;
            }

            FastOpenDoor = null;
        }

        public void UpdateSuppressionDecay()
        {
            var time = Time.time;
            var delta = time - _lastSuppressionDecayTime;
            _lastSuppressionDecayTime = time;
            if (delta < 0.25f || SuppressionNumber <= 0f)
            {
                return;
            }

            SuppressionNumber = Mathf.Max(0f, SuppressionNumber - 0.75f * delta);
        }

        public void AddSuppression(float damage)
        {
            SuppressionNumber = Mathf.Min(SUPPRESSION_MAX, SuppressionNumber + Mathf.Clamp(damage / 20f, 0.5f, 2f));
        }

        public void AddSuppressionFromNearMiss()
        {
            SuppressionNumber = Mathf.Min(SUPPRESSION_MAX, SuppressionNumber + 0.15f);
        }

        public Vector2 BottomScreenPos = Vector2.zero;
        public string Info = "";
        public bool IsVisible = false;
        public Color Color
        {
            get;
            set
            {
                if (field != value)
                {
                    if (GUIStyle != null)
                    {
                        GUIStyle.normal.textColor = value;
                    }
                }
                field = value;
            }
        }
        public GUIStyle GUIStyle
        {
            get; protected set;
        }
        public Rect Rect;
        public int Distance = 0;
        public string TeamInfo = "";
        public string BaseInfo = "";
        public string WeaponInfo = "";
        public string EffectsInfo = "";
        public string SuppliesInfo = "";
        public StringBuilder BaseInfoBuilder = new StringBuilder();
        public StringBuilder WeaponInfoBuilder = new StringBuilder();
        public StringBuilder EffectsInfoBuilder = new StringBuilder();
        public StringBuilder SuppliesInfoBuilder = new StringBuilder();
        private readonly GUIContent _measureContent = new GUIContent();
        private string _measuredInfo = null;
        private int _measuredFontSize = -1;
        private Vector2 _measuredGuiSize = Vector2.zero;
        private readonly List<string> _effectEntries = new();

        internal int IntentVersion
        {
            get; private set;
        }

        public void SetIntent(string[] exclude = null, params string[] intents)
        {
            ClearLab();
            ProxyDoor?.Release(BotOwner);
            ProxyDoor = null;
            D2Switch = null;
            D2Next = null;
            D2Submitted = null;
            D2Deadline = D2Review = 0f;
            DoorAttempts = 0;
            ClearingGate = false;
            DoorDeadline = 0f;
            EscortExit = null;
            EscortZone = QuestZone = null;
            EscortStop = null;
            NextEscortReview = 0f;
            RetryEscortStop = false;
            ClearanceStop = null;
            NextClearanceCheck = 0f;
            _yieldDoor = null;
            IntentVersion++;
            ClearTrain();
            List<string> preserved = null;
            if (exclude != null)
            {
                preserved = new List<string>();
                foreach (var e in exclude)
                {
                    if (_intents.Contains(e))
                    {
                        preserved.Add(e);
                    }
                }
            }

            _intents.Clear();

            if (intents != null)
            {
                foreach (var intent in intents)
                {
                    _intents.Add(intent);
                }
            }

            if (preserved != null)
            {
                foreach (var p in preserved)
                {
                    _intents.Add(p);
                }
            }
        }

        public bool HasIntent(params string[] intents)
        {
            foreach (var intent in intents)
            {
                if (!_intents.Contains(intent))
                {
                    return false;
                }
            }
            return true;
        }

        public bool HasAnyIntent(params string[] intents)
        {
            if (intents == null)
            {
                return false;
            }

            foreach (var intent in intents)
            {
                if (_intents.Contains(intent))
                {
                    return true;
                }
            }
            return false;
        }

        public void AddIntent(params string[] intents)
        {
            foreach (var intent in intents)
            {
                _intents.Add(intent);
            }
        }

        public void RemoveIntent(params string[] intents)
        {
            foreach (var intent in intents)
            {
                if (intent == Intents.ShouldQuestProxyAction)
                {
                    QuestZone = null;
                }

                if (intent == Intents.ShouldInteractionProxyAction)
                {
                    _yieldDoor = null;
                    ClearLab();
                    D2Switch = null;
                    D2Next = null;
                    D2Submitted = null;
                    D2Deadline = D2Review = 0f;
                    ClearingGate = false;
                    ProxyDoor?.Release(BotOwner);
                    ProxyDoor = null;
                }
                if (intent == Intents.ShouldEscort)
                {
                    EscortExit = null;
                    EscortZone = null;
                    EscortStop = null;
                    RetryEscortStop = false;
                    ClearanceStop = null;
                    ClearTrain();
                }
                _intents.Remove(intent);
            }
        }

        public McsBotPlayerData(Player bossPlayer, McsAILeadPlayer mcsAILeadPlayer, Player player, Item item) : base(player, item)
        {
            _botOwnerRef = player.AIData.BotOwner;
            ActivationPosition = player.Position;
            BotOwner.SetMcsBotPlayerData(this);
            _mcsAILeadPlayerRef = mcsAILeadPlayer;
            _leadPlayeRef = bossPlayer;
            CollectVanishingCurseLootItems();
            if (mcsAILeadPlayer.McsBotPlayerConfig.EnableKeepFormation)
            {
                AddIntent(Intents.ShouldKeepFormation);
            }
            else
            {
                RemoveIntent(Intents.ShouldKeepFormation);
            }

            GUIStyle = Draw.CreateGuiStyleCopy();

            var role = player.Profile.Info.Settings.Role;
            var stringBuilder = new StringBuilder();
            if (player.Profile.Side == EPlayerSide.Savage)
            {
                stringBuilder.Append(Tools.IsBoss(role) ? "BOSS/" : "");
                stringBuilder.Append(Tools.GetTypeName(role));
            }
            else
            {
                stringBuilder.Append(player.Profile.Side);
            }
            TeamInfo = stringBuilder.ToString();
        }

        public void CollectVanishingCurseLootItems()
        {
            if (_vanishingCurseLootItems == null)
            {
                _vanishingCurseLootItems = new();
            }

            var slots = InventoryEquipment.AllSlotNames
                .Where(slotName => slotName is not EquipmentSlot.Dogtag)
                .Select(BotOwner.Profile.Inventory.Equipment.GetSlot).ToArray();

            foreach (var slot in slots)
            {
                if (slot.ContainedItem == null)
                {
                    continue;
                }

                var allItems = slot.ContainedItem.GetAllItems();
                foreach (var item in allItems)
                {
                    var itemData = item.GetData();
                    if (itemData == null)
                    {
                        continue;
                    }

                    if (itemData is not LootData lootData)
                    {
                        continue;
                    }

                    if (lootData.ItemType is EItemType.Backpack or EItemType.Equipment)
                    {
                        continue;
                    }

                    if (lootData.VanishingCurse)
                    {
                        _vanishingCurseLootItems.Add(lootData);
                    }
                }
            }
        }

        internal static bool CriticalWound(bool bleeding, float head, float chest, bool losingHealth) =>
            bleeding || head < 0.65f || chest < 0.65f || losingHealth;

        private bool TreatsWound(Meds med)
        {
            if (med == null)
            {
                return false;
            }

            if (_bleeding.HasValue)
            {
                return BotOwner.Medecine.FirstAid.CanTreatEffect(med, _bleeding.Value);
            }

            return med.TryCast<MedKit>() != null && med.TryGetItemComponent(out MedKitComponent kit) && kit.HpResource > 0f
                && Player.HealthController.CanApplyItem(med, _woundPart);
        }

        internal void ReviewWounds(bool report = false)
        {
            var now = Time.time;
            var player = Player;
            var health = player?.HealthController;
            if (health?.IsAlive != true || BotOwner?.Medecine?.FirstAid == null)
            {
                return;
            }

            if (now >= _nextWoundCheck)
            {
                _nextWoundCheck = now + 0.5f;
                var heavy = health.FindExistingEffect<IHeavyBleeding>(EBodyPart.Common);
                var light = health.FindExistingEffect<ILightBleeding>(EBodyPart.Common);
                var head = health.GetBodyPartHealth(EBodyPart.Head, false).Normalized;
                var chest = health.GetBodyPartHealth(EBodyPart.Chest, false).Normalized;
                var total = health.GetBodyPartHealth(EBodyPart.Common, false).Current;
                if (_lastHealth > total + 0.05f && now - LastHitTime > 1f)
                {
                    _losingHealthUntil = now + 2f;
                }

                _lastHealth = total;
                _bleeding = heavy != null ? EDamageEffectType.HeavyBleeding : light != null ? EDamageEffectType.LightBleeding : null;
                _woundPart = heavy?.BodyPart ?? light?.BodyPart ?? (head < chest ? EBodyPart.Head : EBodyPart.Chest);
                var urgent = CriticalWound(_bleeding.HasValue, head, chest, now < _losingHealthUntil);
                if (urgent != UrgentWound)
                {
                    _nextEmergencyNeedCheckTime = 0f;
                }

                UrgentWound = urgent;
                CanTreatWound = false;
                _woundMed = null;
                if (!urgent)
                {
                    return;
                }

                if (BotOwner.Settings.FileSettings.Mind.CAN_USE_MEDS && player.InventoryController != null)
                {
                    _availableMeds.Clear();
                    player.InventoryController.GetAcceptableItemsNonAlloc(BotMedecine.anySlots, _availableMeds);
                    foreach (var med in _availableMeds)
                    {
                        if (!TreatsWound(med))
                        {
                            continue;
                        }

                        CanTreatWound = true;
                        _refreshFirstAid = true;
                        _woundMed = med;
                        break;
                    }
                    _availableMeds.Clear();
                }
            }
            if (report && _woundMed != null && !BotOwner.Medecine.Using && !IsTaskRunning
                && (_refreshFirstAid || BotOwner.Medecine.FirstAid.CurUsingMeds?.Pointer != _woundMed.Pointer))
            {
                _refreshFirstAid = false;
                BotOwner.Medecine.FirstAid.CurUsingMeds = _woundMed;
                BotOwner.Medecine.FirstAid.GetDamaged();
            }
            if (report && UrgentWound && !CanTreatWound && now >= _nextWoundReport && !IsTaskRunning)
            {
                _nextWoundReport = now + 30f;
                BotOwner.TalkMsg(new Models.McsMsg { PhraseTrigger = EPhraseTrigger.NeedMedkit });
            }
        }

        internal bool KeepLootAfterContact()
        {
            if (HasIntent(Intents.ShouldLootProxyAction) || IsTaskRunning || LootingTarget == null)
            {
                return true;
            }

            ReviewWounds();
            if (!UrgentWound)
            {
                return true;
            }

            if (!CanTreatWound && LootingTarget.Item?.TryCast<Meds>() is { } med && TreatsWound(med) && TryGetLootPosition(out var at)
                && (at - BotOwner.Position).sqrMagnitude <= 64f && (Time.time < _nextMedicalPathCheck || SafeMedicalPickup(at)))
            {
                if (Time.time >= _nextMedicalPathCheck)
                {
                    _nextMedicalPathCheck = Time.time + 0.5f;
                }

                return true;
            }
            FinishLoot(false);
            return false;
        }

        private bool SafeMedicalPickup(Vector3 at)
        {
            var from = BotOwner.Position;
            if ((at - from).sqrMagnitude > 64f || Mathf.Abs(at.y - from.y) > 1.8f
                || !NavMesh.SamplePosition(at, out var floor, 1.6f, -1) || Mathf.Abs(floor.position.y - from.y) > 0.65f
                || TrapAvoidanceMgr.Blocked(floor.position, floor.position, BotOwner) || !NavGapDetector.CanStand(floor.position))
            {
                return false;
            }

            if (Physics.Linecast(floor.position + Vector3.up, at + Vector3.up * 0.1f, out var barrier,
                LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore) && (barrier.point - at).sqrMagnitude > 0.25f)
            {
                return false;
            }

            if (NavBridge.Arrived(from, floor.position, 0.35f))
            {
                return true;
            }

            if (!NavBridge.TryLeg(from, floor.position, out var path) || NavGapDetector.PathLength(path) > 10f
                || TrapAvoidanceMgr.Current?.ClearDetour(BotOwner, path) == false)
            {
                return false;
            }

            for (var i = 1; i < path.Length; i++)
            {
                if (TrapAvoidanceMgr.Blocked(path[i - 1], path[i], BotOwner))
                {
                    return false;
                }
            }

            return true;
        }

        public void SetLootingTarget(List<ItemData> itemDatas)
        {
            if (LootingTarget != null || IsTaskRunning || NeedRestoreLootWeapon || Player?.HealthController?.IsAlive != true
                || HasAnyIntent(Intents.ShouldLootProxyAction, Intents.ShouldQuestProxyAction, Intents.ShouldFollowMe,
                    Intents.ShouldHoldPosition, Intents.ShouldInteractionProxyAction, Intents.ShouldStationaryWeaponProxyAction,
                    Intents.ShouldUseStationaryWeapon, Intents.ShouldExfil, Intents.ShouldClearArea, Intents.ShouldEscort, Intents.ShouldGoToPoint,
                    Intents.ShouldEscortToBtr, Intents.ShouldDropTargetLoot))
            {
                return;
            }

            ReviewWounds();
            var emergencyLootNeed = GetEmergencyLootNeed();
            if (UrgentWound)
            {
                if (!CanTreatWound && emergencyLootNeed == ELootNeedType.Meds && BotOwner.Settings.FileSettings.Mind.CAN_USE_MEDS)
                {
                    TrySetEmergencyLootingTarget(itemDatas, ELootNeedType.Meds);
                }

                return;
            }
            if (emergencyLootNeed != ELootNeedType.None)
            {
                if (TrySetEmergencyLootingTarget(itemDatas, emergencyLootNeed))
                {
                    return;
                }

                var botOwner = BotOwner;
                if (emergencyLootNeed != ELootNeedType.Ammo && botOwner != null && NeedAmmo(botOwner) && TrySetEmergencyLootingTarget(itemDatas, ELootNeedType.Ammo))
                {
                    return;
                }

                if (emergencyLootNeed != ELootNeedType.Meds && GetMissingMedEffects().Count > 0 && TrySetEmergencyLootingTarget(itemDatas, ELootNeedType.Meds))
                {
                    return;
                }

            }

            if (!McsAILeadPlayer.McsBotPlayerConfig.EnableLooting)
            {
                return;
            }

            var filtedLootDatas = new List<LootData>(itemDatas.Count);
            var usefulContainers = new List<LootData>();
            foreach (var itemData in itemDatas)
            {
                if (itemData == null)
                {
                    continue;
                }

                if (itemData is not LootData lootData)
                {
                    continue;
                }

                if (lootData.IsInSecureContainerItem || lootData.LootProps == null || lootData.Offer == null || lootData.Item == null)
                {
                    continue;
                }

                if (!lootData.LootProps.TryGetValue(McsAILeadPlayer, out var lootProp))
                {
                    continue;
                }

                if (lootProp.IsBlockItem)
                {
                    continue;
                }

                if (lootProp.IsLootOnColdown(BotOwner))
                {
                    continue;
                }

                if (lootProp.IsShouldTakeContainer(BotOwner) || lootProp.IsShouldEquipContainer(BotOwner) || lootProp.IsShouldSwapContainer(BotOwner) || lootProp.IsShouldNestContainer(BotOwner) is ENestType.In or ENestType.Out)
                {
                    usefulContainers.Add(lootData);
                    continue;
                }

                if (!lootProp.IsHighPriceItem && (!McsAILeadPlayer.McsBotPlayerConfig.LootingKeywordItem || !lootProp.IsKeywordItem))
                {
                    continue;
                }

                filtedLootDatas.Add(lootData);
            }

            usefulContainers.Sort((a, b) => b.ContainerGridCount.CompareTo(a.ContainerGridCount));
            foreach (var containerData in usefulContainers)
            {
                if (TryReserveLoot(containerData))
                {
                    return;
                }
            }

            filtedLootDatas.Sort((a, b) => b.Offer.Price.CompareTo(a.Offer.Price));
            foreach (var lootData in filtedLootDatas)
            {
                if (TryReserveLoot(lootData))
                {
                    return;
                }
            }
        }

        public void SetInfo()
        {
            EnsureGuiStyle();

            if (GUIStyle == null)
            {
                return;
            }

            var fontSize = GUIStyle.fontSize;
            if (!ReferenceEquals(_measuredInfo, Info) || _measuredFontSize != fontSize)
            {
                _measuredInfo = Info;
                _measuredFontSize = fontSize;
                _measureContent.text = Info;
                _measuredGuiSize = GUIStyle.CalcSize(_measureContent);
            }

            Rect = new Rect(new Vector2(BottomScreenPos.x - (_measuredGuiSize.x / 2), BottomScreenPos.y), _measuredGuiSize);
        }

        public void SyncFontSize()
        {
            if (GUIStyle == null || Draw.GuiCommonStyle == null)
            {
                return;
            }

            GUIStyle.fontSize = Draw.GuiCommonStyle.fontSize;
        }

        private void EnsureGuiStyle()
        {
            if (GUIStyle != null)
            {
                return;
            }

            GUIStyle = Draw.CreateGuiStyleCopy();

            if (GUIStyle == null)
            {
                return;
            }

            GUIStyle.normal.textColor = Color;
        }

        public void EnsureGuiStyleForDraw()
        {
            EnsureGuiStyle();

            if (GUIStyle == null || Draw.GuiCommonStyle == null)
            {
                return;
            }

            GUIStyle.fontSize = Draw.GuiCommonStyle.fontSize;
            GUIStyle.normal.textColor = Color;
        }

        public Vector2 GetBottomScreenPos()
        {
            try
            {
                BottomScreenPos = WorldPointToVisibleScreenPoint(Player.Position);
                return BottomScreenPos;
            }
            catch
            {
                BottomScreenPos = new Vector2(-10000, -10000);
                return BottomScreenPos;
            }
        }

        public bool IsInCameraView()
        {
            var pos = GetBottomScreenPos();
            return pos.x != -10000 && pos.y != -10000;
        }

        public Vector2 WorldPointToVisibleScreenPoint(Vector3 worldPoint)
        {
            var mainCamera = Gameloop.MainCamera;
            var opticCamera = Gameloop.OpticCamera;

            if (!mainCamera)
            {
                return new Vector2(-10000, -10000);
            }

            var screenWidth = Screen.width;
            var screenHeight = Screen.height;
            Vector3 screenPoint;

            var isOpticAiming = Gameloop.OpticCamera != null && Gameloop.OpticCamera.gameObject.activeSelf;

            if (Gameloop.IsAiming && isOpticAiming)
            {
                if (!opticCamera)
                {
                    return new Vector2(-10000, -10000);
                }

                screenPoint = opticCamera.WorldToScreenPoint(worldPoint);

                var scopeSize = Mathf.Min(screenWidth, screenHeight) * 0.6766f;
                var scopeX = (screenWidth - scopeSize) * 0.5f;
                var scopeY = (screenHeight - scopeSize) * 0.5f;

                var uvX = screenPoint.x / opticCamera.pixelWidth;
                var uvY = screenPoint.y / opticCamera.pixelHeight;

                screenPoint.x = scopeX + uvX * scopeSize;
                screenPoint.y = scopeY + (1 - uvY) * scopeSize;
            }
            else
            {
                screenPoint = mainCamera.WorldToScreenPoint(worldPoint);
                var scale = screenHeight / (float)mainCamera.scaledPixelHeight;
                screenPoint.x = screenPoint.x * scale;
                screenPoint.y = screenHeight - screenPoint.y * scale;
            }

            if (screenPoint.z <= 0.01f)
            {
                return new Vector2(-10000, -10000);
            }
            else if (screenPoint.x < -5f || screenPoint.x > screenWidth + 5f)
            {
                return new Vector2(-10000, -10000);
            }
            else if (screenPoint.y < -5f || screenPoint.y > screenHeight + 5f)
            {
                return new Vector2(-10000, -10000);
            }

            return screenPoint;
        }

        public void UpdateBaseInfo()
        {
            var player = Player;
            if (player == null)
            {
                return;
            }

            var isAlive = player.HealthController.IsAlive;
            BaseInfoBuilder.Clear();

            BaseInfoBuilder.Append(player.Profile.McsNickname);
            BaseInfoBuilder.Append('(').Append(TeamInfo).Append(')');
            BaseInfoBuilder.Append('\n');

            if (isAlive)
            {
                var hp = player.HealthController.GetBodyPartHealth(EBodyPart.Common, true).Current;
                var hpmax = player.HealthController.GetBodyPartHealth(EBodyPart.Common, true).Maximum;
                BaseInfoBuilder.Append(hp).Append('/').Append(hpmax).Append(' ');
            }

            BaseInfoBuilder.Append('[').Append(Distance).Append("]M");

            try
            {
                var botOwner = player.AIData?.BotOwner;
                if (botOwner?.Memory?.GoalEnemy != null)
                {
                    BaseInfoBuilder.Append('\n').Append("GoalEnemy: ").Append(botOwner.Memory.GoalEnemy.Person.Profile.Nickname);
                    BaseInfoBuilder.Append('\n').Append("GoalEnemyDist: [").Append(botOwner.Memory.GoalEnemy.Distance).Append("] M");
                }

                var brain = botOwner?.Brain;
                if (brain?.BaseBrain != null)
                {
                    BaseInfoBuilder.Append('\n').Append("Brain: ").Append(brain.BaseBrain.ShortName());
                    BaseInfoBuilder.Append('\n').Append("Layer: ").Append(brain.ActiveLayerName());
                    BaseInfoBuilder.Append('\n').Append("EnterBy: ").Append(brain.GetActiveNodeReason());
                }
            }
            catch
            {

            }

            if (_intents.Count > 0)
            {
                BaseInfoBuilder.Append('\n').Append("Intents: ").Append(string.Join(", ", _intents.OrderBy(intent => intent)));
            }

            BaseInfo = BaseInfoBuilder.ToString();
            UpdateWeaponInfo(isAlive);
            UpdateEffectsInfo(isAlive);
            UpdateSuppliesInfo(isAlive);
        }

        private void UpdateWeaponInfo(bool isAlive)
        {
            if (!isAlive)
            {
                WeaponInfo = "";
                return;
            }

            var player = Player;
            var handsItem = player?.HandsController?.Item;
            var weapon = handsItem == null ? null : handsItem.TryCast<Weapon>();
            if (weapon != null)
            {
                WeaponInfoBuilder.Clear();
                var magazine = weapon.GetCurrentMagazine();
                if (magazine != null)
                {
                    WeaponInfoBuilder.Append('\n')
                                .Append(weapon.ChamberAmmoCount)
                                .Append('+')
                                .Append(magazine.Count)
                                .Append('/')
                                .Append(magazine.MaxCount)
                                .Append(' ');
                }
                else
                {
                    WeaponInfoBuilder.Append('\n')
                                .Append(weapon.ChamberAmmoCount)
                                .Append(' ');
                }

                var weaponName = weapon.ShortName.McsLocalized();
                if (weaponName == "")
                {
                    weaponName = weapon.Name.McsLocalized();
                }

                WeaponInfoBuilder.Append(weaponName)
                            .Append(' ')
                            .Append(weapon.SelectedFireMode.ToString().McsLocalized())
                            .Append(' ')
                            .Append(weapon.WeapClass.McsLocalized());

                WeaponInfo = WeaponInfoBuilder.ToString();
            }
            else
            {
                WeaponInfo = "";
            }
        }

        private void UpdateEffectsInfo(bool isAlive)
        {
            EffectsInfo = "";
            if (!isAlive)
            {
                return;
            }

            var player = Player;
            if (player?.HealthController == null)
            {
                return;
            }

            _effectEntries.Clear();
            try
            {
                foreach (var activeEffect in player.HealthController.GetAllActiveEffects())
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

                    _effectEntries.Add(activeEffect.BodyPart.ToString().McsLocalized() + " " + effectType.McsLocalized());
                }
            }
            catch
            {

            }

            if (_effectEntries.Count == 0)
            {
                return;
            }

            EffectsInfoBuilder.Clear();
            EffectsInfoBuilder.Append("\nEffects: ");
            for (int i = 0; i < _effectEntries.Count; i++)
            {
                if (i > 0)
                {
                    EffectsInfoBuilder.Append(i % 2 == 0 ? ",\n" : ", ");
                }
                EffectsInfoBuilder.Append(_effectEntries[i]);
            }

            EffectsInfo = EffectsInfoBuilder.ToString();
        }

        private void UpdateSuppliesInfo(bool isAlive)
        {
            SuppliesInfo = "";
            if (!isAlive)
            {
                return;
            }

            var player = Player;
            if (player?.InventoryController == null)
            {
                return;
            }

            SuppliesInfoBuilder.Clear();

            var handsItem = player.HandsController == null ? null : player.HandsController.Item;
            var currentWeapon = handsItem == null ? null : handsItem.TryCast<Weapon>();
            if (currentWeapon != null
                && CollectWeaponAmmoAndMagCount(currentWeapon, out var ammoCount, out var magCount))
            {
                SuppliesInfoBuilder.Append("\nAmmo: ").Append(ammoCount).Append(" Mag: ").Append(magCount);
            }

            CountMedSupplies(out var firstAidCount, out var surgicalKitCount, out var splintCount);
            SuppliesInfoBuilder.Append("\nFirstAid: ").Append(firstAidCount)
                        .Append(" Splint: ").Append(splintCount)
                        .Append("\nSurgicalKit: ").Append(surgicalKitCount);

            SuppliesInfo = SuppliesInfoBuilder.ToString();
        }

        public void UpdateData()
        {
            try
            {
                GetBottomScreenPos();
                if (Player == null)
                {
                    return;
                }

                Info = BaseInfo + WeaponInfo + EffectsInfo + SuppliesInfo;
                SetInfo();
            }
            catch
            {

            }
        }

        public override void Dispose()
        {
            _yieldDoor = null;
            ClearLab();
            ClearTrain();
            ProxyDoor?.Release(BotOwner);
            ProxyDoor = null;
            D2Switch = null;
            D2Next = null;
            D2Submitted = null;
            IsLooting = false;
            base.Dispose();
            _botOwnerRef = null;
            _leadPlayeRef = null;
            _mcsAILeadPlayerRef = null;
            _enemyVelocityKey = null;
            _enemyVelocityPosition = Vector3.zero;
            _enemyVelocityTime = 0f;
            _enemyVelocity = Vector3.zero;
        }

        public void HandleBalanceRestriction()
        {
            foreach (var lootData in _vanishingCurseLootItems)
            {
                var item = lootData.Item;
                if (item?.CurrentAddress == null || !lootData.VanishingCurse)
                {
                    continue;
                }

                var slotContainer = item.CurrentAddress.Container;
                var slot = slotContainer == null ? null : slotContainer.TryCast<Slot>();
                if (slot != null && slot.ContainedItem == item && Enum.TryParse<EquipmentSlot>(slot.ID, out var equipmentSlot))
                {
                    if (equipmentSlot is EquipmentSlot.Backpack or EquipmentSlot.TacticalVest or EquipmentSlot.Pockets)
                    {
                        continue;
                    }

                    var parentItem = item.Parent.GetRootItem();
                    var itemData = parentItem.GetData();
                    if (itemData is PlayerData playerData)
                    {
                        if ((equipmentSlot is EquipmentSlot.FirstPrimaryWeapon && playerData.Player.HandsController.Item == item)
                        || (equipmentSlot is EquipmentSlot.SecondPrimaryWeapon && playerData.Player.HandsController.Item == item)
                        || (equipmentSlot is EquipmentSlot.Holster && playerData.Player.HandsController.Item == item)
                        || (equipmentSlot is EquipmentSlot.Scabbard && playerData.Player.HandsController.Item == item))
                        {
                            continue;
                        }
                    }

                    slot.RemoveItemWithoutRestrictions();
                }
                else
                {
                    item.McsRemoveItem();
                }
            }
        }

        public ELootNeedType GetEmergencyLootNeed()
        {
#if DEBUG
            // 外部子系统（基准测试）可以整体压掉应急补给：护航缺弹匣 / 缺药就自己跑出去捡东西，
            // 会把跑动类测试搅乱（实测：一名护航在开测前等待期就跑出去 26m，再没回来）。
            // 产线无订阅者时这一句恒为 false，行为完全不变。
            if (Extensibility.McsSubsystemBootstrap.SuppressEmergencyLootNeed?.Invoke(this) == true)
            {
                return ELootNeedType.None;
            }
#endif

            ReviewWounds();
            if (UrgentWound)
            {
                return CanTreatWound ? ELootNeedType.None : ELootNeedType.Meds;
            }

            if (Time.time < _nextEmergencyNeedCheckTime)
            {
                return _cachedEmergencyLootNeed;
            }

            _nextEmergencyNeedCheckTime = Time.time + EMERGENCY_NEED_CHECK_INTERVAL;
            _cachedEmergencyLootNeed = ELootNeedType.None;

            var botOwner = BotOwner;
            var player = Player;
            if (botOwner == null || player == null)
            {
                return _cachedEmergencyLootNeed;
            }

            var weaponManager = botOwner.WeaponManager;
            if (weaponManager == null || player.InventoryController == null)
            {
                return _cachedEmergencyLootNeed;
            }

            if (NeedMagazine(weaponManager.CurrentWeapon))
            {
                _cachedEmergencyLootNeed = ELootNeedType.Magazine;
                return _cachedEmergencyLootNeed;
            }

            if (NeedAmmo(botOwner))
            {
                _cachedEmergencyLootNeed = ELootNeedType.Ammo;
                return _cachedEmergencyLootNeed;
            }

            if (GetMissingMedEffects().Count > 0)
            {
                _cachedEmergencyLootNeed = ELootNeedType.Meds;
                return _cachedEmergencyLootNeed;
            }

            return _cachedEmergencyLootNeed;
        }

        public bool HasEmergencyLootNeed()
        {
            return GetEmergencyLootNeed() != ELootNeedType.None;
        }

        private bool NeedMagazine(Weapon weapon)
        {
            if (weapon == null || weapon.GetMagazineSlot() == null)
            {
                return false;
            }

            if (weapon.ReloadMode == Weapon.EReloadMode.InternalMagazine)
            {
                return false;
            }

            CollectWeaponAmmoAndMagCount(weapon, out _, out var magCount);
            return magCount < REQUIRED_MAG_COUNT;
        }

        private bool NeedAmmo(BotOwner botOwner)
        {
            var totalAmmo = CollectAllAmmoCount(botOwner);
            if (totalAmmo <= 0)
            {
                return true;
            }

            var weapon = botOwner.WeaponManager?.CurrentWeapon;
            if (weapon == null)
            {
                return false;
            }

            var magCapacity = GetMagCapacity(weapon, botOwner);
            if (magCapacity <= 0)
            {
                return false;
            }

            return totalAmmo < magCapacity * AMMO_SUFFICIENT_MULTIPLIER;
        }

        private int CollectAllAmmoCount(BotOwner botOwner)
        {
            var total = 0;
            var player = botOwner.GetPlayer;
            if (player == null)
            {
                return total;
            }

            var inventoryController = player.InventoryController;

            var allAmmoList = new Il2CppSystem.Collections.Generic.List<Ammo>();
            inventoryController.GetAcceptableItemsNonAlloc(BotReload._availableEquipmentSlots, allAmmoList, null, null);
            foreach (var ammo in allAmmoList)
            {
                if (ammo != null && ammo.StackObjectsCount > 0)
                {
                    total += ammo.StackObjectsCount;
                }
            }

            var allMagList = new Il2CppSystem.Collections.Generic.List<Magazine>();
            inventoryController.GetAcceptableItemsNonAlloc(BotReload._availableEquipmentSlots, allMagList, null, null);
            foreach (var magazine in allMagList)
            {
                if (magazine != null)
                {
                    total += magazine.Count;
                }
            }

            var equipment = inventoryController.Inventory.Equipment;
            foreach (var slot in new[] { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster })
            {
                var slotContainedItem = equipment.GetSlot(slot).ContainedItem;
                var weapon = slotContainedItem == null ? null : slotContainedItem.TryCast<Weapon>();
                if (weapon != null)
                {
                    total += weapon.GetCurrentMagazine()?.Count ?? 0;
                    total += weapon.ChamberAmmoCount;
                }
            }

            return total;
        }

        private int GetMagCapacity(Weapon weapon, BotOwner botOwner)
        {
            var currentMagazine = weapon.GetCurrentMagazine();
            if (currentMagazine != null && currentMagazine.MaxCount > 0)
            {
                return currentMagazine.MaxCount;
            }

            var magazineSlot = weapon.GetMagazineSlot();
            if (magazineSlot != null)
            {
                var player = botOwner.GetPlayer;
                if (player != null)
                {
                    var allMagList = new Il2CppSystem.Collections.Generic.List<Magazine>();
                    player.InventoryController.GetAcceptableItemsNonAlloc(BotReload._availableEquipmentSlots, allMagList, null, null);
                    var maxCapacity = 0;
                    foreach (var magazine in allMagList)
                    {
                        if (magazine != null && magazineSlot.CanAccept(magazine) && magazine.MaxCount > maxCapacity)
                        {
                            maxCapacity = magazine.MaxCount;
                        }
                    }

                    if (maxCapacity > 0)
                    {
                        return maxCapacity;
                    }
                }
            }

            return DEFAULT_MAG_CAPACITY;
        }

        public bool CollectCurrentWeaponAmmoAndMagCount(out int ammoCount, out int magCount)
        {
            ammoCount = 0;
            magCount = 0;

            var player = Player;
            var handsItem = player?.HandsController?.Item;
            var weapon = handsItem == null ? null : handsItem.TryCast<Weapon>();
            if (weapon == null)
            {
                return false;
            }

            return CollectWeaponAmmoAndMagCount(weapon, out ammoCount, out magCount);
        }

        public bool CollectWeaponAmmoAndMagCount(Weapon weapon, out int ammoCount, out int magCount)
        {
            ammoCount = 0;
            magCount = 0;

            var player = Player;
            var inventoryController = player?.InventoryController;
            if (weapon == null || inventoryController == null)
            {
                return false;
            }

            ammoCount += weapon.ChamberAmmoCount;

            var magazineSlot = weapon.GetMagazineSlot();
            if (magazineSlot != null)
            {
                var currentMagazine = weapon.GetCurrentMagazine();
                if (currentMagazine != null)
                {
                    magCount++;
                    ammoCount += currentMagazine.Count;
                }

                var magazineList = new Il2CppSystem.Collections.Generic.List<Magazine>();
                inventoryController.GetAcceptableItemsNonAlloc(BotReload._availableEquipmentSlots, magazineList, null, null);
                foreach (var magazine in magazineList)
                {
                    if (magazine != null && magazineSlot.CanAccept(magazine))
                    {
                        magCount++;
                        ammoCount += magazine.Count;
                    }
                }
            }

            var ammoList = new Il2CppSystem.Collections.Generic.List<Ammo>();
            inventoryController.GetAcceptableItemsNonAlloc(BotReload._availableEquipmentSlots, ammoList, null, null);
            foreach (var ammo in ammoList)
            {
                if (ammo != null && ammo.StackObjectsCount > 0 && IsAmmoCompatible(ammo, weapon))
                {
                    ammoCount += ammo.StackObjectsCount;
                }
            }

            return true;
        }

        public void CountMedSupplies(out int firstAidCount, out int surgicalKitCount, out int splintCount)
        {
            firstAidCount = 0;
            surgicalKitCount = 0;
            splintCount = 0;

            var player = Player;
            if (player?.InventoryController == null)
            {
                return;
            }

            var medsList = new Il2CppSystem.Collections.Generic.List<Meds>();
            player.InventoryController.GetAcceptableItemsNonAlloc(BotMedecine.anySlots, medsList);
            foreach (var meds in medsList)
            {
                if (meds == null)
                {
                    continue;
                }

                var healthEffectsComponent = meds.HealthEffectsComponent;
                if (healthEffectsComponent == null)
                {
                    continue;
                }

                var damageEffects = healthEffectsComponent.DamageEffects;
                if (damageEffects == null)
                {
                    continue;
                }

                if (damageEffects.ContainsKey(EDamageEffectType.DestroyedPart))
                {
                    surgicalKitCount++;
                    continue;
                }

                if (damageEffects.ContainsKey(EDamageEffectType.HeavyBleeding)
                    || damageEffects.ContainsKey(EDamageEffectType.LightBleeding)
                    || meds.TryCast<MedKit>() != null
                    || (healthEffectsComponent.HealthEffects != null && healthEffectsComponent.HealthEffects.ContainsKey(EHealthFactorType.Health)))
                {
                    firstAidCount++;
                    continue;
                }

                if (damageEffects.ContainsKey(EDamageEffectType.Fracture))
                {
                    splintCount++;
                }
            }
        }

        public HashSet<EDamageEffectType> GetMissingMedEffects()
        {
            _missingMedEffects.Clear();
            _missingMedEffects.Add(EDamageEffectType.Fracture);
            _missingMedEffects.Add(EDamageEffectType.HeavyBleeding);
            _missingMedEffects.Add(EDamageEffectType.LightBleeding);
            _missingMedEffects.Add(EDamageEffectType.DestroyedPart);

            var player = Player;
            if (player == null)
            {
                return _missingMedEffects;
            }

            var medsList = new Il2CppSystem.Collections.Generic.List<Meds>();
            player.InventoryController.GetAcceptableItemsNonAlloc(BotMedecine.anySlots, medsList);
            foreach (var meds in medsList)
            {
                if (meds == null)
                {
                    continue;
                }

                var damageEffects = meds.HealthEffectsComponent?.DamageEffects;
                if (damageEffects == null)
                {
                    continue;
                }

                if (damageEffects.ContainsKey(EDamageEffectType.Fracture) && !damageEffects.ContainsKey(EDamageEffectType.DestroyedPart))
                {
                    _missingMedEffects.Remove(EDamageEffectType.Fracture);
                }

                if (damageEffects.ContainsKey(EDamageEffectType.HeavyBleeding))
                {
                    _missingMedEffects.Remove(EDamageEffectType.HeavyBleeding);
                }

                if (damageEffects.ContainsKey(EDamageEffectType.LightBleeding))
                {
                    _missingMedEffects.Remove(EDamageEffectType.LightBleeding);
                }

                if (damageEffects.ContainsKey(EDamageEffectType.DestroyedPart))
                {
                    _missingMedEffects.Remove(EDamageEffectType.DestroyedPart);
                }
            }

            return _missingMedEffects;
        }

        private bool TrySetEmergencyLootingTarget(List<ItemData> itemDatas, ELootNeedType needType)
        {
            if (itemDatas == null)
            {
                return false;
            }

            var botOwner = BotOwner;
            if (botOwner == null)
            {
                return false;
            }

            var weapon = botOwner.WeaponManager?.CurrentWeapon;
            if (weapon == null && needType != ELootNeedType.Meds)
            {
                return false;
            }

            var missingMedEffects = needType == ELootNeedType.Meds ? GetMissingMedEffects() : null;
            var candidateLootDatas = new List<LootData>();
            var coveredMedEffectCounts = new Dictionary<LootData, int>();

            foreach (var itemData in itemDatas)
            {
                if (itemData is not LootData lootData)
                {
                    continue;
                }

                if (lootData.IsInSecureContainerItem)
                {
                    continue;
                }

                if (lootData.RootTransform == null || lootData.LootProps == null || lootData.Offer == null)
                {
                    continue;
                }

                if (LootDataMgr.IsLockedLootingTarget(lootData))
                {
                    continue;
                }

                if (LootDataMgr.IsLockedLootingTargetRootTransform(lootData.RootTransform))
                {
                    continue;
                }

                if (!lootData.LootProps.TryGetValue(McsAILeadPlayer, out var lootProp))
                {
                    continue;
                }

                if (lootProp.IsLootOnColdown(botOwner))
                {
                    continue;
                }

                switch (needType)
                {
                    case ELootNeedType.Magazine:
                        if (IsCompatibleMagazine(lootData, weapon))
                        {
                            candidateLootDatas.Add(lootData);
                        }
                        break;
                    case ELootNeedType.Ammo:
                        if (IsCompatibleAmmo(lootData, weapon))
                        {
                            candidateLootDatas.Add(lootData);
                        }
                        break;
                    case ELootNeedType.Meds:
                        {
                            if (UrgentWound && (lootData.Item?.TryCast<Meds>() is not { } med || !TreatsWound(med) || med.QuestItem
                                || (lootData.RootTransform.position - botOwner.Position).sqrMagnitude > 64f))
                            {
                                continue;
                            }

                            var coveredCount = UrgentWound ? 1 : GetCoveredMissingMedEffectCount(lootData, missingMedEffects);
                            if (coveredCount > 0)
                            {
                                candidateLootDatas.Add(lootData);
                                coveredMedEffectCounts[lootData] = coveredCount;
                            }
                            break;
                        }
                }
            }

            if (candidateLootDatas.Count == 0)
            {
                return false;
            }

            var botPos = botOwner.Position;
            if (needType == ELootNeedType.Meds)
            {
                candidateLootDatas.Sort((a, b) =>
                {
                    var countCompare = coveredMedEffectCounts[b].CompareTo(coveredMedEffectCounts[a]);
                    if (countCompare != 0)
                    {
                        return countCompare;
                    }

                    return a.RootTransform.position.McsSqrDistance(botPos).CompareTo(b.RootTransform.position.McsSqrDistance(botPos));
                });
            }
            else if (needType == ELootNeedType.Magazine)
            {
                candidateLootDatas.Sort((a, b) =>
                {
                    var aMagazine = a.Item == null ? null : a.Item.TryCast<Magazine>();
                    var bMagazine = b.Item == null ? null : b.Item.TryCast<Magazine>();
                    var aHasAmmo = aMagazine?.Count > 0;
                    var bHasAmmo = bMagazine?.Count > 0;
                    if (aHasAmmo != bHasAmmo)
                    {
                        return aHasAmmo ? -1 : 1;
                    }

                    return a.RootTransform.position.McsSqrDistance(botPos).CompareTo(b.RootTransform.position.McsSqrDistance(botPos));
                });
            }
            else
            {
                candidateLootDatas.Sort((a, b) => a.RootTransform.position.McsSqrDistance(botPos).CompareTo(b.RootTransform.position.McsSqrDistance(botPos)));
            }

            if (UrgentWound)
            {
                for (var i = 0; i < Math.Min(4, candidateLootDatas.Count); i++)
                {
                    if (SafeMedicalPickup(candidateLootDatas[i].RootTransform.position) && TryReserveLoot(candidateLootDatas[i]))
                    {
                        return true;
                    }
                }

                return false;
            }
            return TryReserveLoot(candidateLootDatas.FirstOrDefault());
        }

        private bool IsCompatibleMagazine(LootData lootData, Weapon weapon)
        {
            var magazine = lootData.Item == null ? null : lootData.Item.TryCast<Magazine>();
            if (magazine == null)
            {
                return false;
            }

            var magazineSlot = weapon.GetMagazineSlot();
            if (magazineSlot == null)
            {
                return false;
            }

            return magazineSlot.CanAccept(magazine);
        }

        private bool IsCompatibleAmmo(LootData lootData, Weapon weapon)
        {
            var ammo = lootData.Item == null ? null : lootData.Item.TryCast<Ammo>();
            if (ammo == null)
            {
                return false;
            }

            return IsAmmoCompatible(ammo, weapon);
        }

        private bool IsAmmoCompatible(Ammo ammo, Weapon weapon)
        {
            if (weapon.Chambers != null)
            {
                foreach (var chamber in weapon.Chambers)
                {
                    if (chamber != null && chamber.CanAccept(ammo))
                    {
                        return true;
                    }
                }
            }

            var currentMagazine = weapon.GetCurrentMagazine();
            if (currentMagazine?.Cartridges?.Filters != null && currentMagazine.Cartridges.Filters.CheckItemFilter(ammo))
            {
                return true;
            }

            return false;
        }

        private int GetCoveredMissingMedEffectCount(LootData lootData, HashSet<EDamageEffectType> missingMedEffects)
        {
            var meds = lootData.Item == null ? null : lootData.Item.TryCast<Meds>();
            if (meds == null)
            {
                return 0;
            }

            var damageEffects = meds.HealthEffectsComponent?.DamageEffects;
            if (damageEffects == null)
            {
                return 0;
            }

            var coveredCount = 0;
            foreach (var missingEffect in missingMedEffects)
            {
                switch (missingEffect)
                {
                    case EDamageEffectType.Fracture:
                        if (damageEffects.ContainsKey(EDamageEffectType.Fracture) && !damageEffects.ContainsKey(EDamageEffectType.DestroyedPart))
                        {
                            coveredCount++;
                        }
                        break;
                    default:
                        if (damageEffects.ContainsKey(missingEffect))
                        {
                            coveredCount++;
                        }
                        break;
                }
            }

            return coveredCount;
        }
    }
}
