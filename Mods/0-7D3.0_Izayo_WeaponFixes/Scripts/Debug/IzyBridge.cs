using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Platform;
using UnityEngine;

// Test bridge: lets an outside tool drive the game for testing without touching the desktop.
//
// DORMANT unless the game is started with the "-izybridge" command line argument. Without it nothing is created,
// no file is watched and the diagnostic patches (category "IzyBridge") are not applied.
//
// When active, write commands (one per line) to %TEMP%\izybridge\cmd.txt. The bridge picks the file up, deletes it,
// runs the commands in order on the main thread and appends the results to %TEMP%\izybridge\out.txt. Each batch ends
// with a "#done <batch id>" line. Commands: see Run() below.
public class IzyBridge : MonoBehaviour
{
    public const string Arg = "-izybridge";
    public const string HarmonyCategory = "IzyBridge";

    public static bool Enabled { get; private set; }

    private static readonly string Dir = Path.Combine(Path.GetTempPath(), "izybridge");
    private static readonly string CmdFile = Path.Combine(Dir, "cmd.txt");
    private static readonly string OutFile = Path.Combine(Dir, "out.txt");

    private readonly Queue<string> queue = new Queue<string>();
    private bool running;
    private float nextPoll;
    private int batch;

    public static bool RequestedOnCommandLine()
    {
        return Environment.GetCommandLineArgs().Any(a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase));
    }

    public static void Start()
    {
        if (Enabled) return;
        Enabled = true;
        Directory.CreateDirectory(Dir);
        var go = new GameObject("IzyBridge");
        DontDestroyOnLoad(go);
        go.AddComponent<IzyBridge>();
        Application.runInBackground = true;
        Out("#bridge started " + DateTime.Now.ToString("s"));
        Log.Out("[IzyBridge] active, watching " + CmdFile);
    }

    private static void Out(string line)
    {
        try { File.AppendAllText(OutFile, line + Environment.NewLine); } catch { }
        Log.Out("[IzyBridge] " + line);
    }

    private void Update()
    {
        if (Time.unscaledTime < nextPoll) return;
        nextPoll = Time.unscaledTime + 0.25f;

        if (!running && queue.Count > 0)
        {
            StartCoroutine(RunQueue());
            return;
        }

        if (running || !File.Exists(CmdFile)) return;
        string[] lines;
        try
        {
            lines = File.ReadAllLines(CmdFile);
            File.Delete(CmdFile);
        }
        catch { return; }

        foreach (string l in lines)
        {
            string t = l.Trim();
            if (t.Length > 0 && !t.StartsWith("//")) queue.Enqueue(t);
        }
        queue.Enqueue("#end");
    }

    private IEnumerator RunQueue()
    {
        running = true;
        batch++;
        while (queue.Count > 0)
        {
            string line = queue.Dequeue();
            if (line == "#end")
            {
                Out("#done " + batch);
                continue;
            }
            Out("> " + line);
            IEnumerator step = null;
            try { step = Run(line); }
            catch (Exception e) { Out("! " + e.Message); }
            if (step == null) continue;

            while (true)
            {
                object current;
                try
                {
                    if (!step.MoveNext()) break;
                    current = step.Current;
                }
                catch (Exception e)
                {
                    Out("! " + e);
                    break;
                }
                yield return current;
            }
        }
        running = false;
    }

    private static EntityPlayerLocal Player => GameManager.Instance?.World?.GetPrimaryPlayer();

    private static IEnumerator Run(string line)
    {
        string[] p = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        string cmd = p[0].ToLowerInvariant();
        string rest = line.Length > p[0].Length ? line.Substring(p[0].Length).Trim() : "";

        switch (cmd)
        {
            case "wait":
                return WaitSeconds(float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture));
            case "frames":
                return WaitFrames(int.Parse(p[1]));
            case "newgame":
                return NewGame(p[1], p[2]);
            case "spawn":
                return Spawn();
            case "console":
                foreach (string o in SingletonMonoBehaviour<SdtdConsole>.Instance.ExecuteSync(rest, null))
                    Out("  " + o);
                return null;
            case "give":
                Give(int.Parse(p[1]), p[2], p.Length > 3 ? int.Parse(p[3]) : 6, p.Length > 4 ? p[4] : null);
                return null;
            case "bag":
                Bag(p[1], int.Parse(p[2]));
                return null;
            case "select":
                return Select(int.Parse(p[1]));
            case "ftap":
                FTap();
                return WaitFrames(3);
            case "radialpick":
                return RadialPick(int.Parse(p[1]));
            case "reload":
                Reload();
                return WaitFrames(3);
            case "fire":
                return Fire(p.Length > 1 ? int.Parse(p[1]) : 1);
            case "crouch":
                Player.CrouchingLocked = p[1] == "1";
                if (Player.CrouchingLocked) Player.Buffs.AddBuff("buffCrouching");
                return WaitFrames(5);
            case "kick":
                IzyBridgeHooks.InvokeKick?.Invoke(Player);
                return WaitFrames(3);
            case "state":
                State();
                return null;
            case "tf":
                Transforms(p.Skip(1).ToArray());
                return null;
            case "eval":
                Eval(rest);
                return null;
            case "shot":
                return Screenshot(p[1]);
            case "fpv":
                Player?.SetFirstPersonView(p[1] == "1", false);
                return WaitFrames(10);
            case "look":
                Look(float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture));
                return null;
            case "quit":
                Application.Quit();
                return null;
            default:
                Out("! unknown command " + cmd);
                return null;
        }
    }

    private static IEnumerator WaitSeconds(float s)
    {
        float end = Time.unscaledTime + s;
        while (Time.unscaledTime < end) yield return null;
    }

    private static IEnumerator WaitFrames(int n)
    {
        for (int i = 0; i < n; i++) yield return null;
    }

    private static bool gameStartDone;

    private static IEnumerator NewGame(string world, string name)
    {
        if (GameManager.Instance.World != null)
        {
            Out("  world already loaded");
            yield break;
        }

        // Starting while the game is still loading breaks its XUi setup: wait for the main menu.
        float menuTimeout = Time.unscaledTime + 300f;
        while (Time.unscaledTime < menuTimeout)
        {
            var ui = LocalPlayerUI.primaryUI;
            if (ui != null && !string.IsNullOrEmpty(XUiC_MainMenu.ID) && ui.windowManager.IsWindowOpen(XUiC_MainMenu.ID))
                break;
            yield return null;
        }
        yield return WaitSeconds(3f);
        Out("  main menu is up");

        var loc = PathAbstractions.WorldsSearchPaths.GetLocation(world);
        Out($"  world location: {loc.FullPath} ({loc.Type})");
        GamePrefs.Set(EnumGamePrefs.GameWorld, world);
        GamePrefs.Set(EnumGamePrefs.GameName, name);
        GamePrefs.Set(EnumGamePrefs.GameWorldLocationType, (int)loc.Type);
        GamePrefs.Set(EnumGamePrefs.GameSaveStorageType, (int)PlatformManager.MultiPlatform.UserDataRoaming.DefaultSaveStorage);
        LocalPlayerUI.primaryUI.windowManager.Close(XUiC_MainMenu.ID);

        gameStartDone = false;
        ModEvents.GameStartDone.RegisterHandler(OnGameStartDone);
        var err = SingletonMonoBehaviour<ConnectionManager>.Instance.StartServers(GamePrefs.GetString(EnumGamePrefs.ServerPassword), true);
        if (err != 0)
        {
            Out("! StartServers failed: " + err);
            ModEvents.GameStartDone.UnregisterHandler(OnGameStartDone);
            yield break;
        }
        float timeout = Time.unscaledTime + 600f;
        while (!gameStartDone && Time.unscaledTime < timeout) yield return null;
        ModEvents.GameStartDone.UnregisterHandler(OnGameStartDone);
        Out(gameStartDone ? "  game started" : "! timed out waiting for game start");
    }

    private static void OnGameStartDone(ref ModEvents.SGameStartDoneData _data)
    {
        gameStartDone = true;
    }

    private static IEnumerator Spawn()
    {
        float timeout = Time.unscaledTime + 600f;
        bool pressed = false;
        while (Time.unscaledTime < timeout)
        {
            var player = Player;
            var ui = LocalPlayerUI.GetUIForPrimaryPlayer();
            if (!pressed && ui != null && XUiC_SpawnSelectionWindow.IsOpenInUI(ui))
            {
                var w = XUiC_SpawnSelectionWindow.GetWindow(ui);
                if (w != null && (w.bChooseSpawnPosition || w.bEnteringGame))
                {
                    w.SpawnButtonPressed(SpawnMethod.Invalid);
                    pressed = true;
                    Out("  pressed spawn");
                }
            }
            if (player != null && player.Spawned && !(ui != null && XUiC_SpawnSelectionWindow.IsOpenInUI(ui)))
            {
                Out("  spawned at " + player.position);
                yield break;
            }
            yield return null;
        }
        Out("! timed out waiting for spawn");
    }

    private static void Give(int slot, string itemName, int quality, string mods)
    {
        var player = Player;
        ItemValue iv = ItemClass.GetItem(itemName, true);
        if (iv == null || iv.IsEmpty()) { Out("! unknown item " + itemName); return; }
        iv = new ItemValue(iv.type, quality, quality, false);
        if (!string.IsNullOrEmpty(mods))
        {
            foreach (string m in mods.Split(','))
            {
                ItemValue mv = ItemClass.GetItem(m, true);
                if (mv == null || mv.IsEmpty()) { Out("! unknown mod " + m); continue; }
                bool placed = false;
                for (int i = 0; i < iv.modifications.Length; i++)
                {
                    if (iv.modifications[i] == null || iv.modifications[i].IsEmpty())
                    {
                        iv.modifications[i] = new ItemValue(mv.type);
                        placed = true;
                        break;
                    }
                }
                if (!placed) Out("! no free mod slot for " + m);
            }
        }
        if (iv.ItemClass.Actions[0] is ItemActionRanged ranged)
            iv.Meta = (int)EffectManager.GetValue(PassiveEffects.MagazineSize, iv, ranged.BulletsPerMagazine, player);
        player.inventory.SetItem(slot, iv, 1);
        Out($"  slot {slot} = {iv.ItemClass.Name} q{iv.Quality} meta={iv.Meta} mods=[{string.Join(",", iv.modifications.Where(m => m != null && !m.IsEmpty()).Select(m => m.ItemClass.Name))}]");
    }

    private static void Bag(string itemName, int count)
    {
        ItemValue iv = ItemClass.GetItem(itemName, true);
        if (iv == null || iv.IsEmpty()) { Out("! unknown item " + itemName); return; }
        bool ok = Player.bag.AddItem(new ItemStack(new ItemValue(iv.type), count));
        Out($"  bag += {count} {itemName}: {ok}");
    }

    private static IEnumerator Select(int slot)
    {
        var player = Player;
        player.MoveController.swapItem(slot);
        float timeout = Time.unscaledTime + 10f;
        while (Time.unscaledTime < timeout && (player.inventory.holdingItemIdx != slot || player.inventory.IsHandSwitching()))
            yield return null;
        for (int i = 0; i < 5; i++) yield return null;
        Out($"  holding slot {player.inventory.holdingItemIdx}: {player.inventory.holdingItem?.Name}");
    }

    // Same calls PlayerMoveController makes when the "activate item" (F) key goes down. The key is not actually held,
    // so on its next update the radial sees it released before the display delay, which is a quick tap.
    private static void FTap()
    {
        var player = Player;
        var ui = player.PlayerUI;
        player.MoveController.timeActivatePressed = Time.time;
        ui.xui.RadialWindow.Open();
        ui.xui.RadialWindow.SetActivatableItemData(player);
    }

    // Holds F long enough for the radial to open, then picks the given entry.
    private static IEnumerator RadialPick(int index)
    {
        var player = Player;
        var radial = player.PlayerUI.xui.RadialWindow;
        IzyBridgeHooks.HoldRadialButton = true;
        radial.Open();
        radial.SetActivatableItemData(player);
        yield return WaitSeconds(0.5f);
        radial.selectedIndex = index;
        radial.CallContextAction();
        IzyBridgeHooks.HoldRadialButton = false;
        yield return null;
    }

    // Same calls PlayerMoveController makes when the reload (R) key goes down; released at once = quick tap.
    private static void Reload()
    {
        var player = Player;
        var inv = player.inventory;
        ItemAction primary = inv.GetHoldingPrimary();
        if (primary == null) { Out("! nothing to reload"); return; }
        if (primary.HasRadial())
        {
            player.MoveController.timeActivatePressed = Time.time;
            player.PlayerUI.xui.RadialWindow.Open();
            primary.SetupRadial(player.PlayerUI.xui.RadialWindow, player);
        }
        else
        {
            Out("  primary has no radial");
        }
    }

    private static IEnumerator Fire(int shots)
    {
        var player = Player;
        for (int i = 0; i < shots; i++)
        {
            player.inventory.Execute(0, false, player.playerInput);
            yield return null;
            yield return null;
            player.inventory.Execute(0, true, player.playerInput);
            yield return WaitSeconds(0.4f);
        }
    }

    private static void Look(float pitch, float yaw)
    {
        var player = Player;
        player.SetRotation(new Vector3(pitch, yaw, 0f));
    }

    private static IEnumerator Screenshot(string name)
    {
        string path = Path.Combine(Dir, name + ".png");
        try { File.Delete(path); } catch { }
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(path);
        for (int i = 0; i < 10; i++) yield return null;
        Out("  screenshot " + path);
    }

    private static string Desc(ItemValue iv) => iv == null || iv.IsEmpty() ? "-" : $"{iv.ItemClass?.Name}[act={iv.Activated}]";

    private static void State()
    {
        var player = Player;
        if (player == null) { Out("  no player"); return; }
        var inv = player.inventory;
        var iv = inv.holdingItemItemValue;
        var sb = new StringBuilder();
        sb.Append($"  held slot={inv.holdingItemIdx} item={Desc(iv)} meta={iv?.Meta}");
        if (iv != null && iv.modifications != null)
            sb.Append(" mods=[" + string.Join(",", iv.modifications.Where(m => m != null && !m.IsEmpty()).Select(Desc)) + "]");
        Out(sb.ToString());

        var data = inv.holdingItemData;
        Out($"  needsRebuild={data?.NeedsRebuild} equipCount={IzyBridgeHooks.EquipCount} unequipCount={IzyBridgeHooks.UnequipCount} model={(data?.model != null ? data.model.name + "#" + data.model.GetInstanceID() : "null")}");
        if (data?.actionData != null && data.actionData.Count > 0 && data.actionData[0] is ItemActionRanged.ItemActionDataRanged r)
            Out($"  reload: isReloading={r.isReloading} weaponReloading={r.isWeaponReloading} requested={r.isReloadRequested} cancelled={r.isReloadCancelled} weaponCancelled={r.isWeaponReloadCancelled}");
        Out($"  crouching={player.IsCrouching} fpv={player.bFirstPersonView} stamina={player.Stats.Stamina.Value:F0}");
        Out("  buffs: " + string.Join(",", player.Buffs.ActiveBuffs.Select(b => b.BuffName)));
        var pool = new List<ItemValue>();
        player.CollectActivatableItems(pool);
        Out("  activatables: " + string.Join(",", pool.Select(Desc)));
    }

    private static void Transforms(string[] names)
    {
        var player = Player;
        Transform held = player.inventory.GetHoldingItemTransform();
        foreach (string n in names)
        {
            var sb = new StringBuilder("  " + n + ": ");
            int found = 0;
            foreach (Transform root in new[] { held, player.RootTransform })
            {
                if (root == null) continue;
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (t.name != n) continue;
                    found++;
                    sb.Append($"[{TPath(t)} self={t.gameObject.activeSelf} inHier={t.gameObject.activeInHierarchy}] ");
                }
                if (found > 0) break;
            }
            if (found == 0) sb.Append("not found");
            Out(sb.ToString());
        }
    }

    private static string TPath(Transform t)
    {
        var parts = new List<string>();
        for (int i = 0; t != null && i < 6; i++, t = t.parent) parts.Add(t.name);
        parts.Reverse();
        return string.Join("/", parts);
    }

    // Small fixed set of probes that are handy while testing.
    private static void Eval(string what)
    {
        var player = Player;
        switch (what)
        {
            case "editmode":
                Out("  editMode=" + GameManager.Instance.IsEditMode());
                break;
            case "ammo":
                var r = player.inventory.GetHoldingGun();
                if (r != null)
                {
                    var iv = player.inventory.holdingItemItemValue;
                    var ammo = ItemClass.GetItem(r.MagazineItemNames[iv.SelectedAmmoTypeIndex]);
                    Out($"  meta={iv.Meta} ammoInBag={player.bag.GetItemCount(ammo)} ammoInToolbelt={player.inventory.GetItemCount(ammo)} ammo={ammo.ItemClass.Name}");
                }
                break;
            case "kickactions":
                foreach (string s in IzyBridgeHooks.DescribeKick?.Invoke(player) ?? new List<string> { "(no kick hook)" })
                    Out("  " + s);
                break;
            default:
                Out("! unknown eval " + what);
                break;
        }
    }
}

// Hooks the bridge uses, set by the real code so the bridge drives the same paths as the keys.
public static class IzyBridgeHooks
{
    public static bool HoldRadialButton;
    public static int EquipCount;
    public static int UnequipCount;
    public static Action<EntityPlayerLocal> InvokeKick;
    public static Func<EntityPlayerLocal, List<string>> DescribeKick;
}
