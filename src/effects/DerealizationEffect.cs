using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace SchizoLC;

internal sealed partial class DerealizationEffect : EffectModule, IEffect<EffectContext> {
    private const float Duration = 4f;
    private const float AddedFieldOfView = 10f;

    private static DerealizationEffect? _active;
    private PlayerControllerB? _player;
    private StartOfRound? _round;
    private AudioSource? _warning;
    private Camera? _renderCamera;
    private float _originalFieldOfView;
    private double _startedAt;

    internal static bool IsActive => _active != null;

    private float Progress => Mathf.Clamp01((float)(Time.realtimeSinceStartupAsDouble - _startedAt) / Duration);

    public override void Register(EffectRegistry registry) {
        registry.Register<EffectContext>("Derealization", EffectTrigger.MoonHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Medium, 1f, TryPrepare, this, repeatDuringVisit: true);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(MovementPatch)).Patch();
        harmony.CreateClassProcessor(typeof(LookPatch)).Patch();
    }

    private static bool TryPrepare(EffectContext context, out EffectContext playback) {
        playback = context;
        var round = StartOfRound.Instance;
        return round != null && CanPlay(context.Player, round) && round.HUDSystemAlertSFX != null &&
            !HeightEffect.IsActive && !AlmostHereEffect.IsActive && !DrowningEffect.IsActive &&
            (context.IsForced || (!IsActive && round.currentLevel?.sceneName != "CompanyBuilding"));
    }

    private static bool CanPlay(PlayerControllerB player, StartOfRound round) {
        var camera = player.gameplayCamera;
        return round.shipHasLanded && !round.shipIsLeaving && player.isPlayerControlled && !player.isPlayerDead &&
            camera != null && camera.isActiveAndEnabled && camera == round.activeCamera;
    }

    public void Activate(EffectContext context) {
        Deactivate();
        _player = context.Player;
        _round = StartOfRound.Instance;
        PrepareWorldMeshes(_player);
        _startedAt = Time.realtimeSinceStartupAsDouble;
        _active = this;

        var playback = new GameObject("SchizoLC Derealization");
        _warning = playback.AddComponent<AudioSource>();
        _warning.playOnAwake = false;
        _warning.loop = true;
        _warning.volume = 0f;
        _warning.clip = _round.HUDSystemAlertSFX;
        var uiAudio = HUDManager.Instance != null ? HUDManager.Instance.UIAudio : null;
        if (uiAudio != null) _warning.outputAudioMixerGroup = uiAudio.outputAudioMixerGroup;
        _warning.Play();

        RenderPipelineManager.beginContextRendering += ApplyFieldOfView;
        RenderPipelineManager.endContextRendering += RestoreFieldOfViewAfterRender;
    }

    public override void LateUpdate() {
        if (_active != this) return;

        float progress = Progress;
        if (progress >= 1f || _player == null || _round == null || _round != StartOfRound.Instance ||
            _player != GameNetworkManager.Instance?.localPlayerController || !CanPlay(_player, _round)) {
            Deactivate();
            return;
        }

        if (_warning != null) _warning.volume = progress;
        MoveWorldTriangles(progress);
    }

    private void ApplyFieldOfView(ScriptableRenderContext context, List<Camera> cameras) {
        if (_player == null || _round == null || _renderCamera != null || !CanPlay(_player, _round)) return;

        var camera = _player.gameplayCamera;
        float progress = Progress;
        if (!cameras.Contains(camera) || progress >= 1f) return;

        _renderCamera = camera;
        _originalFieldOfView = camera.fieldOfView;
        camera.fieldOfView = Mathf.Min(_originalFieldOfView + AddedFieldOfView * progress, 179f);
    }

    private void RestoreFieldOfViewAfterRender(ScriptableRenderContext context, List<Camera> cameras) {
        RestoreFieldOfView();
    }

    private void RestoreFieldOfView() {
        if (_renderCamera != null) _renderCamera.fieldOfView = _originalFieldOfView;
        _renderCamera = null;
    }

    public void Deactivate() {
        if (_active != this) return;

        _active = null;
        RenderPipelineManager.beginContextRendering -= ApplyFieldOfView;
        RenderPipelineManager.endContextRendering -= RestoreFieldOfViewAfterRender;
        RestoreFieldOfView();
        RestoreWorldMeshes();
        if (_warning != null) {
            _warning.Stop();
            Object.Destroy(_warning.gameObject);
        }
        _warning = null;
        _player = null;
        _round = null;
    }

    public override void Dispose() { Deactivate(); }

    [HarmonyPatch(typeof(PlayerControllerB), "PlayerLookInput")]
    private static class LookPatch {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
            var scaleLook = AccessTools.Method(typeof(LookPatch), nameof(ScaleLookInput));
            foreach (var instruction in instructions) {
                yield return instruction;
                if (instruction.opcode == OpCodes.Callvirt && instruction.operand is MethodInfo reader &&
                    reader.Name == "ReadValue" && reader.ReturnType == typeof(Vector2) &&
                    reader.DeclaringType?.FullName == "UnityEngine.InputSystem.InputAction") {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, scaleLook);
                }
            }
        }

        private static Vector2 ScaleLookInput(Vector2 input, PlayerControllerB player) {
            var effect = _active;
            if (effect == null || effect._player != player) return input;

            float progress = effect.Progress;
            return progress < 1f ? input * Mathf.Lerp(1f, 0.25f, progress) : input;
        }
    }

    [HarmonyPatch(typeof(PlayerControllerB), "Update")]
    private static class MovementPatch {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
            var hindered = AccessTools.Field(typeof(PlayerControllerB), "movementHinderedPrev");
            var speed = AccessTools.Field(typeof(PlayerControllerB), nameof(PlayerControllerB.movementSpeed));
            var sprintCheck = AccessTools.Method(typeof(MovementPatch), nameof(GetSprintHindrance));
            var walkSpeed = AccessTools.Method(typeof(MovementPatch), nameof(GetMovementSpeed));
            bool patchedSprint = false;

            foreach (var instruction in instructions) {
                // The first hindrance read gates sprinting. Later reads also slow normal movement.
                if (!patchedSprint && instruction.LoadsField(hindered)) {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = sprintCheck;
                    patchedSprint = true;
                } else if (instruction.LoadsField(speed)) {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = walkSpeed;
                }
                yield return instruction;
            }
        }

        private static readonly AccessTools.FieldRef<PlayerControllerB, int> MovementHindrance =
            AccessTools.FieldRefAccess<PlayerControllerB, int>("movementHinderedPrev");

        private static int GetSprintHindrance(PlayerControllerB player) {
            var effect = _active;
            return effect != null && effect._player == player && effect.Progress < 1f ? 1 : MovementHindrance(player);
        }

        private static float GetMovementSpeed(PlayerControllerB player) {
            var effect = _active;
            if (effect == null || effect._player != player || effect.Progress >= 1f)
                return player.movementSpeed;

            return player.movementSpeed * Mathf.Lerp(1f, 0.25f, effect.Progress);
        }
    }
}
