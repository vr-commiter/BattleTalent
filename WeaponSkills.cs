using System;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private sealed class SkillTriggerCall
    {
        internal readonly SkillTriggerCall? Parent;
        internal readonly InteractTrigger Trigger;
        internal readonly string Side;
        internal readonly bool Pressed;
        internal bool Opened;
        internal bool Closed;
        internal bool InstantCost;
        internal bool ManaDenied;

        internal SkillTriggerCall(SkillTriggerCall? parent, InteractTrigger trigger, string side, bool pressed)
        {
            Parent = parent;
            Trigger = trigger;
            Side = side;
            Pressed = pressed;
        }
    }

    [ThreadStatic] private static SkillTriggerCall? skillTriggerCall;

    private static string? SkillSide(InteractBase? item, AttachObj? attach)
    {
        if (item == null) return null;
        if (attach != null && attach.interact == item)
        {
            var hand = attach.attachedHand;
            if (hand != null && hand.attachTo == attach)
                return LocalHandPrefix(hand);
        }
        var slot = item.mountedSlot;
        if (slot == null || slot.mountedItem != item || !item.IsSlotAttach(attach))
            return null;
        var slotHand = slot.GetAttachedHand();
        return slotHand != null && slotHand.character == slot.body ? LocalHandPrefix(slotHand) : null;
    }

    private static string? ActiveSkillSide(InteractTrigger trigger)
    {
        var item = trigger.interact;
        var hand = trigger.triggeringHand;
        if (item == null || hand == null) return null;
        if (HeldItem(hand) == item) return LocalHandPrefix(hand);
        var slot = item.mountedSlot;
        return slot != null && slot.mountedItem == item && slot.GetAttachedHand() == hand
            ? LocalHandPrefix(hand) : null;
    }

    private static void AnnounceOpenedSkill(InteractTrigger trigger, string side)
    {
        var item = trigger.interact;
        if (item == null) return;
        string name = ItemName(item);
        if (!item.IsWeapon() || name.StartsWith("Spell_", StringComparison.Ordinal) || HasDedicatedWeaponResult(name) ||
            trigger.TryCast<WeaponFlyObjBase>() != null ||
            trigger.TryCast<BowBase>() != null || trigger.TryCast<ArrowBase>() != null ||
            trigger.TryCast<BombBase>() != null || trigger.TryCast<ElementalStaff>() != null ||
            trigger.TryCast<WandIce>() != null || trigger.TryCast<ElementalSword>() != null ||
            trigger.TryCast<DragonwingGlavie>() != null)
            return;
        SkillEvent(side, "WeaponSkillActivate", item);
    }

    // These items report the completed action at a later or more specific boundary.
    private static bool HasDedicatedWeaponResult(string name) => name is
        "Revolver" or "ShotGun" or "GrenadeLauncher" or "Gunblade" or "SliverLord" or "Bomb" or "Bomb_Fuzed"
        or "Wand_Fire" or "Wand_Meteorite" or "Wand_Summon" or "Wand_Ice_Spike" or "Spear_Ice"
        or "Axegun" or "ElementalGun" or "Bow_Blade" or "Bow_Curse" or "Bow_Repeating" or "Bow_Propeller"
        or "CrossBow_Connect" or "CrossBow_Simple" or "CrossBow_Propeller" or "Axe_Vampire"
        or "BloodthirstyScimitar" or "Broadsword_BlueFlame" or "Broadsword_BlueFlame_Boss" or "ChainHammer"
        or "ChineseSword" or "DoubleBlade" or "DoubleBlade_Single" or "DragonwingGlaive_old" or "FlyingBroom"
        or "GoldenCudgel" or "Guitar_Tracking" or "HammerBlaster" or "InspectorGun" or "Ironfist_Sprint"
        or "Saw_Separate" or "Scythe_Doom" or "Shield_HarryPair" or "Shield_Retaliation" or "Sword_Flaming"
        or "Sword_Thunder" or "ThunderClaw" or "WhipSword"
        or "Dagger_Dash" or "Demon_Saber" or "Excalibur" or "Fademoon" or "Katana_Slash" or "Katana_Slash_Fire"
        or "LimitsGreatsword" or "MageSlayer" or "Sword_Saber" or "Spear_Sprint" or "Spear_Sprint_Great"
        or "Spear_Thunder" or "Sword_Wind" or "Gun_Bullet" or "BuffGun" or "Forged_Sword"
        or "Potion_HP" or "Potion_MP" or "Potion_ATK_Temp" or "Potion_MP_Temp"
        or "Dagger_Mind" or "Rapier_Light" or "Spear_Return" or "Wine02_Small" or "Wine02_NPCGrab"
        or "StickyBomb" or "Torch_Firework" or "Torch_Firework_Blue" or "Firecracker" or "SM_CratewithFireworks" or "BrandingIron" or "Firework_Rocket";

    private static readonly InteractBase?[] emptyTriggerItems = new InteractBase?[2];

    private static bool GunCannotFire(InteractBase item)
    {
        string name = ItemName(item);
        if (name is "Gunblade" or "SliverLord") return item.GetInteractTrigger()?.IsOnCoolDown() == true;
        if (name is not ("ShotGun" or "Revolver" or "GrenadeLauncher")) return false;
        var self = item.GetInteractTrigger()?.TryCast<InteractTriggerX>()?.script?.self;
        if (self == null) return false;
        bool shotgun = name == "ShotGun";
        var value = self[shotgun ? "isEmpty" : "readyShoot"];
        // These vanilla script fields are boolean or nil. Lua treats nil as false.
        bool set = value != null && value.Unbox<bool>();
        return shotgun ? set : !set;
    }

    private static bool EmptyTriggerHeld(string side, InteractBase item) =>
        emptyTriggerItems[side == "RightHand" ? 0 : 1] == item;

    // This item-level notification is used by both tracked hand input and wearable slot input.
    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnTrigger), typeof(AttachObj), typeof(bool))]
    private static void ItemTriggerInput(InteractBase __instance, AttachObj __0, bool __1)
    {
        if (!__1) return;
        try
        {
            var side = SkillSide(__instance, __0);
            if (side == null) return;
            int hand = side == "RightHand" ? 0 : 1;
            emptyTriggerItems[hand] = GunCannotFire(__instance) ? __instance : null;
        }
        catch (Exception ex) { LogFailure("item trigger input", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnTrigger), typeof(AttachObj), typeof(bool))]
    private static void ItemTriggerEnded(InteractBase __instance, AttachObj __0, bool __1)
    {
        if (__1) return;
        try
        {
            var side = LocalHandPrefix(__0?.attachedHand);
            if (side != null && EmptyTriggerHeld(side, __instance))
                emptyTriggerItems[side == "RightHand" ? 0 : 1] = null;
        }
        catch (Exception ex) { LogFailure("item trigger release", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractTrigger), "OnTrigger", typeof(AttachObj), typeof(bool))]
    private static void SkillTriggerStarted(InteractTrigger __instance, AttachObj __0, bool __1, out SkillTriggerCall? __state)
    {
        __state = null;
        try
        {
            var side = SkillSide(__instance.interact, __0);
            if (side != null)
                skillTriggerCall = __state = new SkillTriggerCall(skillTriggerCall, __instance, side, __1);
        }
        catch (Exception ex) { LogFailure("skill trigger capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTrigger), "OnTrigger", typeof(AttachObj), typeof(bool))]
    private static void SkillTriggerFinished(SkillTriggerCall? __state)
    {
        if (__state == null) return;
        skillTriggerCall = __state.Parent;
        try
        {
            var trigger = __state.Trigger;
            var item = trigger.interact;
            if (item == null) return;
            // Instant skills set opened themselves, then invoke virtual UpdateSkill synchronously.
            bool opened = __state.Opened || (__state.Pressed && trigger.instantSkill && __state.InstantCost &&
                (trigger.opened || __state.Closed));
            if (opened) AnnounceOpenedSkill(trigger, __state.Side);
            if (__state.ManaDenied && !EmptyTriggerHeld(__state.Side, item)) SkillEvent(__state.Side, "ManaDenied", item);
        }
        catch (Exception ex) { LogFailure("skill trigger result", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractTrigger), "OnTrigger", typeof(AttachObj), typeof(bool))]
    private static Exception? SkillTriggerFinalizer(SkillTriggerCall? __state, Exception? __exception)
    {
        if (__state != null && ReferenceEquals(skillTriggerCall, __state)) skillTriggerCall = __state.Parent;
        return __exception;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.CostMana), typeof(InteractTrigger), typeof(float))]
    private static void InstantSkillCost(InteractCharacter __instance, InteractTrigger __0)
    {
        try
        {
            var call = skillTriggerCall;
            if (call != null && call.Pressed && call.Trigger == __0 && __0.instantSkill &&
                __0.triggeringCharacter == __instance) call.InstantCost = true;
        }
        catch (Exception ex) { LogFailure("instant skill cost", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.OpenSkill), typeof(AttachObj))]
    private static void SkillOpening(InteractTrigger __instance, AttachObj __0, out string? __state)
    {
        __state = null;
        try
        {
            if (!__instance.opened) __state = SkillSide(__instance.interact, __0);
        }
        catch (Exception ex) { LogFailure("skill opening", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.OpenSkill), typeof(AttachObj))]
    private static void SkillOpened(InteractTrigger __instance, string? __state)
    {
        if (__state == null) return;
        try
        {
            if (!__instance.opened) return;
            if (skillTriggerCall != null && skillTriggerCall.Trigger == __instance)
                skillTriggerCall.Opened = true;
            else
                AnnounceOpenedSkill(__instance, __state);
        }
        catch (Exception ex) { LogFailure("skill opened", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.CloseSkill))]
    private static void SkillClosing(InteractTrigger __instance, out SkillTriggerCall? __state)
    {
        __state = null;
        try
        {
            if (skillTriggerCall?.Trigger == __instance && __instance.opened) __state = skillTriggerCall;
        }
        catch (Exception ex) { LogFailure("skill closing", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.CloseSkill))]
    private static void SkillClosed(InteractTrigger __instance, SkillTriggerCall? __state)
    {
        try { if (__state != null && !__instance.opened) __state.Closed = true; }
        catch (Exception ex) { LogFailure("skill closed", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTriggerX), nameof(InteractTriggerX.OnChargeReady))]
    private static void LuaChargeReady(InteractTriggerX __instance)
    {
        try
        {
            var call = skillTriggerCall;
            var side = call != null && call.Trigger == __instance ? call.Side : ActiveSkillSide(__instance);
            var item = __instance.interact;
            if (side != null && item != null && !EmptyTriggerHeld(side, item) && ItemName(item) != "FlyingBroom")
                SkillEvent(side, "ChargeReady", item);
        }
        catch (Exception ex) { LogFailure("charge ready", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ElementalSword), nameof(ElementalSword.LocalTryCreateSlashTrail),
        typeof(Vector3), typeof(Vector3), typeof(Vector3))]
    private static void ElementalSlashStarted(ElementalSword __instance, out string? __state)
    {
        __state = null;
        try { __state = ActiveSkillSide(__instance) ?? WeaponHand(__instance.interact); }
        catch (Exception ex) { LogFailure("elemental slash capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(ElementalSword), nameof(ElementalSword.LocalTryCreateSlashTrail),
        typeof(Vector3), typeof(Vector3), typeof(Vector3))]
    private static void ElementalSlashFinished(ElementalSword __instance, ElementSlash __result, string? __state)
    {
        try
        {
            if (__state != null && __result != null && __instance.interact != null)
                SkillEvent(__state, "WeaponSkillRelease", __instance.interact);
        }
        catch (Exception ex) { LogFailure("elemental slash result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DragonwingGlavie), nameof(DragonwingGlavie.LocalChangeState), typeof(DragonwingGlavie.State))]
    private static void DragonwingStateStarted(DragonwingGlavie __instance, DragonwingGlavie.State __0,
        out string? __state)
    {
        __state = null;
        try
        {
            var before = __instance.CurrentState;
            if (before == __0) return;
            if ((__0 == DragonwingGlavie.State.Flying && before == DragonwingGlavie.State.Idle) ||
                __0 is DragonwingGlavie.State.Plunging or DragonwingGlavie.State.FlyDashing)
                __state = ActiveSkillSide(__instance) ?? WeaponHand(__instance.interact);
        }
        catch (Exception ex) { LogFailure("dragonwing transition capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(DragonwingGlavie), nameof(DragonwingGlavie.LocalChangeState), typeof(DragonwingGlavie.State))]
    private static void DragonwingStateFinished(DragonwingGlavie __instance, DragonwingGlavie.State __0,
        string? __state)
    {
        try
        {
            if (__state != null && __instance.CurrentState == __0 && __instance.interact != null)
                SkillEvent(__state, "WeaponSkillRelease", __instance.interact);
        }
        catch (Exception ex) { LogFailure("dragonwing transition result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DragonwingGlavie), "TryActivateUltimateSkill")]
    private static void DragonwingUltimateStarted(DragonwingGlavie __instance, out (string? Side, int ActionId) __state)
    {
        __state = default;
        try
        {
            if (__instance.ultimateCharge > 0 && __instance.UltimateReady)
                __state = (ActiveSkillSide(__instance) ?? WeaponHand(__instance.interact), __instance.ultimateGrabActionId);
        }
        catch (Exception ex) { LogFailure("dragonwing ultimate capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(DragonwingGlavie), "TryActivateUltimateSkill")]
    private static void DragonwingUltimateFinished(DragonwingGlavie __instance, (string? Side, int ActionId) __state)
    {
        try
        {
            if (__state.Side != null && __instance.ultimateCharge == 0 &&
                __instance.ultimateGrabActionId != __state.ActionId && __instance.interact != null)
                SkillEvent(__state.Side, "WeaponSkillRelease", __instance.interact);
        }
        catch (Exception ex) { LogFailure("dragonwing ultimate result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(SelfieCamTrigger), nameof(SelfieCamTrigger.OpenSkill), typeof(AttachObj))]
    private static void CameraModeStarted(SelfieCamTrigger __instance, AttachObj __0,
        out (string? Side, SelfieCamTrigger.FollowMode Mode) __state)
    {
        __state = default;
        try { __state = (SkillSide(__instance.interact, __0), __instance.followMode); }
        catch (Exception ex) { LogFailure("camera mode capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(SelfieCamTrigger), nameof(SelfieCamTrigger.OpenSkill), typeof(AttachObj))]
    private static void CameraModeFinished(SelfieCamTrigger __instance, (string? Side, SelfieCamTrigger.FollowMode Mode) __state)
    {
        try
        {
            if (__state.Side != null && __instance.followMode != __state.Mode && __instance.interact != null)
                SkillStage(__state.Side, "CameraMode" + __instance.followMode, __instance.interact);
        }
        catch (Exception ex) { LogFailure("camera mode result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.Enchant),
        typeof(InteractTriggerX), typeof(float), typeof(int), typeof(string), typeof(string), typeof(FullCharacterControl), typeof(bool))]
    private static void EnchantStarted(InteractBase __instance, out (string? Side, bool Active, InteractTriggerX? Source, float Start) __state)
    {
        __state = default;
        try { __state = (WeaponHand(__instance), __instance.isEnchant, __instance.enchantTrig, __instance.startEnchantTime); }
        catch (Exception ex) { LogFailure("enchantment capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.Enchant),
        typeof(InteractTriggerX), typeof(float), typeof(int), typeof(string), typeof(string), typeof(FullCharacterControl), typeof(bool))]
    private static void EnchantFinished(InteractBase __instance, InteractTriggerX __0,
        (string? Side, bool Active, InteractTriggerX? Source, float Start) __state)
    {
        try
        {
            if (__state.Side != null && __0 != null && __instance.isEnchant && __instance.enchanter != null &&
                __instance.enchantTrig == __0 && (!__state.Active || __state.Source != __0 || __instance.startEnchantTime != __state.Start))
            {
                if (!__state.Active || __state.Source != __0)
                    SkillEvent(__state.Side, "WeaponEnchanted", __instance);
                else
                    SkillStage(__state.Side, "WeaponEnchantApplied", __instance);
            }
        }
        catch (Exception ex) { LogFailure("enchantment result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.EnchantSkillCountUpdate))]
    private static void EnchantUseStarted(InteractBase __instance, out (string? Side, int Count, int Limit) __state)
    {
        __state = default;
        try
        {
            if (__instance.isEnchant)
                __state = (WeaponHand(__instance), __instance.enchantCount, __instance.enchantMaxCount);
        }
        catch (Exception ex) { LogFailure("enchantment use capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.EnchantSkillCountUpdate))]
    private static void EnchantUseFinished(InteractBase __instance, (string? Side, int Count, int Limit) __state)
    {
        if (__state.Side == null) return;
        try
        {
            // A spent enchantment resets the counter to zero inside RemoveEnchant before we return.
            long next = (long)__state.Count + 1;
            bool depleted = !__instance.isEnchant && __instance.enchantCount == 0 && next >= __state.Limit;
            if (__instance.enchantCount == next || depleted)
                SkillStage(__state.Side, "WeaponEnchantUse", __instance);
        }
        catch (Exception ex) { LogFailure("enchantment use result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.RemoveEnchant))]
    private static void EnchantRemoveStarted(InteractBase __instance, out string? __state)
    {
        __state = null;
        try { if (__instance.isEnchant) __state = WeaponHand(__instance); }
        catch (Exception ex) { LogFailure("enchantment removal capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.RemoveEnchant))]
    private static void EnchantRemoveFinished(InteractBase __instance, string? __state)
    {
        try
        {
            if (__state != null && !__instance.isEnchant) SkillStage(__state, "WeaponEnchantRemoved", __instance);
        }
        catch (Exception ex) { LogFailure("enchantment removal result", ex); }
    }
}
