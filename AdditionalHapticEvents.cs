using System;
using CrossLink;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private sealed class BreakContact
    {
        internal readonly DestructibleObj Target;
        internal readonly PhysicsUnit Source;
        internal readonly Collider SourceCollider, TargetCollider;
        internal readonly InteractHand Hand;
        internal readonly int TargetId;
        internal readonly Vector3 Point;
        internal Il2CppReferenceArray<Rigidbody>? Fragments;
        internal bool Broke;

        internal BreakContact(DestructibleObj target, PhysicsUnit source, InteractHand hand, Collider sourceCol, Collider other, Vector3 point)
        {
            Target = target; Source = source; Hand = hand; SourceCollider = sourceCol; TargetCollider = other;
            TargetId = SurfaceTargetId(other); Point = point;
        }
    }

    [ThreadStatic] private static BreakContact? breakContact;

    private static InteractHand? BreakingHand(PhysicsUnit source)
    {
        var physical = source.TryCast<PhysicsHand>();
        if (physical != null)
        {
            var hand = physical.logicHand;
            if (hand == null || hand.physicsHand != physical || hand.attachTo != null || hand.fingerGrabBuilt ||
                !physical.IsFistState()) return null;
            return LocalHandPrefix(hand) != null ? hand : null;
        }
        var item = source.TryCast<InteractBase>();
        if (item == null || item.IsBodyPart()) return null;
        var holder = item.GetPrimaryHand();
        return holder != null && LocalHandPrefix(holder) != null && HeldItem(holder) == item ? holder : null;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DestructibleObj), nameof(DestructibleObj.OnCollisionEnter), typeof(Collision))]
    private static void BeginBreakContact(DestructibleObj __instance, Collision __0, out BreakContact? __state)
    {
        __state = breakContact;
        breakContact = null;
        try
        {
            if (__instance.hasDoBreak || __0 == null || __0.contactCount == 0) return;
            var sourceCollider = __0.collider;
            var point = __0.GetContact(0);
            var targetCollider = point.thisCollider;
            if (sourceCollider == null || targetCollider == null || sourceCollider == targetCollider) return;
            var source = PhysicsUnit.GetPhysicsUnit(sourceCollider, true);
            var hand = source != null ? BreakingHand(source) : null;
            if (hand != null) breakContact = new(__instance, source!, hand, sourceCollider, targetCollider, point.point);
        }
        catch (Exception ex) { LogFailure("breakable contact", ex); }
    }

    // The game guards DoBreak with hasDoBreak, then sets it before spawning fragments and playing its effects.
    [HarmonyPrefix, HarmonyPatch(typeof(DestructibleObj), nameof(DestructibleObj.DoBreak))]
    private static void BeforeObjectBreak(DestructibleObj __instance, out bool __state)
    {
        __state = false;
        try { __state = breakContact?.Target == __instance && !__instance.hasDoBreak; }
        catch (Exception ex) { LogFailure("breakable state", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(DestructibleObj), nameof(DestructibleObj.DoBreak))]
    private static void AfterObjectBreak(DestructibleObj __instance, bool __state)
    {
        try { if (__state && breakContact is { } hit && hit.Target == __instance && __instance.hasDoBreak) hit.Broke = true; }
        catch (Exception ex) { LogFailure("breakable result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DestructibleObj), nameof(DestructibleObj.ApplyBreakFragmentImpulse), typeof(Il2CppReferenceArray<Rigidbody>))]
    private static void CaptureBreakFragments(DestructibleObj __instance, Il2CppReferenceArray<Rigidbody> __0)
    {
        if (breakContact?.Target == __instance) breakContact.Fragments = __0;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(DestructibleObj), nameof(DestructibleObj.OnCollisionEnter), typeof(Collision))]
    private static void FinishBreakContact(Exception? __exception, BreakContact? __state)
    {
        var hit = breakContact;
        breakContact = __state;
        try
        {
            if (__exception != null || hit?.Broke != true) return;
            SetSpecificImpact(hit.Source, hit.Hand, hit.TargetId, hit.SourceCollider, hit.TargetCollider, hit.Point,
                ImpactKind.Break, "ObjectBreak");
            if (hit.Fragments != null)
                foreach (var body in hit.Fragments)
                    if (body != null) SuppressNewFragment(hit.Source, hit.Hand, hit.SourceCollider, body, hit.Point);
        }
        catch (Exception ex) { LogFailure("breakable feedback", ex); }
    }
}
