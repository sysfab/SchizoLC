using GameNetcodeStuff;

namespace SchizoLC;

internal sealed class ScaredEffect : EffectModule, IEffect<PlayerControllerB> {
    public override void Register(EffectRegistry registry) {
        registry.Register<PlayerControllerB>("Scared", EffectTrigger.FacilityHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Low, 0.5f,
            TryPrepare, this, repeatDuringVisit: true);
    }

    private static bool TryPrepare(EffectContext context, out PlayerControllerB player) {
        player = context.Player;
        return !player.isPlayerDead;
    }

    public void Activate(PlayerControllerB player) { player.JumpToFearLevel(1f); }

    // The game handles the fear audio, screen filter, and decay.
    public void Deactivate() { }
}
