using System;
using System.Collections.Generic;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    // InteractTrigger.Update adds unscaledDeltaTime to chargeAcc. Above 0.05 it resets the
    // accumulator and calls HapticPulse(0.5f) on the triggering hand and any second holding hand.
    private const float OriginalChargePeriod = 0.05f;
    private sealed class ControllerChargeFrame
    {
        internal InteractTrigger Trigger = null!;
        internal InteractBase Item = null!;
        internal InteractHand Hand = null!;
        internal float Before, Delta, OpenTime;
        internal bool CheckedDuration, HandRequested, SecondRequested;
        internal InteractHand? Second;
    }
    private readonly record struct ControllerChargeScope(ControllerChargeFrame? Parent, ControllerChargeFrame? Frame);
    [ThreadStatic] private static ControllerChargeFrame? controllerChargeFrame;
    [ThreadStatic] private static ControllerChargeFrame? spareChargeFrame;

    private sealed class ControllerChargeUse
    {
        internal InteractTrigger Trigger = null!;
        internal InteractBase Item = null!;
        internal InteractHand Hand = null!;
        internal string Side = "";
        internal string Suffix = "";
        internal float OpenTime;
        internal int LastUpdate, FirstPulse;
        internal bool Repeated;
        internal double Next;
    }
    // One hand may simultaneously hold a weapon and operate a different spell in its glove.
    private static readonly List<ControllerChargeUse> controllerCharges = new(4);

    private static void ClearControllerChargePulses()
    {
        controllerCharges.Clear();
        controllerChargeFrame = spareChargeFrame = null;
    }

    private static bool OwnsChargeItem(InteractHand hand, InteractBase item)
    {
        if (HeldItem(hand) == item) return true;
        var slot = item.mountedSlot;
        return slot != null && slot.mountedItem == item && slot.body == hand.character && slot.GetAttachedHand() == hand;
    }

    private static bool IsSelectionControl(InteractTrigger trigger) =>
        trigger.TryCast<ItemSelector>() != null || trigger.TryCast<RogueSelectorTrigger>() != null ||
        trigger.TryCast<WaveSelector>() != null || trigger.TryCast<IAPShopToken>() != null;

    private static bool IsChargeHand(InteractTrigger trigger, InteractHand hand, InteractBase item) =>
        OwnsChargeItem(hand, item) || (trigger.triggeringHand == hand && IsSelectionControl(trigger));

    private static string ControllerChargeSuffix(InteractTrigger trigger, InteractBase item) =>
        !IsSelectionControl(trigger) && (item.IsWeapon() || ItemName(item).StartsWith("Spell_", StringComparison.Ordinal))
            ? "WeaponSkillActivate" : "ItemUse";

    [HarmonyPrefix, HarmonyPatch(typeof(InteractTrigger), "Update", new Type[0])]
    private static void ControllerChargeUpdating(InteractTrigger __instance, out ControllerChargeScope __state)
    {
        var parent = controllerChargeFrame;
        controllerChargeFrame = null;
        __state = new(parent, null);
        try
        {
            if (!__instance.opened || __instance.skillChargeEndTime <= 0 || Time.timeScale <= 0) return;
            var hand = __instance.triggeringHand;
            var item = __instance.interact;
            if (hand == null || item == null || LocalHandPrefix(hand) is not string side ||
                EmptyTriggerHeld(side, item) || !IsChargeHand(__instance, hand, item)) return;
            if (ItemName(item) == "FlyingBroom") return;
            var frame = spareChargeFrame ?? new ControllerChargeFrame();
            spareChargeFrame = null;
            frame.Trigger = __instance;
            frame.Item = item;
            frame.Hand = hand;
            frame.OpenTime = __instance.openUTime;
            frame.Before = __instance.chargeAcc;
            frame.Delta = Time.unscaledDeltaTime;
            frame.CheckedDuration = frame.HandRequested = frame.SecondRequested = false;
            frame.Second = null;
            controllerChargeFrame = frame;
            __state = new(parent, frame);
        }
        catch (Exception ex) { LogFailure("controller charge capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.GetChargeEndTime), new Type[0])]
    private static void ControllerChargeDurationChecked(InteractTrigger __instance, float __result)
    {
        var frame = controllerChargeFrame;
        if (frame == null || __result <= 0) return;
        try { if (frame.Trigger == __instance) frame.CheckedDuration = true; }
        catch (Exception ex) { LogFailure("controller charge duration", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.HapticPulse), typeof(float))]
    private static void ControllerChargeRequested(InteractHand __instance, float __0)
    {
        var frame = controllerChargeFrame;
        if (frame == null || !frame.CheckedDuration || __0 != 0.5f || frame.Before + frame.Delta <= OriginalChargePeriod) return;
        try
        {
            if (frame.Trigger.chargeAcc != 0) return;
            if (__instance == frame.Hand) frame.HandRequested = true;
            else if (frame.HandRequested && frame.Item.GetGrabHandNum() > 1 && frame.Item.GetSecondaryHand() == __instance)
            {
                frame.Second = __instance;
                frame.SecondRequested = true;
            }
        }
        catch (Exception ex) { LogFailure("controller charge request", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractTrigger), "Update", new Type[0])]
    private static void ControllerChargeUpdated(ControllerChargeScope __state, Exception? __exception)
    {
        controllerChargeFrame = __state.Parent;
        var frame = __state.Frame;
        if (frame == null) return;
        try
        {
            if (__exception != null || !frame.CheckedDuration || !frame.Trigger.opened || !frame.Trigger.enabled ||
                frame.Trigger.openUTime != frame.OpenTime || frame.Trigger.triggeringHand != frame.Hand ||
                frame.Trigger.interact != frame.Item || !IsChargeHand(frame.Trigger, frame.Hand, frame.Item)) return;
            float after = frame.Trigger.chargeAcc;
            bool advancing = frame.Delta > 0 && after > frame.Before && after <= OriginalChargePeriod &&
                Mathf.Approximately(after, frame.Before + frame.Delta);
            bool requested = frame.HandRequested && after == 0;
            if (!requested && !advancing) return;
            ObserveControllerCharge(frame, frame.Hand, requested);
            var second = requested ? frame.Second : frame.Item.GetSecondaryHand();
            if (second != null && second != frame.Hand && HeldItem(second) == frame.Item && (advancing || frame.SecondRequested))
                ObserveControllerCharge(frame, second, requested);
        }
        catch (Exception ex) { LogFailure("controller charge result", ex); }
        finally
        {
            frame.Trigger = null!;
            frame.Hand = null!;
            frame.Item = null!;
            frame.Second = null;
            spareChargeFrame = frame;
        }
    }

    private static void ObserveControllerCharge(ControllerChargeFrame frame, InteractHand hand, bool requested)
    {
        string? side = LocalHandPrefix(hand);
        if (side == null) return;
        int tick = Time.frameCount;
        for (int i = controllerCharges.Count - 1; i >= 0; i--)
        {
            var use = controllerCharges[i];
            if (use.Trigger != frame.Trigger || use.Hand != hand) continue;
            if (use.Item != frame.Item || use.OpenTime != frame.OpenTime || tick - use.LastUpdate > 1)
            {
                controllerCharges.RemoveAt(i);
                break;
            }
            use.LastUpdate = tick;
            if (requested && tick != use.FirstPulse) use.Repeated = true;
            return;
        }
        if (requested) controllerCharges.Add(new ControllerChargeUse {
            Trigger = frame.Trigger, Item = frame.Item, Hand = hand, Side = side,
            Suffix = ControllerChargeSuffix(frame.Trigger, frame.Item),
            OpenTime = frame.OpenTime, FirstPulse = tick, LastUpdate = tick
        });
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.LateUpdate), new Type[0])]
    private static void FinishControllerChargePulses(InteractCharacter __instance)
    {
        if (controllerCharges.Count == 0) return;
        try
        {
            if (__instance != InteractCharacter.PlayerInstance) return;
            int tick = Time.frameCount;
            for (int i = controllerCharges.Count - 1; i >= 0; i--)
            {
                var use = controllerCharges[i];
                if (use.LastUpdate != tick || Time.timeScale <= 0 || !NativeSkillAlive(__instance) ||
                    use.Trigger == null || !use.Trigger.isActiveAndEnabled || !use.Trigger.opened ||
                    use.Trigger.openUTime != use.OpenTime || use.Hand == null || use.Item == null ||
                    use.Trigger.interact != use.Item || LocalHandPrefix(use.Hand) != use.Side ||
                    !IsChargeHand(use.Trigger, use.Hand, use.Item))
                {
                    controllerCharges.RemoveAt(i);
                    continue;
                }
                if (use.Repeated && !HasRecentSpecificHaptic(use.Side, use.Item) &&
                    SustainedPulseDue(ref use.Next, Time.unscaledTimeAsDouble)) SendControllerChargePulse(use.Side, use.Suffix, use.Item);
            }
        }
        catch (Exception ex) { LogFailure("controller charge cadence", ex); }
    }
}
