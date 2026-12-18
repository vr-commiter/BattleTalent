using System;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    // Physics calls LocalChangeState(Locked) at the seating depth and ChangeState(Idle) on full separation.
    // The same native setters also run during initialization, network replication and forced disconnects.
    [ThreadStatic] private static Scabbard? updatingScabbard;

    [HarmonyPrefix, HarmonyPatch(typeof(Scabbard), nameof(Scabbard.ConnectedUpdate), new Type[0])]
    private static void ScabbardPhysicsBegan(Scabbard __instance, out Scabbard? __state)
    {
        __state = updatingScabbard;
        updatingScabbard = __instance;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(Scabbard), nameof(Scabbard.ConnectedUpdate), new Type[0])]
    private static void ScabbardPhysicsEnded(Scabbard? __state) => updatingScabbard = __state;

    private static InteractHand? HandOperatingScabbard(Scabbard sheath, ScabbardUser blade)
    {
        var player = InteractCharacter.PlayerInstance;
        if (player == null || !player.IsInitFin || CrossLink.Network.VRNetworkManager.ServerOnly) return null;
        var hands = player.hands;
        if (hands == null || hands.Length < 2) return null;
        InteractHand? sheathHand = null;
        for (int i = 0; i < 2; i++)
        {
            var hand = hands[i];
            if (hand == null || hand.character != player) continue;
            var attach = hand.attachTo;
            if (attach == null || attach.attachedHand != hand) continue;
            if (attach.interact == blade.ib)
            {
                if (!blade.IsMockScabbardGrab(attach)) return hand;
                sheathHand = hand;
            }
            else if (attach.interact == sheath.ib) sheathHand = hand;
        }
        // A remote hand driving the blade does not become a local draw just because the local player holds the sheath.
        var holder = blade.ib.GetPrimaryHand();
        if (holder != null && holder.character != player) return null;
        var slotOwner = blade.ib.mountedSlot?.body;
        return slotOwner != null && slotOwner != player ? null : sheathHand;
    }

    private readonly record struct SheathChange(ScabbardUser? User, InteractBase? Blade, InteractHand? Hand, AttachObj? SheathProxyGrip, bool Physical);

    [HarmonyPrefix, HarmonyPatch(typeof(Scabbard), nameof(Scabbard.LocalChangeState), typeof(Scabbard.State), typeof(bool))]
    private static void SheathChangeBegan(Scabbard __instance, Scabbard.State __0, out SheathChange __state)
    {
        __state = default;
        try
        {
            var current = __instance.CurrentState;
            if (current == __0 || (__0 != Scabbard.State.Locked && __0 != Scabbard.State.Idle)) return;
            var user = __instance.ScabbardUser;
            if (user == null || user.ib == null) return;
            bool fromPhysics = updatingScabbard == __instance && current == Scabbard.State.Connected;
            bool previouslyLocked = __instance.previousState == Scabbard.State.Locked;
            bool physical = fromPhysics && (__0 == Scabbard.State.Idle ? previouslyLocked : !previouslyLocked);
            var hand = physical ? HandOperatingScabbard(__instance, user) : null;
            var grip = hand?.attachTo;
            var proxy = grip != null && grip.interact == user.ib && user.IsMockScabbardGrab(grip) ? grip : null;
            __state = new(user, user.ib, hand, proxy, physical);
        }
        catch (Exception ex) { LogFailure("scabbard transition capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Scabbard), nameof(Scabbard.LocalChangeState), typeof(Scabbard.State), typeof(bool))]
    private static void SheathChangeEnded(Scabbard __instance, Scabbard.State __0, bool __result, SheathChange __state)
    {
        try
        {
            if (!__result || __state.Blade == null || __instance.CurrentState != __0) return;
            var side = __state.Physical ? LocalHandPrefix(__state.Hand) : null;
            bool stored = __0 == Scabbard.State.Locked;
            if (stored && __instance.ScabbardUser != __state.User) return;
            if (side == null) return;
            var action = SlotAction.Store;
            if (!stored)
            {
                var grip = __state.Hand!.attachTo;
                bool hasBlade = grip != null && grip != __state.SheathProxyGrip && HeldItem(__state.Hand) == __state.Blade &&
                    __state.User != null && !__state.User.IsMockScabbardGrab(grip);
                action = hasBlade ? SlotAction.Grab : SlotAction.Take;
            }
            ReportSlotTransition(side, action, __state.Blade, "Scabbard", "ScabbardSlot");
        }
        catch (Exception ex) { LogFailure("scabbard transition result", ex); }
    }

    // The original swaps a real scabbard for a handle on the blade while locked and swaps it back on unlock.
    // Both methods issue mechanical hand grabs and body-slot transfers for these same two objects.
    private sealed record SheathProxy(SheathProxy? Parent, InteractBase? Blade, InteractBase? Sheath);
    [ThreadStatic] private static SheathProxy? switchingScabbard;

    private static bool IsScabbardProxyTransfer(InteractBase? item)
    {
        if (item == null) return false;
        for (var swap = switchingScabbard; swap != null; swap = swap.Parent)
            if (item == swap.Blade || item == swap.Sheath) return true;
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ScabbardUser), nameof(ScabbardUser.TurnOnMockScabbard))]
    private static void SheathProxyBegan(ScabbardUser __instance, out SheathProxy? __state)
    {
        __state = switchingScabbard;
        try { switchingScabbard = new(__state, __instance.ib, __instance.Scabbard?.ib); }
        catch (Exception ex) { LogFailure("scabbard proxy capture", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(ScabbardUser), nameof(ScabbardUser.TurnOnMockScabbard))]
    private static void SheathProxyEnded(SheathProxy? __state) => switchingScabbard = __state;

    [HarmonyPrefix, HarmonyPatch(typeof(Scabbard), nameof(Scabbard.SwitchBackScabbardGrab))]
    private static void SheathProxyRestoreBegan(Scabbard __instance, out SheathProxy? __state)
    {
        __state = switchingScabbard;
        try { switchingScabbard = new(__state, __instance.ScabbardUser?.ib, __instance.ib); }
        catch (Exception ex) { LogFailure("scabbard proxy restore", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(Scabbard), nameof(Scabbard.SwitchBackScabbardGrab))]
    private static void SheathProxyRestoreEnded(SheathProxy? __state) => switchingScabbard = __state;
}
