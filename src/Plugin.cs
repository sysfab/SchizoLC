using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using ChatCommandAPI.Utils;
using HarmonyLib;

namespace SchizoLC;

[BepInPlugin(PluginId, "SchizoLC", "0.1.0")]
[BepInDependency(ChatCommandAPI.MyPluginInfo.PLUGIN_GUID)]
public sealed class Plugin : BaseUnityPlugin {
    private const string PluginId = "sysfab.schizolc";

    public EffectRegistry? Effects => EffectRuntime.Current?.Effects;

    private void Awake() {
        // Bind settings before the main menu builds its mod configuration list.
        using (var settings = new EffectRegistry(Config)) {
            settings.LoadEffects(Logger);
        }

        var harmony = new Harmony(PluginId);
        StartRoundPatch.Initialize(Config, Logger);
        harmony.CreateClassProcessor(typeof(StartRoundPatch)).Patch();
        _ = new TriggerCommand(Logger);
        Logger.LogInfo("SchizoLC loaded");
    }

    [HarmonyPatch(typeof(StartOfRound), "Start")]
    private static class StartRoundPatch {
        private static ConfigFile _config = null!;
        private static ManualLogSource _logger = null!;

        internal static void Initialize(ConfigFile config, ManualLogSource logger) {
            _config = config;
            _logger = logger;
        }

        private static void Postfix(StartOfRound __instance) {
            var runtime = __instance.gameObject.AddComponent<EffectRuntime>();
            var harmony = new Harmony($"{PluginId}.effects.{__instance.GetInstanceID()}");
            runtime.Initialize(new EffectRegistry(_config), harmony, _logger);
        }
    }

    private sealed class TriggerCommand : ChatCommandAPI.Command {
        private readonly ManualLogSource _logger;

        public TriggerCommand(ManualLogSource logger) { _logger = logger; }

        public override string Command => "trigger";
        public override string Description => "List SchizoLC events or activate one locally.";
        public override string[] Syntax => new[] { "[event name]" };

        public override void Invoke(string args) {
            string id = args.Trim();
            var effects = EffectRuntime.Current?.Effects;
            string message;
            if (effects == null || !effects.IsInGame)
                message = "You must be in an active game to use /trigger.";
            else
                message = id.Length == 0
                    ? $"Usage: /trigger <event name>. {effects.AvailableEvents}"
                    : effects.ForceActivate(id);

            _logger.LogInfo($"/trigger {id}: {message}");
            Chat.Print($"SchizoLC: {message}");
        }
    }
}
