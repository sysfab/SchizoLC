using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using BepInEx.Logging;
using GameNetcodeStuff;
using HarmonyLib;
using Time = UnityEngine.Time;

namespace SchizoLC;

public delegate bool TryPrepareEffect<TContext>(EffectContext triggerContext, out TContext context);

public interface IEffect<in TContext> {
    void Activate(TContext context);

    // Safe to call even when the effect is inactive.
    void Deactivate();
}

public sealed class EffectRegistry : IDisposable {
    public enum EffectImpact {
        Low,
        Medium,
        High,
    }

    private const double AloneCheckInterval = 0.25;
    private const double AloneDuration = 10;
    private const double FacilityAloneRollInterval = 30;
    private const double FacilityHalfMinuteRollInterval = 30;
    private const double MoonHalfMinuteRollInterval = 30;
    private const double WalkingRollInterval = 30;
    private const double LocationRollInterval = 60;

    private readonly ConfigFile _config;
    private readonly ConfigEntry<float> _startingCancellationPercent;
    private readonly ConfigEntry<float> _cancellationDecreasePerMoon;
    private readonly Dictionary<EffectImpact, ConfigEntry<int>> _eventLimits;
    private readonly Random _random = new();
    private readonly Dictionary<string, RegisteredEffect> _effectsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<EffectTrigger, List<RegisteredEffect>> _effectsByTrigger = new();
    private readonly HashSet<RegisteredEffect> _activatedThisVisit = new();
    private readonly HashSet<RegisteredEffect> _activatedLastVisit = new();
    private readonly Dictionary<EffectImpact, int> _eventCountsThisVisit = new();
    private readonly List<RegisteredEffect> _activeEffects = new();
    private readonly List<EffectModule> _modules = new();
    private StartOfRound? _observedRound;
    private StartOfRound? _moonVisit;
    private int _moonVisitsStarted;
    private PlayerControllerB? _trackedPlayer;
    private double _nextAloneCheck;
    private double? _aloneSince;
    private double? _nextFacilityAloneRoll;
    private bool _firedWhileAlone;
    private PlayerControllerB? _timedPlayer;
    private EffectTrigger? _timedTrigger;
    private double _nextLocationRoll;
    private double? _nextMoonHalfMinuteRoll;
    private double _nextFacilityHalfMinuteRoll;
    private PlayerControllerB? _outdoorsWalkingPlayer;
    private double _outdoorsWalkingTime;
    private PlayerControllerB? _facilityWalkingPlayer;
    private double _facilityWalkingTime;
    private bool _playerWasDead;
    private bool _disposed;

    public EffectRegistry(ConfigFile config) {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _startingCancellationPercent = _config.Bind(
            "NaturalEvents",
            "StartingCancellationPercent",
            100f,
            new ConfigDescription(
                "Percentage chance to cancel a natural event on the first moon visit of a lobby or after the Company fires the crew. Set to 0 to disable cancellation.",
                new AcceptableValueRange<float>(0f, 100f)));
        _cancellationDecreasePerMoon = _config.Bind(
            "NaturalEvents",
            "CancellationDecreasePerMoon",
            20f,
            new ConfigDescription(
                "Percentage points subtracted from the natural event cancellation chance each subsequent moon visit, down to 0.",
                new AcceptableValueRange<float>(0f, 100f)));
        _eventLimits = new() {
            [EffectImpact.Low] = BindEventLimit(EffectImpact.Low, 5),
            [EffectImpact.Medium] = BindEventLimit(EffectImpact.Medium, 3),
            [EffectImpact.High] = BindEventLimit(EffectImpact.High, 1),
        };
    }

    private ConfigEntry<int> BindEventLimit(EffectImpact impact, int defaultLimit) {
        return _config.Bind(
            "NaturalEvents",
            $"Max{impact}ImpactEventsPerMoon",
            defaultLimit,
            new ConfigDescription(
                $"Maximum number of automatic {impact.ToString().ToLowerInvariant()}-impact events per moon visit. Set to 0 to disable automatic events of this impact.",
                new AcceptableValueRange<int>(0, int.MaxValue)));
    }

    internal void LoadEffects(ManualLogSource logger) {
        var moduleType = typeof(EffectModule);
        var types = moduleType.Assembly.GetTypes();
        Array.Sort(types, (left, right) => string.CompareOrdinal(left.FullName, right.FullName));

        foreach (var type in types) {
            if (type.IsAbstract || type.ContainsGenericParameters || !moduleType.IsAssignableFrom(type)) continue;

            var module = (EffectModule)Activator.CreateInstance(type, nonPublic: true)!;
            module.Register(this);
            _modules.Add(module);
        }

        foreach (var id in _effectsById.Keys)
            logger.LogInfo($"[SchizoLC] Loaded '{id}'");
    }

