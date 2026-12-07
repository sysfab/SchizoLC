using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed class BloodEffect : EffectModule, IEffect<StartOfRound> {
    private const int MaximumDecals = 200;

    private static BloodEffect? _active;
    private readonly List<GameObject> _decals = new();
    private StartOfRound? _round;
    private int _nextDecal;

    public override void Register(EffectRegistry registry) {
        registry.Register<StartOfRound>("Blood", EffectTrigger.FacilityWalkingHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Low, 1f,
            TryPrepare, this, persistAfterDeath: true);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(FootstepPatch)).Patch();
    }

    private static bool TryPrepare(EffectContext context, out StartOfRound round) {
        round = StartOfRound.Instance;
        return round != null && round.playerBloodPrefab != null &&
            (context.IsForced || context.Location == EffectLocation.Facility);
    }

    public void Activate(StartOfRound round) {
        _round = round;
        _active = this;
    }

    public override void LateUpdate() {
        if (_active == this && (_round == null || _round.shipIsLeaving || !_round.shipHasLanded))
            Deactivate();
    }

    private void LeaveBlood(PlayerControllerB player) {
        var round = _round;
        if (round == null || round.shipIsLeaving || !round.shipHasLanded ||
            !player.isPlayerControlled || player.isPlayerDead ||
            SoloEffect.HidesPlayerLocally(player) || WhereEffect.HidesPlayer(player))
            return;

        if (!Physics.Raycast(player.transform.position + Vector3.up * 0.5f, Vector3.down, out var floor,
            1.5f, round.walkableSurfacesMask, QueryTriggerInteraction.Ignore))
            return;

        var parent = player.isInElevator ? round.elevatorTransform : round.bloodObjectsContainer;
        var decal = _decals.Count < MaximumDecals ? null : _decals[_nextDecal];
        if (decal == null) {
            decal = Object.Instantiate(round.playerBloodPrefab, parent);
            if (_decals.Count < MaximumDecals) { _decals.Add(decal); }
            else { _decals[_nextDecal] = decal; }
        } else {
            decal.transform.SetParent(parent, false);
        }
        _nextDecal = (_nextDecal + 1) % MaximumDecals;

        var rotation = Quaternion.FromToRotation(Vector3.down, -floor.normal) *
            Quaternion.Euler(90f, 0f, Random.Range(-180f, 180f));
        decal.transform.SetPositionAndRotation(floor.point + floor.normal * 0.45f, rotation);
        float size = Random.Range(0.23f, 0.62f);
        decal.transform.localScale = new Vector3(size, size, 0.55f);
        decal.SetActive(true);
    }

    public void Deactivate() {
        if (_active == this) _active = null;
        foreach (var decal in _decals) {
            if (decal == null) continue;

            decal.SetActive(false);
            Object.Destroy(decal);
        }
        _decals.Clear();
        _nextDecal = 0;
        _round = null;
    }

    [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.PlayFootstepSound))]
    private static class FootstepPatch {
        private static void Postfix(PlayerControllerB __instance) { _active?.LeaveBlood(__instance); }
    }
}
