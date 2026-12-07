using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SchizoLC;

internal sealed partial class MainlessEffect : EffectModule, IEffect<EntranceTeleport[]> {
    private const int MainEntranceId = 0;

    private static MainlessEffect? _active;
    private readonly List<Renderer> _hiddenRenderers = new();
    private readonly List<Collider> _disabledScanColliders = new();
    private readonly Dictionary<InteractTrigger, (bool Interactable, string Tip, Sprite? Icon)> _triggers = new();
    private bool _refreshEntrances;

    public override void Register(EffectRegistry registry) {
        registry.Register<EntranceTeleport[]>("Mainless", EffectTrigger.StartedLanding,
            EffectRegistry.EffectImpact.High, 1f, TryPrepare, this,
            persistAfterDeath: true);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(EntranceAwakePatch)).Patch();
        harmony.CreateClassProcessor(typeof(EntranceUsePatch)).Patch();
        harmony.CreateClassProcessor(typeof(EntranceOpeningPatch)).Patch();
    }

    internal static bool HidesEntrance(EntranceTeleport entrance) {
        return _active != null && entrance.entranceId == MainEntranceId;
    }

    private static bool TryPrepare(EffectContext context, out EntranceTeleport[] entrances) {
        entrances = Object.FindObjectsByType<EntranceTeleport>(FindObjectsSortMode.None);
        return Array.Exists(entrances, entrance => entrance.entranceId == MainEntranceId);
    }

    public void Activate(EntranceTeleport[] entrances) {
        _active = this;
        HideEntrances(entrances);
    }

    public override void LateUpdate() {
        if (_active != this) return;

        if (StartOfRound.Instance.shipIsLeaving) {
            Deactivate();
        } else if (_refreshEntrances) {
            _refreshEntrances = false;
            HideEntrances(Object.FindObjectsByType<EntranceTeleport>(FindObjectsSortMode.None));
        }
    }

    private void HideEntrances(EntranceTeleport[] entrances) {
        foreach (var entrance in entrances) {
            if (!HidesEntrance(entrance)) continue;

            // Keep the teleport objects and their colliders available to vanilla game logic.
            if (entrance.TryGetComponent<InteractTrigger>(out var trigger) &&
                _triggers.TryAdd(trigger, (trigger.interactable, trigger.disabledHoverTip, trigger.disabledHoverIcon))) {
                trigger.interactable = false;
                trigger.disabledHoverTip = "";
                trigger.disabledHoverIcon = null;
            }

            HideRenderers(entrance.gameObject);
            var animator = entrance.thisEntranceAnimator;
            var visualDoor = animator != null ? animator.gameObject : null;
            if (visualDoor == null && !entrance.isEntranceToBuilding) {
                // Vanilla resolves the separate interior door lazily by tag.
                visualDoor = GameObject.FindGameObjectWithTag("InsideEntranceDoor");
            }
            if (visualDoor != null) HideRenderers(visualDoor);
            AddBarricade(entrance, visualDoor);
        }

        var hud = HUDManager.Instance;
        foreach (var node in Object.FindObjectsByType<ScanNodeProperties>(FindObjectsSortMode.None)) {
            if (!string.Equals(node.headerText, "Main entrance", StringComparison.OrdinalIgnoreCase)) continue;

            foreach (var collider in node.GetComponents<Collider>()) {
                if (!collider.enabled) continue;

                collider.enabled = false;
                _disabledScanColliders.Add(collider);
            }
            if (hud != null) HudScanner.RemoveNode(hud, node);
        }
    }

    private void HideRenderers(GameObject root) {
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true)) {
            if (renderer.forceRenderingOff) continue;

            renderer.forceRenderingOff = true;
            _hiddenRenderers.Add(renderer);
        }
    }

    public void Deactivate() {
        if (_active == this) _active = null;
        _refreshEntrances = false;
        RemoveBarricades();

        foreach (var renderer in _hiddenRenderers) {
            if (renderer != null) renderer.forceRenderingOff = false;
        }
        foreach (var collider in _disabledScanColliders) {
            if (collider != null) collider.enabled = true;
        }
        foreach (var (trigger, state) in _triggers) {
            if (trigger == null) continue;

            trigger.interactable = state.Interactable;
            trigger.disabledHoverTip = state.Tip;
            trigger.disabledHoverIcon = state.Icon;
        }

        _hiddenRenderers.Clear();
        _disabledScanColliders.Clear();
        _triggers.Clear();
    }

    [HarmonyPatch(typeof(EntranceTeleport), "Awake")]
    private static class EntranceAwakePatch {
        private static void Postfix(EntranceTeleport __instance) {
            if (_active is { } effect && HidesEntrance(__instance)) effect._refreshEntrances = true;
        }
    }

    [HarmonyPatch(typeof(EntranceTeleport), nameof(EntranceTeleport.TeleportPlayer))]
    private static class EntranceUsePatch {
        private static bool Prefix(EntranceTeleport __instance) { return !HidesEntrance(__instance); }
    }

    [HarmonyPatch(typeof(EntranceTeleport), nameof(EntranceTeleport.StartOpeningEntrance))]
    private static class EntranceOpeningPatch {
        private static bool Prefix(EntranceTeleport __instance) { return !HidesEntrance(__instance); }
    }
}
