using System;
using CrossLink;
using CrossLink.Network;
using HarmonyLib;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private readonly record struct DurabilitySnapshot(string? Side, int Value, bool WasFragile);

    private static DurabilitySnapshot CaptureDurability(InteractBase item)
    {
        var side = WeaponHand(item);
        return side != null && item.IsWeapon()
            ? new(side, item.durability, item.IsBrokwnWarning())
            : default;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.SetDurability), typeof(int), typeof(Il2CppSystem.Action))]
    private static void DurabilityChanging(InteractBase __instance, int __0, out DurabilitySnapshot __state)
    {
        __state = default;
        try { if (__instance.durability != __0) __state = CaptureDurability(__instance); }
        catch (Exception ex) { LogFailure("weapon durability capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.SetDurability), typeof(int), typeof(Il2CppSystem.Action))]
    private static void DurabilityChanged(InteractBase __instance, DurabilitySnapshot __state)
    {
        if (__state.Side == null) return;
        try
        {
            int remaining = __instance.durability;
            if (__state.Value > 0 && remaining == 0)
                SkillEvent(__state.Side, "WeaponDurabilityEmpty", __instance);
            else if (remaining > 0 && remaining < __state.Value && !__state.WasFragile && __instance.IsBrokwnWarning())
                SkillEvent(__state.Side, "WeaponFragile", __instance);
            else
                ConfirmRepair(__instance, __state);
        }
        catch (Exception ex) { LogFailure("weapon durability result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.SetRecovery))]
    private static void RecoveryStarted(InteractBase __instance, out DurabilitySnapshot __state)
    {
        __state = default;
        try { __state = CaptureDurability(__instance); }
        catch (Exception ex) { LogFailure("weapon recovery capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.SetRecovery))]
    private static void RecoveryFinished(InteractBase __instance, DurabilitySnapshot __state)
    {
        try { ConfirmRepair(__instance, __state); }
        catch (Exception ex) { LogFailure("weapon recovery result", ex); }
    }

    private static void ConfirmRepair(InteractBase item, DurabilitySnapshot state)
    {
        if (state.Side != null && state.Value >= 0 && item.durability > state.Value &&
            (state.Value == 0 || state.WasFragile) && !item.IsBrokwnWarning())
            SkillEvent(state.Side, "WeaponRepaired", item);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.UpdateForgeLevel), typeof(int))]
    private static void ForgeLevelChanging(InteractBase __instance, out (string? Side, int Level) __state)
    {
        __state = default;
        try { if (__instance.IsWeapon()) __state = (WeaponHand(__instance), __instance.ForgeLevel); }
        catch (Exception ex) { LogFailure("forge capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.UpdateForgeLevel), typeof(int))]
    private static void ForgeLevelChanged(InteractBase __instance, (string? Side, int Level) __state)
    {
        try
        {
            if (__state.Side != null && __instance.ForgeLevel > __state.Level)
                SkillEvent(__state.Side, "WeaponForged", __instance);
        }
        catch (Exception ex) { LogFailure("forge result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.UpgradeForceLevel))]
    private static void ForgeUpgradeStarted(InteractBase __instance, out (string? Side, int Level) __state)
        => ForgeLevelChanging(__instance, out __state);

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.UpgradeForceLevel))]
    private static void ForgeUpgradeFinished(InteractBase __instance, (string? Side, int Level) __state)
        => ForgeLevelChanged(__instance, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.SetSuperMode), typeof(bool))]
    private static void FocusChanging(InteractCharacter __instance, bool __0, out bool __state)
    {
        __state = false;
        try
        {
            __state = !VRNetworkManager.ServerOnly && __instance == InteractCharacter.PlayerInstance &&
                __instance.IsInitFin && InteractCharacter.InSuperMode != __0;
        }
        catch (Exception ex) { LogFailure("focus capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.SetSuperMode), typeof(bool))]
    private static void FocusChanged(InteractCharacter __instance, bool __0, bool __state)
    {
        try
        {
            if (__state && __instance == InteractCharacter.PlayerInstance && InteractCharacter.InSuperMode == __0)
                Play(__0 ? "PlayerFocusStart" : "PlayerFocusEnd");
        }
        catch (Exception ex) { LogFailure("focus result", ex); }
    }

    private static void MarkManaDenied(InteractTrigger trigger)
    {
        var call = skillTriggerCall;
        if (call != null && call.Pressed && call.Trigger == trigger) call.ManaDenied = true;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.RemindNoMana))]
    private static void ManaDeniedForSkill(InteractTrigger __instance) => MarkManaDenied(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(ElementalSword), nameof(ElementalSword.LocalRemindNoMana))]
    private static void ManaDeniedForSword(ElementalSword __instance) => MarkManaDenied(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(SpearReturn), nameof(SpearReturn.LocalRemindNoMana))]
    private static void ManaDeniedForSpear(SpearReturn __instance) => MarkManaDenied(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(DragonwingGlavie), nameof(DragonwingGlavie.RemindNoMana))]
    private static void ManaDeniedForGlaive(DragonwingGlavie __instance) => MarkManaDenied(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(Excalibur), nameof(Excalibur.RemindNoMana))]
    private static void ManaDeniedForExcalibur(Excalibur __instance) => MarkManaDenied(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(BeastReins), nameof(BeastReins.RemindNoMana), typeof(InteractCharacter))]
    private static void ManaDeniedForReins(BeastReins __instance, InteractCharacter __0)
    {
        try { if (__0 != null && __0 == InteractCharacter.PlayerInstance) MarkManaDenied(__instance); }
        catch (Exception ex) { LogFailure("reins mana warning", ex); }
    }
}
