using GameNetcodeStuff;
using HarmonyLib;

namespace SchizoLC;

[HarmonyPatch(typeof(PlayerControllerB), "Jump_performed")]
internal static class Input {
    private static bool Prefix(PlayerControllerB __instance) {
        return !HeightEffect.BlocksJump(__instance) && !AlmostHereEffect.BlocksJump(__instance);
    }
}
