using System;
using System.Collections.Generic;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    // InteractHand.HAND_SPEED_FAST in the shipped game metadata. Its highest hand speed is 6 m/s.
    private const float OrdinaryHitSpeed = 2.6f;
    private enum ImpactKind { Contact, Surface, Stab, Break }

    // A compound blade/target can send many Enter, Stay and HP callbacks during one continuous contact.
    private sealed class ContactShapes
    {
        internal readonly Collider Source, Target;
        private readonly bool canQuery;
        internal Vector3 SourcePoint, TargetPoint;
        internal ContactShapes(Collider source, Collider target)
        {
            Source = source; Target = target;
            canQuery = ConvexShape(source) || ConvexShape(target);
        }

        private static bool ConvexShape(Collider col) => col.TryCast<BoxCollider>() != null ||
            col.TryCast<SphereCollider>() != null || col.TryCast<CapsuleCollider>() != null ||
            col.TryCast<MeshCollider>()?.convex == true;
        internal void Locate(Vector3 point)
        {
            SourcePoint = Source.transform.InverseTransformPoint(point);
            TargetPoint = Target.transform.InverseTransformPoint(point);
        }

        internal bool BoundsAreApart()
        {
            if (Source == null || Target == null || !Source.enabled || !Target.enabled ||
                !Source.gameObject.activeInHierarchy || !Target.gameObject.activeInHierarchy) return true;
            var bounds = Source.bounds;
            bounds.Expand(2f * Math.Max(0.003f, Source.contactOffset + Target.contactOffset));
            return !bounds.Intersects(Target.bounds);
        }

        internal bool StillTouching()
        {
            if (Source == null || Target == null || !Source.enabled || !Target.enabled ||
                !Source.gameObject.activeInHierarchy || !Target.gameObject.activeInHierarchy) return false;
            var a = Source.transform;
            var b = Target.transform;
            float contactGap = Math.Max(0.003f, Source.contactOffset + Target.contactOffset);
            if (BoundsAreApart()) return false;
            if ((a.TransformPoint(SourcePoint) - b.TransformPoint(TargetPoint)).sqrMagnitude <= contactGap * contactGap) return true;
            if (!canQuery || !Source.bounds.Intersects(Target.bounds)) return false;
            return Physics.ComputePenetration(Source, a.position, a.rotation, Target, b.position, b.rotation, out _, out float depth) && depth > 0f;
        }
    }

    private sealed class StrikeContact
    {
        internal readonly PhysicsUnit Source;
        internal readonly InteractHand Hand;
        internal readonly int Target;
        internal readonly List<ContactShapes> Shapes = new();
        internal double Seen, Started;
        internal bool Published, Closed, Withdrawn;
        internal StabObject? Stabber;
        internal List<StabObject.StabInfo>? Pins;
        internal string? Name;
        internal ImpactKind Kind;
        internal int StaticParent;
        internal Vector3 Point, Normal;
        internal StrikeContact(PhysicsUnit source, InteractHand hand, int target, double now)
        {
            Source = source; Hand = hand; Target = target; Seen = Started = now;
        }

        internal void Touch(Collider? self, Collider? other, Vector3 point, double now)
        {
            Seen = now;
            if (self == null || other == null) return;
            foreach (var contact in Shapes)
                if (contact.Source == self && contact.Target == other) { contact.Locate(point); return; }
            var shapes = new ContactShapes(self, other);
            shapes.Locate(point);
            Shapes.Add(shapes);
        }

        internal bool HasTarget(Collider target)
        {
            foreach (var contact in Shapes)
            {
                var other = contact.Target;
                if (other == target) return true;
                if (other == null || target.attachedRigidbody == null || other.attachedRigidbody != target.attachedRigidbody) continue;
                var unit = StrikeTargetUnit(target);
                var otherUnit = StrikeTargetUnit(other);
                if (!IsRoomGeometry(target.attachedRigidbody, unit ?? otherUnit) &&
                    (unit == null || otherUnit == null || unit == otherUnit)) return true;
            }
            return false;
        }
    }

    private static readonly List<StrikeContact> strikeContacts = new();
    private static void ResetSurfaceContacts() => strikeContacts.Clear();

    private static PhysicsUnit? StrikeTargetUnit(Collider collider) =>
        PhysicsUnit.GetPhysicsUnit(collider, false) ?? collider.GetComponentInParent<PhysicsUnit>();

    private static int SurfaceTargetId(Collider target)
    {
        var unit = StrikeTargetUnit(target);
        var body = target.attachedRigidbody;
        // The stock levels put many distinct walls and floors on one kinematic room body.
        if (IsRoomGeometry(body, unit)) return target.transform.GetInstanceID();
        if (unit != null) return unit.GetInstanceID();
        return body != null ? body.GetInstanceID() : target.transform.GetInstanceID();
    }

    private static bool IsRoomGeometry(Rigidbody? body, PhysicsUnit? unit) => body != null && body.isKinematic &&
        (unit != null ? unit.unitType is Tagger.Tag.Env or Tagger.Tag.EnvGround :
            body.gameObject.layer == LayerDefine.EnvLayer.value || body.gameObject.layer == LayerDefine.EnvOnlyLayer.value);

    private static StrikeContact? FindStrike(PhysicsUnit source, InteractHand hand, int target, Collider? shape)
    {
        foreach (var hit in strikeContacts)
            if (!hit.Closed && hit.Source == source && hit.Hand == hand &&
                (hit.Target == target || (shape != null && hit.HasTarget(shape)))) return hit;
        return null;
    }

    private static StrikeContact NewStrike(PhysicsUnit source, InteractHand hand, int target, double now)
    {
        var hit = new StrikeContact(source, hand, target, now);
        strikeContacts.Add(hit);
        return hit;
    }

    private static bool ConfirmMeleeContact(PhysicsUnit source, InteractHand hand, FullCharacterControl victim,
        Collider? self, Collider? other, Vector3 point)
    {
        double now = Time.fixedTimeAsDouble;
        int id = victim.GetInstanceID();
        var hit = FindStrike(source, hand, id, other) ?? NewStrike(source, hand, id, now);
        hit.Touch(self, other, point, now);
        if (hit.Published) return false;
        hit.Published = true;
        hit.Name = null;
        return true;
    }

    private static StrikeContact SetSpecificImpact(PhysicsUnit source, InteractHand hand, int targetId, Collider? self,
        Collider other, Vector3 point, ImpactKind kind, string name)
    {
        double now = Time.fixedTimeAsDouble;
        var hit = FindStrike(source, hand, targetId, other) ?? NewStrike(source, hand, targetId, now);
        hit.Touch(self, other, point, now);
        if (!hit.Published && kind > hit.Kind) { hit.Kind = kind; hit.Name = name; }
        return hit;
    }

    private static bool HasStabJoint(StrikeContact hit)
    {
        if (hit.Stabber == null || hit.Pins == null) return false;
        var pins = hit.Stabber.stabInfoMap;
        if (pins == null) return false;
        foreach (var pin in hit.Pins) if (pins.ContainsValue(pin)) return true;
        return false;
    }

    private static void DeliverStrike(StrikeContact hit)
    {
        var name = hit.Name;
        if (name == null) return;
        hit.Name = null;
        hit.Published = true;
        if (LocalHandPrefix(hit.Hand) is string side) Play(side + name);
    }

    private static void SuppressNewFragment(PhysicsUnit source, InteractHand hand, Collider self, Rigidbody body, Vector3 point)
    {
        double now = Time.fixedTimeAsDouble;
        foreach (var shape in body.GetComponentsInChildren<Collider>())
        {
            if (shape == null || shape.isTrigger || shape.attachedRigidbody != body) continue;
            int id = SurfaceTargetId(shape);
            var hit = FindStrike(source, hand, id, shape) ?? NewStrike(source, hand, id, now);
            hit.Touch(self, shape, shape.bounds.ClosestPoint(point), now);
            if (hit.Kind >= ImpactKind.Stab) continue;
            hit.Published = true;
            hit.Name = null;
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractWeapon), nameof(InteractWeapon.OnCollisionStay), typeof(Collision))]
    private static void WeaponStrikeStayed(InteractWeapon __instance, Collision __0) => HeldWeaponContact(__instance, __0, true);

    [HarmonyPostfix, HarmonyPatch(typeof(PhysicsHand), nameof(PhysicsHand.OnCollisionStay), typeof(Collision))]
    private static void FistStrikeStayed(PhysicsHand __instance, Collision __0) => FistContact(__instance, __0, true);

    private static bool RefreshStrike(PhysicsUnit source, Collision collision)
    {
        if (strikeContacts.Count == 0) return false;
        bool claimed = false;
        try
        {
            foreach (var hit in strikeContacts)
            {
                if (hit.Closed || hit.Source.Pointer != source.Pointer || collision == null || collision.contactCount == 0) continue;
                var target = collision.collider;
                if (target == null) return false;
                if (!hit.HasTarget(target) && SurfaceTargetId(target) != hit.Target &&
                    CharacterMgr.Instance?.GetFullCharacterByChild(target.transform)?.GetInstanceID() != hit.Target) continue;
                for (int i = 0; i < collision.contactCount; i++)
                {
                    var point = collision.GetContact(i);
                    if (point.thisCollider?.attachedRigidbody == source.rb && point.otherCollider == target)
                    {
                        hit.Touch(point.thisCollider, target, point.point, Time.fixedTimeAsDouble);
                        claimed |= hit.Published || hit.Name != null;
                    }
                }
            }
        }
        catch (Exception ex) { LogFailure("continued strike contact", ex); }
        return claimed;
    }

    // FixedUpdate runs before the next simulation. The previous complete physics step must
    // have no Enter/Stay for this pair, and all observed shapes must actually have separated.
    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.FixedUpdate))]
    private static void RearmSeparatedStrikes(InteractCharacter __instance)
    {
        if (strikeContacts.Count == 0) return;
        try
        {
            if (__instance != InteractCharacter.PlayerInstance) return;
            double now = Time.fixedTimeAsDouble;
            foreach (var hit in strikeContacts)
            {
                if (hit.Closed) continue;
                if (hit.Source == null || LocalHandPrefix(hit.Hand) == null) { hit.Closed = true; continue; }
                if (HasStabJoint(hit)) continue;
                if (now >= hit.Seen && now - hit.Seen <= 1.5 * Time.fixedDeltaTime)
                {
                    bool clear = hit.Shapes.Count != 0;
                    foreach (var shapes in hit.Shapes) if (!shapes.BoundsAreApart()) { clear = false; break; }
                    if (!clear) continue;
                }
                bool touching = false;
                foreach (var shapes in hit.Shapes) if (shapes.StillTouching()) { touching = true; break; }
                if (!touching) hit.Closed = true;
            }
        }
        catch (Exception ex) { LogFailure("strike separation", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(AttachObj), nameof(AttachObj.UnGrab), typeof(InteractHand))]
    private static void ReleasedStrikeGrip(AttachObj __instance, InteractHand __0)
    {
        if (strikeContacts.Count == 0) return;
        try
        {
            if (__instance.attachedHand == __0 || (__0.attachTo != null && HeldItem(__0) == __instance.interact)) return;
            foreach (var hit in strikeContacts) if (hit.Hand == __0 && hit.Source == __instance.interact) hit.Closed = true;
        }
        catch (Exception ex) { LogFailure("released strike grip", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.LateUpdate))]
    private static void FlushSurfaceContacts(InteractCharacter __instance)
    {
        if (strikeContacts.Count == 0) return;
        try
        {
            if (__instance != InteractCharacter.PlayerInstance) return;
            double now = Time.fixedTimeAsDouble;
            for (int i = 0; i < strikeContacts.Count;)
            {
                var hit = strikeContacts[i];
                if (hit.Name != null && (now > hit.Started || hit.Closed)) DeliverStrike(hit);
                if (hit.Closed) strikeContacts.RemoveAt(i);
                else i++;
            }
        }
        catch (Exception ex) { LogFailure("surface impact delivery", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractWeapon), nameof(InteractWeapon.OnCollisionEnter), typeof(Collision))]
    private static void WeaponSurfaceEntered(InteractWeapon __instance, Collision __0) => HeldWeaponContact(__instance, __0, false);

    private static void HeldWeaponContact(InteractWeapon __instance, Collision collision, bool stayed)
    {
        try
        {
            if (__instance.IsShadow()) return;
            var hand = __instance.GetPrimaryHand();
            if (LocalHandPrefix(hand) != null && HeldItem(hand!) == __instance)
                ObserveSurfaceContact(__instance, hand!, __instance, collision, stayed);
        }
        catch (Exception ex) { LogFailure("held weapon contact", ex); }
    }

    // Some physical weapons use InteractBase and only expose Unity contacts on CollisionEffect.
    [HarmonyPostfix, HarmonyPatch(typeof(CollisionEffect), nameof(CollisionEffect.OnCollisionEnter), typeof(Collision))]
    private static void BaseWeaponSurfaceEntered(Collision __0)
    {
        try
        {
            var hands = InteractCharacter.PlayerInstance?.hands;
            if (hands == null) return;
            for (int i = 0; i < hands.Length; i++)
            {
                var hand = hands[i];
                var item = hand == null ? null : HeldItem(hand);
                if (item == null || item.TryCast<InteractWeapon>() != null || item.GetPrimaryHand() != hand ||
                    LocalHandPrefix(hand) == null || item.rb == null || __0.contactCount == 0) continue;
                if (__0.GetContact(0).thisCollider?.attachedRigidbody != item.rb) continue;
                if (!item.IsWeapon() && ItemName(item) is not ("ClawBlade" or "Sword_Huge" or "Shuriken") &&
                    !IsHeldClashShield(item)) continue;
                ObserveSurfaceContact(item, hand!, item, __0);
                return;
            }
        }
        catch (Exception ex) { LogFailure("held item contact", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(PhysicsHand), nameof(PhysicsHand.OnCollisionEnter), typeof(Collision))]
    private static void FistSurfaceEntered(PhysicsHand __instance, Collision __0) => FistContact(__instance, __0, false);

    private static void FistContact(PhysicsHand __instance, Collision collision, bool stayed)
    {
        try
        {
            var hand = __instance.logicHand;
            if (LocalHandPrefix(hand) == null || hand!.physicsHand != __instance || hand.attachTo != null ||
                hand.fingerGrabBuilt || !__instance.IsFistState()) return;
            ObserveSurfaceContact(__instance, hand, null, collision, stayed);
        }
        catch (Exception ex) { LogFailure("closed fist contact", ex); }
    }

    private static void ObserveSurfaceContact(PhysicsUnit source, InteractHand hand, InteractBase? weapon, Collision collision, bool stayed = false)
    {
        if (collision == null || collision.contactCount == 0 || source.rb == null) return;
        var target = collision.collider;
        if (target == null || target.isTrigger) return;
        var targetBody = target.attachedRigidbody;
        if (targetBody == source.rb) return;
        var first = collision.GetContact(0);
        if (first.thisCollider == null || first.thisCollider.attachedRigidbody != source.rb ||
            first.otherCollider != target) return;
        if (RefreshStrike(source, collision)) return;
        ContactPoint strike = default;
        bool confirmed = false;
        // Most Stay calls are resting contacts. Screen them before ownership and layer lookups.
        if (stayed)
        {
            confirmed = FindStrongSurfaceContact(source, hand, target, collision, out strike);
            if (!confirmed) return;
        }
        var unit = StrikeTargetUnit(target);
        var other = unit?.TryCast<InteractBase>();
        if (unit == source) return;
        if (other != null && weapon != null && !stayed && HandleHeldWeaponPair(weapon, hand, other, collision)) return;
        if (other != null && (other.IsGrabbed() || other.IsAttachedByFC() || other.mountedSlot != null)) return;
        if (unit != null && unit.unitType is not (Tagger.Tag.Env or Tagger.Tag.EnvGround or Tagger.Tag.SceneObject
            or Tagger.Tag.InteractObj or Tagger.Tag.InteractWeapon)) return;

        bool fixedSurface = targetBody == null || targetBody.isKinematic;
        if (unit == null)
        {
            int layer = target.gameObject.layer;
            bool sceneLayer = layer == LayerDefine.EnvLayer.value || layer == LayerDefine.EnvOnlyLayer.value;
            // Sandbox_Tomb's FloorLedge colliders use RagdollOnly on the level's kinematic MainStatic body.
            bool sceneLedge = layer == LayerDefine.RagdollOnlyLayer.value && targetBody != null && targetBody.isKinematic &&
                targetBody.gameObject.layer == LayerDefine.EnvLayer.value;
            if (!sceneLayer && !sceneLedge && layer != LayerDefine.DefaultLayer.value &&
                !(targetBody != null && layer == LayerDefine.InteractLayer.value)) return;
        }
        if (CharacterMgr.Instance?.GetFullCharacterByChild(target.transform) != null) return;
        if (confirmed || FindStrongSurfaceContact(source, hand, target, collision, out strike))
            QueueSurfaceStrike(source, hand, target, fixedSurface, weapon == null, strike);
    }

    private static bool FindStrongSurfaceContact(PhysicsUnit source, InteractHand hand, Collider target, Collision collision,
        out ContactPoint strike)
    {
        var targetBody = target.attachedRigidbody;
        for (int i = 0; i < collision.contactCount; i++)
        {
            var point = collision.GetContact(i);
            if (point.thisCollider?.attachedRigidbody != source.rb || point.otherCollider != target) continue;
            if (!StruckSurface(source, hand, targetBody, collision.relativeVelocity, point)) continue;
            strike = point;
            return true;
        }
        strike = default;
        return false;
    }

    private static bool StruckSurface(PhysicsUnit source, InteractHand hand, Rigidbody? target, Vector3 relative, ContactPoint point) =>
        StrongContact(source, hand, target, relative, point.normal, point.point, target == null || target.isKinematic);

    private static bool StrongOrdinaryImpact(float closing, float sourceToward, float bodyToward) =>
        float.IsFinite(closing) && float.IsFinite(sourceToward) && float.IsFinite(bodyToward) &&
        closing >= OrdinaryHitSpeed && sourceToward - Math.Max(0f, bodyToward) >= OrdinaryHitSpeed;

    // The normal faces the attacker. A moving target needs independent swing evidence.
    // On a fixed surface the collision retains the attacker's pre-solver impact speed.
    private static bool StrongContact(PhysicsUnit source, InteractHand hand, Rigidbody? target, Vector3 relative,
        Vector3 normal, Vector3 point, bool allowStaticEstimate)
    {
        if (source.rb == null || normal.sqrMagnitude < 0.99f || normal.sqrMagnitude > 1.01f) return false;
        // Unity reports other velocity minus this velocity. A positive projection is closing.
        float impact = Vector3.Dot(relative, normal);
        if (!float.IsFinite(impact)) return false;
        float targetToward = target == null ? 0f : Vector3.Dot(target.GetPointVelocity(point), normal);
        float sourceToward = -Vector3.Dot(source.rb.GetPointVelocity(point), normal);
        float closing = Math.Max(impact, sourceToward + targetToward);
        if (!float.IsFinite(closing) || closing < OrdinaryHitSpeed) return false;

        var player = hand.character;
        var capsule = player?.capsuleRB;
        float bodyToward = capsule == null ? 0f : -Vector3.Dot(capsule.GetPointVelocity(point), normal);
        if (player != null && LatestVelocity(player.velEstor, out var priorBody))
            bodyToward = Math.Max(bodyToward, -Vector3.Dot(priorBody, normal));

        // On the broom both the item and the capsule are driven by propulsion. The tracked
        // hand must also be moving into the contact before its wall hits qualify as swings.
        var item = source.TryCast<InteractBase>();
        if (item != null && ItemName(item) == "FlyingBroom")
            return StrongHandContact(hand, normal, point, closing, bodyToward);

        if (allowStaticEstimate && StrongOrdinaryImpact(impact, impact - Math.Max(0f, targetToward), bodyToward)) return true;
        if (StrongOrdinaryImpact(closing, sourceToward, bodyToward)) return true;

        try
        {
            var weapon = source.TryCast<InteractWeapon>();
            if (weapon != null && StrongOrdinaryImpact(closing, -Vector3.Dot(weapon.GetLastVelocity(), normal), bodyToward)) return true;
        }
        catch (Exception ex) { LogFailure("surface weapon velocity history", ex); }
        return StrongHandContact(hand, normal, point, closing, bodyToward);
    }

    private static bool StrongHandContact(InteractHand hand, Vector3 normal, Vector3 point, float closing, float bodyToward)
    {
        var physical = hand.physicsHand?.rb;
        if (physical != null && StrongOrdinaryImpact(closing, -Vector3.Dot(physical.GetPointVelocity(point), normal), bodyToward)) return true;
        try { return LatestVelocity(hand.velocityEstimator, out var v) && StrongOrdinaryImpact(closing, -Vector3.Dot(v, normal), bodyToward); }
        catch (Exception ex) { LogFailure("surface hand velocity history", ex); return false; }
    }

    private static bool LatestVelocity(VelocityCalculator? estimator, out Vector3 velocity)
    {
        velocity = default;
        var samples = estimator?.velocitySamples;
        if (samples == null || estimator!.sampleCount <= 0) return false;
        int index = estimator.velocitySampleHead;
        if ((uint)index >= (uint)samples.Length) return false;
        velocity = samples[index];
        return true;
    }

    private static void QueueSurfaceStrike(PhysicsUnit source, InteractHand hand, Collider target, bool fixedSurface, bool fist, ContactPoint point)
    {
        double now = Time.fixedTimeAsDouble;
        int targetId = SurfaceTargetId(target);
        var body = target.attachedRigidbody;
        var parent = body == null || (body.isKinematic && IsRoomGeometry(body, StrikeTargetUnit(target))) ?
            target.transform.parent : null;
        int staticParent = parent != null ? parent.GetInstanceID() : 0;
        var hit = FindStrike(source, hand, targetId, target);
        if (hit == null && staticParent != 0)
        {
            foreach (var prior in strikeContacts)
            {
                if (!prior.Closed && prior.Source == source && prior.Hand == hand && prior.StaticParent == staticParent &&
                    Vector3.Dot(prior.Normal, point.normal) > 0.97f && (prior.Point - point.point).sqrMagnitude < 0.0225f)
                { hit = prior; break; }
            }
        }
        hit ??= NewStrike(source, hand, targetId, now);
        hit.Touch(point.thisCollider, target, point.point, now);
        if (hit.Published || hit.Kind >= ImpactKind.Surface) return;
        hit.StaticParent = staticParent;
        hit.Point = point.point;
        hit.Normal = point.normal;
        hit.Kind = ImpactKind.Surface;
        hit.Name = fist ? (fixedSurface ? "PunchSurfaceHit" : "PunchPropHit") : (fixedSurface ? "WeaponSurfaceHit" : "WeaponPropHit");
    }
}
