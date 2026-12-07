using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;

namespace SchizoLC;

internal static class Inventory {
    private static readonly AccessTools.FieldRef<PlayerControllerB, bool> ThrowingObject =
        AccessTools.FieldRefAccess<PlayerControllerB, bool>("throwingObject");
    private static readonly AccessTools.FieldRef<PlayerControllerB, bool> WaitingToDropItem =
        AccessTools.FieldRefAccess<PlayerControllerB, bool>("waitingToDropItem");

    internal static bool IsThrowingOrWaitingToDrop(PlayerControllerB player) {
        return ThrowingObject(player) || WaitingToDropItem(player);
    }

    internal static IEnumerable<MethodBase> GetChangeMethods() {
        var playerType = typeof(PlayerControllerB);
        yield return AccessTools.Method(playerType, "SwitchToItemSlot");
        yield return AccessTools.Method(playerType, nameof(PlayerControllerB.DropAllHeldItems));
        yield return AccessTools.Method(playerType, nameof(PlayerControllerB.DiscardHeldObject));
        yield return AccessTools.Method(playerType, nameof(PlayerControllerB.DespawnHeldObject));
        yield return AccessTools.Method(playerType, nameof(PlayerControllerB.DestroyItemInSlotAndSync));
        yield return AccessTools.Method(playerType, nameof(PlayerControllerB.DestroyItemInSlot));
        yield return AccessTools.Method(playerType, nameof(PlayerControllerB.SetObjectAsNoLongerHeld));
        yield return AccessTools.Method(playerType, nameof(PlayerControllerB.PlaceGrabbableObject));
    }
}
