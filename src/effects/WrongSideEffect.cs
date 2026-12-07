using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace SchizoLC;

internal sealed class WrongSideEffect : EffectModule, IEffect<Pose?> {
    private const double Duration = 1;
    private const float MoveInputThreshold = 0.1f;
    private const float MoveDistance = 0.05f;

    private static WrongSideEffect? _instance;
    private readonly EffectTrigger _usedExit = new();
    private bool _armed;
    private Pose? _sourceView;
    private Pose _playbackView;
    private PlayerControllerB? _player;
    private StartOfRound? _round;
    private Camera? _camera;
    private Vector3 _arrivalPosition;
    private double _endsAt;
    private Transform? _renderView;
    private Pose _destinationView;
    private Transform? _visor;
    private Pose _destinationVisor;

    public override void Register(EffectRegistry registry) {
        registry.Register<Pose?>("WrongSide", _usedExit,
            EffectRegistry.EffectImpact.Low, 2f, TryPrepare, this, repeatDuringVisit: true);
    }

    public override void InstallPatches(Harmony harmony) {
        _instance = this;
        harmony.CreateClassProcessor(typeof(FacilityExitPatch)).Patch();
    }

    private bool TryPrepare(EffectContext context, out Pose? sourceView) {
        sourceView = context.IsForced ? null : _sourceView;
        return (context.IsForced || sourceView.HasValue) && !context.Player.isPlayerDead;
    }

    public void Activate(Pose? sourceView) {
        if (!sourceView.HasValue) {
            _armed = true;
            return;
        }

        var round = StartOfRound.Instance;
        var player = GameNetworkManager.Instance?.localPlayerController;
        if (round == null || player == null || !CanPlay(player, round)) return;

        StopPlayback();
        _playbackView = sourceView.Value;
        _round = round;
        _player = player;
        _camera = player.gameplayCamera;
        _arrivalPosition = player.transform.position;
        _endsAt = Time.realtimeSinceStartupAsDouble + Duration;
        round.playerTeleportedEvent.AddListener(OnPlayerMoved);
        round.PlayerJumpEvent.AddListener(OnPlayerMoved);
        RenderPipelineManager.beginContextRendering += ApplyView;
        RenderPipelineManager.endContextRendering += EndView;
    }

    private static bool CanPlay(PlayerControllerB player, StartOfRound round) {
        var camera = player.gameplayCamera;
        return round.shipHasLanded && !round.shipIsLeaving && player.isPlayerControlled && !player.isPlayerDead &&
            !player.isFreeCamera && camera != null && camera.isActiveAndEnabled && camera == round.activeCamera &&
            !AlmostHereEffect.IsActive && !HeightEffect.IsActive && !DrowningEffect.IsActive &&
            !DerealizationEffect.IsActive;
    }

    private void OnUsedExit(PlayerControllerB player, Pose sourceView) {
        var round = StartOfRound.Instance;
        if (round == null || !CanPlay(player, round)) return;

        if (_armed) {
            _armed = false;
            Activate(sourceView);
            return;
        }

        _sourceView = sourceView;
        try {
            _usedExit.Fire(new EffectContext(player));
        } finally {
            _sourceView = null;
        }
    }

    public override void LateUpdate() {
        if (_player is null) return;

        RestoreView();
        if (!CanContinue()) StopPlayback();
    }

    private bool CanContinue() {
        var player = _player;
        var round = _round;
        var network = GameNetworkManager.Instance;
        if (player == null || round == null || round != StartOfRound.Instance ||
            network == null || network.isDisconnecting || player != network.localPlayerController ||
            _camera != player.gameplayCamera || !CanPlay(player, round) ||
            Time.realtimeSinceStartupAsDouble >= _endsAt ||
            player.moveInputVector.sqrMagnitude > MoveInputThreshold * MoveInputThreshold)
            return false;

        // Ignore vertical settling at the spawn point. Intentional jumps end playback via PlayerJumpEvent.
        var displacement = player.transform.position - _arrivalPosition;
        displacement.y = 0f;
        return displacement.sqrMagnitude < MoveDistance * MoveDistance;
    }

    private void OnPlayerMoved(PlayerControllerB player) {
        if (player == _player) StopPlayback();
    }

    private void ApplyView(ScriptableRenderContext context, List<Camera> cameras) {
        if (_renderView != null || _camera == null || !cameras.Contains(_camera) || !CanContinue()) return;

        // Temporarily move only the rendered view. Vanilla interaction and movement use the destination.
        var view = _camera.transform;
        _renderView = view;
        _destinationView = new Pose(view.localPosition, view.localRotation);
        var visor = _player!.localVisor;
        if (visor != null && !visor.IsChildOf(view)) {
            _visor = visor;
            _destinationVisor = new Pose(visor.localPosition, visor.localRotation);
            var rotation = _playbackView.rotation * Quaternion.Inverse(view.rotation);
            visor.SetPositionAndRotation(_playbackView.position + rotation * (visor.position - view.position),
                rotation * visor.rotation);
        }
        view.SetPositionAndRotation(_playbackView.position, _playbackView.rotation);
    }

    private void EndView(ScriptableRenderContext context, List<Camera> cameras) { RestoreView(); }

    private void RestoreView() {
        if (_renderView != null) {
            _renderView.localPosition = _destinationView.position;
            _renderView.localRotation = _destinationView.rotation;
        }
        if (_visor != null) {
            _visor.localPosition = _destinationVisor.position;
            _visor.localRotation = _destinationVisor.rotation;
        }
        _renderView = null;
        _visor = null;
    }

    private void StopPlayback() {
        RenderPipelineManager.beginContextRendering -= ApplyView;
        RenderPipelineManager.endContextRendering -= EndView;
        if (_round != null) {
            _round.playerTeleportedEvent.RemoveListener(OnPlayerMoved);
            _round.PlayerJumpEvent.RemoveListener(OnPlayerMoved);
        }
        RestoreView();
        _camera = null;
        _player = null;
        _round = null;
    }

    public void Deactivate() {
        _armed = false;
        StopPlayback();
    }

    public override void Dispose() {
        Deactivate();
        if (_instance == this) _instance = null;
    }

    [HarmonyPatch(typeof(EntranceTeleport), nameof(EntranceTeleport.TeleportPlayer))]
    private static class FacilityExitPatch {
        private static void Prefix(EntranceTeleport __instance, out Pose? __state) {
            __state = null;
            if (__instance.isEntranceToBuilding || AlmostHereEffect.IsTeleporting) return;

            var player = GameNetworkManager.Instance?.localPlayerController;
            var round = StartOfRound.Instance;
            if (player == null || !player.isInsideFactory || round == null || !CanPlay(player, round)) return;

            var view = player.gameplayCamera.transform;
            var arrival = __instance.entrancePoint;
            // Vanilla sets the player's yaw from the arrival point and keeps their vertical look angle.
            float turn = arrival != null ? Mathf.DeltaAngle(view.eulerAngles.y, arrival.eulerAngles.y) : 180f;
            __state = new Pose(view.position, Quaternion.AngleAxis(turn, Vector3.up) * view.rotation);
        }

        private static void Postfix(Pose? __state) {
            var player = GameNetworkManager.Instance?.localPlayerController;
            if (__state.HasValue && player != null && !player.isInsideFactory)
                _instance?.OnUsedExit(player, __state.Value);
        }
    }
}
