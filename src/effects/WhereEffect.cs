using System.Collections.Generic;
using System.Reflection.Emit;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;

namespace SchizoLC;

internal sealed class WhereEffect : EffectModule, IEffect<WhereEffect.Disappearance> {
    private const double SightCheckInterval = 0.1;
    private const double HiddenDuration = 10;
    private const float MinimumMovementSquared = 0.05f * 0.05f;

    private static WhereEffect? _active;

    private readonly EffectTrigger _leftSight = new();
    private readonly Dictionary<PlayerControllerB, Vector3> _visibleTeammates = new();
    private readonly Dictionary<Renderer, bool> _renderers = new();
    private PlayerControllerB? _observer;
    private PlayerControllerB? _departingTeammate;
    private Disappearance? _disappearance;
    private double _nextSightCheck;
    private double _revealAfter;

    public override void Register(EffectRegistry registry) {
        registry.Register<Disappearance>("Where", _leftSight,
            EffectRegistry.EffectImpact.Medium, 1f, TryPrepare, this, repeatDuringVisit: true);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(FootstepPatch)).Patch();
    }

    private bool TryPrepare(EffectContext context, out Disappearance disappearance) {
        disappearance = default;
        var round = StartOfRound.Instance;
        if (SoloEffect.IsActive || round == null || round.shipIsLeaving) return false;

        var teammate = context.IsForced ? FindClosestTeammate(context.Player, round) : _departingTeammate;
        if (!IsTeammate(context.Player, teammate)) return false;

        disappearance = new Disappearance(round, context.Player, teammate!);
        return true;
    }

    public void Activate(Disappearance disappearance) {
        Deactivate();
        _disappearance = disappearance;
        _revealAfter = Time.realtimeSinceStartupAsDouble + HiddenDuration;
        _active = this;

        var teammate = disappearance.Teammate;
        if (teammate.meshContainer != null) {
            foreach (var renderer in teammate.meshContainer.GetComponentsInChildren<Renderer>(true))
                HideRenderer(renderer);
        }

        HideRenderer(teammate.thisPlayerModel);
        HideRenderer(teammate.thisPlayerModelLOD1);
        HideRenderer(teammate.thisPlayerModelLOD2);
        HideRenderer(teammate.playerBetaBadgeMesh);
        HideName(teammate);
    }

    public override void LateUpdate() {
        var round = StartOfRound.Instance;
        var observer = GameNetworkManager.Instance?.localPlayerController;
        if (round == null || !round.shipHasLanded || round.shipIsLeaving || SoloEffect.IsActive ||
            observer == null) {
            Deactivate();
            return;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        var camera = observer.isPlayerDead ? round.activeCamera : observer.gameplayCamera;
        if (_disappearance is { } disappearance) {
            var teammate = disappearance.Teammate;
            if (disappearance.Round != round || disappearance.Observer != observer ||
                !IsTeammate(observer, teammate) ||
                (now >= _revealAfter && camera != null && !IsInSight(camera, teammate, round))) {
                Deactivate();
            } else {
                HideName(teammate);
            }
            return;
        }

        if (_observer != observer || observer.isPlayerDead || !observer.isPlayerControlled || camera == null) {
            _visibleTeammates.Clear();
            _observer = observer;
            if (observer.isPlayerDead || !observer.isPlayerControlled || camera == null) return;
        }
        if (now < _nextSightCheck) return;

        _nextSightCheck = now + SightCheckInterval;
        foreach (var teammate in round.allPlayerScripts) {
            if (teammate == null) continue;

            if (!IsTeammate(observer, teammate)) {
                _visibleTeammates.Remove(teammate);
                continue;
            }

            var position = teammate.transform.position;
            if (IsInSight(camera, teammate, round)) {
                _visibleTeammates[teammate] = position;
                continue;
            }

            if (!_visibleTeammates.Remove(teammate, out var previousPosition) ||
                (position - previousPosition).sqrMagnitude < MinimumMovementSquared)
                continue;

            _departingTeammate = teammate;
            _leftSight.Fire(new EffectContext(observer));
            _departingTeammate = null;
            if (_active == this) break;
        }
    }

    private static bool IsTeammate(PlayerControllerB observer, PlayerControllerB? teammate) {
        return teammate != null && teammate != observer && teammate.isPlayerControlled &&
            !teammate.isPlayerDead && teammate.thisPlayerModel != null;
    }

    private static PlayerControllerB? FindClosestTeammate(PlayerControllerB observer, StartOfRound round) {
        var camera = observer.isPlayerDead ? round.activeCamera : observer.gameplayCamera;
        var origin = camera != null ? camera.transform.position : observer.transform.position;
        PlayerControllerB? closest = null;
        float closestDistance = float.PositiveInfinity;
        foreach (var teammate in round.allPlayerScripts) {
            if (!IsTeammate(observer, teammate)) continue;

            float distance = (teammate.transform.position - origin).sqrMagnitude;
            if (distance >= closestDistance) continue;

            closest = teammate;
            closestDistance = distance;
        }
        return closest;
    }

    private static bool IsInSight(Camera camera, PlayerControllerB teammate, StartOfRound round) {
        if ((camera.cullingMask & (1 << teammate.thisPlayerModel.gameObject.layer)) == 0) return false;

        // Use live avatar positions so sight checks keep working when the mesh is hidden.
        var feet = teammate.transform.position;
        var view = teammate.gameplayCamera;
        var head = view != null ? view.transform.position : feet + Vector3.up * 1.75f;
        return EffectContext.CanSee(camera, head, round) ||
            EffectContext.CanSee(camera, Vector3.Lerp(feet, head, 0.6f), round) ||
            EffectContext.CanSee(camera, Vector3.Lerp(feet, head, 0.25f), round);
    }

    private void HideRenderer(Renderer? renderer) {
        if (renderer == null) return;

        _renderers.TryAdd(renderer, renderer.forceRenderingOff);
        renderer.forceRenderingOff = true;
    }

    private static void HideName(PlayerControllerB teammate) {
        if (teammate.usernameAlpha != null) { teammate.usernameAlpha.alpha = 0f; }
    }

    internal static void CancelActive() { _active?.Deactivate(); }

    public void Deactivate() {
        if (_active == this) _active = null;
        foreach (var (renderer, wasHidden) in _renderers) {
            if (renderer != null) { renderer.forceRenderingOff = wasHidden; }
        }

        _renderers.Clear();
        _visibleTeammates.Clear();
        _observer = null;
        _disappearance = null;
    }

    internal static bool HidesPlayer(PlayerControllerB player) {
        return _active?._disappearance?.Teammate == player;
    }

    [HarmonyPatch(typeof(PlayerControllerB), "PlayFootstepSound")]
    private static class FootstepPatch {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
            var play = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayOneShot),
                new[] { typeof(AudioClip), typeof(float) });
            var transmit = AccessTools.Method(typeof(WalkieTalkie), nameof(WalkieTalkie.TransmitOneShotAudio));
            var playLocally = AccessTools.Method(typeof(FootstepPatch), nameof(PlayLocally));
            var playOnRadio = AccessTools.Method(typeof(FootstepPatch), nameof(PlayOnRadio));

            foreach (var instruction in instructions) {
                // Leave the game's footstep counters and held-item effects intact.
                if (instruction.Calls(play)) {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = playLocally;
                } else if (instruction.Calls(transmit)) {
                    instruction.operand = playOnRadio;
                }
                yield return instruction;
            }
        }

        private static bool MutesFootsteps(AudioSource source) {
            return _active?._disappearance?.Teammate is { } teammate &&
                teammate != null && teammate.movementAudio == source;
        }

        private static void PlayLocally(AudioSource source, AudioClip clip, float volume) {
            if (!MutesFootsteps(source)) { source.PlayOneShot(clip, volume); }
        }

        private static void PlayOnRadio(AudioSource source, AudioClip clip, float volume) {
            if (!MutesFootsteps(source)) { WalkieTalkie.TransmitOneShotAudio(source, clip, volume); }
        }
    }

    internal readonly struct Disappearance {
        public Disappearance(StartOfRound round, PlayerControllerB observer, PlayerControllerB teammate) {
            Round = round;
            Observer = observer;
            Teammate = teammate;
        }

        public StartOfRound Round { get; }
        public PlayerControllerB Observer { get; }
        public PlayerControllerB Teammate { get; }
    }
}
