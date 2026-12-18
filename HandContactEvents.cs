using System;
using System.Collections.Generic;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    // Called by the same net-HP-loss transaction as a held-weapon hit.
    private static InteractHand? LocalPunchHand(DamageBasicData? data)
    {
        if (data == null || data.otherIB != null || data.otherFO != null || data.otherCol == null)
            return null;
        var physical = data.hitPu?.TryCast<PhysicsHand>() ?? data.otherHand?.physicsHand;
        var hand = physical?.logicHand;
        if (physical == null || LocalHandPrefix(hand) == null || hand!.physicsHand != physical ||
            (data.otherHand != null && data.otherHand != hand) || (data.hitPu != null && data.hitPu != physical) ||
            hand.attachTo != null || hand.fingerGrabBuilt || !physical.IsFistState()) return null;
        var body = data.otherCol.attachedRigidbody;
        return (body != null && body == physical.rb) || PhysicsUnit.GetPhysicsUnit(data.otherCol, false) == physical ? hand : null;
    }

    // The game's scheduled recall step calls Grab only after the requested object reaches the hand.
    [ThreadStatic] private static InteractHand.__c__DisplayClass148_0? handCallStep;

    [HarmonyPrefix, HarmonyPatch(typeof(InteractHand.__c__DisplayClass148_0), "_CallAndGrab_b__0", typeof(Scheduler), typeof(float), typeof(float))]
    private static void RecallStepStarted(InteractHand.__c__DisplayClass148_0 __instance, out InteractHand.__c__DisplayClass148_0? __state)
    {
        __state = handCallStep;
        handCallStep = __instance;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractHand.__c__DisplayClass148_0), "_CallAndGrab_b__0", typeof(Scheduler), typeof(float), typeof(float))]
    private static void RecallStepEnded(InteractHand.__c__DisplayClass148_0? __state) => handCallStep = __state;

    // Extra feedback belongs to the confirmed grip that acquired the physical item.
    private static string? CompletedGrabKind(AttachObj attach, InteractHand hand)
    {
        try
        {
            if (handCallStep != null && handCallStep.attach == attach && handCallStep.__4__this == hand)
                return "ForcePullCatch";
            var body = attach.interact?.rb;
            return body != null && IsCharacterMuscle(body) ? "CharacterGrab" : null;
        }
        catch (Exception ex) { LogFailure("physical grab classification", ex); return null; }
    }

    private static bool IsCharacterMuscle(Rigidbody body)
    {
        var actor = CharacterMgr.Instance?.GetFullCharacterByChild(body.transform);
        var muscle = actor?.ra?.GetMuscle(body.transform);
        return actor != null && !actor.isLocalPlayer && muscle != null && muscle.rb == body;
    }

    private sealed class GripReceipt
    {
        internal readonly InteractHand Hand;
        internal readonly string Side;
        internal readonly UnityEngine.Object Target;
        internal AttachObj? Attach;
        internal Rigidbody? FingerBody;
        internal InteractBase? Item;
        internal string? Special;
        internal bool ItemGrip, Published, SpecialPublished;

        internal GripReceipt(InteractHand hand, string side, UnityEngine.Object target) =>
            (Hand, Side, Target) = (hand, side, target);
    }

    private static readonly GripReceipt?[] confirmedGrips = new GripReceipt?[2];
    private sealed record GrabAttempt(GrabAttempt? Parent, InteractHand Hand, AttachObj Attach, InteractBase? Previous, string Side);
    [ThreadStatic] private static GrabAttempt? grabAttempt;

    private static void ClearConfirmedGrips()
    {
        Array.Clear(confirmedGrips, 0, confirmedGrips.Length);
        grabAttempt = null;
    }

    private static InteractHand? HandOnSide(string side)
    {
        var hands = InteractCharacter.PlayerInstance?.hands;
        int index = SlotSideIndex(side);
        if (hands == null || hands.Length <= index) return null;
        var hand = hands[index];
        return LocalHandPrefix(hand) == side ? hand : null;
    }

    private static InteractBase? HeldItemOnSide(string side) => HandOnSide(side) is { } hand ? HeldItem(hand) : null;

    private static GripReceipt CaptureGrip(InteractHand hand, string side, UnityEngine.Object target)
    {
        int index = SlotSideIndex(side);
        var grip = confirmedGrips[index];
        if (grip != null && grip.Hand == hand && grip.Target == target) return grip;
        return confirmedGrips[index] = new GripReceipt(hand, side, target);
    }

    private static GripReceipt? AttachedGrip(AttachObj attach, InteractHand hand, string side)
    {
        var item = attach.interact;
        if (item == null || attach.attachedHand != hand || hand.attachTo != attach ||
            LocalHandPrefix(hand) != side || IsScabbardProxyTransfer(item)) return null;
        int other = 1 - SlotSideIndex(side);
        var previous = confirmedGrips[other];
        if (previous?.Attach == attach && previous.Hand != hand && HeldItem(previous.Hand) != item)
            confirmedGrips[other] = null;
        var grip = CaptureGrip(hand, side, item);
        grip.Attach = attach;
        grip.Item = item;
        bool climb = ConfirmedGrabSuffix(attach) == "ClimbGrab";
        grip.ItemGrip = !climb || (item.rb != null && !item.rb.isKinematic &&
            item.unitType is Tagger.Tag.InteractObj or Tagger.Tag.InteractWeapon);
        grip.Special ??= CompletedGrabKind(attach, hand) ?? (climb ? "ClimbGrab" : null);
        return grip;
    }

    private static void PublishGrip(GripReceipt grip, string? slotDetail = null)
    {
        if (!grip.Published)
        {
            grip.Published = true;
            if (grip.ItemGrip)
            {
                var displayItem = grip.Item;
                if (slotDetail == null && grip.Attach != null && displayItem != null)
                {
                    try
                    {
                        var user = displayItem.GetScabbardUser();
                        if (user != null && user.IsMockScabbardGrab(grip.Attach) && user.Scabbard?.ib is { } sheath)
                            displayItem = sheath;
                    }
                    catch (Exception ex) { LogFailure("held scabbard identity", ex); }
                }
                string item = displayItem != null ? ItemName(displayItem) : grip.FingerBody?.name ?? "";
                WriteEvent(grip.Side + "GrabItem", slotDetail ?? (string.IsNullOrWhiteSpace(item) ? "" : " item=" + SlotLogField(item)));
            }
        }
        if (grip.Special != null && !grip.SpecialPublished)
        {
            grip.SpecialPublished = true;
            Play(grip.Side + grip.Special);
        }
    }

    private static void PublishSlotGrab(string side, string detail)
    {
        var hand = HandOnSide(side);
        var attach = hand?.attachTo;
        if (attach == null) return;
        var grip = AttachedGrip(attach, hand!, side);
        if (grip != null) PublishGrip(grip, detail);
    }

    private static void CompleteAttachedGrab(AttachObj attach, InteractHand hand, string side)
    {
        var grip = AttachedGrip(attach, hand, side);
        if (grip != null && !IsSocketTakeGrab(attach, hand) && !DeferSlotGrab(attach, hand)) PublishGrip(grip);
    }

    private static bool InsideGrabAttempt(InteractHand hand, AttachObj attach)
    {
        for (var attempt = grabAttempt; attempt != null; attempt = attempt.Parent)
            if (attempt.Hand == hand && attempt.Attach == attach) return true;
        return false;
    }

    private static GrabAttempt? BeforeHandPickup(InteractHand hand, AttachObj? attach)
    {
        try
        {
            if (attach?.interact == null || LocalHandPrefix(hand) is not string side || IsScabbardProxyTransfer(attach.interact)) return null;
            return grabAttempt = new GrabAttempt(grabAttempt, hand, attach, HeldItem(hand), side);
        }
        catch (Exception ex) { LogFailure("hand pickup capture", ex); return null; }
    }

    private static void AfterHandPickup(GrabAttempt? __state, Exception? __exception)
    {
        if (__state == null) return;
        grabAttempt = __state.Parent;
        try
        {
            if (__exception == null && __state.Attach.interact != __state.Previous &&
                !InsideGrabAttempt(__state.Hand, __state.Attach) && LocalHandPrefix(__state.Hand) == __state.Side)
                CompleteAttachedGrab(__state.Attach, __state.Hand, __state.Side);
        }
        catch (Exception ex) { LogFailure("hand pickup result", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(AttachObj), nameof(AttachObj.UnGrab), typeof(InteractHand))]
    private static void AfterItemGripReleased(AttachObj __instance, InteractHand __0)
    {
        try
        {
            if (LocalHandPrefix(__0) is not string side || __instance.attachedHand == __0 ||
                IsScabbardProxyTransfer(__instance.interact)) return;
            int index = SlotSideIndex(side);
            var grip = confirmedGrips[index];
            if (grip?.Hand != __0 || grip.Attach != __instance || HeldItem(__0) == grip.Item) return;
            if (grabAttempt?.Hand == __0 && grabAttempt.Attach.interact == grip.Item && grabAttempt.Previous == grip.Item) return;
            confirmedGrips[index] = null;
        }
        catch (Exception ex) { LogFailure("grip released", ex); }
    }

    // A rejected transfer can still leave an item in the hand. Resolve it before a same-frame release.
    private static void FinishPendingGrip(InteractHand? hand)
    {
        try
        {
            if (hand == null || LocalHandPrefix(hand) is not string side) return;
            var grip = confirmedGrips[SlotSideIndex(side)];
            if (grip == null || grip.Published || grip.Hand != hand || grip.Attach == null ||
                HeldItem(hand) != grip.Item || IsSocketTakeGrab(grip.Attach, hand) || DeferSlotGrab(grip.Attach, hand)) return;
            PublishGrip(grip);
        }
        catch (Exception ex) { LogFailure("pending hand pickup", ex); }
    }

    private static PhysicsUnit? FingerGripUnit(Rigidbody body) =>
        PhysicsUnit.GetPhysicsUnit(body.transform, false) ?? body.GetComponentInParent<PhysicsUnit>();

    // BuildFingerGrab and the normal AttachObj grab are separate branches of the game's physical grip.
    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.OnFingerGrab), typeof(InteractHand))]
    private static void FingerGripBuilt(InteractCharacter __instance, InteractHand __0)
    {
        try
        {
            var side = LocalHandPrefix(__0);
            if (side == null || __0.character != __instance || !__0.fingerGrabBuilt || __0.attachTo != null) return;
            var body = __0.GetFingerGrabObj();
            if (body == null) return;
            var actor = CharacterMgr.Instance?.GetFullCharacterByChild(body.transform);
            bool muscle = actor != null && !actor.isLocalPlayer && actor.ra?.GetMuscle(body.transform)?.rb == body;
            var unit = FingerGripUnit(body);
            var item = unit?.TryCast<InteractBase>();
            if (!muscle && actor != null && item == null) return;
            if (!muscle && item == null && (body.isKinematic || (unit != null ? unit.unitType != Tagger.Tag.InteractObj :
                body.gameObject.layer != LayerDefine.DefaultLayer.value && body.gameObject.layer != LayerDefine.InteractLayer.value))) return;
            if (!muscle && unit != null && unit.unitType is Tagger.Tag.Env or Tagger.Tag.EnvGround or Tagger.Tag.SceneObject) return;
            var grip = CaptureGrip(__0, side, item != null ? item : body);
            grip.FingerBody = body;
            grip.Item = item;
            grip.ItemGrip = true;
            if (muscle) grip.Special ??= "CharacterGrab";
            PublishGrip(grip);
        }
        catch (Exception ex) { LogFailure("physical character grip", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.ReleaseFingerGrab), typeof(bool))]
    private static void FingerGripReleased(InteractHand __instance)
    {
        try
        {
            if (LocalHandPrefix(__instance) is not string side) return;
            int index = SlotSideIndex(side);
            var grip = confirmedGrips[index];
            if (grip?.Hand == __instance && grip.FingerBody != null && (!__instance.fingerGrabBuilt ||
                __instance.GetFingerGrabObj() != grip.FingerBody) && (grip.Item == null || HeldItem(__instance) != grip.Item))
                confirmedGrips[index] = null;
        }
        catch (Exception ex) { LogFailure("finger grip released", ex); }
    }

    private readonly record struct HandDraw(string? Side, InteractHand? Hand, BowBase? Bow, InteractBase? Arrow, int BannedCount);

    private static HandDraw CaptureDraw(ArrowPuller puller, InteractHand hand)
    {
        try
        {
            var bow = puller.interact?.GetInteractTrigger()?.TryCast<BowBase>();
            var bowHand = bow?.interact?.GetPrimaryHand();
            var side = LocalHandPrefix(hand);
            if (side == null || bow == null || bowHand == hand || LocalHandPrefix(bowHand) == null ||
                HeldItem(bowHand!) != bow.interact || puller.bannedHandStack.Contains(hand)) return default;
            var item = HeldItem(hand);
            bool arrow = item != null && (item.GetInteractTrigger()?.TryCast<ArrowBase>() != null ||
                ItemName(item) is "ArrowLua" or "Arrow_Connect" or "Arrow_Curse" or "Arrow_Energy" or "Arrow_Hook" or "Arrow_Propeller");
            return new HandDraw(side, hand, bow, arrow && bow.GetPutedWeapon() != item ? item : null, puller.bannedHandStack.Count);
        }
        catch (Exception ex) { LogFailure("bow draw capture", ex); return default; }
    }

    private static void DrawConfirmed(ArrowPuller puller, HandDraw draw)
    {
        if (draw.Side == null || draw.Hand == null || draw.Bow == null) return;
        try
        {
            if (puller.usingHand != draw.Hand) return;
            // Automatic arrow creation has no corresponding item held by this hand before the pull.
            if (draw.Arrow != null && draw.Bow.GetPutedWeapon() == draw.Arrow)
                Play(draw.Side + "ArrowNock");
            else
                Play("BowDraw");
        }
        catch (Exception ex) { LogFailure("bow draw result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ArrowPuller), nameof(ArrowPuller.StartPull), typeof(InteractHand))]
    private static void BeforeHostDraw(ArrowPuller __instance, InteractHand __0, out HandDraw __state)
        => __state = CaptureDraw(__instance, __0);

    [HarmonyPostfix, HarmonyPatch(typeof(ArrowPuller), nameof(ArrowPuller.StartPull), typeof(InteractHand))]
    private static void AfterHostDraw(ArrowPuller __instance, bool __result, HandDraw __state)
    {
        if (__result) DrawConfirmed(__instance, __state);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ArrowPuller), nameof(ArrowPuller.ClientStartPull), typeof(InteractHand))]
    private static void BeforeClientDraw(ArrowPuller __instance, InteractHand __0, out HandDraw __state)
        => __state = CaptureDraw(__instance, __0);

    [HarmonyPostfix, HarmonyPatch(typeof(ArrowPuller), nameof(ArrowPuller.ClientStartPull), typeof(InteractHand))]
    private static void AfterClientDraw(ArrowPuller __instance, HandDraw __state)
    {
        if (__state.Side == null) return;
        try
        {
            // ClientStartPull is void. Its accepted path calls BanHand, which pushes this hand.
            var banned = __instance.bannedHandStack;
            if (banned.Count > __state.BannedCount && banned.Peek() == __state.Hand) DrawConfirmed(__instance, __state);
        }
        catch (Exception ex) { LogFailure("client bow draw", ex); }
    }

    // A bare Unity contact can represent scenery, incidental rubbing or another player's block.
    // The game's completed DoBlockSucc within ApplyDamageEffect confirms this exact weapon contact.
    private sealed class HandWeaponBlock
    {
        internal FullBodyMuscleState Owner = null!;
        internal InteractHand Hand = null!;
        internal string Side = "";
        internal bool Shield;
        internal bool Confirmed;
        internal bool DefenseReported;
    }

    [ThreadStatic] private static HandWeaponBlock? handWeaponBlock;

    [HarmonyPrefix, HarmonyPatch(typeof(FullBodyMuscleState), nameof(FullBodyMuscleState.ApplyDamageEffect), typeof(DamageEffectData), typeof(bool))]
    private static void BlockEffectStarting(FullBodyMuscleState __instance, DamageEffectData __0, out HandWeaponBlock? __state)
    {
        __state = handWeaponBlock;
        handWeaponBlock = null;
        try
        {
            var data = __0?.basicData;
            if (__0 == null || __0.blockType == BlockType.None || data?.otherIB == null || data.otherFO != null ||
                data.otherCol == null || data.thisCol == null) return;
            var item = data.otherIB;
            var hand = data.otherHand ?? item.GetPrimaryHand();
            var side = LocalHandPrefix(hand);
            if (side == null || HeldItem(hand!) != item || !item.IsWeapon()) return;
            var opposing = StrikeTargetUnit(data.thisCol)?.TryCast<InteractBase>();
            if (opposing == null || opposing == item || !opposing.IsWeapon() || !opposing.IsAttachedByFC()) return;
            handWeaponBlock = new HandWeaponBlock { Side = side, Hand = hand!, Owner = __instance,
                Shield = item.GetInteractTrigger()?.TryCast<ShieldNormal>() != null || item.IsExistItemType("Shield") };
        }
        catch (Exception ex) { LogFailure("weapon block capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(FullBodyMuscleState), nameof(FullBodyMuscleState.DoBlockSucc),
        new[] { typeof(bool), typeof(ActionCombatData), typeof(float), typeof(bool), typeof(InteractBase) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Ref })]
    private static void HandBlockSucceeded(FullBodyMuscleState __instance)
    {
        if (handWeaponBlock != null && handWeaponBlock.Owner == __instance) handWeaponBlock.Confirmed = true;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(FullBodyMuscleState), nameof(FullBodyMuscleState.ApplyDamageEffect), typeof(DamageEffectData), typeof(bool))]
    private static void BlockEffectEnded(HandWeaponBlock? __state, Exception? __exception)
    {
        var current = handWeaponBlock;
        handWeaponBlock = __state;
        if (current != null && __exception == null && current.Confirmed && !current.DefenseReported)
            Play(current.Side + (current.Shield ? "ShieldClash" : "WeaponClash"));
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.TriggerParryEvent), typeof(FullCharacterControl), typeof(InteractHand))]
    private static void MarkParryOnBlock(InteractHand __1) => MarkAnnouncedDefense(__1);

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.TriggerDeflectEvent), typeof(FullCharacterControl), typeof(InteractHand))]
    private static void MarkDeflectOnBlock(InteractHand __1) => MarkAnnouncedDefense(__1);

    private static void MarkAnnouncedDefense(InteractHand hand)
    {
        if (handWeaponBlock != null && handWeaponBlock.Hand == hand) handWeaponBlock.DefenseReported = true;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(StabObject), nameof(StabObject.BuildStab))]
    private static void StabStarting(StabObject __instance, out int __state)
    {
        __state = -1;
        try { __state = __instance.stabInfoCount; }
        catch (Exception ex) { LogFailure("stab count", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(StabObject), nameof(StabObject.BuildStab))]
    private static void StabEstablished(StabObject __instance, Collider __1, StabObject.StabInfo __result, int __state)
    {
        try
        {
            if (__state < 0 || __result == null || __result.fakeStab || __instance.stabInfoCount <= __state ||
                !__instance.stabInfoMap.ContainsValue(__result) || __result.stabTargetCol == null) return;
            var item = __instance.ib;
            var hand = item.GetPrimaryHand();
            if (LocalHandPrefix(hand) == null || HeldItem(hand!) != item || !item.IsWeapon()) return;
            // Body hits and contacts with another combatant's weapon have their own publishers.
            var characters = CharacterMgr.Instance;
            var target = __result.stabTargetCol;
            if (characters == null || characters.GetFullCharacterByChild(target.transform) != null) return;
            var equipment = StrikeTargetUnit(target)?.TryCast<InteractBase>();
            if (equipment != null && (equipment.IsAttachedByFC() || equipment.IsGrabbed() || equipment.mountedSlot != null)) return;
            var hit = SetSpecificImpact(item, hand!, SurfaceTargetId(target), __1, target, __result.GetStabPos(), ImpactKind.Stab, "WeaponStab");
            hit.Stabber = __instance;
            hit.Pins ??= new List<StabObject.StabInfo>();
            if (!hit.Pins.Contains(__result)) hit.Pins.Add(__result);
        }
        catch (Exception ex) { LogFailure("weapon stab result", ex); }
    }

    private readonly record struct BladeWithdrawal(string Side, InteractHand Hand, InteractBase Item, Collider Target, int TargetId, StabObject.StabInfo Entry);
    [ThreadStatic] private static (StabObject? Owner, List<BladeWithdrawal>? Entries) physicalStabUpdate;

    [HarmonyPrefix, HarmonyPatch(typeof(StabObject), nameof(StabObject.UpdateStabJoint), new Type[0])]
    private static void StabPhysicsStarted(StabObject __instance, out (StabObject?, List<BladeWithdrawal>?) __state)
    {
        __state = physicalStabUpdate;
        physicalStabUpdate = (__instance, null);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(StabObject), nameof(StabObject.BreakStabInfo), typeof(StabObject.StabInfo), typeof(bool))]
    private static void BladeLeaving(StabObject __instance, StabObject.StabInfo __0)
    {
        try
        {
            if (physicalStabUpdate.Owner != __instance || __0 == null || __0.fakeStab || !__0.allowPullAway ||
                __0.stabTargetCol == null || !__instance.stabInfoMap.ContainsValue(__0)) return;
            var item = __instance.ib;
            var hand = item.GetPrimaryHand();
            var side = LocalHandPrefix(hand);
            if (side == null || !item.IsWeapon() || item.rb == null || __0.stabGeo == null) return;
            if (HeldItem(hand!) != item) return;
            var point = __0.GetStabPos();
            var relative = item.rb.GetPointVelocity(point);
            if (__0.stabTargetRB != null) relative -= __0.stabTargetRB.GetPointVelocity(point);
            if (Vector3.Dot(relative, __0.stabGeo.GetForwardWorld(__instance.trans)) >= 0f) return;
            var entries = physicalStabUpdate.Entries ??= new List<BladeWithdrawal>();
            foreach (var entry in entries) if (entry.Entry == __0) return;
            var target = __0.stabTargetCol;
            var victim = CharacterMgr.Instance?.GetFullCharacterByChild(target.transform);
            entries.Add(new BladeWithdrawal(side, hand!, item, target, victim != null ? victim.GetInstanceID() : SurfaceTargetId(target), __0));
        }
        catch (Exception ex) { LogFailure("blade withdrawal direction", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(StabObject), nameof(StabObject.UpdateStabJoint), new Type[0])]
    private static void StabPhysicsEnded(StabObject __instance, (StabObject?, List<BladeWithdrawal>?) __state, Exception? __exception)
    {
        var entries = physicalStabUpdate.Entries;
        physicalStabUpdate = __state;
        if (entries == null || __exception != null) return;
        try
        {
            foreach (var entry in entries)
            {
                if (__instance.stabInfoMap.ContainsValue(entry.Entry)) continue;
                var hit = FindStrike(entry.Item, entry.Hand, entry.TargetId, entry.Target)
                    ?? NewStrike(entry.Item, entry.Hand, entry.TargetId, Time.fixedTimeAsDouble);
                if (hit.Withdrawn || HasStabJoint(hit)) continue;
                hit.Withdrawn = true;
                if (hit.Kind == ImpactKind.Stab) DeliverStrike(hit);
                Play(entry.Side + "WeaponWithdraw");
            }
        }
        catch (Exception ex) { LogFailure("blade withdrawal result", ex); }
    }
}
