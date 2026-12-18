using System;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private static string? HeldInteractionSide(InteractBase? item)
    {
        if (item == null) return null;
        var hand = item.GetPrimaryHand();
        var side = LocalHandPrefix(hand);
        return side != null && HeldItem(hand!) == item ? side : null;
    }

    // The handle's own Update tests grip displacement before it calls UnlockDoor.
    // Scripted door unlocks elsewhere do not pass through this action.
    [HarmonyPrefix, HarmonyPatch(typeof(DoorHandle), nameof(DoorHandle.Update), new Type[0])]
    private static void CaptureDoorPull(DoorHandle __instance, out string? __state)
    {
        __state = null;
        try
        {
            if (__instance.door != null && __instance.door.IsLocked)
                __state = HeldInteractionSide(__instance);
        }
        catch (Exception ex) { LogFailure("door handle grip", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(DoorHandle), nameof(DoorHandle.Update), new Type[0])]
    private static void ConfirmDoorPull(DoorHandle __instance, string? __state)
    {
        if (__state == null) return;
        try
        {
            if (__instance.door != null && !__instance.door.IsLocked)
                SkillEvent(__state, "DoorUnlatch", __instance);
        }
        catch (Exception ex) { LogFailure("door latch", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractBellRope), nameof(InteractBellRope.LateUpdate), new Type[0])]
    private static void CaptureBellPull(InteractBellRope __instance, out string? __state)
    {
        __state = null;
        try
        {
            if (__instance.isGrabed && !__instance.isExecuted)
                __state = HeldInteractionSide(__instance.interact);
        }
        catch (Exception ex) { LogFailure("bell rope grip", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBellRope), nameof(InteractBellRope.LateUpdate), new Type[0])]
    private static void ConfirmBellPull(InteractBellRope __instance, string? __state)
    {
        if (__state == null) return;
        try
        {
            // The game sets this latch after dispatching the pull action and rearms at the reset angle.
            if (__instance.isExecuted) SkillEvent(__state, "BellPull", __instance.interact);
        }
        catch (Exception ex) { LogFailure("bell rope pull", ex); }
    }

    private readonly record struct CutContact(string Side, InteractBase Tool, Catapult Owner);

    [HarmonyPrefix, HarmonyPatch(typeof(CatapultRope), nameof(CatapultRope.NotifyNodeTriggerEnter), typeof(Collider))]
    private static void CaptureRopeContact(CatapultRope __instance, Collider __0, out CutContact? __state)
    {
        __state = null;
        try
        {
            var owner = __instance.owner;
            if (owner == null || owner.ropeCut || __0 == null) return;
            var item = PhysicsUnit.GetPhysicsUnitTopDown(__0)?.TryCast<InteractBase>();
            if (item != null && HeldInteractionSide(item) is string side)
                __state = new CutContact(side, item, owner);
        }
        catch (Exception ex) { LogFailure("catapult rope contact", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(CatapultRope), nameof(CatapultRope.NotifyNodeTriggerEnter), typeof(Collider))]
    private static void ConfirmRopeCut(CutContact? __state)
    {
        if (__state is not CutContact cut) return;
        try
        {
            if (cut.Owner != null && cut.Owner.ropeCut) SkillEvent(cut.Side, "RopeCut", cut.Tool);
        }
        catch (Exception ex) { LogFailure("catapult rope cut", ex); }
    }
}
