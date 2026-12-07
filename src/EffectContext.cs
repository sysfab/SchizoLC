using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using Time = UnityEngine.Time;

namespace SchizoLC;

public enum EffectLocation {
    Unknown,
    Outdoors,
    Facility,
    Ship,
}

public readonly struct EffectContext {
    private readonly IReadOnlyList<PlayerControllerB>? _nearbyPlayers;

    public EffectContext(PlayerControllerB player) : this(player, isForced: false) { }

    internal EffectContext(PlayerControllerB player, bool isForced) {
        Player = player;
        IsForced = isForced;
        OccurredAt = Time.realtimeSinceStartupAsDouble;
        Location = GetLocation(player);

        var round = StartOfRound.Instance;
        var level = round != null ? round.currentLevel : null;
        var time = TimeOfDay.Instance;
        Moon = level != null ? level.PlanetName : null;
        MoonTime = level != null && level.planetHasTime && time != null
            ? time.normalizedTimeOfDay
            : null;
        _nearbyPlayers = GetNearbyPlayers(player, round);
    }

    public PlayerControllerB Player { get; }
    internal bool IsForced { get; }

    // Unscaled seconds since game startup, captured when the context is created.
    public double OccurredAt { get; }
    public EffectLocation Location { get; }
    public string? Moon { get; }

    // Normalized time of day at the trigger, or null on moons without a clock.
    public float? MoonTime { get; }

    // Players within proximity voice range when the trigger fired.
    public IReadOnlyList<PlayerControllerB> NearbyPlayers =>
        _nearbyPlayers ?? Array.Empty<PlayerControllerB>();

    public bool IsAlone => NearbyPlayers.Count == 0;

    internal static bool CanSee(Camera camera, Vector3 target, StartOfRound round) {
        var viewport = camera.WorldToViewportPoint(target);
        return viewport.z > camera.nearClipPlane && viewport.z < camera.farClipPlane &&
            viewport.x >= 0f && viewport.x <= 1f && viewport.y >= 0f && viewport.y <= 1f &&
            !Physics.Linecast(camera.transform.position, target, round.collidersRoomDefaultAndFoliage,
                QueryTriggerInteraction.Ignore);
    }

    private static IReadOnlyList<PlayerControllerB> GetNearbyPlayers(PlayerControllerB player, StartOfRound? round) {
        if (player == null || round == null || round.allPlayerScripts == null) {
            return Array.Empty<PlayerControllerB>();
        }

        var listener = player.gameplayCamera != null ? player.gameplayCamera.transform : player.transform;
        var nearby = new List<PlayerControllerB>();
        foreach (var other in round.allPlayerScripts) {
            if (other == null || other == player || !other.isPlayerControlled || other.isPlayerDead) continue;

            var voice = other.voicePlayerState;
            var source = other.currentVoiceChatAudioSource;
            if (voice == null || !voice.IsConnected || voice.IsLocallyMuted || voice.Volume <= 0f ||
                source == null || !source.isActiveAndEnabled || source.mute || source.volume <= 0f)
                continue;

            // The tracker stays current even when the player isn't speaking.
            var position = voice.Tracker?.Position ?? other.transform.position;
            float range = source.maxDistance;
            if ((position - listener.position).sqrMagnitude < range * range) { nearby.Add(other); }
        }

        return nearby.Count == 0 ? Array.Empty<PlayerControllerB>() : nearby.AsReadOnly();
    }

    internal static EffectLocation GetLocation(PlayerControllerB? player) {
        if (player == null) { return EffectLocation.Unknown; }
        if (player.isInHangarShipRoom) { return EffectLocation.Ship; }
        if (player.isInsideFactory) { return EffectLocation.Facility; }

        return EffectLocation.Outdoors;
    }
}
