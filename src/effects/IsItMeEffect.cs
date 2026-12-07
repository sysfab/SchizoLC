using System.Collections.Generic;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SchizoLC;

internal sealed partial class IsItMeEffect : EffectModule, IEffect<IsItMeEffect.Appearance> {
    private const float TeammateRadius = 5f;
    private const float DismissDistance = 1.5f;
    private const double SeenDuration = 2;
    private const double UnseenDuration = 8;

    private readonly EffectTrigger _doorCrossed = new();
    private readonly List<Apparition> _apparitions = new();
    private Vector3 _doorPosition;

    public override void Register(EffectRegistry registry) {
        registry.Register<Appearance>("IsItMe", _doorCrossed,
            EffectRegistry.EffectImpact.Low, 2f, TryPrepare, this, repeatDuringVisit: true);
    }

    private bool TryPrepare(EffectContext context, out Appearance appearance) {
        appearance = default;
        var round = StartOfRound.Instance;
        var camera = round.activeCamera;
        var player = context.Player;
        var model = player.thisPlayerModel;
        var animator = player.playerBodyAnimator;
        if (camera == null || model == null || model.sharedMesh == null || animator == null ||
            round.otherClientsAnimatorController == null)
            return false;

        var position = _doorPosition;
        if (context.IsForced) {
            // Allow manual activation anywhere on a landed moon, even without a doorway.
            var view = camera.transform;
            var forward = Vector3.ProjectOnPlane(view.forward, Vector3.up).normalized;
            if (forward.sqrMagnitude == 0f) { forward = player.transform.forward; }
            position = view.position + forward * 3f;
            position = FindFloor(position, 5f, round, player.transform.position.y);
        }

        appearance = new Appearance(player, position, FindBrackenVoice(round));
        return true;
    }

    private static AudioSource? FindBrackenVoice(StartOfRound round) {
        foreach (var level in round.levels) {
            if (level == null || level.Enemies == null) continue;

            foreach (var spawn in level.Enemies) {
                var prefab = spawn?.enemyType?.enemyPrefab;
                if (prefab != null && prefab.TryGetComponent<FlowermanAI>(out var bracken) &&
                    bracken.creatureAngerVoice != null && bracken.creatureAngerVoice.clip != null)
                    return bracken.creatureAngerVoice;
            }
        }
        return null;
    }

    private static Vector3 FindFloor(Vector3 from, float distance, StartOfRound round, float fallbackHeight) {
        if (Physics.Raycast(from, Vector3.down, out var hit, distance, round.collidersRoomDefaultAndFoliage,
                QueryTriggerInteraction.Ignore))
            return hit.point;

        return new Vector3(from.x, fallbackHeight, from.z);
    }

    public void Activate(Appearance appearance) {
        var player = appearance.Player;
        var source = player.thisPlayerModel;
        var rig = player.playerBodyAnimator;
        var root = new GameObject("SchizoLC Is It Me");
        root.SetActive(false);
        root.transform.position = appearance.Position;

        // Copy the mesh and its transform paths only. The stock remote animator idles with default inputs.
        var transforms = new Dictionary<Transform, Transform> { [player.transform] = root.transform };
        var mesh = CopyTransform(source.transform, transforms).gameObject.AddComponent<SkinnedMeshRenderer>();
        mesh.sharedMesh = source.sharedMesh;
        mesh.sharedMaterials = source.sharedMaterials;
        mesh.localBounds = source.localBounds;
        var bones = source.bones;
        for (int i = 0; i < bones.Length; i++) {
            if (bones[i] != null) { bones[i] = CopyTransform(bones[i], transforms); }
        }
        mesh.bones = bones;
        if (source.rootBone != null) { mesh.rootBone = CopyTransform(source.rootBone, transforms); }

        var animator = CopyTransform(rig.transform, transforms).gameObject.AddComponent<Animator>();
        animator.avatar = rig.avatar;
        animator.runtimeAnimatorController = StartOfRound.Instance.otherClientsAnimatorController;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        var voice = appearance.Voice;
        AudioSource? audio = null;
        if (voice != null) {
            audio = root.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.clip = voice.clip;
            audio.volume = voice.volume;
            audio.outputAudioMixerGroup = voice.outputAudioMixerGroup;
            audio.spatialBlend = 1f;
            audio.rolloffMode = AudioRolloffMode.Linear;
            audio.minDistance = 2f;
            audio.maxDistance = 18f;
        }

        Face(root.transform, StartOfRound.Instance.activeCamera.transform.position, 360f);
        _apparitions.Add(new Apparition(root, mesh, Time.realtimeSinceStartupAsDouble + UnseenDuration));
        root.SetActive(true);
        if (audio != null) { audio.Play(); }
    }

