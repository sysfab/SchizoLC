using GameNetcodeStuff;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace SchizoLC;

internal sealed class ShopEffect : EffectModule, IEffect<ShopEffect.Delivery> {
    private const float LandedDuration = 30f;
    // The vanilla HUD clock starts at 06:00.
    private const float MinutesUntilCutoff = (13 - 6) * 60;
    private const int AnimatorLayer = 0;
    private static readonly int Idle = Animator.StringToHash("Base Layer.ItemShipIdleGone");
    private static readonly int Landing = Animator.StringToHash("landing");

    private Delivery _delivery;
    private StartOfRound? _round;
    private GameObject? _localRoot;
    private Animator? _animator;
    private InteractTrigger? _retrieve;
    private ShopAnimationEvents? _animationEvents;
    private int _stagedFrame;
    private bool _leaving;

    public override void Register(EffectRegistry registry) {
        registry.Register<Delivery>("Shop", EffectTrigger.MoonHalfMinuteElapsed,
            EffectRegistry.EffectImpact.Low, 0.5f, TryPrepare, this, IsBeforeCutoff);
    }

    private static bool IsBeforeCutoff(EffectContext context) {
        var time = TimeOfDay.Instance;
        return time != null && time.currentDayTimeStarted && context.MoonTime is float moonTime &&
            moonTime * (60f * time.numberOfHours) < MinutesUntilCutoff;
    }

    private static bool TryPrepare(EffectContext context, out Delivery delivery) {
        delivery = default;
        var ship = Object.FindObjectOfType<ItemDropship>();
        var terminal = Object.FindObjectOfType<Terminal>();
        if (ship == null || ship.shipAnimator == null || ship.triggerScript == null ||
            terminal == null || StartOfRound.Instance == null || StartOfRound.Instance.shipIsLeaving)
            return false;

        delivery = new Delivery(context, ship, terminal);
        return context.IsForced || (!HasPendingOrder(terminal) && IsIdle(ship.shipAnimator));
    }

    public void Activate(Delivery delivery) {
        Deactivate();
        _delivery = delivery;
        _round = StartOfRound.Instance;
    }

    public override void LateUpdate() {
        if (_round == null) return;

        var ship = _delivery.Ship;
        var terminal = _delivery.Terminal;
        if (_round != StartOfRound.Instance || _round.shipIsLeaving || ship == null ||
            ship.shipAnimator == null || terminal == null) {
            Deactivate();
            return;
        }

        bool realShipIdle = IsIdle(ship.shipAnimator);
        if (_localRoot == null) {
            if (!_delivery.Context.IsForced && (!realShipIdle || HasPendingOrder(terminal))) {
                Deactivate();
            } else if (_round.shipHasLanded && realShipIdle) {
                StageDropship(ship);
            }
            return;
        }

        // Both ships use the same landing spot. Give it back on a real delivery.
        if (!realShipIdle) {
            Deactivate();
            return;
        }

        if (!_localRoot.activeSelf) {
            // Destroy the cloned gameplay components before they can enter the active scene.
            if (_stagedFrame == Time.frameCount) return;

            _localRoot.SetActive(true);
            _animator!.SetBool(Landing, true);
            return;
        }

        if (_leaving) {
            if (IsIdle(_animator!)) Deactivate();
            return;
        }

        if (_animationEvents!.LandedAt is float landedAt) {
            if (Time.time - landedAt >= LandedDuration) {
                Leave();
            } else {
                _retrieve!.interactable = true;
            }
        }
    }

