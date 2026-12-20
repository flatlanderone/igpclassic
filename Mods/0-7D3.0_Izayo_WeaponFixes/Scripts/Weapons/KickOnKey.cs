using HarmonyLib;
using System;
using System.Collections.Generic;

// The pack starts its kick (buff IZYRangeWPmeleeKick / IZYRangeWPmeleeKick2) from the weapon's onSelfItemActivate
// and onSelfItemDeactivate events, which is the "activate item" key (F). In 3.4+ that no longer works:
//  - The kick triggers put the weapon itself into the activatable item list, ahead of its flashlight / laser mod, so
//    a tap of F toggles the weapon (a kick) instead of the light. The pack's IZY light groups also only react while
//    crouching and not kicking, which was how F used to tell "light" from "kick".
//  - Equipping fires the weapon's current activation state, so every equip also started a kick.
//  - A toggle re-equips the weapon (see ActivationToggleNoRebuild), which removes the kick buff again right away
//    (onSelfEquipStop / onSelfHoldingItemCreated remove it) before its effects have run.
//
// Move the kick to its own key: once the item XML is loaded, take the kick actions out of the activate / deactivate
// events of every item and keep them here; the K key (the "Prefab" binding, which only does something in prefab
// edit mode, so it is free in normal play and follows the player's rebinding) runs them, with the same requirements
// the XML gives them (cooldown, unholster, crouching, the Combat Sandbox on/off options). F is left to the lights,
// and the light groups no longer need crouching.
public static class KickOnKey
{
    private const string KickBuffPrefix = "IZYRangeWPmeleeKick";
    private const string CrouchBuff = "buffcrouching";   // HasBuff lower-cases its names

    private struct KickAction
    {
        public MinEffectGroup Group;
        public MinEventActionBase Action;
    }

    private static readonly Dictionary<ItemClass, List<KickAction>> Kicks = new Dictionary<ItemClass, List<KickAction>>();

    public static int ItemsWithKick => Kicks.Count;

