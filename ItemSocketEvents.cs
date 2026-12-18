using System;
using System.Collections.Generic;
using CrossLink;
using HarmonyLib;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private readonly record struct GemOffer(InteractHand Hand, AttachObj Grip);
    private static readonly Dictionary<int, Dictionary<int, GemOffer>> ringOffers = new();
    [ThreadStatic] private static GemRing? checkingRingCandidates;

    // The sword registers a candidate while it is held and installs it after the release.
    [HarmonyPostfix, HarmonyPatch(typeof(GemRing), nameof(GemRing.AddCandidateGem), typeof(ElementalGem))]
    private static void RingGemPresented(GemRing __instance, ElementalGem __0)
    {
        try
        {
            if (__0 == null) return;
            var item = __0.GemIB;
            var hand = item?.GetPrimaryHand();
            var grip = hand?.attachTo;
            if (item == null || grip == null || LocalHandPrefix(hand) == null || HeldItem(hand!) != item ||
                !__instance.candidateGems.Contains(__0)) return;
            int ring = __instance.GetInstanceID();
            if (!ringOffers.TryGetValue(ring, out var offers))
                ringOffers[ring] = offers = new Dictionary<int, GemOffer>();
            offers[__0.GetInstanceID()] = new GemOffer(hand!, grip);
        }
        catch (Exception ex) { LogFailure("gem ring candidate", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(GemRing), nameof(GemRing.RemoveCandidateGem), typeof(ElementalGem))]
    private static void RingCandidateLeft(GemRing __instance, ElementalGem __0)
    {
        try
        {
            if (__0 == null || __instance.candidateGems.Contains(__0)) return;
            int ring = __instance.GetInstanceID();
            if (!ringOffers.TryGetValue(ring, out var offers)) return;
            offers.Remove(__0.GetInstanceID());
            if (offers.Count == 0) ringOffers.Remove(ring);
        }
        catch (Exception ex) { LogFailure("gem ring candidate exit", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(GemRing), nameof(GemRing.ClearCandidateGems), new Type[0])]
    private static void RingCandidatesCleared(GemRing __instance) => ForgetRingOffers(__instance);

    // ElementalSword.OnDead calls UnSlotAllGems before the detector is disabled or the sword is pooled.
    [HarmonyPrefix, HarmonyPatch(typeof(GemRing), nameof(GemRing.UnSlotAllGems), new Type[0])]
    private static void RingBeingEmptied(GemRing __instance) => ForgetRingOffers(__instance);

    private static void ForgetRingOffers(GemRing ring)
    {
        try { ringOffers.Remove(ring.GetInstanceID()); }
        catch (Exception ex) { LogFailure("gem ring cleared", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(GemRing), nameof(GemRing.UpdateCandidateGems), new Type[0])]
    private static void RingCandidatesStarting(GemRing __instance, out GemRing? __state)
    {
        __state = checkingRingCandidates;
        checkingRingCandidates = __instance;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(GemRing), nameof(GemRing.UpdateCandidateGems), new Type[0])]
    private static void RingCandidatesFinished(GemRing? __state) => checkingRingCandidates = __state;

    private static GemRing.Slot? RingSocket(GemRing ring, int index) =>
        index >= 0 && index < ring.slots.Count ? ring.slots[index] : null;

    private readonly record struct RingDeposit(string? Side, GemRing.Slot? Slot);

    [HarmonyPrefix, HarmonyPatch(typeof(GemRing), nameof(GemRing.LocalSlotGem), typeof(ElementalGem), typeof(int), typeof(bool))]
    private static void RingDepositStarting(GemRing __instance, ElementalGem __0, int __1, out RingDeposit __state)
    {
        __state = default;
        try
        {
            if (checkingRingCandidates != __instance || __0 == null || __0.IsGrabbed ||
                !ringOffers.TryGetValue(__instance.GetInstanceID(), out var offers) ||
                !offers.TryGetValue(__0.GetInstanceID(), out var offer) || offer.Grip == null ||
                offer.Grip.interact != __0.GemIB || offer.Grip.lastAttachedHand != offer.Hand) return;
            var slot = RingSocket(__instance, __1);
            var side = LocalHandPrefix(offer.Hand);
            if (side != null && slot != null && slot.gem != __0) __state = new RingDeposit(side, slot);
        }
        catch (Exception ex) { LogFailure("gem ring deposit capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(GemRing), nameof(GemRing.LocalSlotGem), typeof(ElementalGem), typeof(int), typeof(bool))]
    private static void RingDepositFinished(GemRing __instance, ElementalGem __0, RingDeposit __state)
    {
        try
        {
            if (__state.Side == null || __state.Slot?.gem != __0 || __0 == null || __0.IsGrabbed) return;
            int ring = __instance.GetInstanceID();
            if (ringOffers.TryGetValue(ring, out var offers))
            {
                offers.Remove(__0.GetInstanceID());
                if (offers.Count == 0) ringOffers.Remove(ring);
            }
            ReportSlotTransition(__state.Side, SlotAction.Store, __0.GemIB, "GemRing[" + __state.Slot.Index + "]", "GemRingSlot");
        }
        catch (Exception ex) { LogFailure("gem ring deposit", ex); }
    }

    private readonly record struct SocketGrip(InteractHand? Hand, InteractBase? Item);
    [ThreadStatic] private static SocketGrip socketGrip;

    private static bool IsSocketTakeGrab(AttachObj attach, InteractHand hand) =>
        socketGrip.Hand == hand && socketGrip.Item != null && socketGrip.Item == attach.interact;

    private readonly record struct RingExchange(SocketGrip Parent, string? Side, GemRing.Slot? Slot,
        InteractHand? Hand, ElementalGem? Previous, ElementalGem? Incoming);

    private static RingExchange OpenRingExchange(GemRing ring, int index, InteractHand hand, ElementalGem? incoming)
    {
        var parent = socketGrip;
        socketGrip = default;
        try
        {
            var slot = RingSocket(ring, index);
            var side = LocalHandPrefix(hand);
            var previous = slot?.gem;
            if (side != null && slot != null && previous != null && previous != incoming &&
                (incoming == null ? HeldItem(hand) == null : HeldItem(hand) == incoming.GemIB))
            {
                socketGrip = new SocketGrip(hand, previous.GemIB);
                return new RingExchange(parent, side, slot, hand, previous, incoming);
            }
        }
        catch (Exception ex) { LogFailure("gem ring exchange capture", ex); }
        return new RingExchange(parent, null, null, null, null, null);
    }

    private static void FinishRingExchange(RingExchange call, bool completed)
    {
        socketGrip = call.Parent;
        if (call.Side == null || call.Slot == null || call.Previous == null) return;
        try
        {
            if (!completed) return;
            var occupant = call.Slot.gem;
            var held = HeldItem(call.Hand!);
            string slot = "GemRing[" + call.Slot.Index + "]";
            if (occupant != call.Previous && held == call.Previous.GemIB)
                ReportSlotTransition(call.Side, SlotAction.Grab, held, slot, "GemRingSlot");
            if (call.Incoming != null && occupant == call.Incoming && held != call.Incoming.GemIB)
                ReportSlotTransition(call.Side, SlotAction.Store, call.Incoming.GemIB, slot, "GemRingSlot");
        }
        catch (Exception ex) { LogFailure("gem ring exchange", ex); }
        finally { FinishPendingGrip(call.Hand); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(GemRing), nameof(GemRing.LocalUnSlotAndGrabGem), typeof(InteractHand), typeof(int))]
    private static void RingTakeStarting(GemRing __instance, InteractHand __0, int __1, out RingExchange __state)
        => __state = OpenRingExchange(__instance, __1, __0, null);

    [HarmonyFinalizer, HarmonyPatch(typeof(GemRing), nameof(GemRing.LocalUnSlotAndGrabGem), typeof(InteractHand), typeof(int))]
    private static void RingTakeFinished(RingExchange __state, bool __result, Exception? __exception)
        => FinishRingExchange(__state, __exception == null && __result);

    [HarmonyPrefix, HarmonyPatch(typeof(GemRing), nameof(GemRing.LocalSwapSlotGem), typeof(InteractHand), typeof(ElementalGem), typeof(int))]
    private static void RingSwapStarting(GemRing __instance, InteractHand __0, ElementalGem __1, int __2, out RingExchange __state)
        => __state = OpenRingExchange(__instance, __2, __0, __1);

    [HarmonyFinalizer, HarmonyPatch(typeof(GemRing), nameof(GemRing.LocalSwapSlotGem), typeof(InteractHand), typeof(ElementalGem), typeof(int))]
    private static void RingSwapFinished(RingExchange __state, Exception? __exception)
        => FinishRingExchange(__state, __exception == null);

    // The staff's save, network and automatic fill also call AddToGemQueue. Only the two
    // player interaction passes below may report. A full queue returns the displaced gem.
    private struct StaffSocketPass
    {
        internal GemQueue? Queue;
        internal bool AcceptDeposit;
        internal ElementalGem? Removed;
    }

    [ThreadStatic] private static StaffSocketPass staffSockets;

    [HarmonyPrefix, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.UpdateCandidateGems), new Type[0])]
    private static void StaffDepositPass(GemQueue __instance, out StaffSocketPass __state)
    {
        __state = staffSockets;
        staffSockets = new StaffSocketPass { Queue = __instance, AcceptDeposit = true };
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.UpdateCandidateGems), new Type[0])]
    private static void StaffDepositPassEnded(StaffSocketPass __state) => staffSockets = __state;

    [HarmonyPrefix, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.UpdateHandsAtSlot), new Type[0])]
    private static void StaffTakePass(GemQueue __instance, out StaffSocketPass __state)
    {
        __state = staffSockets;
        staffSockets = new StaffSocketPass { Queue = __instance };
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.UpdateHandsAtSlot), new Type[0])]
    private static void StaffTakePassEnded(StaffSocketPass __state) => staffSockets = __state;

    [HarmonyPrefix, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.AddToGemQueue), typeof(ElementalGem), typeof(bool))]
    private static void StaffDepositStarting(GemQueue __instance, ElementalGem __0, out string? __state)
    {
        __state = null;
        try
        {
            if (!staffSockets.AcceptDeposit || staffSockets.Queue != __instance || __0 == null ||
                __instance.gemQueue.Contains(__0) || !__instance.candidateGems.TryGetValue(__0, out var hand)) return;
            __state = LocalHandPrefix(hand);
        }
        catch (Exception ex) { LogFailure("gem staff deposit capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.AddToGemQueue), typeof(ElementalGem), typeof(bool))]
    private static void StaffDepositFinished(GemQueue __instance, ElementalGem __0, string? __state)
    {
        try
        {
            if (__state != null && __instance.gemQueue.Contains(__0) && !__0.IsGrabbed)
                ReportSlotTransition(__state, SlotAction.Store, __0.GemIB, "GemQueue", "GemQueueSlot");
        }
        catch (Exception ex) { LogFailure("gem staff deposit", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.PopFirstGem), new Type[0])]
    private static void StaffGemRemoved(GemQueue __instance, ElementalGem __result)
    {
        try
        {
            if (staffSockets.Queue == __instance && __result != null && !__instance.gemQueue.Contains(__result))
                staffSockets.Removed = __result;
        }
        catch (Exception ex) { LogFailure("gem staff removal", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.HandGrabGem), typeof(InteractHand), typeof(ElementalGem))]
    private static void StaffGemTaking(GemQueue __instance, InteractHand __0, ElementalGem __1, out (SocketGrip Parent, string? Side) __state)
    {
        __state = (socketGrip, null);
        socketGrip = default;
        try
        {
            if (staffSockets.Queue != __instance || __1 == null || staffSockets.Removed != __1) return;
            staffSockets.Removed = null;
            var side = LocalHandPrefix(__0);
            if (side == null || HeldItem(__0) == __1.GemIB) return;
            __state.Side = side;
            socketGrip = new SocketGrip(__0, __1.GemIB);
        }
        catch (Exception ex) { LogFailure("gem staff take capture", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(GemQueue), nameof(GemQueue.HandGrabGem), typeof(InteractHand), typeof(ElementalGem))]
    private static void StaffGemTaken(GemQueue __instance, InteractHand __0, ElementalGem __1,
        (SocketGrip Parent, string? Side) __state, Exception? __exception)
    {
        socketGrip = __state.Parent;
        try
        {
            if (__state.Side != null && __exception == null && HeldItem(__0) == __1.GemIB && !__instance.gemQueue.Contains(__1))
                ReportSlotTransition(__state.Side, SlotAction.Grab, __1.GemIB, "GemQueue", "GemQueueSlot");
        }
        catch (Exception ex) { LogFailure("gem staff take", ex); }
        finally { if (__state.Side != null) FinishPendingGrip(__0); }
    }
}
