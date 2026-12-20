using HarmonyLib;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

// Diagnostic logging for the test bridge. Every patch here is in the "IzyBridge" Harmony category, which is applied
// only when the game is started with -izybridge (see IzayoUtilsInit). Lines are tagged [IZYDIAG] in the game log.
public static class IzyDiagnostics
{
    private static void L(string msg) => Log.Out("[IZYDIAG] " + msg);

    private static string Describe(ItemValue iv) =>
        iv == null ? "null" : $"{iv.ItemClass?.Name}(act={iv.Activated})";

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(XUiC_Radial), nameof(XUiC_Radial.SetActivatableItemData))]
    private static class P_SetActivatable
    {
        private static void Postfix(EntityPlayerLocal _epl)
        {
            var pool = new List<ItemValue>();
            _epl.CollectActivatableItems(pool);
            var sb = new StringBuilder();
            foreach (var iv in pool) sb.Append(Describe(iv)).Append(", ");
            L($"SetActivatableItemData pool[{pool.Count}]: {sb}");
        }
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(XUiC_Radial), nameof(XUiC_Radial.handleActivatableItemCommand))]
    private static class P_HandleActivatable
    {
        private static void Prefix(int _commandIndex) => L($"handleActivatableItemCommand idx={_commandIndex}");
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(XUiC_Radial), nameof(XUiC_Radial.radialButtonPressed))]
    private static class P_RadialHeld
    {
        private static void Postfix(ref bool __result)
        {
            if (IzyBridgeHooks.HoldRadialButton) __result = true;
        }
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(Hand), nameof(Hand.Equip))]
    private static class P_Equip
    {
        private static void Prefix(Hand __instance, ItemInventoryData _held)
        {
            if (!(__instance.entity is EntityPlayerLocal)) return;
            IzyBridgeHooks.EquipCount++;
            L($"Hand.Equip item={_held?.item?.Name} switching={__instance.isSwitching}");
        }
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(Hand), nameof(Hand.Unequip))]
    private static class P_Unequip
    {
        private static void Prefix(Hand __instance)
        {
            if (!(__instance.entity is EntityPlayerLocal)) return;
            IzyBridgeHooks.UnequipCount++;
            L($"Hand.Unequip held={__instance.Item?.Name} needsRebuild={__instance.Held?.NeedsRebuild} switching={__instance.isSwitching}");
        }
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(AnimatorRangedReloadState), nameof(AnimatorRangedReloadState.OnStateEnter))]
    private static class P_ReloadEnter
    {
        private static void Postfix(Animator animator)
        {
            L($"ReloadState.OnStateEnter anim={animator.name}");
        }
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(AnimatorRangedReloadState), nameof(AnimatorRangedReloadState.OnStateExit))]
    private static class P_ReloadExit
    {
        private static void Prefix(AnimatorRangedReloadState __instance, Animator animator)
        {
            var d = __instance.actionData;
            if (d == null) return;
            bool held = d.invData?.holdingEntity?.inventory?.holdingItemData == d.invData;
            L($"ReloadState.OnStateExit anim={animator.name} item={d.invData?.item?.Name} cancelled={d.isReloadCancelled} meta={d.invData?.itemValue?.Meta} stillHeld={held}");
        }
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(ItemActionRanged), nameof(ItemActionRanged.CompleteReload))]
    private static class P_CompleteReload
    {
        private static void Postfix(ItemActionRanged.ItemActionDataRanged _adr)
        {
            L($"CompleteReload item={_adr?.invData?.item?.Name} meta={_adr?.invData?.itemValue?.Meta} amount={_adr?.reloadAmount}");
        }
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(MinEventActionAddPart), nameof(MinEventActionAddPart.Execute))]
    private static class P_AddPart
    {
        private static void Prefix(MinEventActionAddPart __instance, MinEventParams _params)
        {
            if (_params?.Self == null || string.IsNullOrEmpty(__instance.parentTransformPath)) return;
            Transform t = GameUtils.FindDeepChildActive(_params.Self.RootTransform, __instance.parentTransformPath);
            L($"AddPart part={__instance.partName} parent={__instance.parentTransformPath} found={(t != null ? t.name : "NULL")} go={__instance.goToInstantiate?.name}");
        }
    }

    [HarmonyPatchCategory(IzyBridge.HarmonyCategory)]
    [HarmonyPatch(typeof(EntityBuffs), nameof(EntityBuffs.AddBuff), new[] { typeof(string), typeof(Vector3i), typeof(int), typeof(bool), typeof(bool), typeof(float), typeof(string) })]
    private static class P_AddBuff
    {
        private static void Postfix(string _name, EntityBuffs.BuffStatus __result)
        {
            if (_name != null && _name.Contains("Kick"))
                L($"AddBuff {_name} -> {__result}");
        }
    }
}
