using System.Collections;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed class HeightEffect : EffectModule, IEffect<HeightEffect.Jump> {
    private const float CheckpointWindow = 1f;
    private const float Gravity = 38f;
    private const float InitialFallSpeed = 7f;
    // Vanilla starts an uncontrolled fall at -7 and deals 100 damage below -48.5.
    private const float LethalDrop = (48.5f * 48.5f - InitialFallSpeed * InitialFallSpeed) / (2f * Gravity);
    private const float WalkOffWindow = 0.55f;
    private const float DeathDisplayTime = 2.5f;
    private const float ShipLiftAcceleration = 6f;
    private const float LandingDisplayTime = 0.2f;
    private const float MaxSimulationTime = 5f;
    private const float MaxApproachTime = 2f;
    private const float SimulationStep = 0.02f;
    private const float CollisionSkin = 0.02f;
    private const float CheckpointWalkTimeout = 3f;
    private const float WaypointSpacing = 0.3f;
    private const float WaypointTolerance = 0.2f;
    private static readonly int GameOver = Animator.StringToHash("gameOver");
    private static readonly int Revive = Animator.StringToHash("revive");
    private static readonly WaitForEndOfFrame EndOfFrame = new();
    private static readonly AccessTools.FieldRef<PlayerControllerB, bool> ForcePositionUpdate =
        AccessTools.FieldRefAccess<PlayerControllerB, bool>("updatePositionForNewlyJoinedClient");
    private static readonly AccessTools.FieldRef<PlayerControllerB, int> SpectateCollisionMask =
        AccessTools.FieldRefAccess<PlayerControllerB, int>("walkableSurfacesNoPlayersMask");
    private static HeightEffect? _active;

    private Jump _jump;
    private StartOfRound? _round;
    private Camera? _camera;
    private Animator? _deathOverlay;
    private bool _showShipDeparture;
    private Coroutine? _restoreView;
    private Transform? _renderedShip;
    private Vector3 _shipLocalPosition;
    private Vector3 _cameraLocalPosition;
    private Quaternion _cameraLocalRotation;
    private float _cameraFieldOfView;
    private float _startedAt;
    private float _replayStartedAt;
    private bool _replaying;
    private Vector3 _eyeOffset;
    private Vector3 _simulatedFeet;
    private Vector3 _previousSimulatedFeet;
    private Vector3 _approachTarget;
    private Vector3? _velocityBeforeGuard;
    private float _approachSpeed;
    private float _takeoffSpeed;
    private Vector3 _airVelocity;
    private Vector2 _airInput;
    private float _fallSpeed;
    private float _airTime;
    private float _simulationTime;
    private float _simulationRemainder;
    private float? _fallEndedAt;
    private float _walkEndedAt;
    private readonly List<Vector3> _groundedPath = new();
    private int _checkpointIndex;
    private int _nextWaypoint = -1;
    private float _checkpointDistance;

    internal static bool IsActive => _active != null;

    public override void Register(EffectRegistry registry) {
        registry.Register<Jump>("Height", EffectTrigger.Jumped,
            EffectRegistry.EffectImpact.Medium, 4f, TryPrepare, this, repeatDuringVisit: true);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(WalkInputPatch)).Patch();
        harmony.CreateClassProcessor(typeof(JumpMotionPatch)).Patch();
    }

    private bool TryPrepare(EffectContext context, out Jump jump) {
        jump = default;
        var player = context.Player;
        var round = StartOfRound.Instance;
        if (_active != null || AlmostHereEffect.IsActive || DrowningEffect.IsActive ||
            DerealizationEffect.IsActive || round == null || !player.isPlayerControlled || player.isPlayerDead ||
            player.gameplayCamera == null ||
            HUDManager.Instance == null || HUDManager.Instance.gameOverAnimator == null)
            return false;

        var controller = player.thisController;
        var velocity = Vector3.ProjectOnPlane(controller.velocity, Vector3.up);
        if (velocity.sqrMagnitude < 0.25f && player.moveInputVector.sqrMagnitude > 0.19f) {
            var direction = player.transform.right * player.moveInputVector.x +
                player.transform.forward * player.moveInputVector.y;
            velocity = direction.normalized * player.movementSpeed;
        }
        var feet = controller.bounds.center;
        feet.y = controller.bounds.min.y + 0.1f;
        int mask = round.collidersAndRoomMaskAndDefault;
        if (controller.isGrounded && !player.jetpackControls && !player.isUnderwater && !player.isSinking &&
            !player.isPlayerSliding && player.slipperyFloor <= 0f &&
            TryFindFall(feet, velocity, mask, out var lip)) {
            jump = new Jump(context, feet, lip, velocity);
            return true;
        }

        if (!context.IsForced) return false;

        // Preview the effect in place when the command is used away from a ledge.
        jump = new Jump(context, feet, feet, Vector3.zero);
        return true;
    }

    private static bool TryFindFall(Vector3 feet, Vector3 velocity, int mask, out Vector3 lip) {
        lip = feet;
        if (velocity.sqrMagnitude < 0.25f) return false;

        const float step = 0.05f;
        for (float t = step; t <= WalkOffWindow; t += step) {
            var next = feet + velocity * t;
            if (Physics.Linecast(lip + Vector3.up * 0.5f, next + Vector3.up * 0.5f,
                mask, QueryTriggerInteraction.Ignore))
                return false;

            lip = next;
            if (Physics.Raycast(next, Vector3.down, 0.55f, mask, QueryTriggerInteraction.Ignore)) continue;

            // Follow the no-jump trajectory so a lower platform or the far side can catch the fall.
            var previous = lip;
            for (float fallTime = step; fallTime <= 1.2f; fallTime += step) {
                var point = FallPosition(lip, velocity, fallTime);
                bool hitGround = Physics.Linecast(previous, point, out var ground, mask,
                    QueryTriggerInteraction.Ignore);
                if (hitGround) point = ground.point;

                if (CrossesKillVolume(previous, point)) return true;

                if (hitGround || lip.y - point.y >= LethalDrop) {
                    if (lip.y - point.y >= LethalDrop) return true;
                    break;
                }
                previous = point;
            }

            // A narrow shaft can put its far wall in the diagonal ray before the kill volume.
            var bottom = Physics.Raycast(lip, Vector3.down, out var floor, LethalDrop, mask,
                QueryTriggerInteraction.Ignore) ? floor.point : lip - Vector3.up * LethalDrop;
            float depth = lip.y - bottom.y;
            return depth >= LethalDrop - 0.01f || CrossesKillVolume(lip, bottom);
        }
        return false;
    }

    private static bool CrossesKillVolume(Vector3 start, Vector3 end) {
        var offset = end - start;
        foreach (var hit in Physics.RaycastAll(start, offset, offset.magnitude, Physics.AllLayers,
            QueryTriggerInteraction.Collide)) {
            var trigger = hit.collider.GetComponentInParent<KillLocalPlayer>();
            if (trigger != null && !trigger.justDamage) return true;
        }
        return false;
    }

    private static Vector3 FallPosition(Vector3 lip, Vector3 velocity, float time) {
        return lip + velocity * time - Vector3.up * (InitialFallSpeed * time + 0.5f * Gravity * time * time);
    }

    public void Activate(Jump jump) {
        _jump = jump;
        _round = StartOfRound.Instance;
        var player = jump.Context.Player;
        _camera = player.gameplayCamera;
        _startedAt = Time.time;
        _velocityBeforeGuard = null;
        _airInput = player.moveInputVector;
        ClearGroundedPath();
        _active = this;
        _round.playerTeleportedEvent.AddListener(OnPlayerTeleported);
        RecordCheckpoint(player);
    }

    public override void LateUpdate() {
        if (_active != this) return;

        var player = _jump.Context.Player;
        if (_round == null || !_round.shipHasLanded || _round.shipIsLeaving || player == null ||
            player.isPlayerDead || !player.isPlayerControlled || player.inSpecialInteractAnimation ||
            player.isClimbingLadder || player.isFreeCamera || _camera == null || !_camera.isActiveAndEnabled ||
            EffectContext.GetLocation(player) != _jump.Context.Location) {
            Deactivate();
            return;
        }

        if (!_replaying) {
            RecordCheckpoint(player);
            // Hand off to the simulated fall as soon as the ledge guard stops real movement.
            if (!_velocityBeforeGuard.HasValue && Time.time - _startedAt < CheckpointWindow) return;
            if (!player.thisController.isGrounded || player.isSinking || player.isUnderwater) {
                Deactivate();
                return;
            }
            _nextWaypoint = _groundedPath.Count - 1;
            var controller = player.thisController;
            _simulatedFeet = controller.bounds.center;
            _simulatedFeet.y = controller.bounds.min.y + CollisionSkin;
            _previousSimulatedFeet = _simulatedFeet;
            _eyeOffset = _camera.transform.position - _simulatedFeet;
            _approachTarget = _jump.Lip + _jump.Velocity.normalized * (2f * controller.radius);
            _airVelocity = _velocityBeforeGuard ?? Vector3.ProjectOnPlane(controller.velocity, Vector3.up);
            _approachSpeed = _airVelocity.magnitude;
            _takeoffSpeed = 0f;
            _fallSpeed = InitialFallSpeed;
            _airTime = 0f;
            _simulationTime = 0f;
            _simulationRemainder = 0f;
            _fallEndedAt = null;
            _replaying = true;
            _replayStartedAt = Time.time;
        }

        float elapsed = Time.time - _replayStartedAt;
        if (_nextWaypoint >= 0 && elapsed >= CheckpointWalkTimeout) StopWalking(player);
        AdvanceFall(player);
        if (_fallEndedAt is float endedAt && _nextWaypoint < 0) {
            // Give the death screen its full hold once the checkpoint view is ready.
            bool showedDeathScreen = _deathOverlay != null;
            float holdStartedAt = showedDeathScreen ? Mathf.Max(endedAt, _walkEndedAt) : endedAt;
            float holdDuration = showedDeathScreen ? DeathDisplayTime : LandingDisplayTime;
            if (Time.time - holdStartedAt >= holdDuration) {
                EffectRuntime.Current?.BlinkOnReturn();
                Deactivate();
                return;
            }
        }

        ShowFallView();
    }

    private void AdvanceFall(PlayerControllerB player) {
        if (_fallEndedAt.HasValue) return;

        _simulationRemainder += Mathf.Min(Time.deltaTime, 0.1f);
        var controller = player.thisController;
        float radius = Mathf.Max(0.05f, controller.radius - controller.skinWidth);
        float height = Mathf.Max(2f * radius, controller.height - controller.skinWidth);
        float moveSpeed = player.movementSpeed / Mathf.Max(1f, player.carryWeight);
        var move = Vector3.ClampMagnitude(player.transform.right * _airInput.x +
            player.transform.forward * _airInput.y, 1f);

        while (_simulationRemainder >= SimulationStep && !_fallEndedAt.HasValue) {
            _simulationRemainder -= SimulationStep;
            _simulationTime += SimulationStep;
            _previousSimulatedFeet = _simulatedFeet;
            bool grounded = _airTime == 0f;
            if (grounded) {
                float speed = Mathf.Max(moveSpeed, _approachSpeed);
                var targetVelocity = move * speed;
                if (_jump.Velocity != Vector3.zero && move.sqrMagnitude < 0.19f) {
                    var approach = Vector3.ProjectOnPlane(_approachTarget - _simulatedFeet, Vector3.up);
                    targetVelocity = Vector3.ClampMagnitude(approach / SimulationStep, speed);
                }
                _airVelocity = Vector3.MoveTowards(_airVelocity, targetVelocity, 10f * speed * SimulationStep);
            } else if (move.sqrMagnitude > 0.01f) {
                // Air steering can change direction without clamping a running takeoff to walking speed.
                var targetVelocity = move.normalized * Mathf.Max(_takeoffSpeed, moveSpeed * move.magnitude);
                _airVelocity = Vector3.MoveTowards(_airVelocity, targetVelocity, 1.33f * moveSpeed * SimulationStep);
            }
            var horizontal = _airVelocity * SimulationStep;
            if (SweepBody(horizontal, radius, height, out var wall)) {
                var slide = Vector3.ProjectOnPlane(_airVelocity, wall.normal);
                _airVelocity = Vector3.ProjectOnPlane(slide, Vector3.up);
            }
            if (_fallEndedAt.HasValue) break;

            if (!grounded) _fallSpeed += Gravity * SimulationStep;
            var down = Vector3.down * (Mathf.Min(150f, _fallSpeed) * SimulationStep);
            bool hasSupport = SweepBody(down, radius, height, out var floor) && floor.normal.y > 0.45f;
            if (_fallEndedAt.HasValue) break;

            if (hasSupport) {
                if (_airTime >= 0.1f) {
                    FinishFall(IsLethalImpact(player, _fallSpeed));
                    break;
                }
                _airTime = 0f;
                _fallSpeed = InitialFallSpeed;
            } else {
                if (grounded) _takeoffSpeed = _airVelocity.magnitude;
                _airTime += SimulationStep;
            }

            if ((hasSupport && _simulationTime >= MaxApproachTime) || _simulationTime >= MaxSimulationTime)
                FinishFall(false);
        }
    }

    private bool SweepBody(Vector3 displacement, float radius, float height, out RaycastHit surface) {
        surface = default;
        float distance = displacement.magnitude;
        if (distance <= 0f) return false;

        var direction = displacement / distance;
        var bottom = _simulatedFeet + Vector3.up * radius;
        var top = _simulatedFeet + Vector3.up * (height - radius);
        int mask = _round!.collidersAndRoomMaskAndDefault;
        bool collided = Physics.CapsuleCast(bottom, top, radius, direction, out surface,
            distance + CollisionSkin, mask, QueryTriggerInteraction.Ignore);
        float travel = collided ? Mathf.Clamp(surface.distance - CollisionSkin, 0f, distance) : distance;

        var player = _jump.Context.Player;
        if (player.AllowPlayerDeath()) {
            foreach (var hit in Physics.CapsuleCastAll(bottom, top, radius, direction, travel,
                Physics.AllLayers, QueryTriggerInteraction.Collide)) {
                var trigger = hit.collider.GetComponentInParent<KillLocalPlayer>();
                if (trigger == null || trigger.justDamage ||
                    (trigger.disallowKillingInShip && (player.isInsideFactory || player.isInHangarShipRoom)))
                    continue;

                _simulatedFeet += direction * hit.distance;
                FinishFall(true);
                return collided;
            }
        }

        _simulatedFeet += direction * travel;
        return collided;
    }

    private static bool IsLethalImpact(PlayerControllerB player, float speed) {
        if (!player.AllowPlayerDeath() || player.isSpeedCheating) return false;

        int damage = speed > 48.5f ? 100 : speed > 45f ? 80 : speed > 40f ? 50 : speed > 38f ? 30 : 0;
        return damage >= player.health && (damage >= 50 || player.criticallyInjured);
    }

    private void FinishFall(bool lethal) {
        _fallEndedAt = Time.time;
        var hud = HUDManager.Instance;
        if (!lethal || hud == null || hud.gameOverAnimator == null) return;

        _showShipDeparture = true;
        var localPlayer = _jump.Context.Player;
        foreach (var player in _round!.allPlayerScripts) {
            if (player != null && player != localPlayer && player.isPlayerControlled && !player.isPlayerDead) {
                _showShipDeparture = false;
                break;
            }
        }

        _deathOverlay = hud.gameOverAnimator;
        _deathOverlay.ResetTrigger(Revive);
        _deathOverlay.SetTrigger(GameOver);
        hud.UIAudio.PlayOneShot(_round!.playerFallDeath);
    }

    private void RecordCheckpoint(PlayerControllerB player) {
        if (!player.thisController.isGrounded || player.isSinking || player.isUnderwater) {
            // A grounded path cannot be retraced across the airborne part of the jump.
            ClearGroundedPath();
            return;
        }

        var position = player.transform.position;
        if (_groundedPath.Count > 0 &&
            (position - _groundedPath[_groundedPath.Count - 1]).sqrMagnitude < WaypointSpacing * WaypointSpacing)
            return;

        _groundedPath.Add(position);
        var travel = Vector3.ProjectOnPlane(position - _jump.Feet, Vector3.up);
        float distance = _jump.Velocity == Vector3.zero ? travel.sqrMagnitude :
            Vector3.Dot(travel, _jump.Velocity.normalized);
        if (distance <= _checkpointDistance) return;

        _checkpointIndex = _groundedPath.Count - 1;
        _checkpointDistance = distance;
    }

    private void ClearGroundedPath() {
        _groundedPath.Clear();
        _checkpointIndex = 0;
        _checkpointDistance = float.NegativeInfinity;
    }

    private void ShowFallView() {
        if (_restoreView != null) {
            _round!.StopCoroutine(_restoreView);
            RestoreView();
        }

        var cameraTransform = _camera!.transform;
        _cameraLocalPosition = cameraTransform.localPosition;
        _cameraLocalRotation = cameraTransform.localRotation;
        _cameraFieldOfView = _camera.fieldOfView;
        if (_deathOverlay != null) {
            ShowDeathView(cameraTransform);
        } else {
            var feet = _fallEndedAt.HasValue ? _simulatedFeet :
                Vector3.Lerp(_previousSimulatedFeet, _simulatedFeet, _simulationRemainder / SimulationStep);
            cameraTransform.position = feet + _eyeOffset;
        }
        _restoreView = _round!.StartCoroutine(RestoreViewAfterRendering());
    }

    private void ShowDeathView(Transform cameraTransform) {
        var spectateCamera = _round!.spectateCamera;
        if (spectateCamera != null) _camera!.fieldOfView = spectateCamera.fieldOfView;
        if (_showShipDeparture && _round.shipAnimator != null && _round.gameOverCameraHandle != null) {
            ShowShipDeparture(cameraTransform);
            return;
        }

        // Use the simulated impact in place of the ragdoll pivot used by vanilla.
        var pivot = _simulatedFeet + Vector3.up * 0.45f;
        var ray = new Ray(pivot, -cameraTransform.forward);
        float distance = Physics.Raycast(ray, out var hit, 1.4f, SpectateCollisionMask(_jump.Context.Player),
            QueryTriggerInteraction.Ignore) ? Mathf.Max(CollisionSkin, hit.distance - 0.25f) : 1.3f;
        cameraTransform.position = ray.GetPoint(distance);
        cameraTransform.LookAt(pivot);
    }

    private void ShowShipDeparture(Transform cameraTransform) {
        // Offset the ship only for rendering so its departure animation and events stay idle.
        _renderedShip = _round!.shipAnimator.transform;
        _shipLocalPosition = _renderedShip.localPosition;
        float elapsed = Time.time - _fallEndedAt!.Value;
        _renderedShip.position += Vector3.up * (0.5f * ShipLiftAcceleration * elapsed * elapsed);

        var handle = _round.gameOverCameraHandle;
        cameraTransform.SetPositionAndRotation(handle.position, handle.rotation);
    }

    private IEnumerator RestoreViewAfterRendering() {
        yield return EndOfFrame;
        RestoreView();
    }

    private void RestoreView() {
        if (_renderedShip != null) _renderedShip.localPosition = _shipLocalPosition;
        _renderedShip = null;
        if (_camera != null) {
            _camera.transform.SetLocalPositionAndRotation(_cameraLocalPosition, _cameraLocalRotation);
            _camera.fieldOfView = _cameraFieldOfView;
        }
        _restoreView = null;
    }

    private bool HasGroundAhead(PlayerControllerB player, Vector3 direction) {
        var controller = player.thisController;
        var feet = controller.bounds.center;
        feet.y = controller.bounds.min.y + 0.35f;
        float lookAhead = Mathf.Max(controller.radius, controller.velocity.magnitude * Time.deltaTime);
        var ahead = feet + direction.normalized * lookAhead;
        return controller.isGrounded && !player.isSinking && !player.isUnderwater && !player.jetpackControls &&
            Physics.Raycast(ahead, Vector3.down, 0.65f, _round!.collidersAndRoomMaskAndDefault,
                QueryTriggerInteraction.Ignore);
    }

    private Vector2 GetWalkInput(PlayerControllerB player) {
        var position = player.transform.position;
        while (_nextWaypoint >= _checkpointIndex) {
            var offset = _groundedPath[_nextWaypoint] - position;
            var direction = Vector3.ProjectOnPlane(offset, Vector3.up);
            if (direction.sqrMagnitude <= WaypointTolerance * WaypointTolerance && Mathf.Abs(offset.y) < 0.45f) {
                _nextWaypoint--;
                continue;
            }

            if (!HasGroundAhead(player, direction)) break;

            direction.Normalize();
            return 0.65f * new Vector2(Vector3.Dot(direction, player.transform.right),
                Vector3.Dot(direction, player.transform.forward));
        }

        StopWalking(player);
        return Vector2.zero;
    }

    private void StopWalking(PlayerControllerB player) {
        _nextWaypoint = -1;
        _walkEndedAt = Time.time;
        ForcePositionUpdate(player) = true;
    }

    private void OnPlayerTeleported(PlayerControllerB player) {
        if (player == _jump.Context.Player) Deactivate();
    }

    public void Deactivate() {
        if (_active != this) return;

        _active = null;
        if (_round != null) _round.playerTeleportedEvent.RemoveListener(OnPlayerTeleported);
        if (_restoreView != null) {
            if (_round != null) _round.StopCoroutine(_restoreView);
            RestoreView();
        }
        if (_deathOverlay != null) {
            _deathOverlay.ResetTrigger(GameOver);
            var player = _jump.Context.Player;
            if (player != null && !player.isPlayerDead) _deathOverlay.SetTrigger(Revive);
        }
        _round = null;
        _camera = null;
        _deathOverlay = null;
        _showShipDeparture = false;
        _replaying = false;
        _nextWaypoint = -1;
        ClearGroundedPath();
    }

    private static HeightEffect? ForPlayer(PlayerControllerB player) {
        return _active is { } effect && player == effect._jump.Context.Player ? effect : null;
    }

    // Vanilla processes the walking animation and position sync from this input.
    [HarmonyPatch(typeof(PlayerControllerB), "SetFaceUnderwaterFilters")]
    private static class WalkInputPatch {
        private static void Postfix(PlayerControllerB __instance, ref Vector3 ___walkForce) {
            var effect = ForPlayer(__instance);
            if (effect == null) return;

            effect._airInput = __instance.moveInputVector;
            if (effect._replaying) {
                bool canWalk = effect._nextWaypoint >= 0 && !__instance.disableMoveInput &&
                    !__instance.isTypingChat && !__instance.quickMenuManager.isMenuOpen;
                __instance.moveInputVector = canWalk ? effect.GetWalkInput(__instance) : Vector2.zero;
                if (!canWalk || effect._nextWaypoint < 0) ___walkForce = Vector3.zero;
                return;
            }

            var input = __instance.moveInputVector;
            var direction = __instance.transform.right * input.x + __instance.transform.forward * input.y;
            bool hasGroundInTravelDirection = effect.HasGroundAhead(__instance, ___walkForce);
            bool hasGroundInInputDirection = effect.HasGroundAhead(__instance, direction);
            if (!hasGroundInTravelDirection || !hasGroundInInputDirection) {
                var velocity = Vector3.ProjectOnPlane(__instance.thisController.velocity, Vector3.up);
                effect._velocityBeforeGuard ??= velocity.sqrMagnitude > 0.04f ? velocity : effect._jump.Velocity;
                ___walkForce = Vector3.zero;
            } else if (input.sqrMagnitude > 0.19f) {
                effect._velocityBeforeGuard = null;
            }

            if (!hasGroundInInputDirection) {
                __instance.moveInputVector = Vector2.zero;
            }
        }
    }

    internal static bool BlocksJump(PlayerControllerB player) { return ForPlayer(player) != null; }

    // The accepted jump raises PlayerJumpEvent just before vanilla creates its motion coroutine.
    [HarmonyPatch(typeof(PlayerControllerB), "PlayerJump")]
    private static class JumpMotionPatch {
        private static bool Prefix(PlayerControllerB __instance, ref bool ___isJumping, ref IEnumerator __result) {
            if (ForPlayer(__instance) == null) return true;

            ___isJumping = false;
            __result = StayOnGround();
            return false;
        }

        private static IEnumerator StayOnGround() { yield break; }
    }

    internal readonly struct Jump {
        public Jump(EffectContext context, Vector3 feet, Vector3 lip, Vector3 velocity) {
            Context = context;
            Feet = feet;
            Lip = lip;
            Velocity = velocity;
        }

        public EffectContext Context { get; }
        public Vector3 Feet { get; }
        public Vector3 Lip { get; }
        public Vector3 Velocity { get; }
    }
}
