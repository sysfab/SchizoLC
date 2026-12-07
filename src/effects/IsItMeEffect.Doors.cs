using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

namespace SchizoLC;

internal sealed partial class IsItMeEffect {
    private static readonly AccessTools.FieldRef<DoorLock, bool> IsDoorOpened =
        AccessTools.FieldRefAccess<DoorLock, bool>("isDoorOpened");
    private static readonly AccessTools.FieldRef<TerminalAccessibleObject, bool> IsSecurityDoorOpen =
        AccessTools.FieldRefAccess<TerminalAccessibleObject, bool>("isDoorOpen");

    private static IsItMeEffect? _tracking;
    private readonly List<Doorway> _doorways = new();
    private readonly Queue<Crossing> _crossings = new();
    private PlayerControllerB? _walkingPlayer;
    private Vector3 _previousPosition;

    public override void InstallPatches(Harmony harmony) {
        _tracking = this;
        harmony.CreateClassProcessor(typeof(DoorAwakePatch)).Patch();
        harmony.CreateClassProcessor(typeof(SecurityDoorPatch)).Patch();
        harmony.CreateClassProcessor(typeof(TeleportPatch)).Patch();

        foreach (var door in Object.FindObjectsOfType<DoorLock>()) { TrackDoor(door); }
        foreach (var door in Object.FindObjectsOfType<TerminalAccessibleObject>()) { TrackSecurityDoor(door); }
    }

    public override void Dispose() {
        if (_tracking == this) { _tracking = null; }
        _doorways.Clear();
    }

    private void TrackDoor(DoorLock door) {
        // The blocker can move with the door animation. Store the closed opening relative to the frame.
        var animation = door.GetComponentInParent<Animator>();
        var frame = animation != null ? animation.transform.parent : door.transform.parent;
        TrackDoorway(door, frame);
    }

    private void TrackSecurityDoor(TerminalAccessibleObject door) {
        if (door.isBigDoor) { TrackDoorway(door, door.transform); }
    }

    private void TrackDoorway(Behaviour door, Transform? frame) {
        if (!door.TryGetComponent<NavMeshObstacle>(out var obstacle) ||
            _doorways.Exists(opening => opening.Door == door))
            return;

        _doorways.Add(new Doorway(door, obstacle, frame != null ? frame : door.transform));
    }

    private void TrackCrossings(StartOfRound round, PlayerControllerB player, double now) {
        if (round.inShipPhase || round.shipIsLeaving || !player.isPlayerControlled || player.isPlayerDead ||
            EffectContext.GetLocation(player) != EffectLocation.Facility) {
            ResetCrossings();
            return;
        }

        var position = player.transform.position + Vector3.up;
        var movement = position - _previousPosition;
        if (_walkingPlayer != player) {
            _doorways.RemoveAll(opening => opening.Door == null);
        } else if (player.moveInputVector.sqrMagnitude > 0f &&
                   movement.sqrMagnitude > 0.000001f && movement.sqrMagnitude < 9f) {
            foreach (var opening in _doorways) {
                if (IsOpen(opening.Door) && opening.WasCrossed(_previousPosition, position))
                    _crossings.Enqueue(new Crossing(opening, now + 1));
            }
        }
        _walkingPlayer = player;
        _previousPosition = position;

        while (_crossings.TryPeek(out var crossing) && now >= crossing.CheckAt) {
            _crossings.Dequeue();
            if (!IsOpen(crossing.Opening.Door)) continue;

            var center = crossing.Opening.Center;
            var floor = FindFloor(center, crossing.Opening.HalfHeight + 1f, round,
                center.y - crossing.Opening.HalfHeight);
            if (HasNearbyTeammate(round, player, floor)) continue;

            _doorPosition = floor;
            _doorCrossed.Fire(new EffectContext(player));
        }
    }

    private static bool IsOpen(Behaviour door) {
        if (door == null || !door.isActiveAndEnabled) return false;
        return door is DoorLock hinged ? IsDoorOpened(hinged) : IsSecurityDoorOpen((TerminalAccessibleObject)door);
    }

