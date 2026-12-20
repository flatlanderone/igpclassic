using HarmonyLib;

// Turning a flashlight / laser on or off (F, or the activation radial) flips ItemValue.Activated on the weapon or on
// the mod. In 3.4+ the held model remembers the item value it was built from, and ItemInventoryData.NeedsRebuild
// compares the two with EqualsExceptUseTimesAndMeta, which includes the Activated flags. So after a toggle the held
// weapon counts as a different item, and the next Hand.Reconcile() (a toggle, or the first shot, which changes the
// toolbelt slot) throws the model away and equips it again: the weapon disappears and comes back, the equip
// animation replays, and the re-equip fires the old activation state again.
//
// The activation events were already fired by the toggle itself, and the flag does not change how the model is
// built, so for the local player copy the Activated flags onto the built copy instead of rebuilding. Remote players
// still rebuild: that rebuild is how they see someone else's light change.
public static class ActivationToggleNoRebuild
{
    [HarmonyPatch(typeof(ItemInventoryData), nameof(ItemInventoryData.NeedsRebuild), MethodType.Getter)]
    private static class Patch_NeedsRebuild
    {
        private static void Postfix(ItemInventoryData __instance, ref bool __result)
        {
            if (!__result || !(__instance.holdingEntity is EntityPlayerLocal) || __instance.item == null)
                return;

            ItemValue live = __instance.itemValue;
            ItemValue built = __instance.physicalItemValue;
            if (live == null || built == null || live.type != built.type)
                return;

            SyncActivation(live, built);
            __result = !live.EqualsExceptUseTimesAndMeta(built);
        }
    }

    private static void SyncActivation(ItemValue live, ItemValue built)
    {
        built.Activated = live.Activated;
        SyncArray(live.modifications, built.modifications);
        SyncArray(live.cosmeticMods, built.cosmeticMods);
    }

    private static void SyncArray(ItemValue[] live, ItemValue[] built)
    {
        if (live == null || built == null || live.Length != built.Length)
            return;

        for (int i = 0; i < live.Length; i++)
        {
            ItemValue a = live[i];
            ItemValue b = built[i];
            if (a != null && b != null && a.type == b.type)
                b.Activated = a.Activated;
        }
    }
}
