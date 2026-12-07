using System.Collections;
using System.Collections.Generic;
using System.Reflection.Emit;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SchizoLC;

internal sealed class AlmostHereEffect : EffectModule, IEffect<AlmostHereEffect.Approach> {
    private const float Duration = 2f;
    private const float MinimumActivationRange = 3f;
    private const float ApproachRange = 4f;
    private const float FacingThreshold = 0.766f; // cos(40 degrees)
    private const float DoorSurfaceTolerance = 0.2f;
    private const float InteractionMargin = 0.25f;
    private const float BrakingDistance = 1.5f;
    private const float EnemyRadius = 7.7f;
    private const float AddedFieldOfView = 20f;
    private const float RollDegrees = 15f;
    private static readonly WaitForEndOfFrame EndOfFrame = new();
    private static AlmostHereEffect? _instance;
    private static AlmostHereEffect? _active;

    private readonly EffectTrigger _approachedExit = new();
    private EntranceTeleport[]? _entrances;
    private EntranceTeleport? _facedExit;
    private Collider? _facedDoor;
    private Approach _approach;
    private StartOfRound? _round;
    private Camera? _camera;
    private AudioSource? _sound;
    private float _startedAt;
    private Quaternion _startingRotation;
    private float _startingFieldOfView;
    private Coroutine? _restoreView;
    private Quaternion _cameraLocalRotation;
    private float _cameraFieldOfView;
    private Transform? _visor;
    private Vector3 _visorLocalPosition;
    private Quaternion _visorLocalRotation;

    internal static bool IsActive => _active != null;
    internal static bool IsTeleporting { get; private set; }

    public override void Register(EffectRegistry registry) {
        registry.Register<Approach>("AlmostHere", _approachedExit,
            EffectRegistry.EffectImpact.Low, 2f, TryPrepare, this, repeatDuringVisit: true);
    }

    public override void InstallPatches(Harmony harmony) {
        _instance = this;
        harmony.CreateClassProcessor(typeof(ApproachInputPatch)).Patch();
        harmony.CreateClassProcessor(typeof(MovementPatch)).Patch();
        harmony.CreateClassProcessor(typeof(EntranceUsePatch)).Patch();
    }

    private static bool CanControl(PlayerControllerB player, StartOfRound round) {
        return round.shipHasLanded && !round.shipIsLeaving && !player.isPlayerDead && player.isPlayerControlled &&
            !player.inSpecialInteractAnimation && !player.isClimbingLadder && !player.isFreeCamera &&
            !player.jetpackControls && player.inAnimationWithEnemy == null &&
            player.gameplayCamera != null && player.gameplayCamera == round.activeCamera;
    }

    private void TrackApproach(PlayerControllerB player) {
        var round = StartOfRound.Instance;
        if (!player.isInsideFactory) _entrances = null;
        if (_active != null || HeightEffect.IsActive || DrowningEffect.IsActive ||
            DerealizationEffect.IsActive || round == null || !CanControl(player, round) ||
            !player.isInsideFactory || player.moveInputVector.y < 0.2f) {
            _facedExit = null;
            _facedDoor = null;
            return;
        }

        var door = FindApproachedExit(player, round, out var exit);
        if (exit == _facedExit) return;

        _facedExit = null;
        _facedDoor = null;
        var manager = RoundManager.Instance;
        if (door == null || manager == null) return;

        foreach (var enemy in manager.SpawnedEnemies) {
            if (enemy != null && !enemy.isEnemyDead &&
                (enemy.transform.position - player.transform.position).sqrMagnitude < EnemyRadius * EnemyRadius)
                return;
        }

        _facedExit = exit;
        _facedDoor = door;
        _approachedExit.Fire(new EffectContext(player));
    }

    private Collider? FindApproachedExit(PlayerControllerB player, StartOfRound round, out EntranceTeleport? exit) {
        exit = null;
        Collider? nearestDoor = null;
        var view = player.gameplayCamera.transform;
        var eye = view.position;
        var move = player.transform.right * player.moveInputVector.x +
            player.transform.forward * player.moveInputVector.y;
        float range = player.grabDistance + ApproachRange;
        float nearestDistance = range * range;

        _entrances ??= Object.FindObjectsOfType<EntranceTeleport>();
        foreach (var entrance in _entrances) {
            if (entrance == null || !entrance.isActiveAndEnabled || entrance.isEntranceToBuilding ||
                MainlessEffect.HidesEntrance(entrance) ||
                !entrance.TryGetComponent<Collider>(out var door) || !door.enabled) continue;

            var bounds = door.bounds;
            float distance = bounds.SqrDistance(eye);
            var offset = bounds.center - eye;
            var direction = offset.normalized;
            if (distance < MinimumActivationRange * MinimumActivationRange || distance >= nearestDistance ||
                Vector3.Dot(view.forward, direction) < FacingThreshold ||
                Vector3.Dot(move, offset) <= 0f) continue;

            // Stop the visibility ray just short of the door so its own geometry does not hide it.
            if (bounds.IntersectRay(new Ray(eye, direction), out float surfaceDistance) &&
                surfaceDistance > DoorSurfaceTolerance &&
                Physics.Raycast(eye, direction, surfaceDistance - DoorSurfaceTolerance,
                    round.collidersAndRoomMaskAndDefault, QueryTriggerInteraction.Ignore))
                continue;

            exit = entrance;
            nearestDoor = door;
            nearestDistance = distance;
        }

        return nearestDoor;
    }