    private static bool HasNearbyTeammate(StartOfRound round, PlayerControllerB player, Vector3 position) {
        foreach (var teammate in round.allPlayerScripts) {
            if (teammate != null && teammate != player && teammate.isPlayerControlled && !teammate.isPlayerDead &&
                (teammate.transform.position - position).sqrMagnitude < TeammateRadius * TeammateRadius)
                return true;
        }
        return false;
    }

    private void ResetCrossings() {
        _walkingPlayer = null;
        _crossings.Clear();
    }

    private readonly struct Crossing {
        public Crossing(Doorway opening, double checkAt) {
            Opening = opening;
            CheckAt = checkAt;
        }

        public Doorway Opening { get; }
        public double CheckAt { get; }
    }

    private sealed class Doorway {
        private readonly Transform _frame;
        private readonly Vector3 _center;
        private readonly Vector3 _width;
        private readonly Vector3 _height;

        public Doorway(Behaviour door, NavMeshObstacle obstacle, Transform frame) {
            Door = door;
            _frame = frame;
            var blocker = obstacle.transform;
            _center = frame.InverseTransformPoint(blocker.TransformPoint(obstacle.center));

            // The obstacle's thinnest horizontal axis is its depth. The frame may use a rotated mesh.
            var size = obstacle.size * 0.5f;
            var axes = new[] {
                blocker.TransformVector(Vector3.right * size.x),
                blocker.TransformVector(Vector3.up * size.y),
                blocker.TransformVector(Vector3.forward * size.z),
            };
            int vertical = 0;
            for (int i = 1; i < axes.Length; i++) {
                if (Mathf.Abs(axes[i].normalized.y) > Mathf.Abs(axes[vertical].normalized.y)) { vertical = i; }
            }
            int first = (vertical + 1) % axes.Length;
            int second = (vertical + 2) % axes.Length;
            var width = axes[first].sqrMagnitude > axes[second].sqrMagnitude ? axes[first] : axes[second];
            _width = frame.InverseTransformVector(width);
            _height = frame.InverseTransformVector(axes[vertical]);
        }

        public Behaviour Door { get; }
        public Vector3 Center => _frame.TransformPoint(_center);
        public float HalfHeight => Mathf.Abs(_frame.TransformVector(_height).y);

        public bool WasCrossed(Vector3 previous, Vector3 current) {
            if (_frame == null) return false;

            var center = Center;
            var width = Vector3.ProjectOnPlane(_frame.TransformVector(_width), Vector3.up);
            var normal = Vector3.Cross(Vector3.up, width);
            float from = Vector3.Dot(previous - center, normal);
            float to = Vector3.Dot(current - center, normal);
            if ((from < 0f) == (to < 0f)) return false;

            var intersection = Vector3.Lerp(previous, current, from / (from - to)) - center;
            return Mathf.Abs(Vector3.Dot(intersection, width.normalized)) <= width.magnitude &&
                Mathf.Abs(intersection.y) <= HalfHeight;
        }
    }

    [HarmonyPatch(typeof(DoorLock), nameof(DoorLock.Awake))]
    private static class DoorAwakePatch {
        private static void Postfix(DoorLock __instance) { _tracking?.TrackDoor(__instance); }
    }

    [HarmonyPatch(typeof(TerminalAccessibleObject), nameof(TerminalAccessibleObject.InitializeValues))]
    private static class SecurityDoorPatch {
        private static void Prefix(TerminalAccessibleObject __instance) { _tracking?.TrackSecurityDoor(__instance); }
    }

    [HarmonyPatch(typeof(PlayerControllerB), nameof(PlayerControllerB.TeleportPlayer))]
    private static class TeleportPatch {
        private static void Postfix(PlayerControllerB __instance) {
            var tracking = _tracking;
            if (tracking != null && tracking._walkingPlayer == __instance) { tracking.ResetCrossings(); }
        }
    }
}
