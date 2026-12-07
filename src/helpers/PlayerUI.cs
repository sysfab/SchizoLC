using GameNetcodeStuff;
using HarmonyLib;

namespace SchizoLC;

[HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.ShowNameBillboard))]
internal static class PlayerUI {
    private static bool Prefix(PlayerControllerB __instance) {
        return !SoloEffect.HidesPlayerLocally(__instance) && !WhereEffect.HidesPlayer(__instance);
    }
}
