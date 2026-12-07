using System;
using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SchizoLC;

internal sealed class BulletHellEffect : EffectModule, IEffect<EffectContext> {
    private const int ScanNodeLayer = 22;
    private const float MinAimDelay = 15f;
    private const float MaxAimDelay = 25f;

    private static BulletHellEffect? _instance;
    private readonly List<Renderer> _hiddenRenderers = new();
    private readonly List<GameObject> _hiddenLights = new();
    private readonly List<Collider> _disabledScanColliders = new();
    private bool _active;
    private PlayerControllerB? _player;
    private AudioSource? _aimAudio;
    private double? _nextAimAt;

    public override void Register(EffectRegistry registry) {
        registry.Register("BulletHell", EffectTrigger.StartedLanding,
            EffectRegistry.EffectImpact.High, 2f, this);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(TurretStartPatch)).Patch();
        _instance = this;
    }

    public void Activate(EffectContext context) {
        _active = true;
        _player = context.Player;
        _nextAimAt = null;
        if (_aimAudio == null) {
            var round = StartOfRound.Instance;
            if (round != null && round.levels != null) {
                foreach (var level in round.levels) {
                    if (level == null || level.spawnableMapObjects == null) continue;
                    foreach (var entry in level.spawnableMapObjects) {
                        var prefab = entry?.prefabToSpawn;
                        if (prefab != null && TryCreateAimAudio(prefab.GetComponentInChildren<Turret>(true)))
                            break;
                    }
                    if (_aimAudio != null) break;
                }
            }
        }

        foreach (var turret in UnityEngine.Object.FindObjectsByType<Turret>(
            FindObjectsInactive.Include, FindObjectsSortMode.None))
            Hide(turret);
    }

    private bool TryCreateAimAudio(Turret? turret) {
        if (turret == null || turret.detectPlayerSFX == null || turret.mainAudio == null) return false;

        var emitter = new GameObject("SchizoLC Turret Aim");
        _aimAudio = emitter.AddComponent<AudioSource>();
        _aimAudio.playOnAwake = false;
        _aimAudio.clip = turret.detectPlayerSFX;
        _aimAudio.outputAudioMixerGroup = turret.mainAudio.outputAudioMixerGroup;
        _aimAudio.volume = turret.mainAudio.volume;
        _aimAudio.pitch = turret.mainAudio.pitch;
        return true;
    }

    public override void LateUpdate() {
        if (_aimAudio == null) return;

        var round = StartOfRound.Instance;
        if (round == null || !round.shipHasLanded || round.shipIsLeaving ||
            _player == null || _player.isPlayerDead || EffectContext.GetLocation(_player) != EffectLocation.Facility) {
            if (_aimAudio.isPlaying) _aimAudio.Stop();
            _nextAimAt = null;
            return;
        }

        double now = Time.timeAsDouble;
        _nextAimAt ??= now + Random.Range(MinAimDelay, MaxAimDelay);
        if (now < _nextAimAt.Value) return;

        _aimAudio.Play();
        _nextAimAt = now + Random.Range(MinAimDelay, MaxAimDelay);
    }

    private void Hide(Turret turret) {
        if (_aimAudio == null) TryCreateAimAudio(turret);

        // The vanilla mesh and scan node are siblings of the turret script.
        var networkRoot = turret.GetComponentInParent<NetworkObject>(true);
        var root = networkRoot != null ? networkRoot.gameObject : turret.gameObject;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true)) {
            if (renderer.forceRenderingOff) continue;

            renderer.forceRenderingOff = true;
            _hiddenRenderers.Add(renderer);
        }

        // The vanilla animator changes Light.enabled on dedicated light objects.
        foreach (var light in root.GetComponentsInChildren<Light>(true)) {
            var lightObject = light.gameObject;
            if (!lightObject.activeSelf || lightObject == root || light.transform.childCount != 0 ||
                !Array.TrueForAll(light.GetComponents<Component>(), IsLightComponent)) continue;

            lightObject.SetActive(false);
            _hiddenLights.Add(lightObject);
        }

        var hud = HUDManager.Instance;
        foreach (var node in root.GetComponentsInChildren<ScanNodeProperties>(true)) {
            if (node.gameObject.layer != ScanNodeLayer) continue;

            foreach (var collider in node.GetComponents<Collider>()) {
                if (!collider.enabled) continue;

                collider.enabled = false;
                _disabledScanColliders.Add(collider);
            }

            // Let the HUD retire any marker already displayed for this node.
            if (hud != null) HudScanner.RemoveNode(hud, node);
        }
    }

    private static bool IsLightComponent(Component component) {
        return component is Transform or Light ||
            (component != null && component.GetType().FullName ==
                "UnityEngine.Rendering.HighDefinition.HDAdditionalLightData");
    }

    public void Deactivate() {
        _active = false;
        if (_aimAudio != null) {
            _aimAudio.Stop();
            UnityEngine.Object.Destroy(_aimAudio.gameObject);
        }
        _aimAudio = null;
        _player = null;
        _nextAimAt = null;

        foreach (var renderer in _hiddenRenderers) {
            if (renderer != null) renderer.forceRenderingOff = false;
        }
        foreach (var light in _hiddenLights) {
            if (light != null) light.SetActive(true);
        }
        foreach (var collider in _disabledScanColliders) {
            if (collider != null) collider.enabled = true;
        }
        _hiddenRenderers.Clear();
        _hiddenLights.Clear();
        _disabledScanColliders.Clear();
    }

    public override void Dispose() {
        if (_instance == this) _instance = null;
    }

    [HarmonyPatch(typeof(Turret), "Start")]
    private static class TurretStartPatch {
        private static void Postfix(Turret __instance) {
            if (_instance is { _active: true } effect) effect.Hide(__instance);
        }
    }
}
