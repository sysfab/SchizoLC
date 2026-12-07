using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed partial class SoloEffect : EffectModule, IEffect<EffectContext> {
    private static SoloEffect? _active;
    internal static bool IsActive => _active != null;

    private static readonly AccessTools.FieldRef<WalkieTalkie, Dictionary<AudioSource, AudioSource>> RadioPlayback =
        AccessTools.FieldRefAccess<WalkieTalkie, Dictionary<AudioSource, AudioSource>>("audioSourcesReceiving");

    private readonly Suppression<Renderer> _renderers = new(
        renderer => renderer.forceRenderingOff, (renderer, value) => renderer.forceRenderingOff = value);
    private readonly Suppression<AudioSource> _audio = new(
        source => source.mute, (source, value) => source.mute = value);
    private readonly List<Renderer> _rendererBuffer = new();
    private readonly List<AudioSource> _audioBuffer = new();
    private readonly List<Transform> _bodyMarkers = new();
    private StartOfRound? _round;
    private PlayerControllerB? _player;

    public override void Register(EffectRegistry registry) {
        registry.Register("Solo", EffectTrigger.BecameAlone,
            EffectRegistry.EffectImpact.High, 2f, this, CanActivate);
    }

    private bool CanActivate(EffectContext context) {
        var round = StartOfRound.Instance;
        if (_active != null || round == null || !round.shipHasLanded) return false;

        foreach (var player in round.allPlayerScripts) {
            if (player != null && player != context.Player && player.isPlayerControlled && !player.isPlayerDead)
                return true;
        }

        return false;
    }

    public void Activate(EffectContext context) {
        if (_active != null) return;

        WhereEffect.CancelActive();
        _round = StartOfRound.Instance;
        _player = context.Player;
        _active = this;
        CreateBodyMarkers();
        Refresh();
    }

    private void CreateBodyMarkers() {
        if (_round == null || _round.playerRagdolls.Count == 0) return;

        var ragdoll = _round.playerRagdolls[0];
        var markerPrefab = ragdoll != null ? ragdoll.GetComponent<DeadBodyInfo>()?.radarDot : null;
        if (markerPrefab == null) return;

        foreach (var player in _round.allPlayerScripts) {
            if (!HidesPlayer(player)) continue;

            var source = player.transform;
            if (player.isPlayerDead) {
                var body = player.deadBody;
                if (body == null || body.radarDot == null || !body.radarDot.gameObject.activeInHierarchy) continue;

                source = body.radarDot;
            } else if (!player.isPlayerControlled) {
                continue;
            }

            var marker = UnityEngine.Object.Instantiate(
                markerPrefab, source.position, Quaternion.Euler(0f, source.eulerAngles.y, 0f));
            _bodyMarkers.Add(marker);
        }
    }

    public override void LateUpdate() { Refresh(); }

    private void Refresh() {
        if (_active != this) return;

        var network = GameNetworkManager.Instance;
        if (_round == null || _round != StartOfRound.Instance || _round.inShipPhase ||
            _player == null || network == null || network.localPlayerController != _player) {
            Deactivate();
            return;
        }

        foreach (var player in _round.allPlayerScripts) {
            if (!HidesPlayer(player)) continue;

            HidePlayerPresentation(player);
        }

        MuteRadioPlayback();
        _renderers.RestoreMissing();
        _audio.RestoreMissing();
    }

    private void HidePlayerPresentation(PlayerControllerB player) {
        HidePresentation(player);
        _audio.Add(player.currentVoiceChatAudioSource);

        if (player.usernameAlpha != null) { player.usernameAlpha.alpha = 0f; }

        HidePresentation(player.mapRadarDotAnimator);
        _renderers.Add(player.mapRadarDirectionIndicator);

        if (player.deadBody != null) {
            HidePresentation(player.deadBody);
            HidePresentation(player.deadBody.radarDot);
            HidePresentation(player.deadBody.detachedHeadObject);
        }

        var item = player.currentlyHeldObjectServer;
        if (item != null && item.playerHeldBy == player) { HidePresentation(item); }
    }

    // Walkies can replay a player's sound on a separate AudioSource.
    private void MuteRadioPlayback() {
        foreach (var radio in WalkieTalkie.allWalkieTalkies) {
            if (radio == null) continue;

            foreach (var (original, playback) in RadioPlayback(radio)) {
                if (_audio.Contains(original)) { _audio.Add(playback); }
            }
        }
    }

    public void Deactivate() {
        if (_active != this) return;

        _active = null;
        foreach (var marker in _bodyMarkers) {
            if (marker != null) { UnityEngine.Object.Destroy(marker.gameObject); }
        }

        _bodyMarkers.Clear();
        _renderers.RestoreAll();
        _audio.RestoreAll();
        _rendererBuffer.Clear();
        _audioBuffer.Clear();
        _round = null;
        _player = null;
    }

    internal static bool HidesPlayerLocally(PlayerControllerB player) {
        return _active?.HidesPlayer(player) == true;
    }

    private bool HidesPlayer(PlayerControllerB player) {
        return _player != null && player != null && player != _player;
    }

    private void HidePresentation(Component root) {
        if (root == null) return;

        root.GetComponentsInChildren(true, _rendererBuffer);
        foreach (var renderer in _rendererBuffer)
            _renderers.Add(renderer);

        root.GetComponentsInChildren(true, _audioBuffer);
        foreach (var source in _audioBuffer)
            _audio.Add(source);
    }

    private sealed class Suppression<T> where T : Component {
        private readonly Func<T, bool> _get;
        private readonly Action<T, bool> _set;
        private readonly Dictionary<T, bool> _original = new();
        private readonly HashSet<T> _seen = new();
        private readonly List<T> _stale = new();

        public Suppression(Func<T, bool> get, Action<T, bool> set) {
            _get = get;
            _set = set;
        }

        public bool Contains(T component) { return component != null && _original.ContainsKey(component); }

        public void Add(T component) {
            if (component == null || !_seen.Add(component)) return;

            _original.TryAdd(component, _get(component));
            _set(component, true);
        }

        public void RestoreMissing() {
            foreach (var (component, value) in _original) {
                if (_seen.Contains(component)) continue;

                _stale.Add(component);
                if (component != null) { _set(component, value); }
            }

            foreach (var component in _stale)
                _original.Remove(component);

            _stale.Clear();
            _seen.Clear();
        }

        public void RestoreAll() {
            _seen.Clear();
            RestoreMissing();
        }
    }
}
