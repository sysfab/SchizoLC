using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed class TeleportingEffect : EffectModule, IEffect<TeleportingEffect.Playback> {
    private const double BeamUpDelay = 3;

    private static TeleportingEffect? _active;
    private Playback _playback;
    private ParticleSystem? _particles;
    private AudioSource? _audio;
    private double _beamUpAt;

    public override void Register(EffectRegistry registry) {
        registry.Register<Playback>("Teleporting", EffectTrigger.FacilityWalkingHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Low, 1f,
            TryPrepare, this, repeatDuringVisit: true);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(RealTeleporterPatch)).Patch();
    }

    private bool TryPrepare(EffectContext context, out Playback playback) {
        playback = default;
        var player = context.Player;
        var round = StartOfRound.Instance;
        if (round == null || !CanPlay(player, round) ||
            (!context.IsForced && (_active != null || context.Location != EffectLocation.Facility)))
            return false;

        var particles = player.beamUpParticle;
        if (particles == null || !particles.gameObject.activeInHierarchy ||
            (particles.isPlaying && particles != _particles))
            return false;

        foreach (var teleporter in Object.FindObjectsOfType<ShipTeleporter>()) {
            if (!teleporter.isActiveAndEnabled || !teleporter.IsSpawned ||
                teleporter.isInverseTeleporter || teleporter.beamUpPlayerBodySFX == null)
                continue;

            playback = new Playback(player, round, teleporter);
            return true;
        }
        return false;
    }

    private static bool CanPlay(PlayerControllerB player, StartOfRound round) {
        return round.shipHasLanded && !round.shipIsLeaving && !round.inShipPhase &&
            player != null && player.isPlayerControlled && !player.isPlayerDead &&
            player.shipTeleporterId <= 0 && !HeightEffect.IsActive && !AlmostHereEffect.IsActive;
    }

    public void Activate(Playback playback) {
        Deactivate();
        _playback = playback;
        _beamUpAt = Time.timeAsDouble + BeamUpDelay;
        _active = this;
        playback.Round.playerTeleportedEvent.AddListener(OnPlayerTeleported);

        var player = playback.Player;
        _particles = player.beamUpParticle;
        _particles.Play();

        var sound = new GameObject("SchizoLC Teleporting Audio");
        _audio = sound.AddComponent<AudioSource>();
        _audio.playOnAwake = false;
        var movement = player.movementAudio;
        if (movement != null) {
            _audio.outputAudioMixerGroup = movement.outputAudioMixerGroup;
            _audio.volume = movement.volume;
        }
        _audio.PlayOneShot(playback.Teleporter.beamUpPlayerBodySFX);
    }

    public override void LateUpdate() {
        if (_active != this) return;

        var player = _playback.Player;
        var round = _playback.Round;
        var teleporter = _playback.Teleporter;
        if (round == null || round != StartOfRound.Instance ||
            player != GameNetworkManager.Instance?.localPlayerController ||
            !CanPlay(player, round) || teleporter == null || !teleporter.isActiveAndEnabled ||
            !teleporter.IsSpawned || _audio == null) {
            Deactivate();
            return;
        }

        if (Time.timeAsDouble < _beamUpAt) return;

        if (_particles != null) {
            StopParticles();
            var clip = teleporter.teleporterBeamUpSFX;
            if (clip != null) _audio.PlayOneShot(clip);
        }
        if (!_audio.isPlaying) Deactivate();
    }

    private void OnPlayerTeleported(PlayerControllerB player) {
        if (player == _playback.Player) Deactivate();
    }

    private void StopParticles() {
        if (_particles != null)
            _particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        _particles = null;
    }

    public void Deactivate() {
        if (_active != this) return;

        _active = null;
        if (_playback.Round != null)
            _playback.Round.playerTeleportedEvent.RemoveListener(OnPlayerTeleported);
        StopParticles();
        if (_audio != null) {
            _audio.Stop();
            Object.Destroy(_audio.gameObject);
        }
        _audio = null;
        _playback = default;
    }

    // Release the player's particle system before the vanilla teleporter starts using it.
    [HarmonyPatch(typeof(ShipTeleporter), "SetPlayerTeleporterId")]
    private static class RealTeleporterPatch {
        private static void Prefix(PlayerControllerB playerScript, int teleporterId) {
            var effect = _active;
            if (effect != null && playerScript == effect._playback.Player && teleporterId > 0)
                effect.Deactivate();
        }
    }

    internal readonly struct Playback {
        public Playback(PlayerControllerB player, StartOfRound round, ShipTeleporter teleporter) {
            Player = player;
            Round = round;
            Teleporter = teleporter;
        }

        public PlayerControllerB Player { get; }
        public StartOfRound Round { get; }
        public ShipTeleporter Teleporter { get; }
    }
}