    internal void InstallPatches(Harmony harmony) {
        EffectTrigger.InstallPatches(harmony);
        harmony.CreateClassProcessor(typeof(Input)).Patch();
        harmony.CreateClassProcessor(typeof(PlayerUI)).Patch();
        harmony.CreateClassProcessor(typeof(ResetShipPatch)).Patch();
        foreach (var module in _modules)
            module.InstallPatches(harmony);
    }

    [HarmonyPatch(typeof(StartOfRound), nameof(StartOfRound.ResetShip))]
    private static class ResetShipPatch {
        private static void Postfix(StartOfRound __instance) {
            var effects = __instance.GetComponent<EffectRuntime>()?.Effects;
            if (effects != null) { effects._moonVisitsStarted = 0; }
        }
    }

    internal void LateUpdateEffects() {
        if (!IsInGame) return;

        foreach (var module in _modules)
            module.LateUpdate();
    }

    // Prepare a fresh effect-specific context for each occurrence that passes eligibility and chance.
    public void Register<TContext>(
        string id,
        EffectTrigger trigger,
        EffectImpact impact,
        float defaultChancePercent,
        TryPrepareEffect<TContext> tryPrepare,
        IEffect<TContext> effect,
        Predicate<EffectContext>? canRun = null,
        bool repeatDuringVisit = false,
        bool persistAfterDeath = false) {
        if (tryPrepare is null) { throw new ArgumentNullException(nameof(tryPrepare)); }
        if (effect is null) { throw new ArgumentNullException(nameof(effect)); }

        Register(id, trigger, impact, defaultChancePercent, triggerContext =>
            tryPrepare(triggerContext, out var context) ? () => effect.Activate(context) : null,
            effect.Deactivate, canRun, repeatDuringVisit, persistAfterDeath);
    }

    public void Register(
        string id,
        EffectTrigger trigger,
        EffectImpact impact,
        float defaultChancePercent,
        IEffect<EffectContext> effect,
        Predicate<EffectContext>? canRun = null) {
        Register(id, trigger, impact, defaultChancePercent, effect, canRun, canPrepare: null);
    }

    internal void Register(
        string id,
        EffectTrigger trigger,
        EffectImpact impact,
        float defaultChancePercent,
        IEffect<EffectContext> effect,
        Predicate<EffectContext>? canRun,
        Predicate<EffectContext>? canPrepare) {
        if (effect is null) { throw new ArgumentNullException(nameof(effect)); }

        Register(id, trigger, impact, defaultChancePercent, context =>
            canPrepare?.Invoke(context) == false ? null : () => effect.Activate(context),
            effect.Deactivate, canRun);
    }

    private void Register(
        string id,
        EffectTrigger trigger,
        EffectImpact impact,
        float defaultChancePercent,
        Func<EffectContext, Action?> prepareActivation,
        Action deactivate,
        Predicate<EffectContext>? canRun,
        bool repeatDuringVisit = false,
        bool persistAfterDeath = false) {
        if (_disposed) { throw new ObjectDisposedException(nameof(EffectRegistry)); }
        if (trigger is null) { throw new ArgumentNullException(nameof(trigger)); }
        if (string.IsNullOrWhiteSpace(id) || id != id.Trim()) {
            throw new ArgumentException("An effect ID must be nonempty and have no surrounding whitespace.", nameof(id));
        }
        if (_effectsById.ContainsKey(id)) {
            throw new ArgumentException($"An effect with ID '{id}' is already registered.", nameof(id));
        }
        if (!(defaultChancePercent >= 0f && defaultChancePercent <= 100f)) {
            throw new ArgumentOutOfRangeException(nameof(defaultChancePercent), "Chance must be between 0 and 100.");
        }
        if (!_eventLimits.ContainsKey(impact)) { throw new ArgumentOutOfRangeException(nameof(impact)); }

        var section = $"Effects.{id}";
        var enabled = _config.Bind(section, "Enabled", true, "Allow this effect to activate.");
        var chance = _config.Bind(
            section,
            "Chance",
            defaultChancePercent,
            new ConfigDescription(
                "Percentage chance per eligible trigger occurrence. Set to 0 to disable.",
                new AcceptableValueRange<float>(0f, 100f)));

        if (!_effectsByTrigger.TryGetValue(trigger, out var effects)) {
            effects = new List<RegisteredEffect>();
            _effectsByTrigger.Add(trigger, effects);
            trigger.Fired += Dispatch;
        }

        var effect = new RegisteredEffect(enabled, chance, impact, prepareActivation, deactivate, canRun,
            repeatDuringVisit, persistAfterDeath);
        effects.Add(effect);
        _effectsById.Add(id, effect);
    }