    private static bool IsKickAction(MinEventActionBase action)
    {
        if (!(action is MinEventActionAddBuff addBuff) || addBuff.buffNames == null || addBuff.buffNames.Length == 0)
            return false;

        foreach (string name in addBuff.buffNames)
        {
            if (name == null || !name.StartsWith(KickBuffPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static void Collect(MinEffectGroup group, MinEventTypes type, List<KickAction> into)
    {
        foreach (MinEventActionBase action in group.GetTriggeredEffects(type))
        {
            if (IsKickAction(action))
                into.Add(new KickAction { Group = group, Action = action });
        }
    }

    // Runs after the XML is loaded (every game start, also after a client got the server's configs). Effect groups
    // can be shared between an item and the items extending it, so first collect for every item, then strip.
    public static void Apply()
    {
        var items = ItemClass.list;
        if (items == null) return;

        var alive = new HashSet<ItemClass>();
        var groups = new HashSet<MinEffectGroup>();
        int collected = 0;

        foreach (ItemClass item in items)
        {
            if (item?.Effects?.EffectGroups == null) continue;
            alive.Add(item);

            var onActivate = new List<KickAction>();
            var onDeactivate = new List<KickAction>();
            foreach (MinEffectGroup group in item.Effects.EffectGroups)
            {
                groups.Add(group);
                Collect(group, MinEventTypes.onSelfItemActivate, onActivate);
                Collect(group, MinEventTypes.onSelfItemDeactivate, onDeactivate);
            }

            // The pack lists each kick twice (on activate and on deactivate, so every press kicks). Keep one set.
            var found = onActivate.Count > 0 ? onActivate : onDeactivate;
            if (found.Count > 0)
            {
                Kicks[item] = found;
                collected++;
            }
        }

        // Items from an earlier load that no longer exist.
        var stale = new List<ItemClass>();
        foreach (ItemClass item in Kicks.Keys)
        {
            if (!alive.Contains(item)) stale.Add(item);
        }
        foreach (ItemClass item in stale) Kicks.Remove(item);

        int stripped = 0, relaxed = 0;
        foreach (MinEffectGroup group in groups)
        {
            stripped += Strip(group, MinEventTypes.onSelfItemActivate);
            stripped += Strip(group, MinEventTypes.onSelfItemDeactivate);
            if (RelaxCrouchGate(group)) relaxed++;
        }

        if (collected > 0 || stripped > 0 || relaxed > 0)
            Log.Out($"[IzayoUtils] Kick moved to its own key: {collected} items with a kick, {stripped} activation triggers removed, {relaxed} light groups no longer need crouching.");
    }

    private static int Strip(MinEffectGroup group, MinEventTypes type)
    {
        if (!group.TriggeredEffects.TryGetValue(type, out List<MinEventActionBase> list))
            return 0;

        int removed = list.RemoveAll(IsKickAction);
        if (list.Count == 0)
            group.TriggeredEffects.Remove(type);   // so the item no longer counts as activatable
        return removed;
    }

    // The pack's IZY flashlight / laser groups require "crouching and not kicking", so that F could mean "light" when
    // crouched and "kick" when standing. With the kick on its own key both requirements are dropped.
    private static bool RelaxCrouchGate(MinEffectGroup group)
    {
        var reqs = group.Requirements?.reqs;
        if (reqs == null) return false;

        int crouch = reqs.FindIndex(r => r is HasBuff hb && !hb.invert && HasName(hb, CrouchBuff));
        int notKicking = reqs.FindIndex(r => r is HasBuff hb && hb.invert && HasName(hb, KickBuffPrefix.ToLowerInvariant()));
        if (crouch < 0 || notKicking < 0) return false;

        reqs.RemoveAll(r => r is HasBuff hb &&
            ((!hb.invert && HasName(hb, CrouchBuff)) || (hb.invert && HasName(hb, KickBuffPrefix.ToLowerInvariant()))));
        return true;
    }

    private static bool HasName(HasBuff req, string name)
    {
        if (req.buffNames == null) return false;
        foreach (string n in req.buffNames)
        {
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // Runs the kick of the held weapon (and of its mods, in case one carries a kick), as the activate event did.
    public static bool TryKick(EntityPlayerLocal player)
    {
        Inventory inventory = player?.inventory;
        ItemValue held = inventory?.holdingItemItemValue;
        if (held == null || held.IsEmpty() || Kicks.Count == 0)
            return false;

        MinEventParams ctx = player.MinEventContext;
        ItemValue previous = ctx.ItemValue;
        ctx.Self = player;
        ctx.ItemValue = held;
        ctx.Transform = inventory.GetHoldingItemTransform();

        bool ran = Run(held.ItemClass, ctx);
        if (held.modifications != null)
        {
            foreach (ItemValue mod in held.modifications)
            {
                if (mod == null || mod.IsEmpty()) continue;
                ctx.ItemValue = mod;
                ran |= Run(mod.ItemClass, ctx);
            }
        }

        ctx.ItemValue = previous;
        return ran;
    }

    private static bool Run(ItemClass item, MinEventParams ctx)
    {
        if (item == null || !Kicks.TryGetValue(item, out List<KickAction> actions))
            return false;

        bool ran = false;
        foreach (KickAction kick in actions)
        {
            if (kick.Group.Requirements != null && !kick.Group.Requirements.IsValid(ctx)) continue;
            if (!kick.Action.CanExecute(MinEventTypes.onSelfItemActivate, ctx)) continue;
            kick.Action.Execute(ctx);
            ran = true;
        }
        return ran;
    }

    public static List<string> Describe(EntityPlayerLocal player)
    {
        var lines = new List<string> { $"items with a kick: {Kicks.Count}" };
        ItemValue held = player?.inventory?.holdingItemItemValue;
        if (held?.ItemClass != null && Kicks.TryGetValue(held.ItemClass, out List<KickAction> actions))
        {
            foreach (KickAction k in actions)
                lines.Add($"held kick: {string.Join(",", ((MinEventActionAddBuff)k.Action).buffNames)} canExecuteNow={k.Action.CanExecute(MinEventTypes.onSelfItemActivate, player.MinEventContext)}");
        }
        else
        {
            lines.Add("held item has no kick");
        }
        var action = player?.MoveController?.playerInput?.Prefab;
        lines.Add($"kick key action: enabled={action?.Enabled} bindings={(action == null ? "-" : string.Join(",", System.Linq.Enumerable.Select(action.Bindings, b => b.Name)))} editMode={GameManager.Instance.IsEditMode()}");
        return lines;
    }

    [HarmonyPatch(typeof(PlayerMoveController), nameof(PlayerMoveController.Update))]
    private static class Patch_PlayerMoveController_Update
    {
        private static void Postfix(PlayerMoveController __instance)
        {
            PlayerActionsLocal input = __instance.playerInput;
            if (input == null || !input.Prefab.WasPressed) return;

            EntityPlayerLocal player = __instance.entityPlayerLocal;
            if (player == null || !player.IsAlive() || player.AttachedToEntity != null) return;
            if (GameManager.Instance == null || GameManager.Instance.IsEditMode()) return;

            GUIWindowManager windows = __instance.windowManager;
            if (windows != null && (windows.IsInputActive() || windows.IsModalWindowOpen())) return;

            TryKick(player);
        }
    }

    // Items and item modifiers are both loaded at this point (it runs after item_modifiers.xml, and again whenever
    // the items are reloaded), before anything is equipped.
    [HarmonyPatch(typeof(ItemClass), nameof(ItemClass.LateInitAll))]
    private static class Patch_ItemClass_LateInitAll
    {
        private static void Postfix()
        {
            OnGameStartDone(ref dummy);
        }

        private static ModEvents.SGameStartDoneData dummy;
    }

    public static void Init()
    {
        ModEvents.GameStartDone.RegisterHandler(OnGameStartDone);
        IzyBridgeHooks.InvokeKick = p => Log.Out("[IzyBridge] kick ran: " + TryKick(p));
        IzyBridgeHooks.DescribeKick = Describe;
    }

    private static void OnGameStartDone(ref ModEvents.SGameStartDoneData _data)
    {
        try
        {
            Apply();
        }
        catch (Exception e)
        {
            Log.Error("[IzayoUtils] Moving the kick to its own key failed: " + e);
        }
    }
}
