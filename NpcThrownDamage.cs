using System;
using System.Collections.Generic;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    // The game's timer is an expiry base (Time.time + offset). AIPlayer accepts it for one more second.
    private sealed record NpcFlight(InteractBase Item, FullCharacterControl Actor, float Marker)
    {
        internal AIProxy? ExpectedLatest;
    }
    private sealed record ThrowAttempt(InteractBase? Item, FullCharacterControl? Actor, ThrowAttempt? Parent)
    {
        internal bool Marked;
    }
    private readonly record struct ThrownImpact(InteractBase? Item, FullCharacterControl? Actor, Collider? Source,
        Collider? Target, RagdollHitInfo? Info, string? Missing);
    private static readonly Dictionary<IntPtr, NpcFlight> npcFlights = new();
    private static float nextFlightCleanup;
    [ThreadStatic] private static ThrowAttempt? activeNpcThrow;

    private static void ClearNpcFlights()
    {
        npcFlights.Clear();
        activeNpcThrow = null;
        nextFlightCleanup = 0;
    }

    private static void RecordNpcFlight(InteractBase item, FullCharacterControl actor)
    {
        if (item == null || actor == null) return;
        ForgetNpcFlight(item);
        if (NpcOwner(actor.ai) != actor || item.rb == null || !item.IsThrowAssistByNpc(1f)) return;
        float now = Time.time;
        if (now >= nextFlightCleanup)
        {
            List<IntPtr>? expired = null;
            foreach (var entry in npcFlights)
                if (entry.Value.Item == null || now >= entry.Value.Marker + 1f)
                    (expired ??= new List<IntPtr>()).Add(entry.Key);
            if (expired != null) foreach (var key in expired) npcFlights.Remove(key);
            nextFlightCleanup = now + 1f;
        }
        // Actor.ThrowData identifies the actor directly and leaves old item ownership metadata intact.
        npcFlights[item.Pointer] = new(item, actor, item.throwAssistByNpc) { ExpectedLatest = item.GetLatestHolder() };
    }

    private static FullCharacterControl? NpcFlightOwner(InteractBase item)
    {
        if (item == null || !npcFlights.TryGetValue(item.Pointer, out var flight) || flight.Item != item ||
            flight.Actor == null || NpcOwner(flight.Actor.ai) != flight.Actor || item.mountedSlot != null ||
            item.IsSettledAfterRelease || item.throwAssistByNpc != flight.Marker || !item.IsThrowAssistByNpc(1f)) return null;
        var holder = item.GetHolder();
        var latest = item.GetLatestHolder();
        return (holder == null || holder == flight.Actor.ai) && (latest == flight.ExpectedLatest || latest == flight.Actor.ai)
            ? flight.Actor : null;
    }

    private static void ForgetNpcFlight(InteractBase item)
    {
        if (npcFlights.Count == 0 && activeNpcThrow == null) return;
        if (item == null) return;
        if (npcFlights.Count != 0) npcFlights.Remove(item.Pointer);
        for (var attempt = activeNpcThrow; attempt != null; attempt = attempt.Parent)
            if (attempt.Item == item) attempt.Marked = false;
    }

    // Goblin KnifeThrow/KnifeThrowL spawn a physical Knife_Small. ThrowData clears its item after the launch.
    [HarmonyPrefix, HarmonyPatch(typeof(Actor.ThrowData), nameof(Actor.ThrowData.ThrowItem))]
    private static void NpcThrowStarted(Actor.ThrowData __instance, FullCharacterControl __1, out ThrowAttempt? __state)
    {
        __state = activeNpcThrow;
        activeNpcThrow = null;
        try
        {
            var item = __instance.throwItem;
            if (item == null) return;
            ForgetNpcFlight(item);
            activeNpcThrow = new(item, __1, __state);
        }
        catch (Exception ex) { LogFailure("NPC throw capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.MarkThrowAssistByNpc))]
    private static void NpcThrowMarked(InteractBase __instance)
    {
        ForgetNpcFlight(__instance);
        if (activeNpcThrow is { } attempt && attempt.Item == __instance) attempt.Marked = true;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(Actor.ThrowData), nameof(Actor.ThrowData.ThrowItem))]
    private static void NpcThrowFinished(ThrowAttempt? __state, Exception? __exception)
    {
        var thrown = activeNpcThrow;
        activeNpcThrow = __state;
        try
        {
            if (__exception == null && thrown is { Marked: true, Item: not null, Actor: not null })
                RecordNpcFlight(thrown.Item, thrown.Actor);
        }
        catch (Exception ex) { LogFailure("NPC throw release", ex); }
    }

    // ActionShootIBData.OnEnter stamps the new object with actor.fc.ai. This callback only runs on release,
    // including the scheduled branch. Some arrow scripts explicitly clear their latest holder inside it.
    [HarmonyPrefix, HarmonyPatch(typeof(ActionShootIBData), nameof(ActionShootIBData.ShootInteractBase))]
    private static void NpcArrowStarted(InteractBase __0, out FullCharacterControl? __state)
    {
        __state = null;
        try { if (__0 != null && __0.IsThrowAssistByNpc(1f)) __state = NpcOwner(__0.GetLatestHolder()); }
        catch (Exception ex) { LogFailure("NPC arrow capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(ActionShootIBData), nameof(ActionShootIBData.ShootInteractBase))]
    private static void NpcArrowFinished(InteractBase __0, FullCharacterControl? __state)
    {
        try { if (__state != null) RecordNpcFlight(__0, __state); }
        catch (Exception ex) { LogFailure("NPC arrow release", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.ClearThrowAssistByNpc))]
    private static void ConsumeNpcFlight(InteractBase __instance)
    {
        try
        {
            var contact = collisionContext;
            if (contact.Victim == null || contact.ParentHit != hitContext.Sequence || !LocalBody(contact.Victim.character) ||
                contact.Collision == null || contact.Collision.contactCount == 0 || !__instance.IsThrowAssistByNpc(1f)) return;
            var collision = contact.Collision;
            var source = collision.collider;
            var point = collision.GetContact(0);
            if (source == null || point.thisCollider == null ||
                (collision.rigidbody == null || __instance.rb != collision.rigidbody) &&
                PhysicsUnit.GetPhysicsUnit(source, true) != __instance) return;
            var actor = NpcFlightOwner(__instance);
            string? missing = actor != null ? null : "unconfirmed-npc-launch";
            collisionContext.Impact = new(__instance, actor, source, point.thisCollider,
                RagdollHitMgr.Instance?.GetHitInfoByCol(source), missing);
        }
        catch (Exception ex) { LogFailure("NPC projectile contact", ex); }
        finally { ForgetNpcFlight(__instance); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.ResetSettledStateForThrow))]
    private static void NpcFlightRelaunched(InteractBase __instance) => ForgetNpcFlight(__instance);
    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.SetLatestHolder))]
    private static void NpcFlightOwnershipChanged(InteractBase __instance, AIProxy? __0)
    {
        if (npcFlights.Count == 0) return;
        try
        {
            if (!npcFlights.TryGetValue(__instance.Pointer, out var flight) || __0 == flight.ExpectedLatest) return;
            if (flight.Actor != null && __0 == flight.Actor.ai) flight.ExpectedLatest = __0;
            else ForgetNpcFlight(__instance);
        }
        catch (Exception ex) { LogFailure("NPC projectile ownership", ex); }
    }
    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnEnable))]
    private static void NpcFlightReenabled(InteractBase __instance) => ForgetNpcFlight(__instance);
    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnGrab))]
    private static void NpcFlightGrabbed(InteractBase __instance) => ForgetNpcFlight(__instance);
    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnSlot))]
    private static void NpcFlightSlotted(InteractBase __instance) => ForgetNpcFlight(__instance);
    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnThrown))]
    private static void NpcFlightPlayerThrown(InteractBase __instance) => ForgetNpcFlight(__instance);
    [HarmonyPrefix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.MarkSettledAfterRelease))]
    private static void NpcFlightSettled(InteractBase __instance) => ForgetNpcFlight(__instance);
}
