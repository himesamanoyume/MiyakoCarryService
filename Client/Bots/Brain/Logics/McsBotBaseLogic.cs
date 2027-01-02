
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using System.Collections.Generic;
using EFT.InventoryLogic;
using MiyakoCarryService.Client.Enums;
using System.Threading.Tasks;
using System.Threading;
using MiyakoCarryService.Client.Datas;
using Comfort.Common;
using System;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Extensions.ToIl2Cpp;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using SPTushonka.Reflection.Il2Cpp;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public abstract class McsBotBaseLogic(BotOwner botOwner) : CustomLogic(botOwner)
    {
        protected McsMgr McsMgr => field ??= MgrAccessor.Get<McsMgr>();
        protected QuestDataMgr QuestDataMgr => field ??= MgrAccessor.Get<QuestDataMgr>();
        protected CommandMgr CommandMgr => field ??= MgrAccessor.Get<CommandMgr>();

        internal static bool SlowLeg(float length, float rise, float outgoing, float dot) =>
            length is >= 0f and <= 2f && outgoing >= 0.5f && dot < 0.7f
            || length >= 1f && Mathf.Abs(rise) >= 0.35f && Mathf.Abs(rise) >= 0.18f * length;

        internal static bool ResumeSprint(float straight, float alignment) => straight >= 3.5f && alignment >= 0.9f;

        internal static float BumpUntil(float now, float last, float until) =>
            Mathf.Max(until, now + (now - last is >= 0f and <= 2.1f ? 2.1f : 1.5f));

        internal static bool StraightAhead(Vector3 at, System.ReadOnlySpan<Vector3> points, int index, Vector3 forward)
        {
            var heading = Vector3.zero;
            var length = 0f;
            for (var i = index; i < points.Length && i < index + 8; i++)
            {
                var delta = points[i] - at;
                at = points[i];
                var flat = new Vector3(delta.x, 0f, delta.z);
                if (Mathf.Abs(delta.y) > flat.magnitude * 0.18f)
                {
                    break;
                }

                if (flat.sqrMagnitude < 0.0001f)
                {
                    continue;
                }

                if (length == 0f)
                {
                    heading = flat.normalized;
                }

                var advance = Vector3.Dot(heading, flat);
                if (advance < 0.95f * flat.magnitude)
                {
                    break;
                }

                length += advance;
                if (length >= 3.5f)
                {
                    break;
                }
            }
            return ResumeSprint(length, Vector3.Dot(heading, forward));
        }

        protected bool WalkTerrain(McsBotPlayerData state, GoToSomePoint logic)
        {
            if (state == null || BotOwner.Memory.HaveEnemy || state.IsTaskRunning || BotOwner.DoorOpener.Interacting)
            {
                return false;
            }

            var now = Time.time;
            if (now >= state.NextFloorCheck)
            {
                state.NextFloorCheck = now + 0.15f;
                var path = BotOwner.Mover.ActualPathController?.CurPath;
                if (path != null && path.CurIndex >= 0 && path.CurIndex < path.Length)
                {
                    var leg = path.CurrentCorner() - BotOwner.Position;
                    var next = path.CurIndex + 1 < path.Length ? path.GetPoint(path.CurIndex + 1) - path.CurrentCorner() : Vector3.zero;
                    var dot = Vector3.Dot(leg.normalized, next.normalized);
                    if (NavGapDetector.UnevenAhead(BotOwner.Position, path))
                    {
                        state.WalkUntil = BumpUntil(now, state.LastBump, state.WalkUntil);
                        state.LastBump = now;
                    }
                    else if (SlowLeg(leg.magnitude, leg.y, next.magnitude, dot))
                    {
                        state.WalkUntil = Mathf.Max(state.WalkUntil, now + 0.65f);
                    }
                    else if (state.WalkUntil > 0f && now >= state.WalkUntil - 0.18f)
                    {
                        // 原生路径可能长于有效拐点数，只读取当前段起的八个点，避免整条数组跨运行时复制。
                        var points = path._path;
                        var index = path.CurIndex;
                        var count = points == null || index < 0 ? 0 : Math.Min(8, Math.Min(points.Length, path.Length) - index);
                        Span<Vector3> ahead = stackalloc Vector3[8];
                        for (var i = 0; i < count; i++)
                        {
                            ahead[i] = points[index + i];
                        }

                        if (count <= 0 || !StraightAhead(BotOwner.Position, ahead[..count], 0, BotOwner.GetPlayer.MovementContext.PlayerRealForward))
                        {
                            state.WalkUntil = Mathf.Max(state.WalkUntil, now + 0.25f);
                        }
                        else if (now >= state.WalkUntil)
                        {
                            state.WalkUntil = 0f;
                        }
                    }
                }
            }
            if (state.WalkUntil <= now && state.BrakeUntil <= now)
            {
                return false;
            }

            if (BotOwner.GetPlayer.MovementContext.IsSprintEnabled)
            {
                BotOwner.Mover.Sprint(false);
            }

            BotOwner.Steering.LookToMovingDirection();
            logic.ChecksWhileMoving(out _);
            BotOwner.GoToSomePointData.UpdateToGo(false, state.BrakeUntil > now ? 0.45f : 0.8f, BotOwner.GetPlayer.MovementContext.PoseLevel);
            return true;
        }

        private static async Task AwaitInventory(Task transaction, CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            var deadline = Task.Delay(15000, timeout.Token);
            if (await Task.WhenAny(transaction, deadline) != transaction)
            {
                // EFT owns an already submitted transaction. Never retry it from this continuation.
                transaction.McsHandleExceptions();
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("Inventory transaction did not complete within 15 seconds.");
            }
            timeout.Cancel();
            await transaction;
        }

        protected async Task<bool> Execute(McsBotPlayerData mcsBotPlayerData, IItemOperationResult action, LootData targetLootData, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var mcsBotPlayer = mcsBotPlayerData.Player;
            var itemId = targetLootData.Item.Id;
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var callback = new Action<IResult>(result =>
            {
                if (completed.TrySetResult(result.Succeed) && result.Succeed && mcsBotPlayer != null && mcsBotPlayer.AIData?.BotOwner != null)
                {
                    mcsBotPlayer.UpdateInteractionCast();
                    mcsBotPlayer.AIData.BotOwner.ExternalItemsController._pickUpedItems.Add(itemId);
                }
            });

            void Submit()
            {
                if (completed.Task.IsCompleted || token.IsCancellationRequested)
                {
                    return;
                }

                try
                {
                    SubmitTransaction();
                }
                catch (Exception error)
                {
                    completed.TrySetException(error);
                }
            }

            void SubmitTransaction()
            {
                if (!mcsBotPlayerData.TryGetLootPosition(out var position) || Vector3.Distance(position, BotOwner.Position) > 3f)
                {
                    completed.TrySetResult(false);
                    return;
                }
                if (action?.TryCast<MoveResult>() != null)
                {
                    var magazineItemClass = targetLootData.Item == null ? null : targetLootData.Item.TryCast<Magazine>();
                    if (magazineItemClass != null)
                    {
                        mcsBotPlayer.InventoryController.StrictCheckMagazine(magazineItemClass, false, 0, false, true);
                    }

                    var containerClass = targetLootData.Item == null ? null : targetLootData.Item.TryCast<ContainerCollection>();
                    if (containerClass != null)
                    {
                        foreach (var collectionItem in containerClass.GetAllItemsFromCollection())
                        {
                            var mag = collectionItem.TryCast<Magazine>();
                            if (mag != null)
                            {
                                mcsBotPlayer.InventoryController.StrictCheckMagazine(mag, false, 0, false, true);
                            }
                        }
                    }
                    BotOwner.AITaskManager.RegisterDelayedTask(BotOwner, 0.5f, new Action(BotOwner.Medecine.RefreshCurMeds));
                }

                mcsBotPlayer.InventoryController.RunNetworkTransaction(action, callback);
            }

            var movement = mcsBotPlayer.MovementContext;
            Il2CppSystem.Action pickup = new Action(Submit);
            var started = false;
            try
            {
                mcsBotPlayer.CurrentManagedState.Pickup(true, pickup);
                started = movement.PickupAction?.Pointer == pickup.Pointer || completed.Task.IsCompleted;
                if (!started)
                {
                    return false;
                }

                await AwaitInventory(completed.Task, token);
                return await completed.Task;
            }
            finally
            {
                completed.TrySetResult(false);
                if (movement.PickupAction?.Pointer == pickup.Pointer)
                {
                    movement.PickupAction = null;
                }

                if (started && mcsBotPlayer != null && mcsBotPlayer.CurrentManagedState?.TryCast<PickUpState>() is { } picking
                    && movement.PickupAction == null)
                {
                    picking.Pickup(false, null);
                }
            }
        }

        protected async Task<bool> HandleLootAction(McsBotPlayerData mcsBotPlayerData, LootData targetLootData, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!targetLootData.LootProps.TryGetValue(mcsBotPlayerData.McsAILeadPlayer, out var lootProp))
            {
                return false;
            }

            var mcsBotPlayerInventoryController = mcsBotPlayerData.Player.InventoryController;
            var normalTake = false;
            var currentSlot = targetLootData.ItemType == EItemType.Backpack ? mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.Backpack) :
                    (targetLootData.ItemType == EItemType.Equipment && (targetLootData.Item == null || targetLootData.Item.TryCast<Headphones>() == null)) ? mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.TacticalVest) : null;

            if (currentSlot == null)
            {
                normalTake = true;
            }

            if (normalTake)
            {
#if DEBUG
                // McsLogger.LogWarning("触发拿取战利品1");
#endif
                await InteractionDelay(targetLootData, token);
                return await Take(mcsBotPlayerData, targetLootData, null, token);
            }
            else
            {
                if (lootProp.IsShouldEquipContainer(mcsBotPlayerData.BotOwner))
                {
#if DEBUG
                    // McsLogger.LogWarning("触发装备战利品");
#endif
                    return await Equip(mcsBotPlayerData, targetLootData, token);
                }
                else if (lootProp.IsShouldNestContainer(mcsBotPlayerData.BotOwner) is ENestType.In or ENestType.Out)
                {
#if DEBUG
                    // McsLogger.LogWarning("触发嵌套战利品");
#endif
                    return await Nest(mcsBotPlayerData, targetLootData, lootProp.IsShouldNestContainer(mcsBotPlayerData.BotOwner), token);
                }
                else if (lootProp.IsShouldSwapContainer(mcsBotPlayerData.BotOwner))
                {
#if DEBUG
                    // McsLogger.LogWarning("触发交换战利品");
#endif
                    return await Swap(mcsBotPlayerData, targetLootData, token);
                }
                else if (lootProp.IsShouldTakeContainer(mcsBotPlayerData.BotOwner))
                {
#if DEBUG
                    // McsLogger.LogWarning("触发拿取战利品2");
#endif
                    await InteractionDelay(targetLootData, token);
                    return await Take(mcsBotPlayerData, targetLootData, null, token);
                }
                else
                {
                    return false;
                }
            }
        }

        protected async Task<bool> Swap(McsBotPlayerData mcsBotPlayerData, LootData targetLootData, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var mcsBotPlayerInventoryController = mcsBotPlayerData.Player.InventoryController;
            var currentSlot = targetLootData.ItemType == EItemType.Backpack ? mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.Backpack) :
                    targetLootData.ItemType == EItemType.Equipment ? mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.TacticalVest) : null;

            if (currentSlot == null)
            {
                return false;
            }

            var currentContainer = currentSlot.ContainedItem;
            if (currentContainer == null)
            {
                return false;
            }

            var currentItemData = currentContainer.GetData();
            if (currentItemData == null || currentItemData is not LootData currentLootData)
            {
                return false;
            }

            if (targetLootData.ItemType == EItemType.Equipment || (targetLootData.ItemType == EItemType.Backpack && !currentLootData.IsContainerWithAdditionalGrid))
            {
                if (!await Transfer(mcsBotPlayerData, currentLootData, targetLootData, token))
                {
                    return false;
                }

                token.ThrowIfCancellationRequested();
                if (!mcsBotPlayerData.TryGetLootPosition(out var pos) || Vector3.Distance(pos, BotOwner.Position) > 3f)
                {
                    return false;
                }

                mcsBotPlayerInventoryController.ThrowItem(currentLootData.Item);
                await InteractionDelay(3, token);
                return await Equip(mcsBotPlayerData, targetLootData, token);
            }

            return false;
        }

        protected async Task<bool> Equip(McsBotPlayerData mcsBotPlayerData, LootData targetLootData, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var mcsBotPlayerInventoryController = mcsBotPlayerData.Player.InventoryController;
            var toAddress = mcsBotPlayerInventoryController.FindSlotToPickUp(targetLootData.Item);

            if (toAddress != null)
            {
                var result = ItemManipulator.Move(
                    targetLootData.Item,
                    toAddress,
                    mcsBotPlayerInventoryController,
                    true
                );

                if (result.Succeeded)
                {
                    if (!await Execute(mcsBotPlayerData, result.Value, targetLootData, token))
                    {
                        return false;
                    }

                    await Sort(mcsBotPlayerInventoryController, token);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 转移原容器中最顶层的物品至新容器
        /// </summary>
        protected async Task<bool> Transfer(McsBotPlayerData mcsBotPlayerData, LootData fromLootData, LootData toLootData, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var fromContainer = fromLootData.Item == null ? null : fromLootData.Item.TryCast<ContainerCollection>();
            if (fromContainer != null)
            {
                var firstLevelItems = new List<Item>();
                foreach (var item in fromContainer.GetFirstLevelItems())
                {
                    if (item != null)
                    {
                        firstLevelItems.Add(item);
                    }
                }
                foreach (var firstLevelItem in firstLevelItems)
                {
                    token.ThrowIfCancellationRequested();
                    if (firstLevelItem.GetData() is not LootData firstLevelLootData
                        || !await Take(mcsBotPlayerData, firstLevelLootData, toLootData, token))
                    {
                        return false;
                    }

                    await InteractionDelay(1, token);
                }
            }
            return true;
        }

        protected async Task<bool> Nest(McsBotPlayerData mcsBotPlayerData, LootData targetLootData, ENestType nestType, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var mcsBotPlayerInventoryController = mcsBotPlayerData.Player.InventoryController;
            var currentSlot = targetLootData.ItemType == EItemType.Backpack ? mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.Backpack) :
                    targetLootData.ItemType == EItemType.Equipment ? mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.TacticalVest) : null;

            if (currentSlot == null)
            {
                return false;
            }

            var currentContainer = currentSlot.ContainedItem;
            if (currentContainer == null)
            {
                return false;
            }

            var currentItemData = currentContainer.GetData();
            if (currentItemData == null || currentItemData is not LootData currentLootData)
            {
                return false;
            }

            if (nestType == ENestType.Out)
            {
                var result = await Take(mcsBotPlayerData, currentLootData, targetLootData, token);
                await InteractionDelay(1, token);
                return result && await Equip(mcsBotPlayerData, targetLootData, token);
            }
            else if (nestType == ENestType.In)
            {
                if (!await Transfer(mcsBotPlayerData, currentLootData, targetLootData, token))
                {
                    return false;
                }

                return await Take(mcsBotPlayerData, targetLootData, currentLootData, token);
            }

            return false;
        }

        /// <summary>
        /// 拾取不再只是单纯往胸挂、背包、口袋槽位内拾取，而是包括胸挂、背包、口袋本身以外还有其中嵌套的容器，全部都要进行尝试放入
        /// </summary>
        protected async Task<bool> Take(McsBotPlayerData mcsBotPlayerData, LootData fromLootData, LootData toLootData, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var mcsBotPlayerInventoryController = mcsBotPlayerData.Player.InventoryController;
            var targets = new List<CompoundItem>();

            if (toLootData != null)
            {
                var toCompoundItem = toLootData.Item == null ? null : toLootData.Item.TryCast<CompoundItem>();
                if (toCompoundItem != null)
                {
                    targets.Add(toCompoundItem);
                }
            }
            else
            {
                var nonAllocContainers = new Il2CppSystem.Collections.Generic.List<Item>();
                var pocketsSlot = mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.Pockets);
                if (pocketsSlot.ContainedItem != null)
                {
                    pocketsSlot.ContainedItem.GetAllItemsNonAlloc(nonAllocContainers, false, true);
                }

                var tacticalVestSlot = mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.TacticalVest);
                if (tacticalVestSlot.ContainedItem != null)
                {
                    tacticalVestSlot.ContainedItem.GetAllItemsNonAlloc(nonAllocContainers, false, true);
                }

                var backpckSlot = mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(EquipmentSlot.Backpack);
                if (backpckSlot.ContainedItem != null)
                {
                    backpckSlot.ContainedItem.GetAllItemsNonAlloc(nonAllocContainers, false, true);
                }

                var allContainers = new List<Item>();
                foreach (var nonAllocContainer in nonAllocContainers)
                {
                    if (nonAllocContainer.IsContainer)
                    {
                        allContainers.Add(nonAllocContainer);
                    }
                }

                foreach (var container in allContainers)
                {
                    var compoundItem = container == null ? null : container.TryCast<CompoundItem>();
                    if (compoundItem != null)
                    {
                        targets.Add(compoundItem);
                    }
                }
            }

            var result = ItemManipulator.QuickFindAppropriatePlace(
                fromLootData.Item,
                mcsBotPlayerInventoryController,
                targets.ToIl2CppList(),
                ItemManipulator.EMoveItemOrder.PickUp,
                true
            );

            if (result.Succeeded)
            {
                if (!await Execute(mcsBotPlayerData, result.Value, fromLootData, token))
                {
                    return false;
                }

                if (toLootData == null)
                {
                    await Sort(mcsBotPlayerInventoryController, token);
                }

                return true;
            }

            return false;
        }

        /// <summary>
        /// 对包括背包、胸挂及其内部的容器全部进行整理，确保空间利用最大化
        /// </summary>
        protected async Task Sort(InventoryController mcsBotPlayerInventoryController, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await InteractionDelay(2, token);

            var allContainers = new Il2CppSystem.Collections.Generic.List<Item>();
            foreach (var slot in new[] { EquipmentSlot.TacticalVest, EquipmentSlot.Backpack })
            {
                mcsBotPlayerInventoryController.Inventory.Equipment.GetSlot(slot).ContainedItem?.GetAllItemsNonAlloc(allContainers, false, false);
            }

            foreach (var item in allContainers)
            {
                var searchableItemItemClass = item?.IsContainer == true ? item.TryCast<SearchableItem>() : null;
                if (searchableItemItemClass != null)
                {
                    var sortResult = ItemManipulator.Sort(searchableItemItemClass, mcsBotPlayerInventoryController, true);
                    if (sortResult.Succeeded)
                    {
                        token.ThrowIfCancellationRequested();
                        await AwaitInventory(mcsBotPlayerInventoryController.TryRunNetworkTransaction(sortResult, null).AsManaged(), token);
                    }
                }
            }
        }

        protected async Task InteractionDelay(LootData lootData, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromMilliseconds(lootData.Item.ExamineTime * 300f), token);
        }

        protected async Task InteractionDelay(float time, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromMilliseconds(time * 1000f), token);
        }

        protected struct SuppressFireData
        {
            public float BurstStartTime;
            public float BurstEndTime;
            public float PeekEndTime;
            public float MinShootSqrDistance;
            public float NextLineCheckTime;
            public bool IsLineFree;
            public Vector3 ShootPoint;
            public Vector3 WeaponPosition;
        }

        protected void UpdateSuppressFire(EnemyInfo goalEnemy, ref SuppressFireData data, bool inCover)
        {
            var time = Time.time;
            if (goalEnemy?.Person?.HealthController?.IsAlive != true || !goalEnemy.HaveSeenPersonal
                || goalEnemy.PersonalLastSeenTime <= 0f || time - goalEnemy.PersonalLastSeenTime >= 15f
                || goalEnemy.PersonalLastPos == Vector3.zero || Tools.IsReloading(BotOwner)
                || !BotOwner.WeaponManager.HaveBullets || BotOwner.WeaponManager.IsMelee || goalEnemy.IgnoreUntilAggression
                || BotOwner.WeaponManager.UnderbarrelLauncherController.IsActive)
            {
                BotOwner.ShootData.EndShoot();
                return;
            }

            if (time >= data.PeekEndTime)
            {
                var minDistance = UnityEngine.Random.Range(5f, 7f);
                data.MinShootSqrDistance = minDistance * minDistance;
                data.BurstStartTime = time + UnityEngine.Random.Range(0.15f, 0.35f);
                data.BurstEndTime = data.BurstStartTime + UnityEngine.Random.Range(0.35f, 0.75f);
                data.PeekEndTime = data.BurstEndTime + UnityEngine.Random.Range(0.25f, 0.8f);
                data.NextLineCheckTime = 0f;
            }

            var origin = BotOwner.WeaponRoot.position;
            if (time >= data.NextLineCheckTime || origin.McsSqrDistance(data.WeaponPosition) > 0.1f * 0.1f)
            {
                data.WeaponPosition = origin;
                data.ShootPoint = goalEnemy.PersonalLastPos + Vector3.up * 1.5f + UnityEngine.Random.insideUnitSphere * 0.4f;
                var direction = data.ShootPoint - origin;
                data.IsLineFree = direction.sqrMagnitude >= data.MinShootSqrDistance
                    && !Physics.Linecast(origin + direction.normalized * 0.1f, data.ShootPoint,
                        LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore);
                data.NextLineCheckTime = time + (data.IsLineFree && inCover ? 2.5f : 0.2f);
            }

            if (!data.IsLineFree || time < data.BurstStartTime || time > data.BurstEndTime)
            {
                BotOwner.ShootData.EndShoot();
                BotOwner.Steering.LookToPoint(data.ShootPoint);
                return;
            }
            if (!AimAndShootAtPoint(data.ShootPoint, false))
            {
                BotOwner.ShootData.EndShoot();
            }
        }

        protected bool AimAndShootAtPoint(Vector3 targetPos, bool requireClearShot = true)
        {
            var goalEnemy = BotOwner.Memory.GoalEnemy;
            if (goalEnemy == null || BotOwner.WeaponManager.IsMelee)
            {
                return false;
            }

            if (requireClearShot && (!goalEnemy.IsVisible || !goalEnemy.CanShoot))
            {
                return false;
            }

            BotOwner.Steering.LookToPoint(targetPos);
            var currentAiming = BotOwner.AimingManager.CurrentAiming;
            if (currentAiming == null)
            {
                return false;
            }

            currentAiming.SetTarget(new BotAimTarget(targetPos, false, ELookObstacleType.None));
            BotOwner.AimingManager.NodeUpdate();
            if (!currentAiming.IsReady)
            {
                return false;
            }

            var weaponRootPos = BotOwner.GetPlayer.PlayerBones.WeaponRoot.position;
            if (BotOwner.ShootData.CheckFriendlyFire(weaponRootPos, currentAiming.RealTargetPoint)
                || (!requireClearShot && Physics.Linecast(weaponRootPos, currentAiming.RealTargetPoint,
                    LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore)))
            {
                BotOwner.ShootData.EndShoot();
                return false;
            }

            return BotOwner.ShootData.Shoot();
        }

        protected void TiltToSide(int direction)
        {
            var movementContext = BotOwner.GetPlayer?.MovementContext;
            if (movementContext != null)
            {
                movementContext.SetTilt(direction * 5f, false);
            }
        }

        protected int CalcAvoidTiltDirection(Vector3 enemyPos)
        {
            var closestFriend = BotOwner.Covers.GetClosestFriend(out var sqrDist);
            if (closestFriend == null || sqrDist >= 1f)
            {
                return MyExtensions.RandomSing();
            }

            var toEnemy = (enemyPos - BotOwner.Position).normalized;
            var toFriend = (closestFriend.Position - BotOwner.Position).normalized;
            var crossY = Vector3.Cross(toEnemy, toFriend).y;
            if (crossY > 0.1f)
            {
                return -1;
            }
            if (crossY < -0.1f)
            {
                return 1;
            }

            return MyExtensions.RandomSing();
        }

        protected void SetLeftStanceShoulder(bool enabled, int tiltDirection)
        {
            var player = BotOwner.GetPlayer;
            var movementContext = player?.MovementContext;
            var stance = movementContext?.LeftStanceController;
            var handsController = player == null ? null : player.HandsController;
            var fireCont = handsController == null ? null : handsController.TryCast<Player.FirearmController>();
            if (stance == null || fireCont == null)
            {
                return;
            }

            if (fireCont.Weapon.IsStationaryWeapon || fireCont.Weapon.BlockLeftStance || movementContext.IsInPronePose)
            {
                return;
            }

            if (stance.LeftStance != enabled)
            {
                stance.SetLeftStanceForce(enabled);
            }
            TiltToSide(tiltDirection);
        }
    }
}
