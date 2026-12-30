using System.Reflection;
using Diz.Binding;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;
using MiyakoCarryService.Client.Utils;

namespace MiyakoCarryService.Client.Patches.Interactive;

public sealed class AvailableInteractionStateSetterPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.PropertySetter(typeof(BindableState<AvailableInteractionState>), "Value");

    [PatchPrefix]
    public static void Prefix(object __instance, ref AvailableInteractionState value) => InteractionMenu.Incoming(__instance, ref value);
}
