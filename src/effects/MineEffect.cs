using GameNetcodeStuff;
using UnityEngine;

namespace SchizoLC;

internal sealed class MineEffect : EffectModule, IEffect<MineEffect.Playback> {
    private const float MinBeepDistance = 5f;
    private const float MaxBeepDistance = 10f;

    private StartOfRound? _round;
    private PlayerControllerB? _player;
    private AudioSource? _source;
    private float _interval;
    private double _nextBeepAt;

    public override void Register(EffectRegistry registry) {
        registry.Register<Playback>("Mine", EffectTrigger.StartedLanding,
            EffectRegistry.EffectImpact.Medium, 3f, TryPrepare, this);
    }

    private static bool TryPrepare(EffectContext context, out Playback playback) {
        playback = default;
        var round = StartOfRound.Instance;
        if (round == null || round.levels == null) return false;

        // Read the prefab so the effect also works when the facility has no real mines.
        foreach (var level in round.levels) {
            if (level == null || level.spawnableMapObjects == null) continue;
            foreach (var entry in level.spawnableMapObjects) {
                var prefab = entry?.prefabToSpawn;
                var mine = prefab != null ? prefab.GetComponentInChildren<Landmine>(true) : null;
                if (mine == null || mine.mineAnimator == null) continue;

                var audioEvent = mine.mineAnimator.GetComponent<PlayAudioAnimationEvent>();
                var controller = mine.mineAnimator.runtimeAnimatorController;
                if (audioEvent == null || audioEvent.audioClip == null || audioEvent.audioToPlay == null ||
                    controller == null) continue;

                // The idle animation plays the beep once per loop.
                foreach (var clip in controller.animationClips) {
                    if (clip == null || clip.name != "LandmineIdle" || clip.length <= 0f) continue;

                    playback = new Playback(context.Player, audioEvent, clip.length);
                    return true;
                }
            }
        }
        return false;
    }

    public void Activate(Playback playback) {
        Deactivate();
        _round = StartOfRound.Instance;
        _player = playback.Player;
        _interval = playback.Interval;

        var template = playback.AudioEvent.audioToPlay;
        var emitter = new GameObject("SchizoLC Mine Beep");
        _source = emitter.AddComponent<AudioSource>();
        _source.playOnAwake = false;
        _source.clip = playback.AudioEvent.audioClip;
        _source.outputAudioMixerGroup = template.outputAudioMixerGroup;
        _source.volume = template.volume;
        _source.pitch = Random.Range(0.9f, 1.1f);
        _source.spatialBlend = 1f;
        _source.spatialize = template.spatialize;
        _source.dopplerLevel = 0f;
        _source.minDistance = template.minDistance;
        _source.maxDistance = template.maxDistance;
        _source.rolloffMode = template.rolloffMode;
        if (template.rolloffMode == AudioRolloffMode.Custom)
            _source.SetCustomCurve(AudioSourceCurveType.CustomRolloff,
                template.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
        if (template.TryGetComponent<OccludeAudio>(out var occlusion))
            emitter.AddComponent<OccludeAudio>().useReverb = occlusion.useReverb;
    }

    public override void LateUpdate() {
        if (_source == null) return;

        var round = _round;
        var player = _player;
        if (round == null || round != StartOfRound.Instance || round.inShipPhase || round.shipIsLeaving ||
            player == null || player.isPlayerDead) {
            Deactivate();
            return;
        }

        if (!round.shipHasLanded || EffectContext.GetLocation(player) != EffectLocation.Facility) {
            _source.Stop();
            _nextBeepAt = 0;
            return;
        }

        double now = Time.timeAsDouble;
        if (now < _nextBeepAt) return;

        _source.transform.position = PickPosition(player.transform.position, round.walkableSurfacesMask);
        _source.Play();
        _nextBeepAt = now + _interval;
    }

    private static Vector3 PickPosition(Vector3 origin, int floorMask) {
        float angle = Random.Range(0f, 2f * Mathf.PI);
        float distance = Random.Range(MinBeepDistance, MaxBeepDistance);
        var position = origin + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * distance;

        if (Physics.Raycast(position + Vector3.up, Vector3.down, out var floor, 2f,
            floorMask, QueryTriggerInteraction.Ignore)) {
            var floorPosition = floor.point + Vector3.up * 0.1f;
            if ((floorPosition - origin).sqrMagnitude <= MaxBeepDistance * MaxBeepDistance)
                return floorPosition;
        }
        return position;
    }

    public void Deactivate() {
        if (_source != null) {
            _source.Stop();
            Object.Destroy(_source.gameObject);
        }
        _source = null;
        _player = null;
        _round = null;
        _nextBeepAt = 0;
    }

    internal readonly struct Playback {
        public Playback(PlayerControllerB player, PlayAudioAnimationEvent audioEvent, float interval) {
            Player = player;
            AudioEvent = audioEvent;
            Interval = interval;
        }

        public PlayerControllerB Player { get; }
        public PlayAudioAnimationEvent AudioEvent { get; }
        public float Interval { get; }
    }
}
