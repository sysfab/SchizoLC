using UnityEngine;

namespace SchizoLC;

internal sealed class TimeToSellEffect : EffectModule, IEffect<AnimatedObjectTrigger> {
    private const string CompanyScene = "CompanyBuilding";
    private const float ApproachDistance = 4f;
    private const float ResetDistance = 5f;
    private const double RingDuration = 4.5;
    private const double RingInterval = 0.75;

    private readonly EffectTrigger _approachedBell = new();
    private AnimatedObjectTrigger? _bell;
    private AudioSource? _ring;
    private bool _nearBell;
    private double _stopAt;
    private double _nextRingAt;

    public override void Register(EffectRegistry registry) {
        registry.Register<AnimatedObjectTrigger>("TimeToSell", _approachedBell,
            EffectRegistry.EffectImpact.Low, 5f, TryPrepare, this,
            repeatDuringVisit: true);
    }

    private static bool IsAtCompany(StartOfRound? round) {
        return round != null && round.shipHasLanded && !round.inShipPhase && !round.shipIsLeaving &&
            round.currentLevel != null && round.currentLevel.sceneName == CompanyScene;
    }

    private AnimatedObjectTrigger? FindBell() {
        if (_bell != null) return _bell;

        var trigger = GameObject.Find("/BellDinger/Trigger");
        if (trigger != null && trigger.scene.name == CompanyScene)
            _bell = trigger.GetComponent<AnimatedObjectTrigger>();
        return _bell;
    }

    private bool TryPrepare(EffectContext context, out AnimatedObjectTrigger bell) {
        bell = null!;
        if (!IsAtCompany(StartOfRound.Instance)) return false;

        var candidate = FindBell();
        if (candidate == null || candidate.thisAudioSource == null ||
            candidate.boolFalseAudios == null || candidate.boolFalseAudios.Length == 0 ||
            candidate.boolFalseAudios[0] == null)
            return false;

        bell = candidate;
        return true;
    }

    public void Activate(AnimatedObjectTrigger bell) {
        Deactivate();

        // Use the vanilla clip without invoking the bell's networked interaction or audible noise.
        var template = bell.thisAudioSource;
        var emitter = new GameObject("SchizoLC Sell Bell");
        emitter.transform.SetParent(template.transform, false);
        _ring = emitter.AddComponent<AudioSource>();
        _ring.playOnAwake = false;
        _ring.clip = bell.boolFalseAudios[0];
        _ring.outputAudioMixerGroup = template.outputAudioMixerGroup;
        _ring.volume = template.volume;
        _ring.pitch = template.pitch;
        _ring.spatialBlend = template.spatialBlend;
        _ring.spatialize = template.spatialize;
        _ring.dopplerLevel = 0f;
        _ring.minDistance = template.minDistance;
        _ring.maxDistance = template.maxDistance;
        _ring.rolloffMode = template.rolloffMode;
        if (template.rolloffMode == AudioRolloffMode.Custom)
            _ring.SetCustomCurve(AudioSourceCurveType.CustomRolloff,
                template.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
        if (template.TryGetComponent<OccludeAudio>(out var occlusion))
            emitter.AddComponent<OccludeAudio>().useReverb = occlusion.useReverb;

        double now = Time.realtimeSinceStartupAsDouble;
        _stopAt = now + RingDuration;
        _nextRingAt = now + RingInterval;
        _ring.PlayOneShot(_ring.clip);
    }

    public override void LateUpdate() {
        var player = GameNetworkManager.Instance?.localPlayerController;
        if (!IsAtCompany(StartOfRound.Instance) || player == null || player.isPlayerDead) {
            _bell = null;
            _nearBell = false;
            Deactivate();
            return;
        }

        if (_ring != null) {
            double now = Time.realtimeSinceStartupAsDouble;
            if (now >= _stopAt) {
                Deactivate();
            } else if (now >= _nextRingAt) {
                _ring.PlayOneShot(_ring.clip);
                _nextRingAt = now + RingInterval;
            }
        }

        var bell = FindBell();
        if (bell == null || !player.isPlayerControlled) {
            _nearBell = false;
            return;
        }

        float distanceSquared = (player.transform.position - bell.transform.position).sqrMagnitude;
        if (_nearBell) {
            if (distanceSquared >= ResetDistance * ResetDistance) _nearBell = false;
            return;
        }

        if (distanceSquared > ApproachDistance * ApproachDistance) return;

        _nearBell = true;
        if (_ring == null) _approachedBell.Fire(new EffectContext(player));
    }

    public void Deactivate() {
        if (_ring != null) {
            _ring.Stop();
            Object.Destroy(_ring.gameObject);
        }
        _ring = null;
    }
}
