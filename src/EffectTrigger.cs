using System;
using GameNetcodeStuff;
using HarmonyLib;

namespace SchizoLC;

public sealed class EffectTrigger {
    public static EffectTrigger EnteredFacility { get; } = new();
    public static EffectTrigger FacilityMinuteElapsed { get; } = new();
    public static EffectTrigger FacilityHalfMinuteElapsed { get; } = new();
    public static EffectTrigger FacilityWalkingHalfMinuteElapsed { get; } = new();
    public static EffectTrigger OutdoorsWalkingHalfMinuteElapsed { get; } = new();
    public static EffectTrigger OutdoorsMinuteElapsed { get; } = new();
    public static EffectTrigger BecameAlone { get; } = new();
    public static EffectTrigger FacilityAloneIntervalElapsed { get; } = new();
    public static EffectTrigger MoonHalfMinuteElapsed { get; } = new();
    public static EffectTrigger StartedLanding { get; } = new();
    public static EffectTrigger Jumped { get; } = new();
    public static EffectTrigger PickedUpItem { get; } = new();

    public event Action<EffectTrigger, EffectContext>? Fired;

    public void Fire(EffectContext context) { Fired?.Invoke(this, context); }

    internal static void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(EntrancePatch)).Patch();
        harmony.CreateClassProcessor(typeof(ItemPickupPatch)).Patch();
    }

    [HarmonyPatch(typeof(PlayerControllerB), "SwitchToItemSlot")]
    private static class ItemPickupPatch {
        private static void Postfix(PlayerControllerB __instance, GrabbableObject fillSlotWithItem) {
            if (fillSlotWithItem != null && __instance.currentlyHeldObjectServer == fillSlotWithItem &&
                GameNetworkManager.Instance?.localPlayerController == __instance)
                PickedUpItem.Fire(new EffectContext(__instance));
        }
    }

    [HarmonyPatch(typeof(EntranceTeleport), nameof(EntranceTeleport.TeleportPlayer))]
    private static class EntrancePatch {
        [HarmonyPrefix]
        private static void BeforeTeleport(EntranceTeleport __instance, out PlayerControllerB? __state) {
            var network = GameNetworkManager.Instance;
            var player = network != null ? network.localPlayerController : null;
            __state = __instance.isEntranceToBuilding && player != null && !player.isInsideFactory
                ? player
                : null;
        }

        [HarmonyPostfix]
        private static void AfterTeleport(PlayerControllerB? __state) {
            if (__state != null && __state.isInsideFactory) { EnteredFacility.Fire(new EffectContext(__state)); }
        }
    }
}
