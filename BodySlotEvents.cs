using System;
using CrossLink;
using HarmonyLib;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private sealed class SlotTransfer
    {
        internal readonly SlotTransfer? Parent;
        internal readonly SlotTrigger Slot;
        internal readonly InteractHand Hand;
        internal readonly string Side;
        internal readonly string Label;
        internal readonly string Route;
        internal readonly InteractBase? Held;
        internal readonly AttachObj? HeldGrip;
        internal readonly string? HeldName;
        internal readonly InteractBase? Slotted;
        internal readonly bool GloveItemMountedAtEntry;
        internal readonly string? SlottedName;
        internal readonly int Count;
        internal readonly string? StackName;
        internal readonly bool Counted;
        internal readonly bool TakeOnly;
        internal AttachObj? DeferredGrab;
        internal int NestedCountChange;
        internal bool Took;

        internal SlotTransfer(SlotTrigger slot, InteractHand hand, string side, string label, InteractBase? original = null, bool takeOnly = false, string? capturedRoute = null)
        {
            Parent = activeSlot;
            Slot = slot;
            Hand = hand;
            Side = side;
            Label = label;
            Route = capturedRoute ?? SlotFeedbackRoute(slot, hand.character);
            Held = HeldItem(hand);
            HeldGrip = Held != null ? hand.attachTo : null;
            HeldName = Held == null ? null : ItemName(Held);
            var mounted = slot.mountedItem;
            Slotted = original ?? (mounted != null && mounted.mountedSlot == slot ? mounted : null);
            SlottedName = Slotted == null ? null : ItemName(Slotted);
            GloveItemMountedAtEntry = (Route is "LeftGloveSlot" or "RightGloveSlot") &&
                Slotted != null && mounted == Slotted && Slotted.mountedSlot == slot;
            Counted = slot.IsContainer();
            Count = Counted ? slot.itemNum : 0;
            StackName = Counted ? StackItemName(slot) : null;
            TakeOnly = takeOnly;
        }
    }

    private sealed record CalledSlotItem(AttachObj Attach, InteractHand Hand, SlotTrigger Slot, string Side, string Label, string Route);
    private sealed class HandPop
    {
        internal HandPop(InteractHand hand, string side) { Parent = activePop; Hand = hand; Side = side; }
        internal readonly HandPop? Parent;
        internal readonly InteractHand Hand;
        internal readonly string Side;
        internal SlotTransfer? Candidate;
        internal SlotTransfer? Removed;
    }

    [ThreadStatic] private static SlotTransfer? activeSlot;
    [ThreadStatic] private static HandPop? activePop;
    private static readonly CalledSlotItem?[] calledSlotItems = new CalledSlotItem?[2];
    private static readonly SlotTransfer?[] delayedStores = new SlotTransfer?[2];

    private static void ResetBodySlotTracking()
    {
        activeSlot = null;
        activePop = null;
        Array.Clear(calledSlotItems, 0, calledSlotItems.Length);
        Array.Clear(delayedStores, 0, delayedStores.Length);
    }

    private static int SlotSideIndex(string side) => side == "RightHand" ? 0 : 1;

    private static string? StackItemName(SlotTrigger slot) =>
        !string.IsNullOrEmpty(slot.itemName) ? slot.itemName : slot.itemPrefab != null ? slot.itemPrefab.name : null;

    private static bool SameSlotItemName(string? first, string? second) =>
        !string.IsNullOrEmpty(first) && string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    // A local hand may operate a free-standing container or a slot on a held item.
    // Walk up to its wearer so that a remote player's carried equipment cannot be mistaken for ours.
    private static string? LocalSlotLabel(SlotTrigger slot, InteractHand hand)
    {
        var current = slot;
        for (int depth = 0; depth < 16; depth++)
        {
            if (current.body != null)
            {
                if (current.body != hand.character) return null;
                break;
            }
            var owner = current.parentInteract;
            if (owner == null) break;
            var ownerHand = owner.GetPrimaryHand();
            if (ownerHand != null && ownerHand.character != hand.character) return null;
            var next = owner.mountedSlot;
            if (next == null) break;
            if (next == current || depth == 15) return null;
            current = next;
        }
        string id = SlotNativeName(slot) + "[" + slot.index + "]";
        var ownerName = ItemName(slot.parentInteract);
        return string.IsNullOrEmpty(ownerName) ? id : ownerName + "/" + id;
    }

    private static string SlotFeedbackRoute(SlotTrigger slot, InteractCharacter player)
    {
        // A weapon can use the same slotName as an avatar. Check actual slot references first.
        var bodySlots = player.bodySlots;
        if (bodySlots != null)
            for (int i = 0; i < bodySlots.Length; i++)
                if (bodySlots[i] == slot) return WornSlotRoute(SlotNativeName(slot));
        var hands = player.hands;
        if (hands != null)
        {
            for (int i = 0; i < hands.Length; i++)
            {
                var worn = hands[i]?.triggerSlots;
                if (worn == null) continue;
                for (int j = 0; j < worn.Length; j++)
                    if (worn[j] == slot) return WornSlotRoute(SlotNativeName(slot));
            }
        }
        return "ItemSlot";
    }

    private static string SlotNativeName(SlotTrigger slot) =>
        string.IsNullOrEmpty(slot.slotName) ? slot.gameObject.name : slot.slotName;

    private static string WornSlotRoute(string? slotName) => slotName switch
    {
        "Slot_BackLeft" => "LeftBackSlot",
        "Slot_BackRight" => "RightBackSlot",
        "Slot_SideLeft" => "LeftWaistSlot",
        "Slot_SideRight" => "RightWaistSlot",
        "Slot_LegLeft" => "LeftHipSLot",
        "Slot_LegRight" => "RightHipSLot",
        "Slot_HandLeft" => "LeftGloveSlot",
        "Slot_HandRight" => "RightGloveSlot",
        _ => "BodySlot"
    };

    private static SlotTransfer? ExistingSlot(SlotTrigger slot, InteractHand hand)
    {
        for (var call = activeSlot; call != null; call = call.Parent)
            if (call.Slot == slot && call.Hand == hand) return call;
        return null;
    }

    private static void BeginSlot(SlotTrigger slot, InteractHand? hand, out SlotTransfer? state, InteractBase? directItem = null)
    {
        state = null;
        try
        {
            if (hand == null || LocalHandPrefix(hand) is not string side || ExistingSlot(slot, hand) != null) return;
            if (directItem != null && (HeldItem(hand) != directItem || IsScabbardProxyTransfer(directItem))) return;
            var label = LocalSlotLabel(slot, hand);
            if (label == null) return;
            delayedStores[SlotSideIndex(side)] = null;
            state = new SlotTransfer(slot, hand, side, label);
            activeSlot = state;
        }
        catch (Exception ex) { LogFailure("slot interaction capture", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(SlotTrigger), nameof(SlotTrigger.DoMount), typeof(InteractHand))]
    private static void BodySlotPrefix(SlotTrigger __instance, InteractHand __0, out SlotTransfer? __state) =>
        BeginSlot(__instance, __0, out __state);

    [HarmonyPostfix, HarmonyPatch(typeof(SlotTrigger), nameof(SlotTrigger.DoMount), typeof(InteractHand))]
    private static void BodySlotPostfix(SlotTransfer? __state) => FinishSlotTransfer(__state);

    [HarmonyFinalizer, HarmonyPatch(typeof(SlotTrigger), nameof(SlotTrigger.DoMount), typeof(InteractHand))]
    private static void BodySlotFinalizer(SlotTransfer? __state) => PopSlot(__state);

    [HarmonyPrefix, HarmonyPatch(typeof(SlotTrigger), nameof(SlotTrigger.DoMount), typeof(InteractBase), typeof(InteractHand))]
    private static void DirectSlotStorePrefix(SlotTrigger __instance, InteractBase __0, InteractHand? __1, out SlotTransfer? __state)
    {
        __state = null;
        try
        {
            if (__0 == null || IsScabbardProxyTransfer(__0)) return;
            // Save/load, arm calibration and automatic equipment restore pass no current holding hand.
            BeginSlot(__instance, __1 ?? __0.GetPrimaryHand(), out __state, __0);
        }
        catch (Exception ex) { LogFailure("direct slot store", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(SlotTrigger), nameof(SlotTrigger.DoMount), typeof(InteractBase), typeof(InteractHand))]
    private static void DirectSlotStorePostfix(SlotTransfer? __state) => FinishSlotTransfer(__state);

    [HarmonyFinalizer, HarmonyPatch(typeof(SlotTrigger), nameof(SlotTrigger.DoMount), typeof(InteractBase), typeof(InteractHand))]
    private static void DirectSlotStoreFinalizer(SlotTransfer? __state) => PopSlot(__state);

    // Native start/load also calls OnSlot directly. Only a current, matching held item
    // can start an observation; both sides of the slot link must subsequently agree.
    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnSlot), typeof(SlotTrigger))]
    private static void DirectItemSlotBegin(InteractBase __instance, SlotTrigger? __0, out SlotTransfer? __state)
    {
        __state = null;
        try
        {
            if (__0 != null && __instance.mountedSlot != __0 && !IsScabbardProxyTransfer(__instance))
                BeginSlot(__0, __instance.GetPrimaryHand(), out __state, __instance);
        }
        catch (Exception ex) { LogFailure("direct item slot", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnSlot), typeof(SlotTrigger))]
    private static void DirectItemSlotEnd(SlotTransfer? __state) => FinishSlotTransfer(__state);

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnSlot), typeof(SlotTrigger))]
    private static void DirectItemSlotCleanup(SlotTransfer? __state) => PopSlot(__state);

    private static void PopSlot(SlotTransfer? state, bool finishGrip = true)
    {
        if (state == null) return;
        if (ReferenceEquals(activeSlot, state)) activeSlot = state.Parent;
        if (finishGrip && state.DeferredGrab != null) FinishPendingGrip(state.Hand);
    }

    private static bool DeferSlotGrab(AttachObj attach, InteractHand hand)
    {
        var item = attach.interact;
        for (var call = activeSlot; call != null; call = call.Parent)
        {
            if (call.Hand != hand || item == null) continue;
            bool extracted = call.Slotted == item ||
                (call.Counted && item != call.Held && SameSlotItemName(ItemName(item), call.StackName ?? StackItemName(call.Slot)));
            if (!extracted) continue;
            call.DeferredGrab = attach;
            return true;
        }
        var pop = PendingPopItem(hand, item);
        if (pop == null) return false;
        pop.DeferredGrab = attach;
        return true;
    }

    private static SlotTransfer? PendingPopItem(InteractHand hand, InteractBase? item)
    {
        if (item == null) return null;
        for (var pop = activePop; pop != null; pop = pop.Parent)
            if (pop.Hand == hand && pop.Candidate?.Slotted == item) return pop.Candidate;
        return null;
    }

    private static void PublishOrdinaryGrab(AttachObj attach, InteractHand hand, string side)
    {
        var grip = AttachedGrip(attach, hand, side);
        if (grip != null) PublishGrip(grip);
    }

    private static void SendSlotItem(SlotTransfer state, SlotAction action, InteractBase? item, string? savedName)
    {
        if (IsScabbardProxyTransfer(item)) return;
        if (item != null) ReportSlotTransition(state.Side, action, item, state.Label, state.Route);
        else if (action != SlotAction.Grab && !string.IsNullOrEmpty(savedName))
            ReportSlotTransition(state.Side, action, savedName, state.Label, state.Route);
    }

    private static void FinishSlotTransfer(SlotTransfer? state)
    {
        if (state == null) return;
        PopSlot(state, false);
        try
        {
            if (LocalHandPrefix(state.Hand) != state.Side || LocalSlotLabel(state.Slot, state.Hand) == null) return;
            var held = HeldItem(state.Hand);
            var mounted = state.Slot.mountedItem;
            bool tookKnown = state.Slotted != null && state.Slotted != state.Held &&
                held == state.Slotted && mounted != held && held.mountedSlot != state.Slot;
            bool storedKnown = state.Held != null && state.Held != state.Slotted && mounted == state.Held &&
                mounted.mountedSlot == state.Slot && held != mounted;
            int rawChange = state.Counted ? state.Slot.itemNum - state.Count : 0;
            var ownChange = rawChange - state.NestedCountChange;
            if (state.Counted && rawChange != 0)
            {
                // Both hands can use the same stack during nested game callbacks.
                // Charge the complete inner change to the nearest outer observation just once.
                for (var parent = state.Parent; parent != null; parent = parent.Parent)
                {
                    if (parent.Slot != state.Slot) continue;
                    parent.NestedCountChange += rawChange;
                    break;
                }
                for (int i = 0; i < delayedStores.Length; i++)
                    if (delayedStores[i]?.Slot == state.Slot) delayedStores[i] = null;
            }
            bool tookStack = ownChange < 0 && held != null && held != state.Held &&
                SameSlotItemName(ItemName(held), state.StackName ?? StackItemName(state.Slot));
            bool storedStack = ownChange > 0 && !string.IsNullOrEmpty(state.HeldName) &&
                (held == null || held != state.Held) && SameSlotItemName(state.HeldName, StackItemName(state.Slot) ?? state.StackName);
            state.Took = state.Counted ? tookStack : tookKnown;
            if (state.Took)
                SendSlotItem(state, SlotAction.Grab, held, state.SlottedName ?? state.StackName);
            else if (state.DeferredGrab != null && held != null && state.DeferredGrab.interact == held &&
                state.Hand.attachTo == state.DeferredGrab && state.DeferredGrab.attachedHand == state.Hand)
                PublishOrdinaryGrab(state.DeferredGrab, state.Hand, state.Side);
            // A swap may remove the old gem without putting it in the operating hand.
            if (!state.Took && state.GloveItemMountedAtEntry && state.Slotted != null &&
                mounted != state.Slotted && state.Slotted.mountedSlot != state.Slot)
                SendSlotItem(state, SlotAction.Eject, state.Slotted, state.SlottedName);
            if (state.TakeOnly) return;
            if (state.Counted ? storedStack : storedKnown)
            {
                delayedStores[SlotSideIndex(state.Side)] = null;
                SendSlotItem(state, SlotAction.Store, state.Held, state.HeldName);
            }
            else if (state.Held != null && state.Held != state.Slotted && held == state.Held &&
                (state.Counted ? ownChange > 0 && SameSlotItemName(state.HeldName, StackItemName(state.Slot)) :
                    mounted == state.Held && mounted.mountedSlot == state.Slot))
                delayedStores[SlotSideIndex(state.Side)] = state;
        }
        catch (Exception ex) { LogFailure("slot interaction result", ex); }
    }

    // Some callers commit a slot before releasing the hand. The slot must still own the
    // same item (or its accepted stack increment) when the original grip actually opens.
    [HarmonyPrefix, HarmonyPatch(typeof(AttachObj), nameof(AttachObj.UnGrab), typeof(InteractHand))]
    private static void BeforeDelayedRelease(AttachObj __instance, InteractHand __0, out SlotTransfer? __state)
    {
        __state = null;
        if (delayedStores[0] == null && delayedStores[1] == null) return;
        try
        {
            if (LocalHandPrefix(__0) is not string side) return;
            var staged = delayedStores[SlotSideIndex(side)];
            if (staged != null && staged.Hand == __0 && staged.HeldGrip == __instance &&
                __instance.attachedHand == __0 && __instance.interact == staged.Held)
                __state = staged;
        }
        catch (Exception ex) { LogFailure("pending slot release", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(AttachObj), nameof(AttachObj.UnGrab), typeof(InteractHand))]
    private static void FinishDelayedStore(AttachObj __instance, InteractHand __0, SlotTransfer? __state)
    {
        if (__state == null) return;
        try
        {
            int index = SlotSideIndex(__state.Side);
            if (!ReferenceEquals(delayedStores[index], __state) || __instance.attachedHand == __0) return;
            delayedStores[index] = null;
            if (LocalSlotLabel(__state.Slot, __0) == null) return;
            bool stored = __state.Counted ? __state.Slot.itemNum > 0 && SameSlotItemName(__state.HeldName, StackItemName(__state.Slot)) :
                __state.Held != null && __state.Slot.mountedItem == __state.Held && __state.Held.mountedSlot == __state.Slot;
            if (stored) SendSlotItem(__state, SlotAction.Store, __state.Held, __state.HeldName);
        }
        catch (Exception ex) { LogFailure("slot store after release", ex); }
    }

    // A newly established grip supersedes a deferred store from an earlier grip lifetime.
    private static void ForgetOldGripStore(string side)
    {
        delayedStores[SlotSideIndex(side)] = null;
    }

    // DoGrab can directly unmount an item before the hand has finished taking its grip.
    // Capture the old slot before this branch and verify the hand/item link after Grab returns.
    private readonly record struct PickupPass(GrabAttempt? Grip, SlotTransfer? Slot);

    [HarmonyPrefix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.Grab), typeof(AttachObj), typeof(bool), typeof(bool))]
    private static void BeginPickupPass(InteractHand __instance, AttachObj? __0, out PickupPass __state)
    {
        var grip = BeforeHandPickup(__instance, __0);
        DirectSlotTakeBegin(__instance, __0, out var slot);
        __state = new PickupPass(grip, slot);
    }

    private static void DirectSlotTakeBegin(InteractHand __instance, AttachObj? __0, out SlotTransfer? __state)
    {
        __state = null;
        try
        {
            if (__0 == null || __0.interact == null || LocalHandPrefix(__instance) is not string side) return;
            var item = __0.interact;
            if (IsScabbardProxyTransfer(item) || IsSocketTakeGrab(__0, __instance) || PendingPopItem(__instance, item) != null) return;
            var slot = item.mountedSlot;
            string? route = null;
            string? label;
            var called = calledSlotItems[SlotSideIndex(side)];
            if (called != null && called.Hand == __instance && called.Attach == __0 && (slot == null || slot == called.Slot) &&
                ((handCallStep != null && handCallStep.attach == __0 && handCallStep.__4__this == __instance) ||
                    (item.CallHand == __instance && __0.IsBeingCalled)))
            {
                slot = called.Slot;
                if (LocalSlotLabel(slot, __instance) == null) return;
                label = called.Label;
                route = called.Route;
            }
            else if (slot != null && slot.mountedItem == item)
                label = LocalSlotLabel(slot, __instance);
            else return;
            if (label == null || ExistingSlot(slot, __instance) != null) return;
            __state = new SlotTransfer(slot, __instance, side, label, item, true, route);
            activeSlot = __state;
        }
        catch (Exception ex) { LogFailure("slotted grab capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.Grab), typeof(AttachObj), typeof(bool), typeof(bool))]
    private static void FinishPickupSlot(PickupPass __state) => DirectSlotTakeEnd(__state.Slot);

    private static void DirectSlotTakeEnd(SlotTransfer? __state)
    {
        if (__state == null) return;
        FinishSlotTransfer(__state);
        try
        {
            var index = SlotSideIndex(__state.Side);
            var called = calledSlotItems[index];
            if (__state.Took && called != null && called.Slot == __state.Slot && called.Attach.interact == __state.Slotted)
                calledSlotItems[index] = null;
        }
        catch (Exception ex) { LogFailure("clear slot recall", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.Grab), typeof(AttachObj), typeof(bool), typeof(bool))]
    private static void FinishPickupPass(PickupPass __state, Exception? __exception)
    {
        PopSlot(__state.Slot);
        AfterHandPickup(__state.Grip, __exception);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.CallAndGrab), typeof(AttachObj), typeof(float))]
    private static void BeforeCallingSlotItem(InteractHand __instance, AttachObj? __0, out CalledSlotItem? __state)
    {
        __state = null;
        try
        {
            if (LocalHandPrefix(__instance) is not string side) return;
            calledSlotItems[SlotSideIndex(side)] = null;
            var item = __0?.interact;
            var slot = item?.mountedSlot;
            if (item == null || slot == null || slot.mountedItem != item || IsScabbardProxyTransfer(item)) return;
            var label = LocalSlotLabel(slot, __instance);
            if (label != null) __state = new CalledSlotItem(__0!, __instance, slot, side, label, SlotFeedbackRoute(slot, __instance.character));
        }
        catch (Exception ex) { LogFailure("slot recall capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.CallAndGrab), typeof(AttachObj), typeof(float))]
    private static void AfterCallingSlotItem(InteractHand __instance, CalledSlotItem? __state)
    {
        try
        {
            if (__state != null && __instance.callActId >= 0 && __state.Attach.IsBeingCalled)
                calledSlotItems[SlotSideIndex(__state.Side)] = __state;
        }
        catch (Exception ex) { LogFailure("slot recall started", ex); }
    }

    // CheckPopOut intentionally ejects the previous item from one of this hand's compatible slots.
    // DoUnMount alone is also used by reset and avatar rebuilding, so it provides no hand attribution.
    [HarmonyPrefix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.CheckPopOut), typeof(InteractBase))]
    private static void BeforeSlotPop(InteractHand __instance, out HandPop? __state)
    {
        __state = null;
        try
        {
            if (LocalHandPrefix(__instance) is not string side) return;
            __state = new HandPop(__instance, side);
            activePop = __state;
        }
        catch (Exception ex) { LogFailure("slot eject capture", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(SlotTrigger), nameof(SlotTrigger.DoUnMount))]
    private static void BeforePopUnmount(SlotTrigger __instance, out SlotTransfer? __state)
    {
        __state = null;
        try
        {
            var pop = activePop;
            if (pop == null || __instance.mountedItem == null || __instance.mountedItem.mountedSlot != __instance ||
                ExistingSlot(__instance, pop.Hand) != null || IsScabbardProxyTransfer(__instance.mountedItem)) return;
            var label = LocalSlotLabel(__instance, pop.Hand);
            if (label != null)
            {
                __state = new SlotTransfer(__instance, pop.Hand, pop.Side, label, takeOnly: true);
                pop.Candidate = __state;
            }
        }
        catch (Exception ex) { LogFailure("slot eject item", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(SlotTrigger), nameof(SlotTrigger.DoUnMount))]
    private static void AfterPopUnmount(SlotTransfer? __state)
    {
        try
        {
            if (__state != null && activePop != null && __state.Slot.mountedItem != __state.Slotted &&
                (__state.Slotted == null || __state.Slotted.mountedSlot != __state.Slot))
                activePop.Removed = __state;
        }
        catch (Exception ex) { LogFailure("slot eject unlink", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.CheckPopOut), typeof(InteractBase))]
    private static void AfterSlotPop(HandPop? __state, bool __result)
    {
        if (__state?.Candidate is not SlotTransfer candidate) return;
        try
        {
            var held = HeldItem(candidate.Hand);
            if (__result && __state.Removed == candidate)
            {
                bool received = held != null && held != candidate.Held && held == candidate.Slotted;
                SendSlotItem(candidate, received ? SlotAction.Grab : SlotAction.Eject, candidate.Slotted, candidate.SlottedName);
            }
            else if (candidate.DeferredGrab != null && held != null && candidate.DeferredGrab.interact == held &&
                candidate.Hand.attachTo == candidate.DeferredGrab && candidate.DeferredGrab.attachedHand == candidate.Hand)
                PublishOrdinaryGrab(candidate.DeferredGrab, candidate.Hand, candidate.Side);
        }
        catch (Exception ex) { LogFailure("slot eject result", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.CheckPopOut), typeof(InteractBase))]
    private static void ClearSlotPop(HandPop? __state)
    {
        if (__state == null || !ReferenceEquals(activePop, __state)) return;
        activePop = __state.Parent;
        if (__state.Candidate?.DeferredGrab != null) FinishPendingGrip(__state.Hand);
    }
}