    internal int RegisteredEventCount => _effectsById.Count;

    internal bool IsInGame => !_disposed && StartOfRound.Instance != null && GetSessionPlayer() != null;

    internal string AvailableEvents => $"Available events: {string.Join(", ", _effectsById.Keys)}";

    internal string ForceActivate(string id) {
        if (!_effectsById.TryGetValue(id, out var effect) &&
            !_effectsById.TryGetValue(id.Replace(" ", ""), out effect))
            return $"Unknown event. {AvailableEvents}";

        var player = GetSessionPlayer();
        var round = StartOfRound.Instance;
        if (round == null || !round.shipHasLanded)
            return "The ship must be landed on a moon to trigger an event.";
        if (_disposed || player == null) return "The local game session is unavailable.";

        ObserveRound(round);
        UpdateMoonVisit(round);
        ObservePlayerDeath(player);
        var context = new EffectContext(player, isForced: true);
        if (!TryActivate(effect, context))
            return $"Could not activate {id}. The effect is unavailable in this session.";

        return $"Activated {id}.";
    }

    internal void Update() {
        if (_disposed) return;

        var player = GetSessionPlayer();
        var round = StartOfRound.Instance;
        ObserveRound(player != null ? round : null);
        UpdateMoonVisit(round);
        ObservePlayerDeath(player);

        if (player == null || !player.isPlayerControlled || player.isPlayerDead ||
            round == null || !round.shipHasLanded)
            player = null;

        CheckAloneTime(player);
        CheckLocationTime(player);
        var moonPlayer = round != null && !round.inShipPhase && !round.shipIsLeaving ? player : null;
        CheckMoonTime(moonPlayer);
        CheckWalkingTime(moonPlayer, EffectLocation.Outdoors, EffectTrigger.OutdoorsWalkingHalfMinuteElapsed,
            ref _outdoorsWalkingPlayer, ref _outdoorsWalkingTime);
        CheckWalkingTime(moonPlayer, EffectLocation.Facility, EffectTrigger.FacilityWalkingHalfMinuteElapsed,
            ref _facilityWalkingPlayer, ref _facilityWalkingTime);
    }

    private static PlayerControllerB? GetSessionPlayer() {
        var network = GameNetworkManager.Instance;
        return network != null && !network.isDisconnecting ? network.localPlayerController : null;
    }

    private void ObserveRound(StartOfRound? round) {
        if (ReferenceEquals(round, _observedRound)) return;

        if (_observedRound != null) {
            _observedRound.LocalPlayerDieEvent.RemoveListener(OnLocalPlayerDied);
            _observedRound.StartedLandingShip -= OnStartedLanding;
            _observedRound.PlayerJumpEvent.RemoveListener(OnPlayerJumped);
        }

        _observedRound = round;
        if (_observedRound != null) {
            _observedRound.LocalPlayerDieEvent.AddListener(OnLocalPlayerDied);
            _observedRound.StartedLandingShip += OnStartedLanding;
            _observedRound.PlayerJumpEvent.AddListener(OnPlayerJumped);
        }
    }

    private void OnPlayerJumped(PlayerControllerB player) {
        if (player != null && player == GetSessionPlayer())
            EffectTrigger.Jumped.Fire(new EffectContext(player));
    }

    private void OnStartedLanding() {
        var round = _observedRound;
        var player = GetSessionPlayer();
        if (round == null || round.inShipPhase || player == null || _moonVisit == round) return;

        UpdateMoonVisit(round, startedLanding: true);
        EffectTrigger.StartedLanding.Fire(new EffectContext(player));
    }

    private void OnLocalPlayerDied(PlayerControllerB player, int deathAnimation) {
        var network = GameNetworkManager.Instance;
        if (network != null && player == network.localPlayerController) {
            _playerWasDead = true;
            _timedPlayer = null;
            _outdoorsWalkingPlayer = null;
            _facilityWalkingPlayer = null;
            DeactivateEffects(playerDied: true);
        }
    }

    private void ObservePlayerDeath(PlayerControllerB? player) {
        bool isDead = player != null && player.isPlayerDead;
        if (player == null) { DeactivateEffects(); }
        else if (isDead && !_playerWasDead) { DeactivateEffects(playerDied: true); }
        _playerWasDead = isDead;
    }

