using System;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private static bool StrongHeldPairImpact(Vector3 relativeMotion, Vector3 sourceFacingNormal)
    {
        float closing = -Vector3.Dot(relativeMotion, sourceFacingNormal);
        return float.IsFinite(closing) && closing >= OrdinaryHitSpeed;
    }

    private static bool IsHeldClashShield(InteractBase item) =>
        item.GetInteractTrigger()?.TryCast<ShieldNormal>() != null || item.IsExistItemType("Shield") ||
        ItemName(item) is "Shield_Normal" or "Shield_Rebound" or "Shield_Retaliation" or "Shield_HarryPair"
            or "Shield_Skel_0" or "FlyingKnivesShield";

    private sealed class ClashShape
    {
        internal readonly Collider Collider;
        internal readonly bool SupportsPenetration;
        internal Bounds Bounds;
        internal bool Solid;

        internal ClashShape(Collider collider)
        {
            Collider = collider;
            var mesh = collider.TryCast<MeshCollider>();
            SupportsPenetration = mesh != null ? mesh.convex :
                collider.TryCast<BoxCollider>() != null || collider.TryCast<SphereCollider>() != null ||
                collider.TryCast<CapsuleCollider>() != null;
        }
    }

    private sealed class ClashItem
    {
        internal readonly InteractBase Item;
        internal readonly string Event;
        internal ClashShape?[] Shapes = Array.Empty<ClashShape?>();
        internal Bounds AllBounds;
        internal bool HasSolids;
        private IntPtr colliderArray;
        private Vector3 position, lastPosition;
        private Quaternion rotation, lastRotation;
        private bool hasPose, hadPose;

        internal ClashItem(InteractBase item, string side, bool shield)
        {
            Item = item;
            Event = side + (shield ? "ShieldClash" : "WeaponClash");
        }

        internal void CapturePose()
        {
            var body = Item.rb;
            if (body == null) { hasPose = hadPose = false; return; }
            hadPose = hasPose;
            lastPosition = position;
            lastRotation = rotation;
            position = body.position;
            rotation = body.rotation;
            hasPose = true;
        }

        internal void SampleShapes()
        {
            HasSolids = false;
            var body = Item.rb;
            if (body == null) return;
            var cols = Item.GetCols(false);
            if (cols == null) { Shapes = Array.Empty<ClashShape?>(); colliderArray = IntPtr.Zero; return; }
            // GetCols(false) returns the game's cached array. SetCols can replace it as the weapon changes.
            if (colliderArray != cols.Pointer)
            {
                colliderArray = cols.Pointer;
                Shapes = new ClashShape?[cols.Length];
                for (int i = 0; i < Shapes.Length; i++)
                    if (cols[i] is { } collider && collider != null) Shapes[i] = new ClashShape(collider);
            }
            foreach (var shape in Shapes)
            {
                if (shape == null) continue;
                var col = shape.Collider;
                shape.Solid = col != null && col.enabled && !col.isTrigger && col.gameObject.activeInHierarchy &&
                    col.attachedRigidbody == body;
                if (!shape.Solid) continue;
                shape.Bounds = col!.bounds;
                if (HasSolids) AllBounds.Encapsulate(shape.Bounds);
                else { AllBounds = shape.Bounds; HasSolids = true; }
            }
        }

        internal Vector3 PoseVelocity(Vector3 point, float dt)
        {
            if (!hadPose || dt <= 0f) return Vector3.zero;
            var local = Quaternion.Inverse(rotation) * (point - position);
            return (point - (lastPosition + lastRotation * local)) / dt;
        }
    }

    // Only the currently equipped left/right pair can produce this event. Never keep scene-wide records.
    private sealed class HeldPair
    {
        internal readonly InteractCharacter Player;
        internal readonly ClashItem Left, Right;
        internal bool Sampled, Consumed, NativeContact;
        internal HeldPair(InteractCharacter player, ClashItem left, ClashItem right)
        { Player = player; Left = left; Right = right; }

        internal void Publish()
        {
            if (Consumed) return;
            Consumed = true;
            Play(Left.Event);
            Play(Right.Event);
        }
    }

    private static HeldPair? heldPair;
    // Keep the classification for this grip even when neither item is eligible.
    private static (InteractCharacter? Player, InteractBase? Left, InteractBase? Right) classifiedPair;

    private static void ClearHeldWeaponPair()
    {
        heldPair = null;
        classifiedPair = default;
    }

    private static bool IsClashWeapon(InteractBase item) =>
        item.IsWeapon() || ItemName(item) is "ClawBlade" or "Sword_Huge" or "Shuriken";

    private static HeldPair? EquippedClashPair(InteractCharacter player)
    {
        var hands = player.hands;
        if (hands == null || hands.Length < 2 || hands[0] == null || hands[1] == null ||
            hands[0].character != player || hands[1].character != player) { ClearHeldWeaponPair(); return null; }
        var right = HeldItem(hands[0]);
        var left = HeldItem(hands[1]);
        if (left == null || right == null || left == right) { ClearHeldWeaponPair(); return null; }
        if (classifiedPair.Player == player && classifiedPair.Left == left && classifiedPair.Right == right) return heldPair;
        bool leftShield = IsHeldClashShield(left), rightShield = IsHeldClashShield(right);
        bool valid = !left.IsShadow() && !right.IsShadow() && (leftShield || IsClashWeapon(left)) &&
            (rightShield || IsClashWeapon(right));
        heldPair = valid ? new HeldPair(player, new ClashItem(left, "LeftHand", leftShield),
            new ClashItem(right, "RightHand", rightShield)) : null;
        classifiedPair = (player, left, right);
        return heldPair;
    }

    // Called before the scenery/loose-item route. A reciprocal callback belongs to the same pair.
    private static bool HandleHeldWeaponPair(InteractBase source, InteractHand hand, InteractBase other, Collision collision)
    {
        if (LocalHandPrefix(hand) == null || HeldItem(hand) != source) return false;
        var otherHand = hand.GetAnotherHand();
        if (otherHand == null || HeldItem(otherHand) != other || other == source) return false;
        var pair = EquippedClashPair(hand.character);
        if (pair == null) return false;
        ObserveHeldPairContact(pair, source, other, collision);
        return true;
    }

    private static void ObserveHeldPairContact(HeldPair pair, InteractBase source, InteractBase other, Collision collision)
    {
        for (int i = 0; i < collision.contactCount; i++)
        {
            var hit = collision.GetContact(i);
            if (!CollidersOnPair(hit, source, other)) continue;
            pair.NativeContact = true;
            if (pair.Consumed) return;
            var normal = hit.thisCollider.attachedRigidbody == source.rb ? hit.normal : -hit.normal;
            var relative = source.rb.GetPointVelocity(hit.point) - other.rb.GetPointVelocity(hit.point);
            // Unity relativeVelocity uses the opposite sign to this body's point velocity
            // minus the other body's. For reciprocal contacts both Unity vectors reverse.
            if (StrongHeldPairImpact(relative, normal) ||
                StrongHeldPairImpact(-collision.relativeVelocity, hit.normal))
            { pair.Publish(); return; }
        }
    }

    private static bool CollidersOnPair(ContactPoint hit, InteractBase source, InteractBase other)
    {
        var a = hit.thisCollider;
        var b = hit.otherCollider;
        return a != null && b != null && !a.isTrigger && !b.isTrigger && source.rb != null && other.rb != null &&
            ((a.attachedRigidbody == source.rb && b.attachedRigidbody == other.rb) ||
             (a.attachedRigidbody == other.rb && b.attachedRigidbody == source.rb));
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractWeapon), nameof(InteractWeapon.OnCollisionStay), typeof(Collision))]
    private static void HeldPairStayed(InteractWeapon __instance, Collision __0)
    {
        var pair = heldPair;
        if (pair == null || (pair.Consumed && pair.NativeContact)) return;
        try
        {
            if (__instance == pair.Left.Item) ObserveHeldPairContact(pair, __instance, pair.Right.Item, __0);
            else if (__instance == pair.Right.Item) ObserveHeldPairContact(pair, __instance, pair.Left.Item, __0);
        }
        catch (Exception ex) { LogFailure("held weapon stay", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.FixedUpdate), new Type[0])]
    private static void HeldPairFixedStep(InteractCharacter __instance)
    {
        try
        {
            if (__instance != InteractCharacter.PlayerInstance || !LocalBody(__instance))
            {
                if (classifiedPair.Player == __instance) ClearHeldWeaponPair();
                return;
            }
            var pair = EquippedClashPair(__instance);
            if (pair == null) return;
            pair.Left.CapturePose();
            pair.Right.CapturePose();
            // A native contact for the current grip already proves these shapes touched.
            if (pair.NativeContact && pair.Consumed)
            {
                pair.Sampled = true;
                pair.NativeContact = false;
                return;
            }
            pair.Left.SampleShapes();
            pair.Right.SampleShapes();
            if (!pair.Left.HasSolids || !pair.Right.HasSolids || !pair.Left.AllBounds.Intersects(pair.Right.AllBounds))
            {
                pair.Sampled = true;
                pair.Consumed = pair.NativeContact = false;
                return;
            }
            bool overlap = false, impact = false;
            foreach (var left in pair.Left.Shapes)
            {
                if (left == null || !left.Solid) continue;
                foreach (var right in pair.Right.Shapes)
                {
                    if (right == null || !right.Solid || !(left.SupportsPenetration || right.SupportsPenetration) ||
                        !left.Bounds.Intersects(right.Bounds)) continue;
                    var a = left.Collider.transform;
                    var b = right.Collider.transform;
                    if (!Physics.ComputePenetration(left.Collider, a.position, a.rotation, right.Collider, b.position,
                        b.rotation, out var normal, out float depth) || !(depth > 0f)) continue;
                    overlap = true;
                    if (!pair.Sampled || pair.Consumed) break;
                    // Estimate the point for velocity only. Penetration itself was confirmed by the actual shapes.
                    var point = (Vector3.Max(left.Bounds.min, right.Bounds.min) + Vector3.Min(left.Bounds.max, right.Bounds.max)) * 0.5f;
                    var relative = pair.Left.Item.rb.GetPointVelocity(point) - pair.Right.Item.rb.GetPointVelocity(point);
                    float dt = Time.fixedDeltaTime;
                    var moved = pair.Left.PoseVelocity(point, dt) - pair.Right.PoseVelocity(point, dt);
                    if (StrongHeldPairImpact(relative, normal) || StrongHeldPairImpact(moved, normal)) { impact = true; break; }
                }
                if (impact || (overlap && (!pair.Sampled || pair.Consumed))) break;
            }
            if (!overlap && !pair.NativeContact) pair.Consumed = false;
            // Already-overlapping equipment has no approach sample on its first step.
            // Leave it unconsumed so a subsequent deliberate inward strike can still count.
            pair.Sampled = true;
            pair.NativeContact = false;
            if (impact) pair.Publish();
        }
        catch (Exception ex) { LogFailure("held weapon geometry", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(AttachObj), nameof(AttachObj.UnGrab), typeof(InteractHand))]
    private static void HeldPairGripReleased(AttachObj __instance, InteractHand __0)
    {
        try
        {
            if (__instance.attachedHand == __0 || __0.character != classifiedPair.Player) return;
            if (__instance.interact == classifiedPair.Left || __instance.interact == classifiedPair.Right) ClearHeldWeaponPair();
        }
        catch (Exception ex) { LogFailure("held weapon release", ex); }
    }
}
