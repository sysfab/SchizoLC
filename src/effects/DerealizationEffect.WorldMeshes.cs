using System.Collections.Generic;
using GameNetcodeStuff;
using UnityEngine;
using UnityEngine.Rendering;

namespace SchizoLC;

internal sealed partial class DerealizationEffect {
    private const float MeshRange = 30f;
    private const int TriangleBudget = 20000;
    private const int TrianglesPerMesh = 3500;

    private readonly List<WorldMesh> _worldMeshes = new();

    private void PrepareWorldMeshes(PlayerControllerB player) {
        var camera = player.gameplayCamera;
        var origin = player.transform.position;
        var candidates = new List<(MeshFilter Filter, float Distance)>();

        foreach (var filter in Object.FindObjectsByType<MeshFilter>(FindObjectsSortMode.None)) {
            var source = filter.sharedMesh;
            if (source == null || !source.isReadable || !filter.TryGetComponent<MeshRenderer>(out var renderer) ||
                !renderer.enabled || renderer.forceRenderingOff || renderer.isPartOfStaticBatch ||
                renderer.additionalVertexStreams != null ||
                (camera.cullingMask & (1 << filter.gameObject.layer)) == 0)
                continue;

            var bounds = renderer.bounds;
            float distance = bounds.SqrDistance(origin);
            if (distance > MeshRange * MeshRange ||
                filter.GetComponentInParent<PlayerControllerB>() != null || filter.GetComponentInParent<Camera>() != null)
                continue;

            candidates.Add((filter, distance));
        }

        candidates.Sort((left, right) => left.Distance.CompareTo(right.Distance));
        var random = new System.Random();
        int remaining = TriangleBudget;
        foreach (var candidate in candidates) {
            if (remaining <= 0) break;

            var mesh = WorldMesh.Create(candidate.Filter, origin, random, Mathf.Min(remaining, TrianglesPerMesh));
            if (mesh == null) continue;

            _worldMeshes.Add(mesh);
            remaining -= mesh.TriangleCount;
        }
    }

    private void MoveWorldTriangles(float progress) {
        foreach (var mesh in _worldMeshes) mesh.MoveTriangles(progress);
    }

    private void RestoreWorldMeshes() {
        foreach (var mesh in _worldMeshes) mesh.Restore();
        _worldMeshes.Clear();
    }

    private sealed class WorldMesh {
        private readonly MeshFilter _filter;
        private readonly Mesh _original;
        private readonly Mesh _distorted;
        private readonly List<Vector3> _positions;
        private readonly Vector3[] _splitPositions;
        private readonly List<(Vector3 Offset, float Exponent, Vector3 Shake, float Frequency, float Phase)> _triangleMotions;

        private WorldMesh(MeshFilter filter, Mesh original, Mesh distorted, List<Vector3> positions,
            List<(Vector3 Offset, float Exponent, Vector3 Shake, float Frequency, float Phase)> triangleMotions) {
            _filter = filter;
            _original = original;
            _distorted = distorted;
            _positions = positions;
            _triangleMotions = triangleMotions;
            _splitPositions = new Vector3[triangleMotions.Count * 3];
            positions.CopyTo(original.vertexCount, _splitPositions, 0, _splitPositions.Length);
            _filter.sharedMesh = _distorted;
        }

        internal int TriangleCount => _triangleMotions.Count;