    private static Transform CopyTransform(Transform source, Dictionary<Transform, Transform> transforms) {
        if (transforms.TryGetValue(source, out var existing)) return existing;

        var parent = CopyTransform(source.parent, transforms);
        var copy = new GameObject(source.name) { layer = source.gameObject.layer }.transform;
        copy.SetParent(parent, false);
        copy.localPosition = source.localPosition;
        copy.localRotation = source.localRotation;
        copy.localScale = source.localScale;
        transforms.Add(source, copy);
        return copy;
    }

    public override void LateUpdate() {
        var round = StartOfRound.Instance;
        var player = GameNetworkManager.Instance?.localPlayerController;
        if (round == null || player == null || !round.shipHasLanded) {
            Deactivate();
            return;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        TrackCrossings(round, player, now);

        var camera = round.activeCamera;
        if (camera == null) return;

        for (int i = _apparitions.Count - 1; i >= 0; i--) {
            var apparition = _apparitions[i];
            if (apparition.Root == null) {
                _apparitions.RemoveAt(i);
                continue;
            }

            var body = apparition.Root.transform;
            var viewer = player.isPlayerDead ? camera.transform.position : player.transform.position;
            if ((viewer - body.position).sqrMagnitude < DismissDistance * DismissDistance ||
                now >= (apparition.HideAt ?? apparition.UnseenUntil)) {
                Object.Destroy(apparition.Root);
                _apparitions.RemoveAt(i);
                continue;
            }

            Face(body, viewer, 360f * Time.unscaledDeltaTime);
            if (!apparition.HideAt.HasValue &&
                (camera.cullingMask & (1 << apparition.Mesh.gameObject.layer)) != 0 &&
                (EffectContext.CanSee(camera, body.position + Vector3.up * 1.15f, round) ||
                 EffectContext.CanSee(camera, body.position + Vector3.up * 1.75f, round)))
                apparition.HideAt = now + SeenDuration;
        }
    }

    private static void Face(Transform body, Vector3 viewer, float maxDegrees) {
        var direction = Vector3.ProjectOnPlane(viewer - body.position, Vector3.up);
        if (direction.sqrMagnitude > 0.001f)
            body.rotation = Quaternion.RotateTowards(body.rotation, Quaternion.LookRotation(direction), maxDegrees);
    }

    public void Deactivate() {
        foreach (var apparition in _apparitions) {
            if (apparition.Root != null) { Object.Destroy(apparition.Root); }
        }
        _apparitions.Clear();
        ResetCrossings();
    }

    internal readonly struct Appearance {
        public Appearance(PlayerControllerB player, Vector3 position, AudioSource? voice) {
            Player = player;
            Position = position;
            Voice = voice;
        }

        public PlayerControllerB Player { get; }
        public Vector3 Position { get; }
        public AudioSource? Voice { get; }
    }

    private sealed class Apparition {
        public Apparition(GameObject root, SkinnedMeshRenderer mesh, double unseenUntil) {
            Root = root;
            Mesh = mesh;
            UnseenUntil = unseenUntil;
        }

        public GameObject Root { get; }
        public SkinnedMeshRenderer Mesh { get; }
        public double UnseenUntil { get; }
        public double? HideAt { get; set; }
    }
}
