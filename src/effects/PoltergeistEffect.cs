using GameNetcodeStuff;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SchizoLC;

internal sealed class PoltergeistEffect : EffectModule, IEffect<PoltergeistEffect.DoorSequence> {
    private const float DoorRadius = 15f;
    private const double ToggleInterval = 0.5;
    private const int ToggleCount = 4;

    private DoorSequence? _sequence;
    private double _nextToggle;
    private int _toggles;

    public override void Register(EffectRegistry registry) {
        registry.Register<DoorSequence>("Poltergeist", EffectTrigger.FacilityHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Low, 1f,
            TryPrepare, this, repeatDuringVisit: true);
    }

    private bool TryPrepare(EffectContext context, out DoorSequence sequence) {
        sequence = null!;
        if (_sequence != null) return false;

        var player = context.Player;
        var eye = GetViewPosition(player);
        var origin = player.isPlayerDead ? eye : player.transform.position;
        int nearbyCount = 0;
        float nearestDistance = float.PositiveInfinity;
        foreach (var trigger in Object.FindObjectsOfType<AnimatedObjectTrigger>()) {
            var animator = trigger.triggerAnimator;
            if (!trigger.isActiveAndEnabled || !trigger.isBool || animator == null ||
                !animator.isActiveAndEnabled || !animator.isInitialized)
                continue;

            trigger.TryGetComponent<DoorLock>(out var hingedDoor);
            if (hingedDoor == null &&
                (!trigger.TryGetComponent<TerminalAccessibleObject>(out var securityDoor) || !securityDoor.isBigDoor))
                continue;

            var position = trigger.transform.position;
            float distance = (position - origin).sqrMagnitude;
            bool nearby = distance <= DoorRadius * DoorRadius;
            if ((!nearby && (!context.IsForced || nearbyCount > 0 || distance >= nearestDistance)) ||
                IsInReach(player, eye, trigger, hingedDoor, position))
                continue;

            if (nearby && Random.Range(0, ++nearbyCount) != 0) continue;

            sequence = new DoorSequence(context, trigger, hingedDoor, position);
            nearestDistance = distance;
        }

        return sequence != null;
    }

    private static Vector3 GetViewPosition(PlayerControllerB player) {
        var camera = player.isPlayerDead ? StartOfRound.Instance.activeCamera : player.gameplayCamera;
        return camera != null ? camera.transform.position : player.transform.position;
    }

    private static bool IsInReach(PlayerControllerB player, Vector3 eye, AnimatedObjectTrigger trigger,
        DoorLock? hingedDoor, Vector3 originalPosition) {
        float reach = player.grabDistance * player.grabDistance;
        return (eye - originalPosition).sqrMagnitude <= reach ||
            (eye - trigger.transform.position).sqrMagnitude <= reach ||
            (hingedDoor != null &&
             (CanReachTrigger(hingedDoor.doorTrigger, eye, reach) ||
              CanReachTrigger(hingedDoor.doorTriggerB, eye, reach)));
    }

    private static bool CanReachTrigger(InteractTrigger? trigger, Vector3 eye, float reach) {
        if (trigger == null) return false;

        var closest = trigger.TryGetComponent<Collider>(out var collider) && collider.enabled
            ? collider.bounds.ClosestPoint(eye)
            : trigger.transform.position;
        return (eye - closest).sqrMagnitude <= reach;
    }

    public void Activate(DoorSequence sequence) {
        _sequence = sequence;
        _toggles = 0;
        Toggle(Time.realtimeSinceStartupAsDouble);
    }

    public override void LateUpdate() {
        var sequence = _sequence;
        if (sequence == null) return;

        var round = StartOfRound.Instance;
        var player = sequence.Player;
        var trigger = sequence.Trigger;
        if (round == null || !round.shipHasLanded || round.shipIsLeaving || player == null ||
            (!sequence.IsForced && EffectContext.GetLocation(player) != EffectLocation.Facility) ||
            trigger == null || !trigger.isActiveAndEnabled || !sequence.IsStillAnimating ||
            IsInReach(player, GetViewPosition(player), trigger, sequence.HingedDoor, sequence.Position)) {
            Deactivate();
            return;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        if (now < _nextToggle) return;

        if (_toggles == ToggleCount) { Deactivate(); }
        else { Toggle(now); }
    }

    private void Toggle(double now) {
        var sequence = _sequence!;
        _toggles++;
        sequence.Toggle();
        _nextToggle = now + ToggleInterval;
    }

    public void Deactivate() {
        _sequence?.Restore();
        _sequence = null;
    }

    internal sealed class DoorSequence {
        private static readonly int SecondaryParameter = Animator.StringToHash("on");
        private readonly Animator _animator;
        private readonly Animator? _secondaryAnimator;
        private readonly int _parameter;
        private readonly bool _original;
        private readonly bool _secondaryOriginal;
        private readonly bool _gameState;
        private bool _current;

        public DoorSequence(EffectContext context, AnimatedObjectTrigger trigger, DoorLock? hingedDoor,
            Vector3 position) {
            Player = context.Player;
            IsForced = context.IsForced;
            Trigger = trigger;
            HingedDoor = hingedDoor;
            Position = position;
            _animator = trigger.triggerAnimator;
            _secondaryAnimator = trigger.triggerAnimatorB;
            _parameter = Animator.StringToHash(trigger.animationString);
            _current = _original = _animator.GetBool(_parameter);
            _secondaryOriginal = _secondaryAnimator != null && _secondaryAnimator.GetBool(SecondaryParameter);
            _gameState = trigger.boolValue;
        }

        public PlayerControllerB Player { get; }
        public bool IsForced { get; }
        public AnimatedObjectTrigger Trigger { get; }
        public DoorLock? HingedDoor { get; }
        public Vector3 Position { get; }

        public bool IsStillAnimating => _animator != null && _animator.isActiveAndEnabled &&
            Trigger.boolValue == _gameState && _animator.GetBool(_parameter) == _current &&
            (_secondaryAnimator == null || _secondaryAnimator.GetBool(SecondaryParameter) == _current);

        public void Toggle() {
            // Bypass the vanilla trigger, which updates door state, sends RPCs and can alert enemies.
            _current = !_current;
            _animator.SetBool(_parameter, _current);
            if (_secondaryAnimator != null) { _secondaryAnimator.SetBool(SecondaryParameter, _current); }

            var clips = _current ? Trigger.boolTrueAudios : Trigger.boolFalseAudios;
            if (clips == null || clips.Length == 0 || Trigger.thisAudioSource == null) return;

            var clip = clips[Random.Range(0, clips.Length)];
            if (clip != null) { Trigger.thisAudioSource.PlayOneShot(clip); }
        }

        public void Restore() {
            // A real interaction can land on the same animator value the effect just wrote.
            bool gameState = Trigger != null ? Trigger.boolValue : _gameState;
            bool gameChanged = gameState != _gameState;
            if (!gameChanged && _animator != null && _animator.GetBool(_parameter) == _current)
                _animator.SetBool(_parameter, _original);
            if (_secondaryAnimator != null && _secondaryAnimator.GetBool(SecondaryParameter) == _current &&
                (!gameChanged || gameState != _current))
                _secondaryAnimator.SetBool(SecondaryParameter, _secondaryOriginal);
        }
    }
}
