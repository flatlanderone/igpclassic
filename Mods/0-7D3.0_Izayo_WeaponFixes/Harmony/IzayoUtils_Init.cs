using System;
using System.Reflection;
using HLib = HarmonyLib;          // avoid clash with namespace Harmony

namespace Harmony
{
    public class IzayoUtilsInit : IModApi
    {
        public void InitMod(Mod _modInstance)
        {
            // --- Harmony setup ---
            var asm = Assembly.GetExecutingAssembly();
            var harmonyId = GetType().FullName;
            var harmony = new HLib.Harmony(harmonyId);

            try
            {
                // Categorized patches (the test bridge diagnostics) are left out here.
                harmony.PatchAllUncategorized(asm);
            }
            catch (Exception ex)
            {
                Log.Error($"[IzayoUtils] PatchAll failed: {ex}");
            }

            KickOnKey.Init();

            // Test bridge: only when the game is started with -izybridge. Otherwise nothing of it runs.
            if (IzyBridge.RequestedOnCommandLine())
            {
                try
                {
                    harmony.PatchCategory(asm, IzyBridge.HarmonyCategory);
                    IzyBridge.Start();
                }
                catch (Exception ex)
                {
                    Log.Error($"[IzayoUtils] Test bridge failed to start: {ex}");
                }
            }
        }
    }
}
