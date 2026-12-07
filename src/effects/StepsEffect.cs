using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using Random = System.Random;

namespace SchizoLC;

internal sealed class StepsEffect : EffectModule, IEffect<StepsEffect.Walk> {
    private const int MinimumSteps = 3;
    private const int MaximumSteps = 6;
    private const int SilentLeadInSteps = 3;
    private const float StepLength = 0.85f;
    private const float StepInterval = 0.48f;

    private readonly Random _random = new();
    private GameObject? _sound;
    private StartOfRound? _round;
    private Walk? _walk;
    private int _nextStep;
    private double _nextSoundAt;
    private int _previousEnding = -1;

    public override void Register(EffectRegistry registry) {
        registry.Register<Walk>("Steps", EffectTrigger.FacilityHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Low, 2f,
            TryPrepare, this, repeatDuringVisit: true);
    }

    private bool TryPrepare(EffectContext context, out Walk walk) {
        walk = null!;
        var player = context.Player;
        var round = StartOfRound.Instance;
        if (round == null || player.isPlayerDead ||
            (!context.IsForced && (_sound != null || context.Location != EffectLocation.Facility)))
            return false;

        var surfaces = round.footstepSurfaces;
        if (surfaces == null || surfaces.Length == 0) return false;

        int surfaceIndex = Mathf.Clamp(player.currentFootstepSurfaceIndex, 0, surfaces.Length - 1);
        var fallback = PickClip(surfaces[surfaceIndex]?.clips);
        if (fallback == null) {
            foreach (var surface in surfaces) {
                fallback = PickClip(surface?.clips);
                if (fallback != null) break;
            }
        }
        var camera = player.gameplayCamera;
        if (fallback == null || camera == null ||
            !TryBuildPath(player.transform.position, camera, round, surfaces, fallback, out var steps))
            return false;

        walk = new Walk(player, context.Location, steps);
        return true;
    }

    private bool TryBuildPath(Vector3 origin, Camera camera, StartOfRound round, FootstepSurface[] surfaces,
        AudioClip fallback, out Step[] steps) {
        steps = System.Array.Empty<Step>();
        int floorMask = round.walkableSurfacesMask;
        int wallMask = round.collidersAndRoomMaskAndDefault;
        if (!Physics.Raycast(origin + Vector3.up, Vector3.down, out var floor, 4f,
            floorMask, QueryTriggerInteraction.Ignore))
            return false;

        float startAngle = (float)_random.NextDouble() * 360f;
        float turn = _random.Next(-12, 13);
        var viewPlanes = GeometryUtility.CalculateFrustumPlanes(camera);
        var candidate = new Step[MaximumSteps];
        for (int attempt = 0; attempt < 24; attempt++) {
            var previous = floor.point;
            int count = 0;

            // Check the ground and walls along the silent approach as well.
            for (int i = -SilentLeadInSteps; i < MaximumSteps; i++) {
                float angle = startAngle + attempt * 15f + i * turn;
                var offset = Quaternion.Euler(0f, angle, 0f) * Vector3.forward * StepLength;
                if (!Physics.Raycast(previous + offset + Vector3.up * 0.65f, Vector3.down, out var hit,
                    1.3f, floorMask, QueryTriggerInteraction.Ignore) || hit.normal.y < 0.55f ||
                    Physics.Linecast(previous + Vector3.up * 0.7f, hit.point + Vector3.up * 0.7f,
                        wallMask, QueryTriggerInteraction.Ignore))
                    break;

                previous = hit.point;
                if (i >= 0)
                    candidate[count++] = new Step(hit.point, PickSurfaceClip(hit.collider, surfaces) ?? fallback);
            }

            if (count < MinimumSteps || count <= steps.Length) continue;

            bool forward = IsOutsideView(candidate[count - 1].Position, viewPlanes);
            bool backward = IsOutsideView(candidate[0].Position, viewPlanes);
            if (!forward && !backward) continue;

            steps = new Step[count];
            System.Array.Copy(candidate, steps, count);
            if (backward && (!forward || _random.Next(2) == 0)) System.Array.Reverse(steps);
            if (count == MaximumSteps) break;
        }

        return steps.Length > 0;
    }

    private static bool IsOutsideView(Vector3 position, Plane[] viewPlanes) {
        var endingBounds = new Bounds(position + Vector3.up * 0.75f, new Vector3(0.6f, 1.5f, 0.6f));
        return !GeometryUtility.TestPlanesAABB(viewPlanes, endingBounds);
    }

    private AudioClip? PickSurfaceClip(Collider floor, FootstepSurface[] surfaces) {
        string tag = floor.tag;
        foreach (var surface in surfaces) {
            if (surface != null && surface.surfaceTag == tag) return PickClip(surface.clips);
        }
        return null;
    }

    private AudioClip? PickClip(AudioClip[]? clips) {
        if (clips == null || clips.Length == 0) return null;

        int start = _random.Next(clips.Length);
        for (int i = 0; i < clips.Length; i++) {
            var clip = clips[(start + i) % clips.Length];
            if (clip != null) return clip;
        }
        return null;
    }

    public void Activate(Walk walk) {
        Deactivate();
        _walk = walk;
        _round = StartOfRound.Instance;
        _round.playerTeleportedEvent.AddListener(OnPlayerTeleported);
        _sound = new GameObject("SchizoLC Steps");
        _nextStep = 0;
        _nextSoundAt = AudioSettings.dspTime;
    }

