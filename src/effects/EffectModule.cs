using HarmonyLib;

namespace SchizoLC;

// The registry creates one instance of each concrete module in this assembly.
internal abstract class EffectModule {
    public abstract void Register(EffectRegistry registry);

    public virtual void InstallPatches(Harmony harmony) { }

    public virtual void LateUpdate() { }

    public virtual void Dispose() { }
}
