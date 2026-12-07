using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SchizoLC;

internal sealed partial class MainlessEffect {
    private readonly Dictionary<EntranceTeleport, GameObject> _barricades = new();
    private Material? _woodMaterial;
    private Texture2D? _woodTexture;

    private void AddBarricade(EntranceTeleport entrance, GameObject? visualDoor) {
        if (_barricades.ContainsKey(entrance) || entrance.entrancePoint == null ||
            !entrance.TryGetComponent<BoxCollider>(out var doorway))
            return;

        bool inside = !entrance.isEntranceToBuilding;
        var facing = Vector3.ProjectOnPlane(entrance.entrancePoint.forward, Vector3.up).normalized;
        if (facing == Vector3.zero || !PrepareWoodMaterial()) return;

        // The arrival point faces into the room. Align to the box's axes to match the frame exactly.
        if (inside) {
            var boxRight = Vector3.ProjectOnPlane(doorway.transform.right, Vector3.up).normalized;
            var boxForward = Vector3.ProjectOnPlane(doorway.transform.forward, Vector3.up).normalized;
            var normal = Mathf.Abs(Vector3.Dot(facing, boxRight)) > Mathf.Abs(Vector3.Dot(facing, boxForward))
                ? boxRight : boxForward;
            facing = normal * Mathf.Sign(Vector3.Dot(normal, facing));
        }

        var rotation = Quaternion.LookRotation(facing);
        var bounds = ProjectBounds(doorway.transform, new Bounds(doorway.center, doorway.size), rotation);
        if (inside && FindDoorFrame(visualDoor) is { } frame) {
            bounds = ProjectBounds(frame.transform, frame.localBounds, rotation);
        }

        var barricade = new GameObject("SchizoLC Mainless Barricade");
        SceneManager.MoveGameObjectToScene(barricade, entrance.gameObject.scene);
        var center = bounds.center;
        center.z = bounds.max.z + 0.07f;
        barricade.transform.SetPositionAndRotation(rotation * center, rotation);
        _barricades.Add(entrance, barricade);

        var tint = new MaterialPropertyBlock();
        float width = bounds.size.x;
        float height = bounds.size.y;
        if (inside) {
            AddBoard(barricade.transform, "Backing panel", new Vector3(0f, 0f, -0.0625f),
                new Vector3(width + 0.1f, height + 0.04f, 0.04f), 0f, 0.52f, tint);
        }

        const int boardCount = 9;
        float rowHeight = height / boardCount;
        for (int row = 0; row < boardCount; row++) {
            float y = -height * 0.5f + (row + 0.5f) * rowHeight;
            float x = (row % 3 - 1) * 0.035f;
            float shade = 0.72f + (row * 7 % boardCount) * 0.03f;
            AddBoard(barricade.transform, "Plank", new Vector3(x, y, 0f),
                new Vector3(width + 0.13f, rowHeight * 0.98f, 0.085f), 0f, shade, tint);
        }

        float braceHeight = height * 0.92f;
        float braceSpacing = width * 0.37f;
        AddBoard(barricade.transform, "Upright", new Vector3(-braceSpacing, 0f, 0.085f),
            new Vector3(braceHeight, 0.16f, 0.085f), 90f, 0.62f, tint);
        AddBoard(barricade.transform, "Upright", new Vector3(braceSpacing, 0f, 0.085f),
            new Vector3(braceHeight, 0.16f, 0.085f), 90f, 0.68f, tint);

        var diagonal = new Vector2(braceSpacing * 2f, braceHeight * 0.82f);
        float angle = Mathf.Atan2(diagonal.y, diagonal.x) * Mathf.Rad2Deg;
        AddBoard(barricade.transform, "Diagonal brace", new Vector3(0f, 0f, 0.09f),
            new Vector3(diagonal.magnitude, 0.16f, 0.085f), angle, 0.78f, tint);
    }

    private static MeshRenderer? FindDoorFrame(GameObject? visualDoor) {
        if (visualDoor == null) return null;

        // Use the stationary frame instead of the moving door leaves.
        foreach (Transform child in visualDoor.transform) {
            if (child.name.Contains("DoorFrame", StringComparison.OrdinalIgnoreCase) &&
                child.TryGetComponent<MeshRenderer>(out var frame))
                return frame;
        }
        return null;
    }

    private static Bounds ProjectBounds(Transform source, Bounds bounds, Quaternion rotation) {
        var inverse = Quaternion.Inverse(rotation);
        var halfSize = bounds.extents;
        var x = inverse * source.TransformVector(Vector3.right * halfSize.x);
        var y = inverse * source.TransformVector(Vector3.up * halfSize.y);
        var z = inverse * source.TransformVector(Vector3.forward * halfSize.z);
        var size = 2f * new Vector3(
            Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
            Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
            Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
        return new Bounds(inverse * source.TransformPoint(bounds.center), size);
    }

    private void AddBoard(Transform parent, string name, Vector3 position, Vector3 size, float angle, float shade,
        MaterialPropertyBlock tint) {
        var board = GameObject.CreatePrimitive(PrimitiveType.Cube);
        board.name = name;
        board.transform.SetParent(parent, false);
        board.transform.SetLocalPositionAndRotation(position, Quaternion.Euler(0f, 0f, angle));
        board.transform.localScale = size;

        // The existing doorway collider already blocks movement.
        var collider = board.GetComponent<Collider>();
        collider.enabled = false;
        Object.Destroy(collider);

        var renderer = board.GetComponent<Renderer>();
        renderer.sharedMaterial = _woodMaterial;
        tint.SetColor("_BaseColor", new Color(shade, shade, shade));
        renderer.SetPropertyBlock(tint);
    }

    private bool PrepareWoodMaterial() {
        if (_woodMaterial != null) return true;

        var shader = Shader.Find("HDRP/Lit");
        if (shader == null) return false;

        const int width = 128;
        const int height = 64;
        _woodTexture = new Texture2D(width, height, TextureFormat.RGBA32, true);
        _woodTexture.name = "SchizoLC Weathered Wood";
        var pixels = new Color[width * height];
        var dark = new Color(0.28f, 0.21f, 0.15f);
        var light = new Color(0.62f, 0.53f, 0.40f);
        for (int y = 0; y < height; y++) {
            for (int x = 0; x < width; x++) {
                float warp = Mathf.PerlinNoise(x * 0.038f, y * 0.065f) * 1.6f;
                float grain = Mathf.PerlinNoise(x * 0.024f, y * 0.49f + warp);
                float wear = Mathf.PerlinNoise(x * 0.15f, y * 0.24f) * 0.2f;
                pixels[y * width + x] = Color.Lerp(dark, light, grain * 0.8f + wear);
            }
        }
        _woodTexture.SetPixels(pixels);
        _woodTexture.Apply(updateMipmaps: true, makeNoLongerReadable: true);
        _woodMaterial = new Material(shader);
        _woodMaterial.SetTexture("_BaseColorMap", _woodTexture);
        _woodMaterial.SetFloat("_Smoothness", 0.16f);
        return true;
    }

    private void RemoveBarricades() {
        foreach (var barricade in _barricades.Values) {
            if (barricade == null) continue;

            barricade.SetActive(false);
            Object.Destroy(barricade);
        }
        _barricades.Clear();

        if (_woodMaterial != null) Object.Destroy(_woodMaterial);
        if (_woodTexture != null) Object.Destroy(_woodTexture);
        _woodMaterial = null;
        _woodTexture = null;
    }
}
