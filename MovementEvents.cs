using System;
using CrossLink;
using CrossLink.Network;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    // CheckGround invokes OnGround only when its grounded flag changes. Unity units are metres.
    private const float HardLandingSpeed = 4f;
    private struct ZipLineHandTravel
    {
        internal IntPtr Rider, Rope, Support;
        internal float LastAlong, TravelStart;
        internal double SampleTime, Deadline, PhysicsStep;
        internal int Direction, SentFrame;
        internal bool Moving, HasSent;
    }
    private static readonly ZipLineHandTravel[] zipLineHands = new ZipLineHandTravel[2];

    private static bool IsLocalMover(CharacterControllerBase? mover)
    {
        if (mover == null || VRNetworkManager.ServerOnly) return false;
        var player = InteractCharacter.PlayerInstance;
        return player != null && player.IsInitFin && player.Pointer == mover.Pointer;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.Jump), typeof(Vector3))]
    private static void BeforePlayerJump(InteractCharacter __instance, out int __state)
    {
        __state = -1;
        try { if (IsLocalMover(__instance)) __state = __instance.jumpCount; }
        catch (Exception ex) { LogFailure("jump capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.Jump), typeof(Vector3))]
    private static void AfterPlayerJump(InteractCharacter __instance, int __state)
    {
        try
        {
            if (__state >= 0 && __instance.jumpCount > __state)
                Play(__state == 0 ? "PlayerJump" : "PlayerAirJump");
        }
        catch (Exception ex) { LogFailure("jump result", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(BeastFormMovementController), nameof(BeastFormMovementController.TryJumpFromWallClimb))]
    private static void AfterWallJump(BeastFormMovementController __instance, bool __result)
    {
        try
        {
            if (__result && IsLocalMover(__instance.character)) Play("PlayerWallJump");
        }
        catch (Exception ex) { LogFailure("wall jump", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(BeastFormMovementController), nameof(BeastFormMovementController.DoGroundHandPhysicsJump), typeof(Vector3))]
    private static void AfterPawJump(BeastFormMovementController __instance, bool __result)
    {
        try
        {
            if (__result && IsLocalMover(__instance.character)) Play("PlayerJump");
        }
        catch (Exception ex) { LogFailure("paw jump", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.OnGround), typeof(CharacterControllerBase), typeof(bool))]
    private static void BeforePlayerGroundContact(InteractCharacter __instance, CharacterControllerBase __0, bool __1, out float __state)
    {
        __state = 0f;
        try
        {
            if (!__1 || __0 != __instance || __instance.prevGround || !IsLocalMover(__instance)) return;
            var rb = __instance.capsuleRB;
            if (rb == null) return;
            float verticalSpeed = rb.velocity.y;
            // The physics solver can already have stopped the capsule when the ground ray fires.
            var history = __instance.velEstor;
            if (history != null) verticalSpeed = Mathf.Min(verticalSpeed, history.GetVelocityEstimate().y);
            __state = verticalSpeed;
        }
        catch (Exception ex) { LogFailure("ground contact", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.OnGround), typeof(CharacterControllerBase), typeof(bool))]
    private static void AfterPlayerGroundContact(InteractCharacter __instance, float __state)
    {
        try
        {
            // CheckGround writes prevGround after this event returns. Its current ray hit
            // has already been stored before invocation and can be checked in this postfix.
            if (__state <= -HardLandingSpeed && __instance.IsLatestHitGround())
                Play("PlayerHardLanding");
        }
        catch (Exception ex) { LogFailure("ground contact result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.DoDash), typeof(Vector3), typeof(bool), typeof(bool))]
    private static void BeforePlayerDash(InteractCharacter __instance, bool __1, bool __2, out int? __state)
    {
        // The movement controller passes false/false. DaggerDash and weapon scripts use the overrides.
        __state = null;
        try { if (!__1 && !__2 && IsLocalMover(__instance)) __state = __instance.dashActId; }
        catch (Exception ex) { LogFailure("dash capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.DoDash), typeof(Vector3), typeof(bool), typeof(bool))]
    private static void AfterPlayerDash(InteractCharacter __instance, int? __state)
    {
        try
        {
            if (__state.HasValue && __instance.dashActId >= 0 && __instance.dashActId != __state.Value)
                Play("PlayerDash");
        }
        catch (Exception ex) { LogFailure("dash result", ex); }
    }

    // The regular grab hook calls this only after the hand and attach point both agree on the grab.
    private static string ConfirmedGrabSuffix(AttachObj attach) =>
        attach.isClimbAttach && attach.reactJoint != null ? "ClimbGrab" : "GrabItem";

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.OnFingerGrab), typeof(InteractHand))]
    private static void AfterEnvironmentGrip(InteractHand __0)
    {
        try
        {
            var side = LocalHandPrefix(__0);
            if (side == null || __0.attachTo != null || !__0.fingerGrabBuilt) return;
            var body = __0.GetFingerGrabObj();
            if (body == null) return;
            // BuildFingerGrab uses the Env and SceneObject tags for its environment path.
            var unit = PhysicsUnit.GetPhysicsUnit(body.transform, false);
            if (unit != null ? unit.unitType is Tagger.Tag.Env or Tagger.Tag.SceneObject :
                body.gameObject.layer == LayerDefine.EnvLayer.value)
                Play(side + "ClimbGrab");
        }
        catch (Exception ex) { LogFailure("environment grip", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(BeastPhysicsHand), nameof(BeastPhysicsHand.ApplyWallClimbPin), typeof(Vector3), typeof(Quaternion), typeof(bool))]
    private static void BeforePawClimb(BeastPhysicsHand __instance, out bool __state)
    {
        __state = true;
        try { __state = __instance.IsWallClimbPinned; }
        catch (Exception ex) { LogFailure("paw climb capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(BeastPhysicsHand), nameof(BeastPhysicsHand.ApplyWallClimbPin), typeof(Vector3), typeof(Quaternion), typeof(bool))]
    private static void AfterPawClimb(BeastPhysicsHand __instance, bool __state)
    {
        try
        {
            if (__state || !__instance.IsWallClimbPinned || !IsLocalMover(__instance.Character)) return;
            var hands = __instance.Character.hands;
            int index = __instance.HandIndex;
            if (hands != null && index >= 0 && index < hands.Length && LocalHandPrefix(hands[index]) is string side)
                Play(side + "ClimbGrab");
        }
        catch (Exception ex) { LogFailure("paw climb result", ex); }
    }

    private static void ResetZipLineTravel() => Array.Clear(zipLineHands, 0, zipLineHands.Length);

    private static void ClearZipLineHand(ref ZipLineHandTravel travel)
    {
        // An exit, a new rope and another native callback can all happen in one rendered frame.
        travel = new ZipLineHandTravel { HasSent = travel.HasSent, SentFrame = travel.SentFrame };
    }

    // Each local player FixedUpdate calls UpdateZipLineState, which selects this exact rope,
    // updates its supporting joints, then optionally applies downhill assistance along -right.
    [HarmonyPostfix, HarmonyPatch(typeof(ZipLineRope), nameof(ZipLineRope.UpdateSlidingJoints), typeof(InteractCharacter))]
    private static void AfterZipLineSupport(ZipLineRope __instance, InteractCharacter __0)
    {
        try
        {
            if (!IsLocalMover(__0) || __0.zipLineSource != __instance) return;
            if (!__0.IsZipLineSliding() || !NativeSkillAlive(__0))
            {
                for (int i = 0; i < zipLineHands.Length; i++)
                    if (zipLineHands[i].Rider == __0.Pointer) ClearZipLineHand(ref zipLineHands[i]);
                return;
            }
            if (Time.timeScale <= 0)
            {
                for (int i = 0; i < zipLineHands.Length; i++) zipLineHands[i].SampleTime = double.NegativeInfinity;
                return;
            }
            var capsule = __0.capsuleRB;
            var axis = __instance.transform;
            var hands = __0.hands;
            float half = __instance.RopeLength * 0.5f;
            if (capsule == null || !float.IsFinite(half) || half <= 0) return;
            var origin = axis.position;
            var direction = axis.right;
            double now = Time.realtimeSinceStartupAsDouble, physicsStep = Time.fixedTimeAsDouble, step = Time.fixedDeltaTime;
            int frame = Time.frameCount;
            for (int i = 0; i < zipLineHands.Length; i++)
            {
                var hand = hands != null && hands.Length >= 2 ? hands[i] : null;
                var item = hand != null && hand.character == __0 && (i == 0 || hand != hands![0]) ? HeldItem(hand) : null;
                var support = FindZipLineHandSupport(__instance, __0, hand, item, out var grip);
                var position = grip?.attachmentPoint != null ? grip.attachmentPoint.position :
                    grip?.rb != null ? grip.rb.position : capsule.position;
                float along = Mathf.Clamp(Vector3.Dot(origin - position, direction), -half, half);
                bool parked = grip != null && (!grip.IsUnlocked || grip.arrivalReported);
                if (ZipLineHandPulseDue(i, __0.Pointer, __instance.Pointer, support, along, now, physicsStep, step, frame, parked))
                    WriteEvent(i == 0 ? "RightHandZipLine" : "LeftHandZipLine", "", sustained: true);
            }
        }
        catch (Exception ex) { LogFailure("zip-line travel", ex); }
    }

    private static IntPtr FindZipLineHandSupport(ZipLineRope rope, InteractCharacter player, InteractHand? hand, InteractBase? held, out ZipLineGrip? grip)
    {
        grip = null;
        if (held == null) return IntPtr.Zero;
        var handle = held.TryCast<ZipLineGrip>();
        if (handle != null)
        {
            if (handle.rope != rope) return IntPtr.Zero;
            grip = handle;
            return handle.Pointer;
        }
        var bare = rope.HandGrab;
        if (bare != null && held == bare)
            return bare.holder == player && bare.sliding && hand != null && hand.isShifting ? bare.Pointer : IntPtr.Zero;

        // UpdateSlidingJoints updates the carriage's supportedWeapons list before this postfix.
        // A player overlap alone cannot identify the hand that supports the carriage.
        var overlaps = rope.overlaps;
        if (overlaps != null) for (int i = 0; i < overlaps.Count; i++)
        {
            var entry = overlaps[i];
            var carriage = entry?.grip;
            if (entry == null || entry.player != player || carriage == null || carriage.rope != rope ||
                carriage.supportedPlayer != player) continue;
            // The network list can outlive a local contact. Require the present overlap to
            // name this exact held weapon before accepting a replicated carriage support.
            if (carriage.supportedWeapons?.Contains(held) != true &&
                (entry.weapon != held || carriage.networkSupportedWeapons?.Contains(held) != true)) continue;
            grip = carriage;
            return carriage.Pointer;
        }
        var joints = rope.slidingJoints;
        if (joints != null) for (int i = 0; i < joints.Count; i++)
        {
            var entry = joints[i];
            if (entry != null && entry.player == player && entry.weapon == held && entry.joint != null) return held.Pointer;
        }
        return IntPtr.Zero;
    }

    private static bool ZipLineHandPulseDue(int handIndex, IntPtr rider, IntPtr rope, IntPtr support, float along,
        double now, double fixedTime, double step, int frame, bool parked)
    {
        if ((uint)handIndex >= zipLineHands.Length || rider == IntPtr.Zero || rope == IntPtr.Zero) return false;
        ref var travel = ref zipLineHands[handIndex];
        if (support == IntPtr.Zero) { ClearZipLineHand(ref travel); return false; }
        if (!float.IsFinite(along) || !double.IsFinite(now) || !double.IsFinite(fixedTime) ||
            !double.IsFinite(step) || step <= 0) return false;
        bool boarding = travel.Rider != rider || travel.Rope != rope;
        if (!boarding && travel.PhysicsStep == fixedTime) return false;
        if (boarding)
        {
            ClearZipLineHand(ref travel);
            travel.Rider = rider;
            travel.Rope = rope;
        }
        float delta = along - travel.LastAlong;
        double gap = now - travel.SampleTime;
        bool switchedAnchor = travel.Support != support;
        travel.Support = support;
        travel.LastAlong = along;
        travel.PhysicsStep = fixedTime;
        travel.SampleTime = now;
        if (switchedAnchor || parked || gap < 0 || gap > 0.35 || Math.Abs(delta) < 0.025 * step)
        {
            travel.Moving = false;
            travel.Direction = 0;
            travel.TravelStart = along;
        }
        else
        {
            int direction = delta > 0 ? 1 : -1;
            if (direction != travel.Direction)
            {
                travel.Direction = direction;
                travel.Moving = false;
                travel.TravelStart = along - delta;
            }
            if (!travel.Moving) travel.Moving = Math.Abs(along - travel.TravelStart) >= 0.018f;
        }
        if ((!boarding && !travel.Moving) || (travel.HasSent && travel.SentFrame == frame) ||
            !SustainedPulseDue(ref travel.Deadline, now)) return false;
        travel.HasSent = true;
        travel.SentFrame = frame;
        return true;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.ExitZipLineState))]
    private static void AfterZipLineExit(InteractCharacter __instance)
    {
        try
        {
            if (!__instance.IsZipLineSliding())
                for (int i = 0; i < zipLineHands.Length; i++)
                    if (zipLineHands[i].Rider == __instance.Pointer) ClearZipLineHand(ref zipLineHands[i]);
        }
        catch (Exception ex) { LogFailure("zip-line exit", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ZipLineRope), "OnDestroy", new Type[0])]
    private static void ZipLineRemoved(ZipLineRope __instance)
    {
        for (int i = 0; i < zipLineHands.Length; i++)
            if (zipLineHands[i].Rope == __instance.Pointer) ClearZipLineHand(ref zipLineHands[i]);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(CharacterIceSurfaceEffect), nameof(CharacterIceSurfaceEffect.TryStartAirSlide), typeof(IceSurfaceTrigger))]
    private static void BeforeIceSlide(CharacterIceSurfaceEffect __instance, out bool __state)
    {
        __state = true;
        try { __state = __instance.airSlideActive; }
        catch (Exception ex) { LogFailure("ice slide capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(CharacterIceSurfaceEffect), nameof(CharacterIceSurfaceEffect.TryStartAirSlide), typeof(IceSurfaceTrigger))]
    private static void AfterIceSlide(CharacterIceSurfaceEffect __instance, bool __state)
    {
        try
        {
            if (!__state && __instance.airSlideActive && IsLocalMover(__instance.controller)) Play("PlayerIceSlide");
        }
        catch (Exception ex) { LogFailure("ice slide result", ex); }
    }

    private static Vector3? CaptureTeleport(InteractCharacter player, bool firstFrame, bool showEffect)
    {
        try { return !firstFrame && showEffect && IsLocalMover(player) ? player.trans.position : null; }
        catch (Exception ex) { LogFailure("teleport capture", ex); return null; }
    }

    private static void ConfirmTeleport(InteractCharacter player, Vector3? previous)
    {
        try
        {
            if (previous.HasValue && (player.trans.position - previous.Value).sqrMagnitude > 0.0625f)
                Play("PlayerTeleport");
        }
        catch (Exception ex) { LogFailure("teleport result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.Transport), typeof(Vector3), typeof(bool), typeof(bool))]
    private static void BeforePositionTeleport(InteractCharacter __instance, bool __1, bool __2, out Vector3? __state) =>
        __state = CaptureTeleport(__instance, __1, __2);

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.Transport), typeof(Vector3), typeof(bool), typeof(bool))]
    private static void AfterPositionTeleport(InteractCharacter __instance, Vector3? __state) => ConfirmTeleport(__instance, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.Transport), typeof(Vector3), typeof(Vector3), typeof(bool), typeof(bool))]
    private static void BeforeDirectedTeleport(InteractCharacter __instance, bool __2, bool __3, out Vector3? __state) =>
        __state = CaptureTeleport(__instance, __2, __3);

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.Transport), typeof(Vector3), typeof(Vector3), typeof(bool), typeof(bool))]
    private static void AfterDirectedTeleport(InteractCharacter __instance, Vector3? __state) => ConfirmTeleport(__instance, __state);
}

