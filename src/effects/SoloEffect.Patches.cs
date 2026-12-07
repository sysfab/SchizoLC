using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed partial class SoloEffect {
    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(RadarUpdatePatch)).Patch();
        harmony.CreateClassProcessor(typeof(RadarNextPatch)).Patch();
        harmony.CreateClassProcessor(typeof(RadarSwitchPatch)).Patch();
        harmony.CreateClassProcessor(typeof(RadarNamePatch)).Patch();
        harmony.CreateClassProcessor(typeof(RadioAudioPatch)).Patch();
        harmony.CreateClassProcessor(typeof(RadioTransmissionPatch)).Patch();
    }

    private bool HidesRadarTarget(ManualCameraRenderer radar, int index) {
        if (_round == null || _player == null || radar == null || radar != _round.mapScreen ||
            index < 0 || index >= radar.radarTargets.Count)
            return false;

        var target = radar.radarTargets[index];
        return target != null && !target.isNonPlayer && target.transform != _player.transform;
    }

    private int LocalRadarIndex(ManualCameraRenderer radar) {
        return radar.radarTargets.FindIndex(target => target != null && target.transform == _player!.transform);
    }

    [HarmonyPatch(typeof(ManualCameraRenderer), "Update")]
    private static class RadarUpdatePatch {
        private static void Prefix(ManualCameraRenderer __instance) {
            var solo = _active;
            if (solo == null || !solo.HidesRadarTarget(__instance, __instance.targetTransformIndex)) return;

            int localIndex = solo.LocalRadarIndex(__instance);
            if (localIndex < 0) return;

            var previous = __instance.targetedPlayer;
            if (previous != null) {
                if (previous.nightVisionRadar != null) { previous.nightVisionRadar.enabled = false; }
                if (previous.deadBody != null && previous.deadBody.nightVisionRadar != null) {
                    previous.deadBody.nightVisionRadar.enabled = false;
                }
            }

            __instance.targetTransformIndex = localIndex;
            __instance.targetedPlayer = solo._player;
            __instance.UpdateRadarTargetName();
        }
    }

    [HarmonyPatch(typeof(ManualCameraRenderer), "GetRadarTargetIndexPlusOne")]
    private static class RadarNextPatch {
        private static void Postfix(ManualCameraRenderer __instance, ref int __result) {
            var solo = _active;
            if (solo == null) return;

            int count = __instance.radarTargets.Count;
            for (int i = 0; i < count && solo.HidesRadarTarget(__instance, __result); i++)
                __result = (__result + 1) % count;
        }
    }

    [HarmonyPatch(typeof(ManualCameraRenderer), "updateMapTarget")]
    private static class RadarSwitchPatch {
        private static void Prefix(ManualCameraRenderer __instance, ref int setRadarTargetIndex, ref bool calledFromRPC) {
            var solo = _active;
            if (solo?._round == null || __instance != solo._round.mapScreen) return;

            if (solo.HidesRadarTarget(__instance, setRadarTargetIndex)) {
                int localIndex = solo.LocalRadarIndex(__instance);
                if (localIndex >= 0) { setRadarTargetIndex = localIndex; }
            }

            // Keep the filtered selection local and preserve the shared radar indices.
            calledFromRPC = true;
        }
    }

    [HarmonyPatch(typeof(Terminal), "CheckForPlayerNameCommand")]
    private static class RadarNamePatch {
        private static void Postfix(ref int __result) {
            var solo = _active;
            if (solo?._round != null && solo.HidesRadarTarget(solo._round.mapScreen, __result)) __result = -1;
        }
    }

    [HarmonyPatch(typeof(WalkieTalkie), nameof(WalkieTalkie.TransmitOneShotAudio))]
    private static class RadioAudioPatch {
        private static bool Prefix(AudioSource audioSource) { return _active?._audio.Contains(audioSource) != true; }
    }

    [HarmonyPatch]
    private static class RadioTransmissionPatch {
        private static IEnumerable<MethodBase> TargetMethods() {
            yield return AccessTools.Method(typeof(WalkieTalkie), "SendWalkieTalkieStartTransmissionSFX");
            yield return AccessTools.Method(typeof(WalkieTalkie), "SendWalkieTalkieEndTransmissionSFX");
            yield return AccessTools.Method(typeof(WalkieTalkie), "BroadcastSFXFromWalkieTalkie");
        }

        private static bool Prefix(object[] __args) {
            var solo = _active;
            if (solo?._round == null) return true;

            int playerIndex = (int)__args[__args.Length - 1];
            var players = solo._round.allPlayerScripts;
            return playerIndex < 0 || playerIndex >= players.Length || !solo.HidesPlayer(players[playerIndex]);
        }
    }
}
