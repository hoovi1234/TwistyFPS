using System;
using HarmonyLib;

namespace TwistyFPS.Patches;

/// <summary>
/// Applies every <c>[HarmonyPatch]</c> class in this assembly, each on its own, so a renamed game or URP method only
/// disables that one patch. The only patch is <see cref="Upscaler.Jitter"/>, which does nothing until the upscaler runs.
/// </summary>
public static class HarmonyPatches
{
    private static Harmony? s_harmony;

    public static void Patch()
    {
        if (s_harmony != null)
            return;

        s_harmony = new Harmony(Constants.Guid);
        foreach (var type in AccessTools.GetTypesFromAssembly(typeof(HarmonyPatches).Assembly))
        {
            try
            {
                s_harmony.CreateClassProcessor(type).Patch();
            }
            catch (Exception ex)
            {
                Log.Warn($"Harmony patch class {type.FullName} failed and was skipped: {ex.GetBaseException().Message}");
            }
        }
    }

    public static void Unpatch()
    {
        s_harmony?.UnpatchSelf();
        s_harmony = null;
    }
}