    private void StageDropship(ItemDropship source) {
        var original = source.shipAnimator.transform;
        _localRoot = new GameObject("SchizoLC Shop Dropship");
        _localRoot.SetActive(false);
        _localRoot.transform.SetParent(original.parent, false);

        var copy = Object.Instantiate(source.shipAnimator.gameObject, _localRoot.transform, false);
        _animator = copy.GetComponent<Animator>();
        _animationEvents = copy.AddComponent<ShopAnimationEvents>();
        var audio = copy.GetComponent<PlayAudioAnimationEvent>();
        if (audio != null) {
            _animationEvents.InitializeAudio(audio.audioToPlay, audio.audioClip);
            Object.Destroy(audio);
        }

        // Instantiation remaps the dropship's retrieve trigger to the copy.
        _retrieve = copy.GetComponent<ItemDropship>()?.triggerScript;
        if (_retrieve == null || !_retrieve.transform.IsChildOf(copy.transform)) {
            Deactivate();
            return;
        }

        foreach (var behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true)) {
            if (behaviour == null || behaviour == _retrieve || behaviour == _animationEvents) continue;

            if (behaviour is NetworkBehaviour or KillLocalPlayer ||
                behaviour.GetType().FullName == "Unity.AI.Navigation.NavMeshModifier")
                Object.Destroy(behaviour);
        }
        foreach (var networkObject in copy.GetComponentsInChildren<NetworkObject>(true))
            Object.Destroy(networkObject);
        foreach (var obstacle in copy.GetComponentsInChildren<NavMeshObstacle>(true))
            Object.Destroy(obstacle);
        foreach (var body in copy.GetComponentsInChildren<Rigidbody>(true))
            Object.Destroy(body);
        foreach (var collider in copy.GetComponentsInChildren<Collider>(true)) {
            if (collider.gameObject != _retrieve.gameObject) Object.Destroy(collider);
        }

        _retrieve.interactable = false;
        _retrieve.interactCooldown = false;
        _retrieve.holdInteraction = false;
        _retrieve.touchTrigger = false;
        _retrieve.onInteract = new InteractEvent();
        _retrieve.onInteract.AddListener(OnRetrieve);
        _stagedFrame = Time.frameCount;
    }

    private void OnRetrieve(PlayerControllerB player) {
        if (player == _delivery.Context.Player) Leave();
    }

    private void Leave() {
        _leaving = true;
        _retrieve!.interactable = false;
        _animator!.SetBool(Landing, false);
    }

    public void Deactivate() {
        if (_localRoot != null) {
            _localRoot.SetActive(false);
            Object.Destroy(_localRoot);
        }

        _localRoot = null;
        _animator = null;
        _retrieve = null;
        _animationEvents = null;
        _round = null;
        _delivery = default;
        _leaving = false;
    }

    private static bool IsIdle(Animator animator) {
        return !animator.GetBool(Landing) && !animator.IsInTransition(AnimatorLayer) &&
            animator.GetCurrentAnimatorStateInfo(AnimatorLayer).fullPathHash == Idle;
    }

    private static bool HasPendingOrder(Terminal terminal) {
        return terminal.numberOfItemsInDropship > 0 || terminal.orderedItemsFromTerminal.Count > 0 ||
            terminal.orderedVehicleFromTerminal != -1 || terminal.vehicleInDropship;
    }

    internal readonly struct Delivery {
        public Delivery(EffectContext context, ItemDropship ship, Terminal terminal) {
            Context = context;
            Ship = ship;
            Terminal = terminal;
        }

        public EffectContext Context { get; }
        public ItemDropship Ship { get; }
        public Terminal Terminal { get; }
    }
}

// Receive the vanilla animation events and play their sounds locally.
internal sealed class ShopAnimationEvents : MonoBehaviour {
    private AudioSource? _source;
    private AudioClip? _touchdownClip;

    internal float? LandedAt { get; private set; }

    internal void InitializeAudio(AudioSource source, AudioClip touchdownClip) {
        _source = source;
        _touchdownClip = touchdownClip;
    }

    public void PlayAudio1DefaultClip() {
        if (_source != null) _source.Play();
    }

    public void StopAudio() {
        if (_source != null) _source.Stop();
    }

    public void PlayAudio1Oneshot() {
        if (_source != null && _touchdownClip != null) _source.PlayOneShot(_touchdownClip);
    }

    public void ShipLandedAnimationEvent() {
        LandedAt = Time.time;
    }
}
