using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace SchizoLC;

internal sealed class EffectRuntime : MonoBehaviour {
    internal static EffectRuntime? Current {
        get {
            var round = StartOfRound.Instance;
            return round != null ? round.GetComponent<EffectRuntime>() : null;
        }
    }

    internal EffectRegistry? Effects { get; private set; }

    private Harmony? _harmony;
    private ManualLogSource? _logger;
    private float _returnBlinkUntil;
    private Image? _blackout;

    internal void Initialize(EffectRegistry effects, Harmony harmony, ManualLogSource logger) {
        Effects = effects;
        _harmony = harmony;
        _logger = logger;
        effects.LoadEffects(logger);
        effects.InstallPatches(harmony);
        logger.LogInfo($"Registered {effects.RegisteredEventCount} events for the game session.");
    }

    private void Update() { Effects?.Update(); }
    private void LateUpdate() {
        Effects?.LateUpdateEffects();
        bool showBlackout = Time.unscaledTime < _returnBlinkUntil;
        if (showBlackout && _blackout == null) {
            var hud = HUDManager.Instance;
            var canvas = hud != null && hud.gameOverAnimator != null
                ? hud.gameOverAnimator.GetComponentInParent<Canvas>()
                : null;
            if (canvas == null) return;

            // A screen-space overlay would cover the camera-rendered HUD regardless of sort order.
            _blackout = new GameObject("SchizoLC Blackout", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            var rootCanvas = canvas.rootCanvas;
            _blackout.gameObject.layer = rootCanvas.gameObject.layer;
            var rect = _blackout.rectTransform;
            rect.SetParent(rootCanvas.transform, false);
            rect.SetAsFirstSibling();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            _blackout.color = Color.black;
            _blackout.raycastTarget = false;
        }
        if (_blackout != null) _blackout.enabled = showBlackout;
    }

    internal void BlinkOnReturn() {
        _returnBlinkUntil = Time.unscaledTime + 0.12f;
    }

    private void OnDisable() {
        if (_blackout != null) _blackout.enabled = false;
    }

    private void OnDestroy() {
        if (_blackout != null) Destroy(_blackout.gameObject);
        _logger?.LogInfo($"SchizoLC runtime destroyed with {Effects?.RegisteredEventCount ?? 0} registered events.");
        Effects?.Dispose();
        _harmony?.UnpatchSelf();
    }
}
