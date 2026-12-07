using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal static class HudScanner {
    private delegate void ScanNodeAttempt(HUDManager hud, ScanNodeProperties node, int index,
        PlayerControllerB player);

    private static readonly AccessTools.FieldRef<HUDManager, List<ScanNodeProperties>> NodesOnScreen =
        AccessTools.FieldRefAccess<HUDManager, List<ScanNodeProperties>>("nodesOnScreen");
    private static readonly AccessTools.FieldRef<HUDManager, Dictionary<RectTransform, ScanNodeProperties>> ScanNodes =
        AccessTools.FieldRefAccess<HUDManager, Dictionary<RectTransform, ScanNodeProperties>>("scanNodes");
    private static readonly ScanNodeAttempt AttemptScanNode = AccessTools.MethodDelegate<ScanNodeAttempt>(
        AccessTools.Method(typeof(HUDManager), "AttemptScanNode"));

    internal static void RemoveNode(HUDManager hud, ScanNodeProperties node) { NodesOnScreen(hud).Remove(node); }

    internal static bool IsOnScreen(HUDManager hud, ScanNodeProperties node) { return NodesOnScreen(hud).Contains(node); }

    internal static void TryScanNode(HUDManager hud, ScanNodeProperties node, PlayerControllerB player) {
        AttemptScanNode(hud, node, 0, player);
    }

    internal static IReadOnlyDictionary<RectTransform, ScanNodeProperties> GetScanMarkers(HUDManager hud) {
        return ScanNodes(hud);
    }
}
