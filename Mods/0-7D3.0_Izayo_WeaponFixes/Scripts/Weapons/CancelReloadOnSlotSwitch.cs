using HarmonyLib;
using System.Collections.Generic;

// Switching toolbelt slots goes through PlayerMoveController.swapItem -> EntityPlayerLocal.CancelInventoryActions.
// That coroutine asks the held weapon to cancel its reload and then waits (while IsReloading()) until the reload
// state clears. Vanilla weapon animators clear it as soon as the cancel is requested; a custom weapon model with
// its own reload animation keeps the state set until its animation has played to the end, so the slot switch is
// stuck behind the reload. Cancel the reload right away, with the same call the game uses when the player dies,
// so the switch doesn't have to wait for the custom animation.
//
// That call (CancelInventoryActionsNow) ends in ForceCancelReload, which also clears the "reload cancelled" flag.
// When the reload animation state then exits (as the weapon is put away), AnimatorRangedReloadState.OnStateExit
// sees a reload that was not cancelled and completes it: R then any slot key reloaded the weapon instantly. So
// remember the reload cancelled here, and make its state exit take the cancelled path. As a safety net for any
// other way of putting the weapon away, a reload state that exits after the weapon left the player's hand is
// treated as cancelled too: its reload never finished.
public static class CancelReloadOnSlotSwitch
{
    private static readonly FastTags<TagGroup.Global> CustomTags = FastTags<TagGroup.Global>.Parse("IZY,IZYG,CustomController");

    private static readonly HashSet<ItemActionRanged.ItemActionDataRanged> CancelledBySwitch = new HashSet<ItemActionRanged.ItemActionDataRanged>();

    [HarmonyPatch(typeof(PlayerMoveController), "swapItem")]
    private static class Patch_SwapItem
    {
        private static void Prefix(PlayerMoveController __instance)
        {
            EntityPlayerLocal player = __instance.entityPlayerLocal;
            ItemClass held = player?.inventory?.holdingItem;
            if (held == null || !held.HasAnyTags(CustomTags))
                return;

            if (!player.IsReloading())
                return;

            var actionData = player.inventory.holdingItemData?.actionData;
            if (actionData != null)
            {
                foreach (ItemActionData data in actionData)
                {
                    if (data is ItemActionRanged.ItemActionDataRanged ranged)
                        CancelledBySwitch.Add(ranged);
                }
            }

            player.CancelInventoryActionsNow(holsterWeapon: true);
        }
    }

    [HarmonyPatch(typeof(AnimatorRangedReloadState), nameof(AnimatorRangedReloadState.OnStateEnter))]
    private static class Patch_ReloadState_Enter
    {
        // A new reload starts: forget a cancel whose state exit never ran (the model was put away first).
        private static void Postfix(AnimatorRangedReloadState __instance)
        {
            if (__instance.actionData != null)
                CancelledBySwitch.Remove(__instance.actionData);
        }
    }

    [HarmonyPatch(typeof(AnimatorRangedReloadState), nameof(AnimatorRangedReloadState.OnStateExit))]
    private static class Patch_ReloadState_Exit
    {
        // Vanilla clears isReloadCancelled again at the end of OnStateExit, so setting it here only affects this exit.
        private static void Prefix(AnimatorRangedReloadState __instance)
        {
            ItemActionRanged.ItemActionDataRanged data = __instance.actionData;
            if (data == null)
                return;

            bool cancel = CancelledBySwitch.Remove(data);
            if (!cancel && data.invData?.holdingEntity is EntityPlayerLocal player && player.inventory?.holdingItemData != data.invData)
                cancel = true;

            if (cancel)
                data.isReloadCancelled = true;
        }
    }
}
