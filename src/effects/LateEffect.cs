using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed class LateEffect : EffectModule, IEffect<EffectContext> {
    // The vanilla HUD clock starts at 06:00.
    private const float EveningHours = 12f;
    private const float LateHours = 17f;
    private const float MidnightHours = 18f;
    private static readonly int SunTime = Animator.StringToHash("timeOfDay");
    private static LateEffect? _active;

    private TimeOfDay? _time;
    private float _displayedHours;

    public override void Register(EffectRegistry registry) {
        registry.Register("Late", EffectTrigger.FacilityHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Medium, 1f, this, CanActivate, CanPrepare);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(TimePresentationPatch)).Patch();
    }

    private static bool CanActivate(EffectContext context) {
        var round = StartOfRound.Instance;
        var time = TimeOfDay.Instance;
        return round != null && !round.shipIsLeaving && time != null && time.currentDayTimeStarted &&
            context.Location == EffectLocation.Facility &&
            context.MoonTime is float moonTime && moonTime * time.numberOfHours >= EveningHours;
    }

    private static bool CanPrepare(EffectContext context) {
        var time = TimeOfDay.Instance;
        return time != null && time.lengthOfHours > 0f &&
            time.currentLevel != null && time.sunAnimator != null &&
            time.shipLeavingSoonDialogue is { Length: > 0 } &&
            HUDManager.Instance != null;
    }

    public void Activate(EffectContext context) {
        _time = TimeOfDay.Instance;
        _displayedHours = LateHours;
        _active = this;
        HUDManager.Instance.ReadDialogue(_time.shipLeavingSoonDialogue);
        ApplyPresentation(_time, HUDManager.Instance);
    }

    private void ApplyPresentation(TimeOfDay time, HUDManager hud) {
        time.sunAnimator.SetFloat(SunTime, Mathf.Min(_displayedHours / MidnightHours, 0.99f));
        hud.SetClock(_displayedHours / MidnightHours, MidnightHours);
        hud.SetClockIcon(DayMode.Midnight);
    }

    public void Deactivate() {
        if (_active != this) return;

        _active = null;
        var time = _time;
        _time = null;
        if (time == null || time != TimeOfDay.Instance) return;

        if (time.sunAnimator != null)
            time.sunAnimator.SetFloat(SunTime, Mathf.Clamp(time.normalizedTimeOfDay, 0f, 0.99f));
        if (HUDManager.Instance != null) { time.RefreshClockUI(); }
    }

    // Apply visual overrides after vanilla updates, before the sun animator evaluates.
    [HarmonyPatch(typeof(TimeOfDay), "Update")]
    private static class TimePresentationPatch {
        private static void Postfix(TimeOfDay __instance) {
            var effect = _active;
            if (effect == null || effect._time != __instance) return;

            var round = StartOfRound.Instance;
            var hud = HUDManager.Instance;
            if (round == null || !round.shipHasLanded || __instance.currentLevel == null ||
                __instance.sunAnimator == null || hud == null) {
                effect.Deactivate();
                return;
            }

            effect._displayedHours += Time.deltaTime * __instance.globalTimeSpeedMultiplier *
                __instance.currentLevel.DaySpeedMultiplier / __instance.lengthOfHours;
            if (effect._displayedHours >= MidnightHours) {
                effect.Deactivate();
                return;
            }

            effect.ApplyPresentation(__instance, hud);
        }
    }
}
