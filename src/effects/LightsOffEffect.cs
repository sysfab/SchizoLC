using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed class LightsOffEffect : EffectModule, IEffect<EffectContext> {
    private static readonly int On = Animator.StringToHash("on");
    private static LightsOffEffect? _active;

    private readonly Dictionary<Animator, bool> _originalStates = new();
    private StartOfRound? _round;
    private RoundManager? _facility;
    private bool? _requestedPower;

    public override void Register(EffectRegistry registry) {
        registry.Register("LightsOff", EffectTrigger.FacilityMinuteElapsed,
            EffectRegistry.EffectImpact.Medium, 0.5f, this,
            context => context.Location == EffectLocation.Facility, CanPrepare);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(FacilityPowerPatch)).Patch();
    }

    private static bool CanPrepare(EffectContext context) {
        var facility = RoundManager.Instance;
        return facility != null &&
            facility.allPoweredLightsAnimators is { Count: > 0 };
    }

    public void Activate(EffectContext context) {
        _round = StartOfRound.Instance;
        _facility = RoundManager.Instance;
        _active = this;
        LateUpdate();
    }

    public override void LateUpdate() {
        if (_active != this) return;

        if (_round == null || _round != StartOfRound.Instance || !_round.shipHasLanded ||
            _facility == null || _facility != RoundManager.Instance) {
            Deactivate();
            return;
        }

        var lights = _facility.allPoweredLightsAnimators;
        if (lights == null) return;

        foreach (var light in lights) {
            if (light == null) continue;

            bool isOn = light.GetBool(On);
            _originalStates.TryAdd(light, isOn);
            if (isOn) { light.SetBool(On, false); }
        }
    }

    public void Deactivate() {
        if (_active != this) return;

        _active = null;
        foreach (var (light, wasOn) in _originalStates) {
            if (light != null) { light.SetBool(On, _requestedPower ?? wasOn); }
        }

        _originalStates.Clear();
        _requestedPower = null;
        _round = null;
        _facility = null;
    }

    // Let the normal power switch run and remember its latest state for cleanup.
    [HarmonyPatch(typeof(RoundManager), nameof(RoundManager.TurnOnAllLights))]
    private static class FacilityPowerPatch {
        private static void Postfix(RoundManager __instance, bool on) {
            var effect = _active;
            if (effect != null && effect._facility == __instance) { effect._requestedPower = on; }
        }
    }
}