    private bool TryPrepare(EffectContext context, out Approach approach) {
        approach = default;
        var player = context.Player;
        var round = StartOfRound.Instance;
        if (_active != null || HeightEffect.IsActive || DrowningEffect.IsActive ||
            DerealizationEffect.IsActive || round == null || !CanControl(player, round))
            return false;

        if (context.IsForced) {
            // A command can use the nearest working entrance on the player's current side of the facility.
            float nearestDistance = float.PositiveInfinity;
            var eye = player.gameplayCamera.transform.position;
            foreach (var entrance in Object.FindObjectsOfType<EntranceTeleport>()) {
                if (entrance.isEntranceToBuilding == player.isInsideFactory || MainlessEffect.HidesEntrance(entrance) ||
                    !entrance.TryGetComponent<Collider>(out var door) || !door.enabled) continue;

                float distance = door.bounds.SqrDistance(eye);
                if (distance >= nearestDistance || !HasDestination(entrance)) continue;

                nearestDistance = distance;
                approach = new Approach(player, entrance, door);
            }
            return approach.Entrance != null;
        }

        if (_facedDoor == null || _facedExit == null || !HasDestination(_facedExit)) return false;

        approach = new Approach(player, _facedExit, _facedDoor);
        return true;
    }

    private static bool HasDestination(EntranceTeleport entrance) {
        return entrance.FindExitPoint() && entrance.exitScript != null && entrance.exitScript.entrancePoint != null;
    }

    public void Activate(Approach approach) {
        _approach = approach;
        _round = StartOfRound.Instance;
        _camera = approach.Player.gameplayCamera;
        _startingRotation = _camera.transform.rotation;
        _startingFieldOfView = _camera.fieldOfView;
        _startedAt = Time.time;
        _active = this;
        _round.playerTeleportedEvent.AddListener(OnPlayerTeleported);
        RenderPipelineManager.beginContextRendering += ApplyView;
        PlaySound();
    }

    private void PlaySound() {
        var soundManager = SoundManager.Instance;
        var fearAudio = soundManager != null ? soundManager.lowAction : null;
        if (fearAudio == null || fearAudio.clip == null) return;

        var hud = HUDManager.Instance;
        var uiAudio = hud != null ? hud.UIAudio : null;
        var sound = new GameObject("SchizoLC Almost Here Sound");
        _sound = sound.AddComponent<AudioSource>();
        _sound.playOnAwake = false;
        _sound.spatialBlend = 0f;
        _sound.reverbZoneMix = 0f;
        _sound.outputAudioMixerGroup = uiAudio != null ? uiAudio.outputAudioMixerGroup : fearAudio.outputAudioMixerGroup;
        _sound.volume = 0.9f;
        _sound.loop = true;
        _sound.clip = fearAudio.clip;
        _sound.Play();
    }

    private float Progress => Mathf.Clamp01((Time.time - _startedAt) / Duration);

    public override void LateUpdate() {
        if (_active != this) return;

        var player = _approach.Player;
        var entrance = _approach.Entrance;
        if (_round == null || player == null || _camera == null || entrance == null ||
            _approach.Door == null || !_approach.Door.enabled || !entrance.isActiveAndEnabled ||
            MainlessEffect.HidesEntrance(entrance) ||
            !CanControl(player, _round) || player.isInsideFactory == entrance.isEntranceToBuilding) {
            Deactivate();
            return;
        }

        float progress = Progress;
        if (progress >= 1f) {
            Deactivate();
            if (HasDestination(entrance)) {
                IsTeleporting = true;
                try {
                    entrance.TeleportPlayer();
                } finally {
                    IsTeleporting = false;
                }
            }
            return;
        }

        if (_restoreView != null) {
            _round.StopCoroutine(_restoreView);
            RestoreView();
        }
    }