    private void CheckMoonTime(PlayerControllerB? player) {
        if (player == null) {
            _nextMoonHalfMinuteRoll = null;
            return;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        _nextMoonHalfMinuteRoll ??= now + MoonHalfMinuteRollInterval;
        if (now < _nextMoonHalfMinuteRoll.Value) return;

        _nextMoonHalfMinuteRoll = now + MoonHalfMinuteRollInterval;
        EffectTrigger.MoonHalfMinuteElapsed.Fire(new EffectContext(player));
    }

    private static void CheckWalkingTime(PlayerControllerB? player, EffectLocation location, EffectTrigger trigger,
        ref PlayerControllerB? walkingPlayer, ref double walkingTime) {
        if (player == null || player.isInElevator || EffectContext.GetLocation(player) != location)
            player = null;
        if (walkingPlayer != player) {
            walkingPlayer = player;
            walkingTime = 0;
        }

        if (player == null || player.thisController == null || !player.thisController.isGrounded ||
            player.isFreeCamera || player.jetpackControls ||
            player.inSpecialInteractAnimation || player.moveInputVector.sqrMagnitude < 0.19f)
            return;

        walkingTime += Time.unscaledDeltaTime;
        if (walkingTime < WalkingRollInterval) return;

        walkingTime -= WalkingRollInterval;
        trigger.Fire(new EffectContext(player));
    }

    private void CheckLocationTime(PlayerControllerB? player) {
        var trigger = EffectContext.GetLocation(player) switch {
            EffectLocation.Facility => EffectTrigger.FacilityMinuteElapsed,
            EffectLocation.Outdoors or EffectLocation.Ship => EffectTrigger.OutdoorsMinuteElapsed,
            _ => null,
        };
        if (player == null || trigger == null) {
            _timedPlayer = null;
            _timedTrigger = null;
            return;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        if (_timedPlayer != player || _timedTrigger != trigger) {
            _timedPlayer = player;
            _timedTrigger = trigger;
            _nextLocationRoll = now + LocationRollInterval;
            _nextFacilityHalfMinuteRoll = now + FacilityHalfMinuteRollInterval;
            return;
        }

        if (trigger == EffectTrigger.FacilityMinuteElapsed && now >= _nextFacilityHalfMinuteRoll) {
            _nextFacilityHalfMinuteRoll = now + FacilityHalfMinuteRollInterval;
            EffectTrigger.FacilityHalfMinuteElapsed.Fire(new EffectContext(player));
        }

        if (now >= _nextLocationRoll) {
            _nextLocationRoll = now + LocationRollInterval;
            trigger.Fire(new EffectContext(player));
        }
    }

    private void CheckAloneTime(PlayerControllerB? player) {
        if (player != _trackedPlayer || player == null) {
            _trackedPlayer = player;
            _aloneSince = null;
            _nextFacilityAloneRoll = null;
            _firedWhileAlone = false;
            _nextAloneCheck = 0;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        if (player == null || now < _nextAloneCheck) return;

        _nextAloneCheck = now + AloneCheckInterval;
        var context = new EffectContext(player);
        if (!context.IsAlone) {
            _aloneSince = null;
            _nextFacilityAloneRoll = null;
            _firedWhileAlone = false;
            return;
        }

        _aloneSince ??= context.OccurredAt;
        if (!_firedWhileAlone && context.OccurredAt - _aloneSince.Value >= AloneDuration) {
            _firedWhileAlone = true;
            EffectTrigger.BecameAlone.Fire(context);
        }

        if (context.Location != EffectLocation.Facility) {
            _nextFacilityAloneRoll = null;
            return;
        }

        _nextFacilityAloneRoll ??= context.OccurredAt + FacilityAloneRollInterval;
        if (context.OccurredAt >= _nextFacilityAloneRoll.Value) {
            _nextFacilityAloneRoll = context.OccurredAt + FacilityAloneRollInterval;
            EffectTrigger.FacilityAloneIntervalElapsed.Fire(context);
        }
    }

    private void UpdateMoonVisit(StartOfRound? round, bool startedLanding = false) {
        // The ship returns to orbit after the performance report and any penalties.
        if (round == null || round.inShipPhase || !ReferenceEquals(_moonVisit, round)) {
            if (!ReferenceEquals(_moonVisit, null)) {
                _activatedLastVisit.Clear();
                _activatedLastVisit.UnionWith(_activatedThisVisit);
                _activatedThisVisit.Clear();
            }

            _moonVisit = null;
            _timedPlayer = null;
            _nextMoonHalfMinuteRoll = null;
            _outdoorsWalkingPlayer = null;
            _facilityWalkingPlayer = null;
            DeactivateEffects();
        }

        if (_moonVisit == null && round != null && !round.inShipPhase && (round.shipHasLanded || startedLanding)) {
            _moonVisit = round;
            _moonVisitsStarted++;
            _eventCountsThisVisit.Clear();
        }
    }

    private void DeactivateEffects(bool playerDied = false) {
        for (int i = _activeEffects.Count - 1; i >= 0; i--) {
            var effect = _activeEffects[i];
            if (playerDied && effect.PersistAfterDeath) continue;

            _activeEffects.RemoveAt(i);
            effect.Deactivate();
        }
    }

    public void Dispose() {
        if (_disposed) return;

        _disposed = true;
        ObserveRound(null);
        foreach (var trigger in _effectsByTrigger.Keys)
            trigger.Fired -= Dispatch;

        DeactivateEffects();
        _activatedThisVisit.Clear();
        _activatedLastVisit.Clear();
        _moonVisit = null;
        _effectsByTrigger.Clear();
        _effectsById.Clear();
        foreach (var module in _modules) { module.Dispose(); }
        _modules.Clear();
    }

    private void Dispatch(EffectTrigger trigger, EffectContext context) {
        if (!_effectsByTrigger.TryGetValue(trigger, out var effects)) return;

        float cancellationPercent = _startingCancellationPercent.Value -
            Math.Max(0, _moonVisitsStarted - 1) * _cancellationDecreasePerMoon.Value;
        if (cancellationPercent >= 100f) return;

        bool duringLanding = trigger == EffectTrigger.StartedLanding;
        // Effects registered during this dispatch take part in subsequent dispatches.
        int effectCount = effects.Count;
        for (int i = 0; i < effectCount && CanActivate(context, duringLanding); i++) {
            var effect = effects[i];
            float chance = effect.Chance.Value;
            if (!effect.Enabled.Value || _activatedLastVisit.Contains(effect) ||
                (!effect.RepeatDuringVisit && _activatedThisVisit.Contains(effect)) || !(chance > 0f) ||
                _eventCountsThisVisit.GetValueOrDefault(effect.Impact) >= _eventLimits[effect.Impact].Value ||
                effect.CanRun?.Invoke(context) == false || !CanActivate(context, duringLanding))
                continue;

            if (chance < 100f && _random.NextDouble() * 100 >= chance) continue;
            if (cancellationPercent > 0f && _random.NextDouble() * 100 < cancellationPercent) continue;

            TryActivate(effect, context, duringLanding);
        }
    }

    private bool TryActivate(RegisteredEffect effect, EffectContext context, bool duringLanding = false) {
        var activate = effect.PrepareActivation(context);
        if (activate == null || !CanActivate(context, duringLanding)) return false;

        int eventCount = _eventCountsThisVisit.GetValueOrDefault(effect.Impact);
        if (!context.IsForced && eventCount >= _eventLimits[effect.Impact].Value) return false;
        if (!context.IsForced && !effect.RepeatDuringVisit && _activatedThisVisit.Contains(effect)) return false;
        _activatedThisVisit.Add(effect);
        if (!_activeEffects.Contains(effect)) { _activeEffects.Add(effect); }
        if (!context.IsForced) { _eventCountsThisVisit[effect.Impact] = eventCount + 1; }
        activate();
        return true;
    }

    private bool CanActivate(EffectContext context, bool duringLanding) {
        return !_disposed && _moonVisit != null && (_moonVisit.shipHasLanded || duringLanding) &&
            _moonVisit == StartOfRound.Instance && context.Player != null &&
            context.Player == GetSessionPlayer() && (context.IsForced || !context.Player.isPlayerDead);
    }

    private sealed class RegisteredEffect {
        public RegisteredEffect(
            ConfigEntry<bool> enabled,
            ConfigEntry<float> chance,
            EffectImpact impact,
            Func<EffectContext, Action?> prepareActivation,
            Action deactivate,
            Predicate<EffectContext>? canRun,
            bool repeatDuringVisit,
            bool persistAfterDeath) {
            Enabled = enabled;
            Chance = chance;
            Impact = impact;
            PrepareActivation = prepareActivation;
            Deactivate = deactivate;
            CanRun = canRun;
            RepeatDuringVisit = repeatDuringVisit;
            PersistAfterDeath = persistAfterDeath;
        }

        public ConfigEntry<bool> Enabled { get; }
        public ConfigEntry<float> Chance { get; }
        public EffectImpact Impact { get; }
        public Func<EffectContext, Action?> PrepareActivation { get; }
        public Action Deactivate { get; }
        public Predicate<EffectContext>? CanRun { get; }
        public bool RepeatDuringVisit { get; }
        public bool PersistAfterDeath { get; }
    }
}
