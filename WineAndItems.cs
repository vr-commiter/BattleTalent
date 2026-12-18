using System;
using System.Collections.Generic;
using CrossLink;
using HarmonyLib;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private readonly record struct PourCall(Wine? OuterWine, bool OuterDrank, float Remaining);
    private readonly record struct PourSession(string Side, bool Drank);
    private static readonly Dictionary<int, PourSession> localPours = new();
    [ThreadStatic] private static Wine? observedPour;
    [ThreadStatic] private static bool observedDrink;

    [HarmonyPrefix, HarmonyPatch(typeof(Wine), nameof(Wine.LocalChangeState), typeof(Wine.State), typeof(bool))]
    private static void BeforeBottleState(Wine __instance, out Wine.State __state) =>
        __state = __instance.CurrentState;

    [HarmonyPostfix, HarmonyPatch(typeof(Wine), nameof(Wine.LocalChangeState), typeof(Wine.State), typeof(bool))]
    private static void AfterBottleState(Wine __instance, Wine.State __state)
    {
        try
        {
            if (__instance.CurrentState != Wine.State.Opened)
            {
                localPours.Remove(__instance.GetInstanceID());
                return;
            }
            if (__state == Wine.State.Closed && WeaponHand(__instance.interact) is string side)
                SkillEvent(side, "ItemUse", __instance.interact);
        }
        catch (Exception ex) { LogFailure("wine bottle state", ex); }
    }

    // OpenedUpdate runs UpdatePouring and then TickPourCast. Only the latter can
    // call ChangeDrunkRate on the character whose head actually intersected the stream.
    [HarmonyPrefix, HarmonyPatch(typeof(Wine), nameof(Wine.OpenedUpdate))]
    private static void BeforeWinePour(Wine __instance, out PourCall __state)
    {
        __state = new PourCall(observedPour, observedDrink, __instance.RemainingWine);
        observedPour = __instance;
        observedDrink = false;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(Wine), nameof(Wine.OpenedUpdate))]
    private static void AfterWinePour(Wine __instance, PourCall __state, Exception? __exception)
    {
        bool drank = observedDrink;
        observedPour = __state.OuterWine;
        observedDrink = __state.OuterDrank;
        if (__exception != null) return;
        try
        {
            int id = __instance.GetInstanceID();
            float remaining = __instance.RemainingWine;
            if (!drank && remaining >= __state.Remaining)
            {
                if (__instance.pourRate <= 0.001f || remaining <= 0f)
                    localPours.Remove(id);
                return;
            }
            var side = WeaponHand(__instance.interact);
            if (side == null)
            {
                localPours.Remove(id);
                return;
            }
            bool continuing = localPours.TryGetValue(id, out var session) && session.Side == side;
            if (!continuing)
                SkillEvent(side, "ItemUse", __instance.interact);
            else if (drank && !session.Drank)
                SkillStage(side, "ItemDrink", __instance.interact);
            localPours[id] = new PourSession(side, drank || continuing && session.Drank);
        }
        catch (Exception ex) { LogFailure("wine pour", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.ChangeDrunkRate), typeof(float), typeof(bool))]
    private static void BeforeWineDrunkRate(InteractCharacter __instance, float __0, out float? __state)
    {
        __state = observedPour != null && __0 > 0f && __instance.IsLocalPlayer ? __instance.drunkRate : null;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.ChangeDrunkRate), typeof(float), typeof(bool))]
    private static void AfterWineDrunkRate(InteractCharacter __instance, float? __state)
    {
        if (__state.HasValue && __instance.drunkRate > __state.Value) observedDrink = true;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Wine), nameof(Wine.OnDestroy))]
    private static void ForgetWine(Wine __instance) => localPours.Remove(__instance.GetInstanceID());

    [HarmonyPrefix, HarmonyPatch(typeof(StickyBomb), nameof(StickyBomb.LocalSetPhase), typeof(int), typeof(double))]
    private static void BeforeStickyPhase(StickyBomb __instance, out StickyBomb.State __state) => __state = __instance.state;

    [HarmonyPostfix, HarmonyPatch(typeof(StickyBomb), nameof(StickyBomb.LocalSetPhase), typeof(int), typeof(double))]
    private static void AfterStickyPhase(StickyBomb __instance, StickyBomb.State __state)
    {
        try
        {
            if (__state == StickyBomb.State.Inactive && __instance.state == StickyBomb.State.Ignited &&
                WeaponHand(__instance.interact) is string side)
                SkillEvent(side, "ItemUse", __instance.interact);
        }
        catch (Exception ex) { LogFailure("sticky bomb ignition", ex); }
    }
}

