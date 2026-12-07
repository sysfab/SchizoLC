namespace SchizoLC;

internal sealed class LeavingEffect : EffectModule, IEffect<LeavingEffect.Announcement> {
    private const float MinimumElapsedHours = 2f;

    // Match the game's lead time for an early departure vote.
    private const float DepartureLeadTime = 0.1f;

    public override void Register(EffectRegistry registry) {
        registry.Register<Announcement>("Leaving", EffectTrigger.FacilityAloneIntervalElapsed,
            EffectRegistry.EffectImpact.Low, 2f,
            TryPrepare, this);
    }

    private static bool TryPrepare(EffectContext context, out Announcement announcement) {
        announcement = default;
        var round = StartOfRound.Instance;
        var time = TimeOfDay.Instance;
        var hud = HUDManager.Instance;
        if (round == null || time == null || hud == null)
            return false;

        float moonTime = context.MoonTime ?? time.normalizedTimeOfDay;
        float departure = moonTime + DepartureLeadTime;
        if (!context.IsForced && (context.Location != EffectLocation.Facility ||
            context.MoonTime == null || round.shipIsLeaving || time.shipLeavingAlertCalled ||
            moonTime * time.numberOfHours < MinimumElapsedHours || departure >= time.shipLeaveAutomaticallyTime))
            return false;

        string departureTime = hud.GetClockTimeFormatted(departure, time.numberOfHours, createNewLine: false);
        announcement = new Announcement(hud, departureTime);
        return true;
    }

    public void Activate(Announcement announcement) {
        announcement.Hud.ReadDialogue(new[] {
            new DialogueSegment {
                bodyText = $"Ship autopilot will leave at {announcement.DepartureTime}. A vote has been cast.",
            },
        });
    }

    // The HUD closes the dialogue after the segment's display time.
    public void Deactivate() { }

    internal readonly struct Announcement {
        public Announcement(HUDManager hud, string departureTime) {
            Hud = hud;
            DepartureTime = departureTime;
        }

        public HUDManager Hud { get; }
        public string DepartureTime { get; }
    }
}