    private void ApplyView(ScriptableRenderContext context, List<Camera> cameras) {
        var camera = _camera;
        if (camera == null || !cameras.Contains(camera) || _round == null || _approach.Door == null ||
            _approach.Player == null || _restoreView != null) return;

        // Apply the offset after the vanilla visor update and before HDRP builds the camera view.
        float progress = Progress;
        var view = camera.transform;
        var originalRotation = view.rotation;
        _cameraLocalRotation = view.localRotation;
        _cameraFieldOfView = camera.fieldOfView;
        var target = _approach.Door.bounds.center;
        target.y = view.position.y;
        var direction = target - view.position;
        if (direction.sqrMagnitude > 0.001f) {
            var facingExit = Quaternion.LookRotation(direction);
            var rotation = Quaternion.Lerp(_startingRotation, facingExit, progress) *
                Quaternion.AngleAxis(progress * RollDegrees, Vector3.forward);
            _visor = _approach.Player.localVisor;
            if (_visor != null && !_visor.IsChildOf(view)) {
                _visorLocalPosition = _visor.localPosition;
                _visorLocalRotation = _visor.localRotation;
                var offset = rotation * Quaternion.Inverse(originalRotation);
                _visor.SetPositionAndRotation(view.position + offset * (_visor.position - view.position),
                    offset * _visor.rotation);
            } else {
                _visor = null;
            }
            view.rotation = rotation;
        }
        camera.fieldOfView = _startingFieldOfView + progress * AddedFieldOfView;
        _restoreView = _round.StartCoroutine(RestoreViewAfterRendering());
    }

    private IEnumerator RestoreViewAfterRendering() {
        yield return EndOfFrame;
        RestoreView();
    }

    private void RestoreView() {
        if (_camera != null) {
            _camera.transform.localRotation = _cameraLocalRotation;
            _camera.fieldOfView = _cameraFieldOfView;
        }
        if (_visor != null) {
            _visor.localPosition = _visorLocalPosition;
            _visor.localRotation = _visorLocalRotation;
        }
        _visor = null;
        _restoreView = null;
    }

    private void OnPlayerTeleported(PlayerControllerB player) {
        if (player == _approach.Player) Deactivate();
    }

    public void Deactivate() {
        _entrances = null;
        _facedExit = null;
        _facedDoor = null;
        if (_active != this) return;

        _active = null;
        RenderPipelineManager.beginContextRendering -= ApplyView;
        if (_sound != null) {
            _sound.Stop();
            Object.Destroy(_sound.gameObject);
        }
        _sound = null;
        if (_round != null) _round.playerTeleportedEvent.RemoveListener(OnPlayerTeleported);
        if (_restoreView != null) {
            if (_round != null) _round.StopCoroutine(_restoreView);
            RestoreView();
        }
        _approach = default;
        _camera = null;
        _round = null;
    }

    public override void Dispose() {
        Deactivate();
        if (_instance == this) _instance = null;
    }

    [HarmonyPatch(typeof(PlayerControllerB), "SetFaceUnderwaterFilters")]
    private static class ApproachInputPatch {
        private static void Postfix(PlayerControllerB __instance) {
            if (__instance == GameNetworkManager.Instance?.localPlayerController)
                _instance?.TrackApproach(__instance);
        }
    }

    [HarmonyPatch(typeof(PlayerControllerB), "Update")]
    private static class MovementPatch {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
            var move = AccessTools.Method(typeof(CharacterController), nameof(CharacterController.Move));
            var limit = AccessTools.Method(typeof(MovementPatch), nameof(Move));
            foreach (var instruction in instructions) {
                if (instruction.Calls(move)) {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = limit;
                }
                yield return instruction;
            }
        }

        private static CollisionFlags Move(CharacterController controller, Vector3 motion) {
            var effect = _active;
            if (effect == null || effect._approach.Player == null || effect._approach.Player.thisController != controller ||
                effect._camera == null || effect._approach.Door == null)
                return controller.Move(motion);

            var horizontal = new Vector3(motion.x, 0f, motion.z) * (1f - effect.Progress);
            var eye = effect._camera.transform.position;
            var toDoor = effect._approach.Door.bounds.ClosestPoint(eye) - eye;
            float clearance = Mathf.Max(0f, toDoor.magnitude - effect._approach.Player.grabDistance - InteractionMargin);
            toDoor.y = 0f;
            var towardDoor = toDoor.normalized;
            float approachStep = Vector3.Dot(horizontal, towardDoor);
            if (approachStep > 0f) {
                // Ease toward zero at the boundary while leaving sideways and outward motion free to slow over time.
                float proximity = 1f - Mathf.Clamp01(clearance / BrakingDistance);
                float allowedStep = Mathf.Min(approachStep * (1f - proximity * proximity), clearance);
                horizontal -= towardDoor * (approachStep - allowedStep);
            }
            return controller.Move(new Vector3(horizontal.x, motion.y, horizontal.z));
        }
    }

    internal static bool BlocksJump(PlayerControllerB player) {
        return _active != null && _active._approach.Player == player;
    }

    [HarmonyPatch(typeof(EntranceTeleport), nameof(EntranceTeleport.TeleportPlayer))]
    private static class EntranceUsePatch {
        private static bool Prefix(EntranceTeleport __instance) {
            return _active == null || _active._approach.Entrance != __instance;
        }
    }

    internal readonly struct Approach {
        public Approach(PlayerControllerB player, EntranceTeleport entrance, Collider door) {
            Player = player;
            Entrance = entrance;
            Door = door;
        }

        public PlayerControllerB Player { get; }
        public EntranceTeleport Entrance { get; }
        public Collider Door { get; }
    }
}
