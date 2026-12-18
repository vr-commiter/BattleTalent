using System;
using CrossLink;
using CrossLink.Network;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private enum NativeAction { None, ReinsTurn, WeaponBind, BowDraw, EarthShake }
    private struct NativeHapticScope
    {
        internal NativeAction Action;
        internal UnityEngine.Object? Source;
    }

    [ThreadStatic] private static NativeHapticScope nativeHapticScope;
    private struct NativeBeat { internal IntPtr Player, Source; internal double Next; }
    private static readonly NativeBeat[,] nativeBeats = new NativeBeat[(int)NativeAction.EarthShake + 1, 2];

    private struct DrawWindow
    {
        internal IntPtr Puller, Hand;
        internal double End;
        internal int Schedule;
    }
    private static readonly DrawWindow[] drawWindows = new DrawWindow[2];

    private static void ClearNativeActionHaptics()
    {
        nativeHapticScope = default;
        Array.Clear(nativeBeats, 0, nativeBeats.Length);
        Array.Clear(drawWindows, 0, drawWindows.Length);
    }

    private static void BeginNativeAction(NativeAction action, UnityEngine.Object? source, out NativeHapticScope parent)
    {
        parent = nativeHapticScope;
        nativeHapticScope = new NativeHapticScope { Action = action, Source = source };
    }

    [HarmonyPrefix, HarmonyPatch(typeof(BeastMountController), "TargetTurningSteeringUpdate", typeof(BeastMountController.ReinsSteeringInput))]
    private static void BeginReinsHaptic(BeastMountController __instance, out NativeHapticScope __state) =>
        BeginNativeAction(NativeAction.ReinsTurn, __instance, out __state);

    [HarmonyPrefix, HarmonyPatch(typeof(NetworkWeaponDuel), "UpdateDuelJoint", new Type[0])]
    private static void BeginBindHaptic(NetworkWeaponDuel __instance, out NativeHapticScope __state) =>
        BeginNativeAction(NativeAction.WeaponBind, __instance, out __state);

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter.ShakeCharacterAction), "Execute", typeof(ScheduleState))]
    private static void BeginEarthShakeHaptic(ScheduleState __0, out NativeHapticScope __state)
    {
        BeginNativeAction(__0.status == ScheduleStatus.Executing ? NativeAction.EarthShake : NativeAction.None, null, out __state);
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(BeastMountController), "TargetTurningSteeringUpdate", typeof(BeastMountController.ReinsSteeringInput))]
    private static void EndReinsHaptic(NativeHapticScope __state) => nativeHapticScope = __state;

    [HarmonyFinalizer, HarmonyPatch(typeof(NetworkWeaponDuel), "UpdateDuelJoint", new Type[0])]
    private static void EndBindHaptic(NativeHapticScope __state) => nativeHapticScope = __state;

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractCharacter.ShakeCharacterAction), "Execute", typeof(ScheduleState))]
    private static void EndEarthShakeHaptic(NativeHapticScope __state) => nativeHapticScope = __state;

    [HarmonyPostfix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.HapticPulse), typeof(float))]
    private static void ObserveNativeActionScalar(InteractHand __instance, float __0)
    {
        var scope = nativeHapticScope;
        if (scope.Action is NativeAction.None or NativeAction.BowDraw || !float.IsFinite(__0) || __0 <= 0) return;
        try
        {
            var side = LocalHandPrefix(__instance);
            if (side == null || !__instance.isActiveAndEnabled || Time.timeScale <= 0 || !NativeSkillAlive(__instance.character)) return;
            var player = __instance.character;
            switch (scope.Action)
            {
                case NativeAction.ReinsTurn:
                    var mount = (BeastMountController?)scope.Source;
                    var reins = mount?.reins?.interact;
                    if (__0 != 0.5f || mount == null || mount.rider != player || reins == null ||
                        HeldItem(__instance) != reins || reins.GetPrimaryHand() != __instance) return;
                    SendNativeBeat(scope.Action, player, reins, side, reins);
                    break;
                case NativeAction.WeaponBind:
                    var duel = (NetworkWeaponDuel?)scope.Source;
                    var weapon = HeldItem(__instance);
                    if (__0 != 2f || duel == null || weapon == null || weapon.GetPrimaryHand() != __instance ||
                        (weapon != duel.networkIB?.ib && weapon != duel.duelWeapon && weapon != duel.otherWeapon &&
                         weapon != duel.thisWeapon) || !duel.InPVPDuel()) return;
                    SendNativeBeat(scope.Action, player, weapon, side, weapon);
                    break;
                case NativeAction.EarthShake:
                    // Execute calls HapticPulse only on its own character.hands. The original
                    // ShakeCharacter does not retain the handle returned by CreateInternal.
                    SendNativeBeat(scope.Action, player, player, null, null);
                    break;
            }
        }
        catch (Exception ex) { LogFailure("native action haptic", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ArrowPuller), "UpdatePull", new Type[0])]
    private static void BeginDrawHaptic(ArrowPuller __instance, out NativeHapticScope __state) =>
        BeginNativeAction(NativeAction.BowDraw, __instance, out __state);

    [HarmonyPrefix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.HapticPulse), typeof(AnimationCurve), typeof(float), typeof(float))]
    private static void BeforeNativeDrawCurve(InteractHand __instance, out int __state)
    {
        __state = -1;
        if (nativeHapticScope.Action != NativeAction.BowDraw) return;
        try { __state = __instance.hapticActId; }
        catch (Exception ex) { LogFailure("bow haptic capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.HapticPulse), typeof(AnimationCurve), typeof(float), typeof(float))]
    private static void NativeDrawCurve(InteractHand __instance, AnimationCurve __0, float __1, float __2, int __state)
    {
        if (nativeHapticScope.Action != NativeAction.BowDraw || __1 != 0.1f || __2 < 0.25f || __2 > 0.5f) return;
        try
        {
            var puller = (ArrowPuller?)nativeHapticScope.Source;
            var side = LocalHandPrefix(__instance);
            int job = __instance.hapticActId;
            if (side == null || puller == null || puller.usingHand != __instance || __0 == null ||
                __0 != __instance.character.hitHapticCurve || job < 0 || job == __state) return;
            drawWindows[SlotSideIndex(side)] = new DrawWindow {
                Puller = puller.Pointer, Hand = __instance.Pointer, Schedule = job, End = Time.realtimeSinceStartupAsDouble + __1
            };
        }
        catch (Exception ex) { LogFailure("bow haptic curve", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(ArrowPuller), "UpdatePull", new Type[0])]
    private static void EndDrawHaptic(ArrowPuller __instance, NativeHapticScope __state, Exception? __exception)
    {
        nativeHapticScope = __state;
        try
        {
            for (int i = 0; i < drawWindows.Length; i++)
            {
                ref var window = ref drawWindows[i];
                if (window.Puller == IntPtr.Zero || window.Puller != __instance.Pointer) continue;
                var hand = __instance.usingHand;
                var side = LocalHandPrefix(hand);
                var bow = __instance.interact;
                var holder = bow?.GetPrimaryHand();
                if (__exception != null || Time.timeScale <= 0 || Time.realtimeSinceStartupAsDouble >= window.End ||
                    side == null || SlotSideIndex(side) != i || hand == null || hand.Pointer != window.Hand ||
                    !NativeSkillAlive(hand.character) || hand.hapticActId != window.Schedule ||
                    __instance.stateType != ArrowPullerState.Pulling || bow == null || holder == hand ||
                    LocalHandPrefix(holder) == null || HeldItem(holder!) != bow)
                {
                    window = default;
                    continue;
                }
                SendNativeBeat(NativeAction.BowDraw, hand.character, bow, side, bow);
            }
        }
        catch (Exception ex) { LogFailure("bow draw cadence", ex); }
    }

    private static void SendNativeBeat(NativeAction action, InteractCharacter player, UnityEngine.Object source, string? side, InteractBase? item)
    {
        ref var beat = ref nativeBeats[(int)action, side == null ? 0 : SlotSideIndex(side)];
        if (beat.Player != player.Pointer || beat.Source != source.Pointer)
            beat = new NativeBeat { Player = player.Pointer, Source = source.Pointer };
        if (!SustainedPulseDue(ref beat.Next, Time.realtimeSinceStartupAsDouble)) return;
        if (side == null)
        {
            WriteEvent("PlayerEarthShake", "", sustained: true);
            return;
        }
        string suffix = action switch
        {
            NativeAction.ReinsTurn => "ReinsTurn",
            NativeAction.WeaponBind => "WeaponBind",
            NativeAction.BowDraw => "BowDraw",
            _ => ""
        };
        if (suffix.Length == 0) return;
        if (item != null) SustainedSkillEvent(side, suffix, item);
        else WriteEvent(SkillEventName(side, suffix), "", sustained: true);
    }
}
