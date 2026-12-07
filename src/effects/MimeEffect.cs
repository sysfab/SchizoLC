using System.Reflection;
using Dissonance;
using HarmonyLib;

namespace SchizoLC;

internal sealed class MimeEffect : EffectModule, IEffect<EffectContext> {
    private static MimeEffect? _active;
    private StartOfRound? _round;

    public override void Register(EffectRegistry registry) {
        registry.Register("Mime", EffectTrigger.StartedLanding,
            EffectRegistry.EffectImpact.High, 2f, this);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(VoiceCapturePatch)).Patch();
    }

    public void Activate(EffectContext context) {
        _round = StartOfRound.Instance;
        _active = this;
    }

    public void Deactivate() {
        if (_active == this) { _active = null; }
        _round = null;
    }

    [HarmonyPatch]
    private static class VoiceCapturePatch {
        private static readonly FieldInfo Capture = AccessTools.Field(typeof(DissonanceComms), "_capture");

        private static MethodBase TargetMethod() {
            return AccessTools.Method(Capture.FieldType, "Update", new[] { typeof(bool), typeof(float) });
        }

        private static void Prefix(object __instance, ref bool muted) {
            var round = _active?._round;
            if (round == null || round != StartOfRound.Instance || round.inShipPhase) return;

            // Both proximity and walkie voice use this capture pipeline.
            var comms = round.voiceChatModule;
            if (comms != null && ReferenceEquals(Capture.GetValue(comms), __instance)) { muted = true; }
        }
    }
}