    public override void LateUpdate() {
        var walk = _walk;
        if (walk == null) return;

        if (_round == null || !_round.shipHasLanded || walk.Player == null || walk.Player.isPlayerDead ||
            EffectContext.GetLocation(walk.Player) != walk.Location) {
            Deactivate();
            return;
        }

        double now = AudioSettings.dspTime;
        if (now < _nextSoundAt) return;

        if (_nextStep < walk.Steps.Length) {
            var step = walk.Steps[_nextStep++];
            float pitch = 0.93f + (float)_random.NextDouble() * 0.14f;
            float duration = PlaySound(step.Clip, step.Position + Vector3.up * 0.1f, 0.6f, pitch);
            float interval = _nextStep == walk.Steps.Length ? Mathf.Max(StepInterval, duration) : StepInterval;
            _nextSoundAt = now + interval;
        } else if (_nextStep == walk.Steps.Length) {
            _nextStep++;
            _nextSoundAt = now + PlayEnding(walk);
        } else {
            Deactivate();
        }
    }

    private float PlayEnding(Walk walk) {
        var position = walk.Steps[walk.Steps.Length - 1].Position;
        int ending = _random.Next(_previousEnding < 0 ? 4 : 3);
        // Map the roll onto the available endings by skipping the previous one.
        if (_previousEnding >= 0 && ending >= _previousEnding) ending++;
        _previousEnding = ending;

        switch (ending) {
            case 0:
                return PlaySound(PickLootDrop(), position + Vector3.up * 0.1f, minDistance: 4f);
            case 1:
                return 0f;
            case 2:
                walk.Player.JumpToFearLevel(1f);
                return PlaySound(_round!.playerFallDeath, position + Vector3.up * 0.5f);
            default:
                walk.Player.JumpToFearLevel(1f);
                return PlayExplosion(position + Vector3.up);
        }
    }

    private AudioClip? PickLootDrop() {
        var round = _round!;
        var clips = new List<AudioClip>();
        if (round.currentLevel != null && round.currentLevel.spawnableScrap != null) {
            foreach (var entry in round.currentLevel.spawnableScrap) {
                var item = entry?.spawnableItem;
                if (item != null && item.dropSFX != null) clips.Add(item.dropSFX);
            }
        }
        if (clips.Count == 0 && round.allItemsList != null && round.allItemsList.itemsList != null) {
            foreach (var item in round.allItemsList.itemsList) {
                if (item != null && item.isScrap && item.dropSFX != null) clips.Add(item.dropSFX);
            }
        }
        return clips.Count == 0 ? null : clips[_random.Next(clips.Count)];
    }

    private float PlayExplosion(Vector3 position) {
        var round = _round!;
        AudioClip? clip = null;
        if (round.levels != null) {
            foreach (var level in round.levels) {
                if (level == null || level.spawnableMapObjects == null) continue;
                foreach (var entry in level.spawnableMapObjects) {
                    var prefab = entry?.prefabToSpawn;
                    var mine = prefab != null ? prefab.GetComponentInChildren<Landmine>(true) : null;
                    if (mine == null || mine.mineDetonate == null) continue;

                    clip = mine.mineDetonate;
                    break;
                }
                if (clip != null) break;
            }
        }

        // Use the vanilla visual prefab without running the mine's gameplay explosion.
        float duration = PlaySound(clip, position, maxDistance: 28f);
        if (round.explosionPrefab == null) return duration;

        var holder = new GameObject("SchizoLC Mine Flash");
        holder.SetActive(false);
        holder.transform.SetParent(_sound!.transform);
        var visual = Object.Instantiate(round.explosionPrefab, position, Quaternion.Euler(-90f, 0f, 0f),
            holder.transform);
        if (clip != null) {
            foreach (var source in visual.GetComponentsInChildren<AudioSource>(true))
                source.enabled = false;
        }
        visual.SetActive(true);
        holder.SetActive(true);
        return Mathf.Max(duration, 4f);
    }

    private float PlaySound(AudioClip? clip, Vector3 position, float volume = 1f, float pitch = 1f,
        float minDistance = 1f, float maxDistance = 15f) {
        if (clip == null) return 0f;

        var emitter = new GameObject("SchizoLC Steps Audio");
        emitter.transform.SetParent(_sound!.transform);
        emitter.transform.position = position;
        var source = emitter.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 1f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = minDistance;
        source.maxDistance = maxDistance;
        source.pitch = pitch;
        var movement = _walk!.Player.movementAudio;
        if (movement != null) source.outputAudioMixerGroup = movement.outputAudioMixerGroup;
        source.PlayOneShot(clip, volume);
        return clip.length / pitch;
    }

    private void OnPlayerTeleported(PlayerControllerB player) {
        if (player == _walk?.Player) Deactivate();
    }

    public void Deactivate() {
        if (_round != null) _round.playerTeleportedEvent.RemoveListener(OnPlayerTeleported);
        if (_sound != null) {
            _sound.SetActive(false);
            Object.Destroy(_sound);
        }
        _round = null;
        _sound = null;
        _walk = null;
    }

    internal readonly struct Step {
        public Step(Vector3 position, AudioClip clip) {
            Position = position;
            Clip = clip;
        }

        public Vector3 Position { get; }
        public AudioClip Clip { get; }
    }

    internal sealed class Walk {
        public Walk(PlayerControllerB player, EffectLocation location, Step[] steps) {
            Player = player;
            Location = location;
            Steps = steps;
        }

        public PlayerControllerB Player { get; }
        public EffectLocation Location { get; }
        public Step[] Steps { get; }
    }
}
