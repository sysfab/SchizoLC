using System.Collections.Generic;
using System.Reflection;
using GameNetcodeStuff;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace SchizoLC;

internal sealed class EmptyHandsEffect : EffectModule, IEffect<EffectContext> {
    private const int UtilitySlot = 50;
    private const float HiddenDuration = 3f;
    private static readonly int CancelHolding = Animator.StringToHash("cancelHolding");

    private static EmptyHandsEffect? _active;
    private PlayerControllerB? _player;
    private GrabbableObject? _item;
    private int _slot;
    private double _nextChange;
    private HUDManager? _hud;
    private Graphic? _icon;
    private Graphic? _twoHandedIcon;
    private float _iconAlpha;
    private float _twoHandedIconAlpha;
    private Animator? _bodyAnimator;
    private bool _cancelHolding;
    private bool _hidden;
    private readonly List<Renderer> _hiddenRenderers = new();

    public override void Register(EffectRegistry registry) {
        registry.Register<EffectContext>("EmptyHands", EffectTrigger.PickedUpItem,
            EffectRegistry.EffectImpact.Low, 3f,
            TryPrepare, this, repeatDuringVisit: true);
    }

    public override void InstallPatches(Harmony harmony) {
        harmony.CreateClassProcessor(typeof(ScrollPatch)).Patch();
        harmony.CreateClassProcessor(typeof(UtilitySlotPatch)).Patch();
        harmony.CreateClassProcessor(typeof(DiscardInputPatch)).Patch();
        harmony.CreateClassProcessor(typeof(GrabPatch)).Patch();
        harmony.CreateClassProcessor(typeof(InventoryChangePatch)).Patch();
        harmony.CreateClassProcessor(typeof(InspectPatch)).Patch();
        harmony.CreateClassProcessor(typeof(ItemUsePatch)).Patch();
    }

    private bool TryPrepare(EffectContext context, out EffectContext prepared) {
        prepared = context;
        var player = context.Player;
        return !_hidden && (_active == null || context.IsForced || _item != player.currentlyHeldObjectServer) &&
            !player.isPlayerDead && player.isPlayerControlled && HUDManager.Instance != null &&
            player.currentlyHeldObjectServer != null && TryGetSlot(player, player.currentItemSlot) ==
            player.currentlyHeldObjectServer;
    }

    public void Activate(EffectContext context) {
        _player = context.Player;
        _item = _player.currentlyHeldObjectServer;
        _slot = _player.currentItemSlot;
        _nextChange = Time.realtimeSinceStartupAsDouble + Random.Range(1f, 2f);
        _active = this;
    }

    public override void LateUpdate() {
        if (_active != this) return;

        var player = _player;
        var round = StartOfRound.Instance;
        if (player == null || _item == null || player.isPlayerDead || !player.isPlayerControlled ||
            round == null || !round.shipHasLanded || round.shipIsLeaving || !StillHoldingItem(player) ||
            (_hidden && (_hud == null || _hud != HUDManager.Instance))) {
            Deactivate();
            return;
        }

        if (Time.realtimeSinceStartupAsDouble < _nextChange) return;
        if (_hidden) {
            Deactivate();
        } else if (!player.isGrabbingObjectAnimation && !player.activatingItem && !player.IsInspectingItem &&
            !Inventory.IsThrowingOrWaitingToDrop(player) && !player.jetpackControls &&
            !player.disablingJetpackControls && !(_item.itemProperties.holdButtonUse && _item.isBeingUsed)) {
            HideItem(player, _item);
        } else {
            Deactivate();
        }
    }

    private void HideItem(PlayerControllerB player, GrabbableObject item) {
        var hud = HUDManager.Instance;
        if (hud == null) { Deactivate(); return; }

        _hud = hud;
        var icons = hud.itemSlotIcons;
        _icon = _slot == UtilitySlot ? hud.itemOnlySlotIcon :
            icons != null && _slot >= 0 && _slot < icons.Length ? icons[_slot] : null;
        _twoHandedIcon = hud.holdingTwoHandedItem;
        _bodyAnimator = player.playerBodyAnimator;
        _hidden = true;
        _nextChange = Time.realtimeSinceStartupAsDouble + HiddenDuration;

        if (_bodyAnimator != null) {
            _cancelHolding = _bodyAnimator.GetBool(CancelHolding);
            _bodyAnimator.SetBool(CancelHolding, true);
        }
        _iconAlpha = HideIcon(_icon);
        _twoHandedIconAlpha = HideIcon(_twoHandedIcon);
        hud.ClearControlTips();

        foreach (var renderer in item.GetComponentsInChildren<Renderer>(true)) {
            if (renderer.forceRenderingOff) continue;

            renderer.forceRenderingOff = true;
            _hiddenRenderers.Add(renderer);
        }
        if (player.itemAudio != null && item.itemProperties.dropSFX != null)
            player.itemAudio.PlayOneShot(item.itemProperties.dropSFX);
    }

