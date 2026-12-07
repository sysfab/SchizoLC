using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;

namespace SchizoLC;

internal sealed class MixupEffect : EffectModule, IEffect<Dictionary<Transform, string>> {
    private readonly System.Random _random = new();
    private StartOfRound? _round;
    private Dictionary<Transform, string>? _names;
    private string? _displayedName;
    private string? _originalName;

    public override void Register(EffectRegistry registry) {
        registry.Register<Dictionary<Transform, string>>("Mixup", EffectTrigger.StartedLanding,
            EffectRegistry.EffectImpact.Low, 5f, TryPrepare, this);
    }

    private bool TryPrepare(EffectContext triggerContext, out Dictionary<Transform, string> names) {
        names = null!;
        var round = StartOfRound.Instance;
        if (round == null || round.mapScreen == null || round.mapScreenPlayerName == null) return false;

        var targets = new List<TransformAndName>();
        foreach (var target in round.mapScreen.radarTargets) {
            if (target == null || target.isNonPlayer || target.transform == null ||
                target.transform == triggerContext.Player.transform || string.IsNullOrEmpty(target.name))
                continue;

            var player = target.transform.GetComponent<PlayerControllerB>();
            if (player != null && (player.isPlayerControlled || player.isPlayerDead)) { targets.Add(target); }
        }

        if (targets.Count < 2) return false;

        var shuffled = targets.ToArray();
        // Sattolo's algorithm moves every name to a different target.
        for (int i = shuffled.Length - 1; i > 0; i--) {
            int other = _random.Next(i);
            (shuffled[i], shuffled[other]) = (shuffled[other], shuffled[i]);
        }

        names = new Dictionary<Transform, string>();
        for (int i = 0; i < targets.Count; i++)
            names.Add(targets[i].transform, shuffled[i].name);

        return true;
    }

    public void Activate(Dictionary<Transform, string> names) {
        Deactivate();
        _round = StartOfRound.Instance;
        _names = names;
        LateUpdate();
    }

    public override void LateUpdate() {
        if (_round == null || _names == null || _round.mapScreenPlayerName == null) return;

        var target = GetCurrentTarget();
        if (target != null && !target.isNonPlayer && target.transform != null &&
            _names.TryGetValue(target.transform, out var name)) {
            _originalName = target.name ?? "";
            _displayedName = name;
            var label = _round.mapScreenPlayerName;
            if (label.text != name) { label.text = name; }
            return;
        }

        RestoreLabel();
    }

    public void Deactivate() {
        RestoreLabel();
        _round = null;
        _names = null;
    }

    private void RestoreLabel() {
        if (_displayedName != null && _round != null && _round.mapScreenPlayerName != null &&
            _round.mapScreenPlayerName.text == _displayedName) {
            _round.mapScreenPlayerName.text = GetCurrentTarget()?.name ?? _originalName;
        }

        _displayedName = null;
        _originalName = null;
    }

    private TransformAndName? GetCurrentTarget() {
        var radar = _round != null ? _round.mapScreen : null;
        if (radar == null) return null;

        int index = radar.targetTransformIndex;
        return index >= 0 && index < radar.radarTargets.Count ? radar.radarTargets[index] : null;
    }
}
