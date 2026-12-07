using System;
using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed class HitWhoEffect : EffectModule, IEffect<HitWhoEffect.ShovelHit> {
    private const float CastOffset = -0.35f;
    private const float CastRadius = 0.8f;
    private const float CastDistance = 1.5f;
    private const int ShovelHitId = 1;
    private const int UtilitySlot = 50;
    private const float WindupDuration = 0.35f;
    private const float SwingDuration = 0.13f;
    private const float RecoveryDuration = 0.3f;

    private static readonly int ReelUpAnimation = Animator.StringToHash("HoldingItemsBothHands.ShovelReelUp");
    private static readonly int SwingAnimation = Animator.StringToHash("HoldingItemsBothHands.HitShovel");
    private static readonly int ImpactAnimation = Animator.StringToHash("HoldingItemsBothHands.HitShovelCollide");
    private static readonly AccessTools.FieldRef<Shovel, int> ShovelMask =
        AccessTools.FieldRefAccess<Shovel, int>("shovelMask");
    private static readonly AccessTools.FieldRef<PlayerControllerB, float> CameraUp =
        AccessTools.FieldRefAccess<PlayerControllerB, float>("cameraUp");
    private static readonly Action<PlayerControllerB, int> SyncSlot =
        AccessTools.MethodDelegate<Action<PlayerControllerB, int>>(
            AccessTools.Method(typeof(PlayerControllerB), "SwitchToSlotServerRpc"));
    private static readonly Action<PlayerControllerB, short, short> SyncRotation =
        AccessTools.MethodDelegate<Action<PlayerControllerB, short, short>>(
            AccessTools.Method(typeof(PlayerControllerB), "UpdatePlayerRotationServerRpc"));
    private static readonly Action<PlayerControllerB, int, float> SyncAnimation =
        AccessTools.MethodDelegate<Action<PlayerControllerB, int, float>>(
            AccessTools.Method(typeof(PlayerControllerB), "UpdatePlayerAnimationServerRpc"));

    private static HitWhoEffect? _active;
    private ShovelHit _hit;
    private int _originalSlot;
    private short _pitch;
    private short _yaw;
    private double _nextPhaseAt;
    private Phase _phase;

    public override void Register(EffectRegistry registry) {
        registry.Register<ShovelHit>("HitWho", EffectTrigger.MoonHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Medium, 3f, TryPrepare, this, repeatDuringVisit: true);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(FacingPatch)).Patch();
        harmony.CreateClassProcessor(typeof(InventoryChangePatch)).Patch();
        harmony.CreateClassProcessor(typeof(ItemUsePatch)).Patch();
    }

    private static bool TryPrepare(EffectContext context, out ShovelHit hit) {
        hit = default;
        var player = context.Player;
        var round = StartOfRound.Instance;
        if (_active != null || round == null || round.shipIsLeaving || !CanSwing(player)) return false;

        int slot = FindShovelSlot(player);
        if (GetSlot(player, slot) is not Shovel shovel || shovel == null || !shovel.IsSpawned ||
            !shovel.IsOwner || shovel.reelingUp)
            return false;

        var camera = player.gameplayCamera.transform;
        PlayerControllerB? target = null;
        float nearestDistance = float.PositiveInfinity;
        foreach (var candidate in CastSwing(camera.position, camera.rotation, shovel)) {
            if (candidate.distance >= nearestDistance ||
                !candidate.transform.TryGetComponent<PlayerControllerB>(out var teammate) ||
                !IsTarget(player, teammate) || IsObstructed(camera.position, candidate, round))
                continue;

            target = teammate;
            nearestDistance = candidate.distance;
        }

        if (target == null) return false;
        hit = new ShovelHit(player, target, shovel, slot);
        return true;
    }

    private static bool CanSwing(PlayerControllerB player) {
        return player != null && player.IsSpawned && player.IsOwner && player.isPlayerControlled &&
            !player.isPlayerDead && !player.twoHanded && !player.activatingItem &&
            !player.isGrabbingObjectAnimation && !player.inSpecialInteractAnimation &&
            !player.inVehicleAnimation && !player.isClimbingLadder && !player.jetpackControls &&
            !player.disablingJetpackControls &&
            !player.disableSyncInAnimation && !Inventory.IsThrowingOrWaitingToDrop(player) &&
            player.gameplayCamera != null && player.thisPlayerBody != null && player.playerBodyAnimator != null;
    }

    private static bool IsTarget(PlayerControllerB player, PlayerControllerB teammate) {
        return teammate != null && teammate != player && teammate.IsSpawned && teammate.isPlayerControlled &&
            !teammate.isPlayerDead && !SoloEffect.HidesPlayerLocally(teammate) && !WhereEffect.HidesPlayer(teammate);
    }

    private static RaycastHit[] CastSwing(Vector3 position, Quaternion rotation, Shovel shovel) {
        var origin = position + rotation * Vector3.right * CastOffset;
        return Physics.SphereCastAll(origin, CastRadius, rotation * Vector3.forward, CastDistance,
            ShovelMask(shovel), QueryTriggerInteraction.Collide);
    }

    private static bool IsObstructed(Vector3 origin, RaycastHit hit, StartOfRound round) {
        // Unity reports a zero point when the cast starts inside the collider.
        return hit.point != Vector3.zero &&
            Physics.Linecast(origin, hit.point, round.collidersAndRoomMaskAndDefault, QueryTriggerInteraction.Ignore);
    }

    private static int FindShovelSlot(PlayerControllerB player) {
        if (GetSlot(player, player.currentItemSlot) is Shovel held && held != null) return player.currentItemSlot;
        if (player.ItemSlots != null) {
            for (int slot = 0; slot < player.ItemSlots.Length; slot++) {
                if (player.ItemSlots[slot] is Shovel shovel && shovel != null) return slot;
            }
        }
        return player.ItemOnlySlot is Shovel utilityShovel && utilityShovel != null ? UtilitySlot : -1;
    }

    private static GrabbableObject? GetSlot(PlayerControllerB player, int slot) {
        if (slot == UtilitySlot) return player.ItemOnlySlot;
        return player.ItemSlots != null && slot >= 0 && slot < player.ItemSlots.Length ? player.ItemSlots[slot] : null;
    }

    public void Activate(ShovelHit hit) {
        _hit = hit;
        _originalSlot = hit.Attacker.currentItemSlot;
        _phase = Phase.Windup;
        _nextPhaseAt = Time.realtimeSinceStartupAsDouble + WindupDuration;
        _active = this;

        // The vanilla RPCs apply equipment, facing and animation to non-owners only.
        if (hit.Slot != _originalSlot) SyncSlot(hit.Attacker, hit.Slot);
        FaceTarget();
        PlayAnimation(ReelUpAnimation);
        hit.Shovel.ReelUpSFXServerRpc();
    }

    public override void LateUpdate() {
        if (_active != this) return;

        var round = StartOfRound.Instance;
        var player = _hit.Attacker;
        if (round == null || !round.shipHasLanded || round.shipIsLeaving || !CanSwing(player) ||
            player.currentItemSlot != _originalSlot || _hit.Shovel == null || !_hit.Shovel.IsSpawned ||
            !_hit.Shovel.IsOwner || _hit.Shovel.reelingUp || GetSlot(player, _hit.Slot) != _hit.Shovel) {
            Deactivate();
            return;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        if (now < _nextPhaseAt) return;

        if (_phase == Phase.Recovery || !IsTarget(player, _hit.Target)) {
            Deactivate();
            return;
        }

        var aim = FaceTarget();
        if (_phase == Phase.Windup) {
            PlayAnimation(SwingAnimation);
            _phase = Phase.Swing;
            _nextPhaseAt = now + SwingDuration;
            return;
        }

        var origin = player.gameplayCamera.transform.position;
        foreach (var candidate in CastSwing(origin, aim, _hit.Shovel)) {
            if (candidate.transform.GetComponent<PlayerControllerB>() != _hit.Target ||
                IsObstructed(origin, candidate, round))
                continue;

            if (((IHittable)_hit.Target).Hit(_hit.Shovel.shovelHitForce, aim * Vector3.forward, player,
                playHitSFX: false, hitID: ShovelHitId)) {
                PlayAnimation(ImpactAnimation);
                _hit.Shovel.HitShovelServerRpc(-1);
            }
            break;
        }
        _phase = Phase.Recovery;
        _nextPhaseAt = now + RecoveryDuration;
    }

    private Quaternion FaceTarget() {
        var player = _hit.Attacker;
        var camera = player.gameplayCamera.transform;
        var target = _hit.Target.gameplayCamera;
        var direction = (target != null ? target.transform.position : _hit.Target.transform.position) - camera.position;
        var rotation = direction.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(direction) : camera.rotation;
        var parent = player.thisPlayerBody.parent;
        var localRotation = parent != null ? Quaternion.Inverse(parent.rotation) * rotation : rotation;
        _pitch = (short)Mathf.DeltaAngle(0f, localRotation.eulerAngles.x);
        _yaw = (short)localRotation.eulerAngles.y;
        SyncRotation(player, _pitch, _yaw);
        return rotation;
    }

    private void PlayAnimation(int state) {
        var player = _hit.Attacker;
        SyncAnimation(player, state, player.playerBodyAnimator.GetFloat("animationSpeed"));
    }

    public void Deactivate() {
        if (_active != this) return;
        _active = null;

        var player = _hit.Attacker;
        if (player != null && player.IsSpawned && player.IsOwner) {
            if (_hit.Slot != _originalSlot && player.currentItemSlot == _originalSlot)
                SyncSlot(player, _originalSlot);

            if (player.thisPlayerBody != null)
                SyncRotation(player, (short)CameraUp(player), (short)player.thisPlayerBody.localEulerAngles.y);

            // Leaving during the windup can otherwise strand the remote model in its reel-up state.
            if (_phase == Phase.Windup && player.playerBodyAnimator != null)
                PlayAnimation(SwingAnimation);
        }

        _hit = default;
    }

    [HarmonyPatch(typeof(PlayerControllerB), "UpdatePlayerRotationServerRpc")]
    private static class FacingPatch {
        private static void Prefix(PlayerControllerB __instance, ref short newRot, ref short newYRot) {
            if (_active is not { } effect || effect._hit.Attacker != __instance || !__instance.IsOwner) return;
            newRot = effect._pitch;
            newYRot = effect._yaw;
        }
    }

    [HarmonyPatch]
    private static class InventoryChangePatch {
        private static IEnumerable<MethodBase> TargetMethods() {
            foreach (var method in Inventory.GetChangeMethods()) yield return method;
            yield return AccessTools.Method(typeof(PlayerControllerB), "BeginGrabObject");
        }

        private static void Prefix(PlayerControllerB __instance) {
            if (_active is { } effect && effect._hit.Attacker == __instance) effect.Deactivate();
        }
    }

    [HarmonyPatch]
    private static class ItemUsePatch {
        private static IEnumerable<MethodBase> TargetMethods() {
            yield return AccessTools.Method(typeof(GrabbableObject), nameof(GrabbableObject.UseItemOnClient));
            yield return AccessTools.Method(typeof(GrabbableObject), nameof(GrabbableObject.ItemInteractLeftRightOnClient));
        }

        private static void Prefix(GrabbableObject __instance) {
            if (_active is { } effect && effect._hit.Attacker.currentlyHeldObjectServer == __instance)
                effect.Deactivate();
        }
    }

    private enum Phase {
        Windup,
        Swing,
        Recovery,
    }

    internal readonly struct ShovelHit {
        public ShovelHit(PlayerControllerB attacker, PlayerControllerB target, Shovel shovel, int slot) {
            Attacker = attacker;
            Target = target;
            Shovel = shovel;
            Slot = slot;
        }

        public PlayerControllerB Attacker { get; }
        public PlayerControllerB Target { get; }
        public Shovel Shovel { get; }
        public int Slot { get; }
    }
}
