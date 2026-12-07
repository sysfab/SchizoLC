using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace SchizoLC;

internal sealed class IsItLootEffect : EffectModule, IEffect<List<Item>> {
    private static IsItLootEffect? _instance;
    private readonly System.Random _random = new();
    private List<Item>? _scrapCandidates;
    private readonly List<Disguise> _disguises = new();

    public override void Register(EffectRegistry registry) {
        registry.Register<List<Item>>("IsItLoot", EffectTrigger.StartedLanding,
            EffectRegistry.EffectImpact.Medium, 2f, TryPrepare, this);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(MineStartPatch)).Patch();
        harmony.CreateClassProcessor(typeof(WalkieAudioPatch)).Patch();
        harmony.CreateClassProcessor(typeof(ScanPatch)).Patch();
        _instance = this;
    }

    public override void LateUpdate() {
        for (int i = _disguises.Count - 1; i >= 0; i--) {
            var disguise = _disguises[i];
            if (disguise.Mine == null) {
                disguise.Restore();
                _disguises.RemoveAt(i);
            } else if (disguise.Mine.hasExploded) {
                disguise.HideScanNode();
            }
        }
    }

    private static bool TryPrepare(EffectContext context, out List<Item> candidates) {
        candidates = new List<Item>();
        var items = StartOfRound.Instance?.allItemsList?.itemsList;
        if (items == null) return false;

        foreach (var item in items) {
            if (item != null && item.isScrap && FindScanNode(item) != null)
                candidates.Add(item);
        }
        return candidates.Count > 0;
    }

    public void Activate(List<Item> candidates) {
        _scrapCandidates = candidates;
        foreach (var mine in Object.FindObjectsByType<Landmine>(FindObjectsSortMode.None))
            DisguiseMine(mine);
    }

    private void DisguiseMine(Landmine mine) {
        var candidates = _scrapCandidates;
        if (candidates == null || mine == null || mine.hasExploded || IsDisguised(mine)) return;

        var scrap = candidates[_random.Next(candidates.Count)];
        var template = FindScanNode(scrap)!;
        float multiplier = RoundManager.Instance != null ? RoundManager.Instance.scrapValueMultiplier : 1f;
        int value = (int)(_random.Next(scrap.minValue, Mathf.Max(scrap.minValue, scrap.maxValue)) * multiplier);
        var disguise = new Disguise(mine, template, scrap.itemName, value);
        disguise.Apply();
        _disguises.Add(disguise);
    }

    private static ScanNodeProperties? FindScanNode(Item scrap) {
        return scrap.spawnPrefab != null ? scrap.spawnPrefab.GetComponentInChildren<ScanNodeProperties>(true) : null;
    }

    private bool IsDisguised(Landmine mine) {
        foreach (var disguise in _disguises) {
            if (disguise.Mine == mine) return true;
        }
        return false;
    }

    public void Deactivate() {
        _scrapCandidates = null;
        foreach (var disguise in _disguises) disguise.Restore();
        _disguises.Clear();
    }

    public override void Dispose() {
        if (_instance == this) _instance = null;
    }

    [HarmonyPatch(typeof(Landmine), "Start")]
    private static class MineStartPatch {
        private static void Postfix(Landmine __instance) {
            _instance?.DisguiseMine(__instance);
        }
    }

    [HarmonyPatch(typeof(WalkieTalkie), nameof(WalkieTalkie.TransmitOneShotAudio))]
    private static class WalkieAudioPatch {
        private static bool Prefix(AudioSource audioSource) {
            var mine = audioSource != null ? audioSource.GetComponentInParent<Landmine>() : null;
            return mine == null || _instance?.IsDisguised(mine) != true;
        }
    }

    [HarmonyPatch(typeof(HUDManager), "AssignNewNodes")]
    private static class ScanPatch {
        private static void Postfix(HUDManager __instance, PlayerControllerB playerScript) {
            var effect = _instance;
            var camera = playerScript.gameplayCamera;
            if (effect == null || camera == null) return;

            foreach (var disguise in effect._disguises) {
                var node = disguise.ScanNode;
                if (node == null || !node.isActiveAndEnabled || disguise.Mine == null ||
                    disguise.Mine.hasExploded || HudScanner.IsOnScreen(__instance, node))
                    continue;

                // The scanner's forward sphere cast can miss a nearby collider it already overlaps.
                var viewport = camera.WorldToViewportPoint(node.transform.position);
                if (viewport.z <= camera.nearClipPlane || viewport.x < 0f || viewport.x > 1f ||
                    viewport.y < 0f || viewport.y > 1f)
                    continue;

                HudScanner.TryScanNode(__instance, node, playerScript);
            }
        }
    }

    private sealed class Disguise {
        private const int ScanNodeLayer = 22;
        private readonly ScanNodeProperties _template;
        private readonly string _itemName;
        private readonly int _value;
        private readonly List<AudioSource> _mutedSources = new();
        private readonly List<GameObject> _disabledLights = new();
        private GameObject? _scanObject;
        private ScanAppearance? _originalAppearance;

        public Disguise(Landmine mine, ScanNodeProperties template, string itemName, int value) {
            Mine = mine;
            _template = template;
            _itemName = itemName;
            _value = value;
        }

        public Landmine Mine { get; }
        public ScanNodeProperties? ScanNode { get; private set; }

        public void Apply() {
            // Leave the animator running. Its detonation event applies the explosion.
            foreach (string name in new[] { "BrightLight", "BrightLight2", "IndirectLight" }) {
                var light = Mine.transform.Find(name);
                if (light == null || !light.gameObject.activeSelf) continue;

                light.gameObject.SetActive(false);
                _disabledLights.Add(light.gameObject);
            }

            foreach (var source in Mine.GetComponentsInChildren<AudioSource>(true)) {
                if (source.mute) continue;

                source.mute = true;
                _mutedSources.Add(source);
            }

            // The vanilla scan node is a sibling of Landmine under the network prefab root.
            var root = Mine.GetComponentInParent<NetworkObject>();
            var node = root != null
                ? root.GetComponentInChildren<ScanNodeProperties>(true)
                : Mine.GetComponentInChildren<ScanNodeProperties>(true);
            if (node != null) {
                _originalAppearance = new ScanAppearance(node);
            } else {
                _scanObject = new GameObject("SchizoLC Scrap Scan Node");
                _scanObject.layer = ScanNodeLayer;
                _scanObject.transform.SetParent(Mine.transform, false);
                _scanObject.transform.position = Mine.transform.position + Vector3.up * 0.25f;
                _scanObject.AddComponent<BoxCollider>().size = Vector3.one * 0.3f;
                node = _scanObject.AddComponent<ScanNodeProperties>();
            }

            var disguise = new ScanAppearance {
                Header = string.IsNullOrEmpty(_template.headerText) ? _itemName : _template.headerText,
                SubText = $"Value: ${_value}",
                NodeType = 2,
                MinRange = 0,
                MaxRange = _template.maxRange,
                RequiresLineOfSight = _template.requiresLineOfSight,
                ScrapValue = _value,
                CreatureScanId = -1,
            };
            disguise.Apply(node);
            ScanNode = node;
        }

        public void HideScanNode() {
            if (ScanNode != null) ScanNode.maxRange = 0;
        }

        public void Restore() {
            if (_scanObject != null) {
                _scanObject.SetActive(false);
                Object.Destroy(_scanObject);
            } else if (ScanNode != null) {
                _originalAppearance?.Apply(ScanNode);
            }

            foreach (var light in _disabledLights) {
                if (light != null) light.SetActive(true);
            }
            foreach (var source in _mutedSources) {
                if (source != null) source.mute = false;
            }
        }
        private struct ScanAppearance {
            public string Header;
            public string SubText;
            public int NodeType;
            public int MinRange;
            public int MaxRange;
            public bool RequiresLineOfSight;
            public int ScrapValue;
            public int CreatureScanId;

            public ScanAppearance(ScanNodeProperties node) {
                Header = node.headerText;
                SubText = node.subText;
                NodeType = node.nodeType;
                MinRange = node.minRange;
                MaxRange = node.maxRange;
                RequiresLineOfSight = node.requiresLineOfSight;
                ScrapValue = node.scrapValue;
                CreatureScanId = node.creatureScanID;
            }

            public void Apply(ScanNodeProperties node) {
                int previousValue = node.nodeType == 2 ? node.scrapValue : 0;
                node.headerText = Header;
                node.subText = SubText;
                node.nodeType = NodeType;
                node.minRange = MinRange;
                node.maxRange = MaxRange;
                node.requiresLineOfSight = RequiresLineOfSight;
                node.scrapValue = ScrapValue;
                node.creatureScanID = CreatureScanId;

                var hud = HUDManager.Instance;
                if (hud == null) return;

                foreach (var entry in HudScanner.GetScanMarkers(hud)) {
                    if (entry.Value != node) continue;

                    int newValue = NodeType == 2 ? ScrapValue : 0;
                    hud.totalScrapScanned = Mathf.Max(0, hud.totalScrapScanned + newValue - previousValue);
                    entry.Key.GetComponent<Animator>().SetInteger("colorNumber", NodeType);
                    break;
                }
            }
        }

    }
}
