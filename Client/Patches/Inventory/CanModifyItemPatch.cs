using SPTushonka.Reflection.Patching;
using System.Reflection;
using EFT.InventoryLogic;
using EFT;
using Diz.LanguageExtensions;
using System.Collections.Generic;
using HarmonyLib;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using System.Linq;

namespace MiyakoCarryService.Client.Patches.Inventory
{
    /// <summary>
    /// 使打开护航背包指令打开护航背包时，允许移动护航背包里的物品
    /// </summary>
    public sealed class CanModifyItemPatch : ModulePatch
    {
        private static McsMgr McsMgr => field ??= MgrAccessor.Get<McsMgr>();

        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemManipulator), nameof(ItemManipulator.CanModifyItem));

        [PatchPrefix]
        public static bool Prefix(Item item, ItemAddress from, ItemController controller, ref Error error, ref bool __result)
        {
            if (!GameLoop.Instance.IsVaildGameWorld)
            {
                return true;
            }

            if (MiyakoCarryServicePlugin.McsPluginClientConfig.BalanceRestriction)
            {
                return true;
            }

            var ownerId = controller?.RootItem?.Owner?.ID;
            if (string.IsNullOrEmpty(ownerId))
            {
                return true;
            }

            var mcsSquad = McsMgr.GetAllMyMcsSquadMembers(out _);
            if (mcsSquad == null || !mcsSquad.Any(player => player.ProfileId == ownerId))
            {
                return true;
            }

            var combinedList = new List<Item>
            {
                item
            };

            foreach (var parent in item.GetAllParentItems(true))
            {
                combinedList.Add(parent);
            }

            foreach (var _item in combinedList)
            {
                if (_item.PinLockState == EItemPinLockState.Locked)
                {
                    error = new ItemManipulator.ItemManuallyLockedError(item);
                    __result = false;
                    return false;
                }
            }

            var fromOwner = from.GetOwner()?.TryCast<ItemController>();
            if (fromOwner?.Pointer != controller.Pointer && from.IsSpecialSlotAddress())
            {
                error = new ItemManipulator.CantRemoveFromEquipmentSlotDuringRaid(item, from.Container.ID);
                __result = false;
                return false;
            }
            
            var observerItemState = controller.SearchController.GetObserverItemState(item, from);
            error = observerItemState == EObserverItemState.Known ? null : new UnknownItemError(item, observerItemState);
            __result = true;
            return false;
        }
    }
}