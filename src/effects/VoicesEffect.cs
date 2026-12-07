using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Dissonance;
using Dissonance.Audio.Playback;
using HarmonyLib;
using UnityEngine;
using Random = System.Random;

namespace SchizoLC;

internal sealed class VoicesEffect : EffectModule, IEffect<EffectContext> {
    private static volatile VoicesEffect? _installed;
    private readonly ConditionalWeakTable<VoicePlayerState, VoiceHistory> _histories = new();
    private readonly ConditionalWeakTable<SamplePlaybackComponent, VoiceBinding> _bindings = new();
    private StartOfRound? _round;
    private int _activationCount;
    private volatile int _activation;

    public override void Register(EffectRegistry registry) {
        registry.Register("Voices", EffectTrigger.StartedLanding,
            EffectRegistry.EffectImpact.High, 1f, this);
    }

    public override void InstallPatches(Harmony harmony) {
        _round = StartOfRound.Instance;
        harmony.CreateClassProcessor(typeof(VoiceUpdatePatch)).Patch();
        harmony.CreateClassProcessor(typeof(VoiceAudioPatch)).Patch();
        harmony.CreateClassProcessor(typeof(VoiceDisabledPatch)).Patch();
        _installed = this;
    }

    public override void Dispose() {
        Deactivate();
        if (_installed == this) { _installed = null; }
    }

    public void Activate(EffectContext context) { _activation = ++_activationCount; }

    public void Deactivate() { _activation = 0; }

    private void Bind(VoicePlayback playback, SamplePlaybackComponent player) {
        if (_round == null || _round != StartOfRound.Instance || _round.voiceChatModule == null ||
            string.IsNullOrEmpty(playback.PlayerName)) {
            _bindings.Remove(player);
            return;
        }

        var voice = _round.voiceChatModule.FindPlayer(playback.PlayerName);
        if (voice == null || !voice.IsConnected || voice.IsLocalPlayer ||
            !ReferenceEquals(voice.Playback, playback)) {
            _bindings.Remove(player);
            return;
        }

        int sampleRate = AudioSettings.outputSampleRate;
        if (!_bindings.TryGetValue(player, out var binding) ||
            !ReferenceEquals(binding.Voice, voice) || binding.History.SampleRate != sampleRate) {
            if (!_histories.TryGetValue(voice, out var history) || history.SampleRate != sampleRate) {
                _histories.Remove(voice);
                history = new VoiceHistory(sampleRate);
                _histories.Add(voice, history);
            }

            _bindings.Remove(player);
            binding = new VoiceBinding(voice, history);
            _bindings.Add(player, binding);
        }

        binding.Audible = !voice.IsLocallyMuted && voice.Volume > 0f;
    }

    private static bool ShouldKeepPlaying(SamplePlaybackComponent player) {
        var effect = _installed;
        return effect != null && effect._activation != 0 &&
            effect._bindings.TryGetValue(player, out var binding) &&
            binding.Audible && binding.History.HasSamples;
    }

    [HarmonyPatch(typeof(VoicePlayback), nameof(VoicePlayback.Update))]
    private static class VoiceUpdatePatch {
        private static void Prefix(VoicePlayback __instance, SamplePlaybackComponent ____player) {
            _installed?.Bind(__instance, ____player);
        }