        internal static WorldMesh? Create(MeshFilter filter, Vector3 origin, System.Random random,
            int triangleLimit) {
            var original = filter.sharedMesh;
            var positions = new List<Vector3>();
            original.GetVertices(positions);
            var transform = filter.transform;
            var localToWorld = transform.localToWorldMatrix;
            var worldToLocal = transform.worldToLocalMatrix;
            var splitVertices = new List<int>();
            var motions = new List<(Vector3 Offset, float Exponent, Vector3 Shake, float Frequency, float Phase)>();
            var submeshIndices = new int[original.subMeshCount][];

            for (int submesh = 0; submesh < original.subMeshCount; submesh++) {
                var indices = original.GetIndices(submesh);
                submeshIndices[submesh] = indices;
                if (original.GetTopology(submesh) != MeshTopology.Triangles) continue;

                for (int i = 0; i < indices.Length && motions.Count < triangleLimit; i += 3) {
                    var a = localToWorld.MultiplyPoint3x4(positions[indices[i]]);
                    var b = localToWorld.MultiplyPoint3x4(positions[indices[i + 1]]);
                    var c = localToWorld.MultiplyPoint3x4(positions[indices[i + 2]]);
                    var center = (a + b + c) / 3f;
                    if ((center - origin).sqrMagnitude > MeshRange * MeshRange) continue;

                    for (int corner = i; corner < i + 3; corner++) {
                        int sourceVertex = indices[corner];
                        indices[corner] = positions.Count;
                        positions.Add(positions[sourceVertex]);
                        splitVertices.Add(sourceVertex);
                    }

                    float angle = (float)random.NextDouble() * Mathf.PI * 2f;
                    float y = (float)random.NextDouble() * 2f - 1f;
                    float horizontal = Mathf.Sqrt(1f - y * y);
                    var direction = new Vector3(Mathf.Cos(angle) * horizontal, y, Mathf.Sin(angle) * horizontal);
                    float edgeLength = Mathf.Max((a - b).magnitude, Mathf.Max((b - c).magnitude, (c - a).magnitude));
                    float distance = Mathf.Clamp(edgeLength * 0.1f, 0.02f, 0.22f);
                    distance *= Mathf.Lerp(0.55f, 1f, (float)random.NextDouble());
                    float exponent = Mathf.Lerp(1f, 2.5f, (float)random.NextDouble());
                    var sideways = new Vector3(-Mathf.Sin(angle), 0f, Mathf.Cos(angle));
                    var shake = worldToLocal.MultiplyVector(sideways * (distance * 0.16f));
                    float frequency = Mathf.Lerp(6f, 12f, (float)random.NextDouble());
                    float phase = (float)random.NextDouble() * Mathf.PI * 2f;
                    motions.Add((worldToLocal.MultiplyVector(direction * distance), exponent, shake, frequency, phase));
                }
            }

            if (motions.Count == 0) return null;

            var distorted = new Mesh {
                name = "SchizoLC Derealization " + original.name,
                indexFormat = positions.Count > ushort.MaxValue ? IndexFormat.UInt32 : original.indexFormat,
            };
            distorted.MarkDynamic();
            distorted.SetVertices(positions);

            var normals = new List<Vector3>();
            var vectors = new List<Vector4>();
            var colors = new List<Color>();
            original.GetNormals(normals);
            original.GetTangents(vectors);
            original.GetColors(colors);
            if (AppendSplitVertices(normals, splitVertices)) distorted.SetNormals(normals);
            if (AppendSplitVertices(vectors, splitVertices)) distorted.SetTangents(vectors);
            if (AppendSplitVertices(colors, splitVertices)) distorted.SetColors(colors);
            for (int channel = 0; channel < 8; channel++) {
                vectors.Clear();
                original.GetUVs(channel, vectors);
                if (AppendSplitVertices(vectors, splitVertices)) distorted.SetUVs(channel, vectors);
            }

            distorted.subMeshCount = original.subMeshCount;
            for (int submesh = 0; submesh < original.subMeshCount; submesh++)
                distorted.SetIndices(submeshIndices[submesh], original.GetTopology(submesh), submesh, false);

            var expandedBounds = original.bounds;
            var padding = Vector3.zero;
            foreach (var (offset, _, shake, _, _) in motions) {
                var extent = new Vector3(
                    Mathf.Abs(offset.x) + Mathf.Abs(shake.x),
                    Mathf.Abs(offset.y) + Mathf.Abs(shake.y),
                    Mathf.Abs(offset.z) + Mathf.Abs(shake.z));
                padding = Vector3.Max(padding, extent);
            }
            expandedBounds.Expand(2f * padding);
            distorted.bounds = expandedBounds;

            return new WorldMesh(filter, original, distorted, positions, motions);
        }

        private static bool AppendSplitVertices<T>(List<T> attribute, List<int> splitVertices) {
            if (attribute.Count == 0) return false;

            foreach (int vertex in splitVertices) attribute.Add(attribute[vertex]);
            return true;
        }

        internal void MoveTriangles(float progress) {
            if (_filter == null || _filter.sharedMesh != _distorted) return;

            int firstSplitVertex = _positions.Count - _splitPositions.Length;
            int vertex = 0;
            float elapsedRadians = progress * Duration * Mathf.PI * 2f;
            float shakeStrength = Mathf.Clamp01(progress * 8f);
            foreach (var (offset, exponent, shake, frequency, phase) in _triangleMotions) {
                float oscillation = Mathf.Sin(elapsedRadians * frequency + phase);
                var shift = offset * Mathf.Pow(progress, exponent) +
                    shake * (oscillation * shakeStrength);
                for (int corner = 0; corner < 3; corner++, vertex++)
                    _positions[firstSplitVertex + vertex] = _splitPositions[vertex] + shift;
            }
            _distorted.SetVertices(_positions, 0, _positions.Count, MeshUpdateFlags.DontRecalculateBounds);
        }

        internal void Restore() {
            if (_filter != null && _filter.sharedMesh == _distorted) _filter.sharedMesh = _original;
            Object.Destroy(_distorted);
        }
    }
}
