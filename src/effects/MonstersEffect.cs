using System;
using UnityEngine;
using UnityEngine.Audio;
using Random = System.Random;

namespace SchizoLC;

internal sealed class MonstersEffect : EffectModule, IEffect<MonstersEffect.Playback> {
    private const double GiantStepInterval = 0.9;

    private readonly Random _random = new();
    private AudioSource? _source;
    private int _stepsRemaining;
    private double _nextStepAt;

    public override void Register(EffectRegistry registry) {
        registry.Register<Playback>("Monsters", EffectTrigger.OutdoorsMinuteElapsed,
            EffectRegistry.EffectImpact.Low, 0.5f,
            TryPrepare, this, repeatDuringVisit: true);
    }

    private bool TryPrepare(EffectContext context, out Playback playback) {
        playback = default;
        var round = StartOfRound.Instance;
        if ((!context.IsForced && context.Location is not (EffectLocation.Outdoors or EffectLocation.Ship)) ||
            round == null || round.levels == null)
            return false;

        // Read the built-in sounds from prefabs so the monsters needn't be present on this moon.
        var dog = default((AudioClip? Clip, AudioSource? Source));
        var giant = default((AudioClip? Clip, AudioSource? Source));
        foreach (var level in round.levels) {
            if (level == null || level.OutsideEnemies == null) continue;

            foreach (var spawn in level.OutsideEnemies) {
                var prefab = spawn?.enemyType?.enemyPrefab;
                if (prefab == null) continue;

                if (dog.Clip == null && prefab.TryGetComponent<MouthDogAI>(out var dogAI)) {
                    dog = (dogAI.breathingSFX, dogAI.creatureVoice);
                }
                if (giant.Clip == null && prefab.TryGetComponent<ForestGiantAI>(out _)) {
                    giant = FindGiantStomp(prefab);
                }
                if (dog.Clip != null && giant.Clip != null) break;
            }
            if (dog.Clip != null && giant.Clip != null) break;
        }

        bool isGiant = giant.Clip != null && (dog.Clip == null || _random.Next(2) == 0);
        var sound = isGiant ? giant : dog;
        if (sound.Clip == null) return false;

        float angle = (float)_random.NextDouble() * 2f * Mathf.PI;
        float distance = isGiant ? 24f + (float)_random.NextDouble() * 8f : 3f;
        var offset = new Vector3(Mathf.Cos(angle) * distance, 0.5f, Mathf.Sin(angle) * distance);
        var mixer = sound.Source != null ? sound.Source.outputAudioMixerGroup : null;
        int playCount = isGiant ? _random.Next(3, 5) : 1;
        playback = new Playback(sound.Clip, context.Player.transform.position + offset, mixer, playCount);
        return true;
    }

    private static (AudioClip? Clip, AudioSource? Source) FindGiantStomp(GameObject prefab) {
        foreach (var audioEvent in prefab.GetComponentsInChildren<PlayAudioAnimationEvent>(true)) {
            if (audioEvent.randomClips == null) continue;

            foreach (var clip in audioEvent.randomClips) {
                if (clip != null && clip.name.StartsWith("GiantStomp", StringComparison.Ordinal))
                    return (clip, audioEvent.audioToPlay);
            }
        }
        return default;
    }

    public void Activate(Playback playback) {
        Deactivate();
        var sound = new GameObject("SchizoLC Monster Sound");
        sound.transform.position = playback.Position;
        _source = sound.AddComponent<AudioSource>();
        _source.playOnAwake = false;
        _source.spatialBlend = 1f;
        _source.rolloffMode = AudioRolloffMode.Linear;
        bool isGiant = playback.PlayCount > 1;
        _source.minDistance = isGiant ? 12f : 2f;
        _source.maxDistance = isGiant ? 65f : 14f;
        _source.outputAudioMixerGroup = playback.Mixer;
        _source.clip = playback.Clip;
        _stepsRemaining = playback.PlayCount - 1;
        _nextStepAt = AudioSettings.dspTime + GiantStepInterval;
        _source.Play();
    }

    public override void LateUpdate() {
        if (_source == null) return;

        var round = StartOfRound.Instance;
        if (round == null || !round.shipHasLanded) {
            Deactivate();
            return;
        }

        if (_stepsRemaining == 0) {
            if (!_source.isPlaying) { Deactivate(); }
            return;
        }

        double now = AudioSettings.dspTime;
        if (now < _nextStepAt) return;

        _source.PlayOneShot(_source.clip);
        _stepsRemaining--;
        _nextStepAt = now + GiantStepInterval;
    }

    public void Deactivate() {
        if (_source != null) {
            _source.Stop();
            UnityEngine.Object.Destroy(_source.gameObject);
        }
        _source = null;
        _stepsRemaining = 0;
    }

    internal readonly struct Playback {
        public Playback(AudioClip clip, Vector3 position, AudioMixerGroup? mixer, int playCount) {
            Clip = clip;
            Position = position;
            Mixer = mixer;
            PlayCount = playCount;
        }

        public AudioClip Clip { get; }
        public Vector3 Position { get; }
        public AudioMixerGroup? Mixer { get; }
        public int PlayCount { get; }
    }
}