        private static void Postfix(VoicePlayback __instance, SamplePlaybackComponent ____player) {
            var source = __instance.AudioSource;
            if (!source.isPlaying && source.clip != null && ShouldKeepPlaying(____player)) { source.Play(); }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
            var stop = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.Stop), Type.EmptyTypes);
            var play = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.Play), Type.EmptyTypes);
            var player = AccessTools.Field(typeof(VoicePlayback), "_player");
            var stopWhenIdle = AccessTools.Method(typeof(VoiceUpdatePatch), nameof(StopWhenIdle));
            var playWhenNeeded = AccessTools.Method(typeof(VoiceUpdatePatch), nameof(PlayWhenNeeded));
            foreach (var instruction in instructions) {
                if (instruction.Calls(stop) || instruction.Calls(play)) {
                    // Keep the carrier running through both the start and end of a speech session.
                    yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction)
                        .MoveBlocksFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Ldfld, player);
                    yield return new CodeInstruction(OpCodes.Call,
                        instruction.Calls(stop) ? stopWhenIdle : playWhenNeeded);
                } else {
                    yield return instruction;
                }
            }
        }

        private static void StopWhenIdle(AudioSource source, SamplePlaybackComponent player) {
            if (!ShouldKeepPlaying(player)) { source.Stop(); }
        }

        private static void PlayWhenNeeded(AudioSource source, SamplePlaybackComponent player) {
            if (!source.isPlaying || !ShouldKeepPlaying(player)) { source.Play(); }
        }
    }

    [HarmonyPatch(typeof(SamplePlaybackComponent), nameof(SamplePlaybackComponent.OnDisable))]
    private static class VoiceDisabledPatch {
        private static void Postfix(SamplePlaybackComponent __instance) {
            _installed?._bindings.Remove(__instance);
        }
    }

    [HarmonyPatch(typeof(SamplePlaybackComponent), nameof(SamplePlaybackComponent.OnAudioFilterRead))]
    private static class VoiceAudioPatch {
        private static void Prefix(SamplePlaybackComponent __instance,
            out (VoicesEffect? Effect, VoiceBinding? Binding, bool HadSession) __state) {
            var effect = _installed;
            VoiceBinding? binding = null;
            effect?._bindings.TryGetValue(__instance, out binding);
            __state = (effect, binding, __instance.HasActiveSession);
        }

        private static void Postfix(SamplePlaybackComponent __instance, float[] data, int channels,
            (VoicesEffect? Effect, VoiceBinding? Binding, bool HadSession) __state) {
            var (effect, binding, hadSession) = __state;
            if (effect == null || binding == null) return;

            // Dissonance has decoded the real voice into its flatline carrier at this point.
            var history = binding.History;
            if (hadSession) { history.Capture(data, channels); }
            if (!__instance.HasActiveSession) { history.ResetCapture(); }

            int activation = effect._activation;
            if (activation == 0 || !history.HasSamples) return;

            if (binding.Audible) { history.Play(data, channels, activation); }
            else { Array.Clear(data, 0, data.Length); }
        }
    }

    private sealed class VoiceBinding {
        public VoiceBinding(VoicePlayerState voice, VoiceHistory history) {
            Voice = voice;
            History = history;
        }

        public VoicePlayerState Voice { get; }
        public VoiceHistory History { get; }
        public volatile bool Audible;
    }

    // Each history belongs to one connected Dissonance player. Only the audio thread writes its samples.
    private sealed class VoiceHistory {
        private const int Capacity = 10;
        private const float MinimumRms = 0.003f;

        private readonly Random _random = new();
        private readonly float[][] _samples = new float[Capacity][];
        private readonly float[] _capture;
        private readonly float[] _playing;
        private int _captured;
        private double _energy;
        private int _nextSlot;
        private volatile int _count;
        private int _position;
        private int _activation;

        public VoiceHistory(int sampleRate) {
            SampleRate = sampleRate;
            _capture = new float[sampleRate];
            _playing = new float[sampleRate];
            for (int i = 0; i < Capacity; i++) { _samples[i] = new float[sampleRate]; }
        }

        public int SampleRate { get; }
        public bool HasSamples => _count != 0;

        public void Capture(float[] data, int channels) {
            for (int i = 0; i < data.Length; i += channels) {
                float sample = data[i];
                _capture[_captured++] = sample;
                _energy += sample * sample;
                if (_captured < SampleRate) continue;

                if (_energy >= (double)MinimumRms * MinimumRms * SampleRate) {
                    var destination = _samples[_nextSlot];
                    for (int j = 0; j < SampleRate; j++) { destination[j] = _capture[SampleRate - 1 - j]; }
                    _nextSlot = (_nextSlot + 1) % Capacity;
                    if (_count < Capacity) { _count++; }
                }
                ResetCapture();
            }
        }

        public void ResetCapture() {
            _captured = 0;
            _energy = 0;
        }

        public void Play(float[] data, int channels, int activation) {
            if (_activation != activation) {
                _activation = activation;
                _position = SampleRate;
            }

            for (int i = 0; i < data.Length; i += channels) {
                if (_position == SampleRate) {
                    // Snapshot the selection so recording can overwrite any slot during playback.
                    Array.Copy(_samples[_random.Next(_count)], _playing, SampleRate);
                    _position = 0;
                }

                float sample = _playing[_position++];
                for (int channel = 0; channel < channels; channel++) { data[i + channel] = sample; }
            }
        }
    }
}