    public void Deactivate() {
        if (_active != this) return;

        var player = _player;
        var hud = _hud;
        bool wasHidden = _hidden;
        _active = null;
        if (wasHidden) RestorePresentation();
        _player = null;
        _item = null;
        _hud = null;
        _bodyAnimator = null;
        _icon = null;
        _twoHandedIcon = null;
        _hidden = false;
        if (wasHidden) RefreshControlTips(player, hud);
    }

    private void RestorePresentation() {
        foreach (var renderer in _hiddenRenderers) {
            if (renderer != null) renderer.forceRenderingOff = false;
        }
        _hiddenRenderers.Clear();

        RestoreIcon(_icon, _iconAlpha);
        RestoreIcon(_twoHandedIcon, _twoHandedIconAlpha);
        if (_bodyAnimator != null && _bodyAnimator.GetBool(CancelHolding))
            _bodyAnimator.SetBool(CancelHolding, _cancelHolding);
    }

    private static void RefreshControlTips(PlayerControllerB? player, HUDManager? hud) {
        if (player == null || player.isPlayerDead || hud == null || hud != HUDManager.Instance) return;

        var held = player.currentlyHeldObjectServer;
        if (held != null && held.isHeld && held.playerHeldBy == player &&
            TryGetSlot(player, player.currentItemSlot) == held) {
            held.SetControlTipsForItem();
        } else {
            hud.ClearControlTips();
        }
    }

    private static float HideIcon(Graphic? icon) {
        if (icon == null) return 0f;

        // Keep the HUD's enabled state and sprite available to inventory updates.
        var color = icon.color;
        float alpha = color.a;
        color.a = 0f;
        icon.color = color;
        return alpha;
    }

    private static void RestoreIcon(Graphic? icon, float alpha) {
        if (icon == null || icon.color.a != 0f) return;

        var color = icon.color;
        color.a = alpha;
        icon.color = color;
    }

    private bool StillHoldingItem(PlayerControllerB player) {
        return _item != null && _item.isHeld && _item.playerHeldBy == player &&
            player.currentItemSlot == _slot && player.currentlyHeldObjectServer == _item &&
            TryGetSlot(player, _slot) == _item;
    }

    private static GrabbableObject? TryGetSlot(PlayerControllerB player, int slot) {
        if (slot == UtilitySlot) return player.ItemOnlySlot;
        return player.ItemSlots != null && slot >= 0 && slot < player.ItemSlots.Length ? player.ItemSlots[slot] : null;
    }

    private static bool BlocksInventoryInput(PlayerControllerB player) {
        return _active is { _hidden: true } effect && effect._player == player &&
            !player.isPlayerDead && effect.StillHoldingItem(player);
    }

    [HarmonyPatch(typeof(PlayerControllerB), "ScrollMouse_performed")]
    private static class ScrollPatch {
        private static bool Prefix(PlayerControllerB __instance) {
            return __instance.inTerminalMenu || !BlocksInventoryInput(__instance);
        }
    }

    [HarmonyPatch(typeof(PlayerControllerB), "UseUtilitySlot_performed")]
    private static class UtilitySlotPatch {
        private static bool Prefix(PlayerControllerB __instance) { return !BlocksInventoryInput(__instance); }
    }

    [HarmonyPatch(typeof(PlayerControllerB), "Discard_performed")]
    private static class DiscardInputPatch {
        private static bool Prefix(PlayerControllerB __instance) {
            return !BlocksInventoryInput(__instance) ||
                (StartOfRound.Instance?.localPlayerUsingController == true && ShipBuildModeManager.Instance?.InBuildMode == true);
        }
    }

    [HarmonyPatch(typeof(PlayerControllerB), "BeginGrabObject")]
    private static class GrabPatch {
        private static bool Prefix(PlayerControllerB __instance) { return !BlocksInventoryInput(__instance); }
    }

    [HarmonyPatch]
    private static class InventoryChangePatch {
        private static IEnumerable<MethodBase> TargetMethods() => Inventory.GetChangeMethods();

        private static void Prefix(PlayerControllerB __instance) {
            // Inventory changes initiated by the game or another mod can proceed normally.
            if (_active is { _hidden: true } effect && effect._player == __instance) effect.Deactivate();
        }
    }

    [HarmonyPatch(typeof(PlayerControllerB), "InspectItem_performed")]
    private static class InspectPatch {
        private static bool Prefix(PlayerControllerB __instance) { return !BlocksInventoryInput(__instance); }
    }

    [HarmonyPatch]
    private static class ItemUsePatch {
        private static IEnumerable<MethodBase> TargetMethods() {
            yield return AccessTools.Method(typeof(GrabbableObject), nameof(GrabbableObject.UseItemOnClient));
            yield return AccessTools.Method(typeof(GrabbableObject), nameof(GrabbableObject.ItemInteractLeftRightOnClient));
        }

        private static bool Prefix(GrabbableObject __instance) {
            return _active is not { } effect || effect._item != __instance || effect._player == null ||
                !BlocksInventoryInput(effect._player);
        }
    }
}
