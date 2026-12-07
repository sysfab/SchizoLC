using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.Rendering;

namespace SchizoLC;

internal sealed class DrowningEffect : EffectModule, IEffect<DrowningEffect.Playback> {
    private const float Duration = 3f;
    private const float VanillaSinkDistance = 2.8f;
    private const float CameraSinkDuration = 5f;

    private static DrowningEffect? _active;
    private Playback _playback;
    private AudioSource? _source;
    private double _startedAt;
    private Transform? _view;
    private Transform? _visor;
    private Vector3 _viewPosition;
    private Vector3 _visorPosition;

    internal static bool IsActive => _active != null;

    public override void Register(EffectRegistry registry) {
        registry.Register<Playback>("Drowning", EffectTrigger.OutdoorsWalkingHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Low, 2f,
            TryPrepare, this, repeatDuringVisit: true);
    }

    private static bool TryPrepare(EffectContext context, out Playback playback) {
        playback = default;
        var player = context.Player;
        var round = StartOfRound.Instance;
        if (round == null || !CanPlay(player, round) || HeightEffect.IsActive || AlmostHereEffect.IsActive ||
            DerealizationEffect.IsActive ||
            (!context.IsForced && IsActive))
            return false;

        var manager = RoundManager.Instance;
        var puddle = manager != null && manager.quicksandPrefab != null
            ? manager.quicksandPrefab.GetComponentInChildren<QuicksandTrigger>(true)
            : null;
        var clips = round.statusEffectClips;
        var breathing = HUDManager.Instance != null ? HUDManager.Instance.breathingUnderwaterAudio : null;
        var clip = puddle != null && clips != null && puddle.audioClipIndex >= 0 && puddle.audioClipIndex < clips.Length
            ? clips[puddle.audioClipIndex]
            : null;
        if (clip == null && breathing != null) clip = breathing.clip;
        if (clip == null) return false;

        playback = new Playback(player, round, clip);
        return true;
    }

    private static bool CanPlay(PlayerControllerB player, StartOfRound round) {
        var camera = player.gameplayCamera;
        return player.isPlayerControlled && !player.isPlayerDead && !player.isSinking && !player.isUnderwater &&
            player.sinkingValue <= 0f && camera != null && camera.isActiveAndEnabled && camera == round.activeCamera;
    }

    public void Activate(Playback playback) {
        Deactivate();
        _playback = playback;
        _startedAt = Time.realtimeSinceStartupAsDouble;
        _active = this;

        var sound = new GameObject("SchizoLC Drowning Sound");
        _source = sound.AddComponent<AudioSource>();
        _source.playOnAwake = false;
        _source.loop = true;
        _source.clip = playback.Clip;
        var vanillaSource = playback.Player.statusEffectAudio;
        if (vanillaSource != null) _source.outputAudioMixerGroup = vanillaSource.outputAudioMixerGroup;
        _source.Play();

        RenderPipelineManager.beginContextRendering += ApplyView;
        RenderPipelineManager.endContextRendering += EndView;
    }

    public override void LateUpdate() {
        if (_active != this) return;

        var player = _playback.Player;
        var round = _playback.Round;
        if (round == null || round != StartOfRound.Instance || !round.shipHasLanded ||
            player == null || player != GameNetworkManager.Instance?.localPlayerController ||
            !CanPlay(player, round) || Time.realtimeSinceStartupAsDouble - _startedAt >= Duration)
            Deactivate();
    }

    private void ApplyView(ScriptableRenderContext context, List<Camera> cameras) {
        var player = _playback.Player;
        var round = _playback.Round;
        if (player == null || round == null || !CanPlay(player, round) || _view != null) return;

        var camera = player.gameplayCamera;
        if (!cameras.Contains(camera)) return;

        // Apply the vanilla mesh sinking curve to the local view for rendering only.
        float elapsed = (float)(Time.realtimeSinceStartupAsDouble - _startedAt);
        if (elapsed >= Duration) return;

        float progress = elapsed / CameraSinkDuration;
        var offset = Vector3.down * (VanillaSinkDistance * round.playerSinkingCurve.Evaluate(progress));
        _view = camera.transform;
        _viewPosition = _view.localPosition;
        var visor = player.localVisor;
        if (visor != null && !visor.IsChildOf(_view)) {
            _visor = visor;
            _visorPosition = visor.localPosition;
            visor.position += offset;
        }
        _view.position += offset;
    }

    private void EndView(ScriptableRenderContext context, List<Camera> cameras) { RestoreView(); }

    private void RestoreView() {
        if (_view != null) _view.localPosition = _viewPosition;
        if (_visor != null) _visor.localPosition = _visorPosition;
        _view = null;
        _visor = null;
    }

    public void Deactivate() {
        if (_active != this) return;

        _active = null;
        RenderPipelineManager.beginContextRendering -= ApplyView;
        RenderPipelineManager.endContextRendering -= EndView;
        RestoreView();
        if (_source != null) {
            _source.Stop();
            Object.Destroy(_source.gameObject);
        }
        _source = null;
        _playback = default;
    }

    internal readonly struct Playback {
        public Playback(PlayerControllerB player, StartOfRound round, AudioClip clip) {
            Player = player;
            Round = round;
            Clip = clip;
        }

        public PlayerControllerB Player { get; }
        public StartOfRound Round { get; }
        public AudioClip Clip { get; }
    }
}
