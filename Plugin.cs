using System;
using System.Collections.Concurrent;
using System.Globalization;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using CrossLink;
using CrossLink.Network;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

[BepInPlugin(Guid, "Battle Talent TrueGear", Version)]
public sealed partial class Plugin : BasePlugin
{
    private const string Guid = "BattleTalent_TrueGear";
    private const string Version = "1.4.22";
    internal const double SustainedSkillInterval = 0.080d;
    private Harmony? patches;
    private static ManualLogSource? logger;
    private static Feedback? feedback;
    private static readonly ConcurrentDictionary<string, byte> reportedErrors = new();

    public override void Load()
    {
        logger = Log;
        patches = new Harmony(Guid);
        try
        {
            patches.PatchAll(typeof(Plugin));
            feedback = new Feedback(Log);
            feedback.Start();
            Log.LogInfo($"Battle Talent TrueGear {Version} loaded. [Event] confirmed action, [Skill] standalone action detail.");
        }
        catch
        {
            patches.UnpatchSelf();
            feedback = null;
            throw;
        }
    }

    public override bool Unload()
    {
        feedback?.Stop();
        feedback = null;
        patches?.UnpatchSelf();
        ForgetScriptActions();
        ClearNativeSkillPulses();
        ClearControllerChargePulses();
        ClearNativeActionHaptics();
        Array.Clear(recentSkillFeedback, 0, recentSkillFeedback.Length);
        Array.Clear(emptyTriggerItems, 0, emptyTriggerItems.Length);
        ClearConfirmedGrips();
        ResetBodySlotTracking();
        ResetHeartbeat();
        ResetSurfaceContacts();
        ClearNpcFlights();
        ClearHeldWeaponPair();
        ringOffers.Clear();
        localPours.Clear();
        ResetZipLineTravel();
        reportedErrors.Clear();
        logger = null;
        return true;
    }

    private static void Play(string name) => PublishEvent(name, null);

    // Called only while the owning action is effective. A long frame restarts the beat without a burst.
    private static bool SustainedPulseDue(ref double deadline, double now)
    {
        if (!double.IsFinite(now) || now < deadline) return false;
        double late = now - deadline;
        deadline = (deadline == 0 || late >= SustainedSkillInterval / 2 ? now : deadline) + SustainedSkillInterval;
        return true;
    }

    private static void PublishEvent(string name, string? item) =>
        WriteEvent(name, item == null ? "" : " item=" + item);

    private static void PublishBodyEvent(string name, string? source, float? damageAngle)
    {
        string detail = source != null && source != name ? " source=" + source : "";
        if (damageAngle.HasValue)
            detail += " angle=" + damageAngle.Value.ToString("R", CultureInfo.InvariantCulture);
        else if (name == "PlayerDamage" || source == "PlayerDamage")
            detail += " angle=unknown";
        WriteEvent(name, detail, damageAngle);
    }

    private enum SlotAction { Store, Grab, Take, Eject }

    // Scene and locally spawned items can leave prefabName empty throughout a play session.
    private static string ItemName(InteractBase? item)
    {
        try
        {
            if (item == null) return string.Empty;
            var prefab = item.prefabName;
            if (!string.IsNullOrWhiteSpace(prefab)) return prefab;
            var name = item.name?.Trim() ?? string.Empty;
            return name.EndsWith("(Clone)", StringComparison.Ordinal) ? name[..^7].TrimEnd() : name;
        }
        catch (Exception ex) { LogFailure("item name", ex); return string.Empty; }
    }

    private static string? GloveSlotEvent(string route, SlotAction action) => route switch
    {
        "LeftGloveSlot" => action == SlotAction.Store ? "LeftGloveSlotInput" : "LeftGloveSlotOutput",
        "RightGloveSlot" => action == SlotAction.Store ? "RightGloveSlotInput" : "RightGloveSlotOutput",
        _ => null
    };

    private static void ReportSlotTransition(string hand, SlotAction action, InteractBase? item, string slot, string route)
    {
        if (action == SlotAction.Grab && (item == null || HeldItemOnSide(hand) != item)) return;
        ReportSlotTransition(hand, action, ItemName(item), slot, route);
    }

    private static void ReportSlotTransition(string hand, SlotAction action, string? itemName, string slot, string route)
    {
        if (hand != "LeftHand" && hand != "RightHand")
            return;
        string verb = action switch
        {
            SlotAction.Store => "store",
            SlotAction.Eject => "eject",
            _ => "take"
        };
        string detail = $" action={verb} hand={hand} item={SlotLogField(itemName)} slot={SlotLogField(slot)}";
        WriteEvent(GloveSlotEvent(route, action) ?? route, detail);
        if (action == SlotAction.Grab) PublishSlotGrab(hand, detail);
    }

    private static string SlotLogField(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "unknown" : value.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static void WriteEvent(string name, string detail, float? damageAngle = null, bool sustained = false)
    {
        try { logger?.LogInfo($"[Event] {name}{detail}"); }
        catch (Exception) { /* A failing log listener must not block the SDK request. */ }
        try
        {
            if (sustained) feedback?.SendSustained(name);
            else feedback?.Send(name, damageAngle);
        }
        catch (Exception ex) { LogFailure("SDK " + name, ex); }
    }

    // A worn spell and a held item can both be active on one hand. Keep independent receipts without retaining Unity objects.
    private static readonly (IntPtr Item, long At)[,] recentSkillFeedback = new (IntPtr, long)[2, 4];

    private static bool HasRecentSpecificHaptic(string side, InteractBase item)
    {
        int hand = SlotSideIndex(side);
        long now = Environment.TickCount64;
        for (int i = 0; i < recentSkillFeedback.GetLength(1); i++)
        {
            var sent = recentSkillFeedback[hand, i];
            if (sent.Item == item.Pointer && now - sent.At < 100) return true;
        }
        return false;
    }

    private static void RememberSkillFeedback(string side, InteractBase item)
    {
        if (item == null) return;
        int hand = SlotSideIndex(side), oldest = 0;
        for (int i = 0; i < recentSkillFeedback.GetLength(1); i++)
        {
            var sent = recentSkillFeedback[hand, i];
            if (sent.Item == item.Pointer) { oldest = i; break; }
            if (sent.At < recentSkillFeedback[hand, oldest].At) oldest = i;
        }
        recentSkillFeedback[hand, oldest] = (item.Pointer, Environment.TickCount64);
    }

    // Keep the operating hand for ownership and charge suppression even when the SDK event is shared.
    private static string SkillEventName(string side, string suffix) => suffix == "BowDraw" ? suffix : side + suffix;

    private static void SkillEvent(string side, string suffix, InteractBase item)
    {
        RememberSkillFeedback(side, item);
        PublishEvent(SkillEventName(side, suffix), SlotLogField(ItemName(item)));
    }

    private static void SustainedSkillEvent(string side, string suffix, InteractBase item)
    {
        RememberSkillFeedback(side, item);
        WriteEvent(SkillEventName(side, suffix), " item=" + SlotLogField(ItemName(item)), sustained: true);
    }

    private static void SendControllerChargePulse(string side, string suffix, InteractBase item) =>
        WriteEvent(side + suffix, " item=" + SlotLogField(ItemName(item)), sustained: true);

    private static void SkillStage(string side, string suffix, InteractBase item)
    {
        try { logger?.LogInfo($"[Skill] {side}{suffix} item={SlotLogField(ItemName(item))}"); }
        catch (Exception) { /* A diagnostic listener must not interrupt the confirmed event that follows. */ }
    }

    private static void LogFailure(string scope, Exception ex)
    {
        if (reportedErrors.TryAdd(scope, 0))
            logger?.LogWarning($"TrueGear {scope}: {ex.GetType().Name}: {ex.Message}");
    }

    private static string? LocalHandPrefix(InteractHand? hand)
    {
        if (hand == null || CrossLink.Network.VRNetworkManager.ServerOnly)
            return null;

        var player = InteractCharacter.PlayerInstance;
        if (player == null || !player.IsInitFin || hand.character != player)
            return null;

        // GetHandIndex searches character.hands. The game's IsRightHand compares the index to 0.
        var hands = player.hands;
        if (hands == null || hands.Length < 2)
            return null;
        if (hands[0] == hand)
            return "RightHand";
        return hands[1] == hand ? "LeftHand" : null;
    }

    private static InteractBase? HeldItem(InteractHand hand)
    {
        var attach = hand.attachTo;
        return attach != null && attach.attachedHand == hand ? attach.interact : null;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(AttachObj), nameof(AttachObj.Grab), typeof(InteractHand))]
    private static void AttachGrabPrefix(AttachObj __instance, InteractHand __0, out string? __state)
    {
        __state = null;
        try
        {
            var side = LocalHandPrefix(__0);
            if (side == null || __instance.interact == null || __instance.attachedHand == __0)
                return;
            ForgetOldGripStore(side);
            if (IsScabbardProxyTransfer(__instance.interact)) return;
            __state = side;
        }
        catch (Exception ex) { LogFailure("grab capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(AttachObj), nameof(AttachObj.Grab), typeof(InteractHand))]
    private static void AttachGrabPostfix(AttachObj __instance, InteractHand __0, string? __state)
    {
        if (__state == null)
            return;
        try
        {
            if (!InsideGrabAttempt(__0, __instance) && __instance.attachedHand == __0 && __0.attachTo == __instance)
                CompleteAttachedGrab(__instance, __0, __state);
        }
        catch (Exception ex) { LogFailure("grab result", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.TriggerParryEvent), typeof(FullCharacterControl), typeof(InteractHand))]
    private static void ParryPostfix(InteractCharacter __instance, InteractHand __1)
        => PlayDefense(__instance, __1, "Parry");

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.TriggerDeflectEvent), typeof(FullCharacterControl), typeof(InteractHand))]
    private static void DeflectPostfix(InteractCharacter __instance, InteractHand __1)
        => PlayDefense(__instance, __1, "Deflect");

    private static void PlayDefense(InteractCharacter player, InteractHand hand, string action)
    {
        try
        {
            var side = LocalHandPrefix(hand);
            if (side != null && hand.character == player)
                Play(side + action);
        }
        catch (Exception ex) { LogFailure(action, ex); }
    }

    // Reset() advances the game's static HitID before populating its reusable collision payload.
    // Keep the generation captured by each active call, including while another hit re-enters.
    private sealed class MeleeGeneration
    {
        internal readonly int HitId;
        internal readonly System.Collections.Generic.HashSet<(int Target, int Weapon, string Side)> Sent = new();
        internal MeleeGeneration(int hitId) => HitId = hitId;
    }

    private sealed class MeleeCall
    {
        internal readonly MeleeCall? Parent;
        internal readonly CharacterStat Hp;
        internal readonly IntPtr HpPointer;
        internal readonly float Before;
        internal float NestedLoss;
        internal bool Uncertain;
        internal bool IsPunch;
        internal PhysicsUnit? Source;
        internal InteractHand? Hand;
        internal FullCharacterControl? Victim;
        internal Collider? SourceShape, TargetShape;
        internal Vector3 Point;
        internal MeleeGeneration? Generation;
        internal (int Target, int Weapon, string Side) Key;

        internal MeleeCall(MeleeCall? parent, CharacterStat hp)
        {
            Parent = parent;
            Hp = hp;
            HpPointer = hp.Pointer;
            Before = hp.BaseValue;
        }
    }

    [ThreadStatic] private static MeleeGeneration? meleeGeneration;
    [ThreadStatic] private static MeleeCall? activeMelee;

    [HarmonyPrefix, HarmonyPatch(typeof(FullBodyMuscleState), "ApplyDamage", typeof(float), typeof(Vector3), typeof(Vector3), typeof(DamageHitData))]
    private static void MeleePrefix(FullBodyMuscleState __instance, float __0, Vector3 __1, DamageHitData __3, out MeleeCall? __state)
    {
        __state = null;
        try
        {
            var data = __3?.basicData;
            var weapon = data?.otherIB;
            string? side = null;
            InteractHand? hand = null;
            if (__0 > 0f && weapon != null && data!.hitPu == weapon && data.otherCol != null &&
                data.otherFO == null && data.otherFC == null)
            {
                // An explicit collision hand wins. A held weapon normally supplies its primary hand.
                hand = data.otherHand;
                if (hand == null)
                    hand = weapon.GetPrimaryHand();
                side = LocalHandPrefix(hand);
                if (side != null && HeldItem(hand!) != weapon)
                    side = null;
            }
            var fist = __0 > 0f && side == null ? LocalPunchHand(data) : null;
            if (fist != null) side = LocalHandPrefix(fist);
            if (side != null && data != null)
            {
                var source = fist != null ? (PhysicsUnit?)fist.physicsHand : weapon;
                var strikingHand = fist ?? hand;
                // OnMuscleCollisionEvent and RecordHit negate the victim's ContactPoint.normal
                // before CalcDamage copies it. The relative velocity retains the victim-side sign.
                if (source == null || strikingHand == null || !StrongContact(source, strikingHand,
                    data.thisCol?.attachedRigidbody, -data.relaVel, data.normal, __1, false)) side = null;
            }
            if (side == null && activeMelee == null)
                return;

            var fc = __instance.fc;
            if (fc != null && fc.isLocalPlayer) return;
            var hp = fc == null || fc.attr == null ? null : fc.attr.hp;
            if (hp == null)
                return;
            var call = new MeleeCall(activeMelee, hp);
            if (side != null && call.Before > 0f)
            {
                int hitId = DamageBasicData.HitID;
                if (meleeGeneration == null || meleeGeneration.HitId != hitId)
                    meleeGeneration = new MeleeGeneration(hitId);
                call.Generation = meleeGeneration;
                call.IsPunch = fist != null;
                call.Source = fist != null ? fist.physicsHand : weapon;
                call.Hand = fist ?? hand;
                call.Victim = fc;
                call.SourceShape = data?.otherCol;
                call.TargetShape = data?.thisCol;
                call.Point = __1;
                call.Key = (fc!.GetInstanceID(), fist != null ? fist.GetInstanceID() : weapon!.GetInstanceID(), side);
            }
            activeMelee = __state = call;
        }
        catch (Exception ex) { LogFailure("melee capture", ex); }
    }

    private static MeleeCall? ParentOnSameTarget(MeleeCall call)
    {
        for (var parent = call.Parent; parent != null; parent = parent.Parent)
            if (parent.HpPointer == call.HpPointer)
                return parent;
        return null;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(FullBodyMuscleState), "ApplyDamage", typeof(float), typeof(Vector3), typeof(Vector3), typeof(DamageHitData))]
    private static void MeleePostfix(MeleeCall? __state)
    {
        if (__state == null)
            return;
        activeMelee = __state.Parent;
        var parent = ParentOnSameTarget(__state);
        try
        {
            float totalLoss = __state.Before - __state.Hp.BaseValue;
            if (parent != null)
                parent.NestedLoss += totalLoss;
            if (__state.Generation != null && !__state.Uncertain && totalLoss > __state.NestedLoss &&
                __state.Source != null && __state.Hand != null && __state.Victim != null &&
                ConfirmMeleeContact(__state.Source, __state.Hand, __state.Victim, __state.SourceShape, __state.TargetShape, __state.Point) &&
                __state.Generation.Sent.Add(__state.Key))
                Play(__state.Key.Side + (__state.IsPunch ? "PunchHit" : "MeleeHit"));
        }
        catch (Exception ex)
        {
            if (parent != null)
                parent.Uncertain = true;
            LogFailure("melee result", ex);
        }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(FullBodyMuscleState), "ApplyDamage", typeof(float), typeof(Vector3), typeof(Vector3), typeof(DamageHitData))]
    private static Exception? MeleeFinalizer(MeleeCall? __state, Exception? __exception)
    {
        if (__state != null && ReferenceEquals(activeMelee, __state))
        {
            activeMelee = __state.Parent;
            var parent = ParentOnSameTarget(__state);
            if (parent != null)
                parent.Uncertain = true;
        }
        return __exception;
    }

#nullable enable
    // Both contexts exist only while the matching original runs on this thread.
    [ThreadStatic] private static (AIPlayer? Victim, Collision? Collision, long ParentHit, ThrownImpact Impact) collisionContext;
    private readonly record struct ProjectileHandSource(FlyObject? Shot, InteractHand? Hand, Collision? Collision,
        Collider? RpcCollider, long ParentHit);
    [ThreadStatic] private static ProjectileHandSource projectileContact;
    private readonly record struct DamageSnapshot(IntPtr Attribute, long Sequence, float? Angle, string? Reason);
    private readonly record struct HitScanOrigin(Collider? Target, Collider? SourceCollider, PhysicsUnit? Source,
        AIProxy? Caster, string? Camp, long ParentHit);

    private readonly record struct AppliedDamageOrigin(AIPlayer? Victim, RagdollHitInfo? Info, Collider? Source,
        Collider? Target, long ParentHit);
    [ThreadStatic] private static AppliedDamageOrigin appliedOrigin;
    [ThreadStatic] private static HitScanOrigin scanOrigin;
    [ThreadStatic] private static long? networkHpParentHit;

    [HarmonyPrefix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.ApplyHitScanDamage))]
    private static void ScanDamageStarted(Collider __0, PhysicsUnit __1, Collider __3, string __5, AIProxy __8,
        out HitScanOrigin __state)
    {
        __state = scanOrigin;
        scanOrigin = new(__0, __3, __1, __8, __5, hitContext.Sequence);
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.ApplyHitScanDamage))]
    private static void ScanDamageFinished(HitScanOrigin __state) => scanOrigin = __state;

    // The shipped ShockWave and DashBladeBlast scripts supply the projectile's collider and hit-info,
    // often without a victim collider. The native ApplyDamage forwards those values and discards the owner.
    [HarmonyPrefix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.ApplyDamage))]
    private static void AppliedDamageStarted(AIPlayer __instance, RagdollHitInfo __1, Collider __4, Collider __7,
        out AppliedDamageOrigin __state)
    {
        __state = appliedOrigin;
        appliedOrigin = new(__instance, __1, __4, __7, hitContext.Sequence);
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.ApplyDamage))]
    private static void AppliedDamageFinished(AppliedDamageOrigin __state) => appliedOrigin = __state;

    private static FlyObject? AppliedProjectile(Collider source, RagdollHitInfo info)
    {
        var unit = PhysicsUnit.GetPhysicsUnit(source, true);
        var shot = unit?.TryCast<FlyObject>() ?? source.GetComponentInParent<FlyObject>();
        return shot != null && shot.col == source && shot.GetRagdollHitInfo()?.Pointer == info.Pointer ? shot : null;
    }

    // This client RPC contains the HP delta only. A separate damage notice has no common hit identifier.
    [HarmonyPrefix, HarmonyPatch(typeof(CrossLink.Network.NetworkPlayerState), "UserCode_RpcSetHp__Single", typeof(float))]
    private static void NetworkHpStarted(out long? __state) { __state = networkHpParentHit; networkHpParentHit = hitContext.Sequence; }

    [HarmonyFinalizer, HarmonyPatch(typeof(CrossLink.Network.NetworkPlayerState), "UserCode_RpcSetHp__Single", typeof(float))]
    private static void NetworkHpFinished(long? __state) => networkHpParentHit = __state;
    [ThreadStatic] private static DamageSnapshot hitContext;
    [ThreadStatic] private static long hitSequence;
    [ThreadStatic] private static HealthChange? healthContext;

    private sealed class HealthChange
    {
        public HealthChange? Parent;
        public CharacterStat Stat = null!;
        public float Before;
        public double ChildDelta;
        public long HitSequence;
        public string? Effect;
        public float? DamageAngle;
        public string? UnknownReason;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.OnCollision), typeof(Collision), typeof(RagdollMuscle))]
    private static void CollisionStarted(AIPlayer __instance, Collision __0, out (AIPlayer?, Collision?, long, ThrownImpact) __state)
    {
        __state = collisionContext;
        collisionContext = (__instance, __0, hitContext.Sequence, default);
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.OnCollision), typeof(Collision), typeof(RagdollMuscle))]
    private static void CollisionFinished((AIPlayer?, Collision?, long, ThrownImpact) __state) => collisionContext = __state;

    [HarmonyPrefix, HarmonyPatch(typeof(FlyObject), nameof(FlyObject.OnCollisionWithPlayerHand), typeof(Collision), typeof(InteractHand))]
    private static void ProjectileHandContactStarted(FlyObject __instance, Collision __0, InteractHand __1,
        out ProjectileHandSource __state)
    {
        __state = projectileContact;
        projectileContact = new(__instance, __1, __0, null, hitContext.Sequence);
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(FlyObject), nameof(FlyObject.OnCollisionWithPlayerHand), typeof(Collision), typeof(InteractHand))]
    private static void ProjectileHandContactFinished(ProjectileHandSource __state)
        => projectileContact = __state;

    [HarmonyPrefix, HarmonyPatch(typeof(FlyObject), nameof(FlyObject.RpcOnCollisionWithPlayerHand))]
    private static void NetworkHandContactStarted(FlyObject __instance, Collider __1, InteractHand __5,
        out ProjectileHandSource __state)
    {
        __state = projectileContact;
        projectileContact = new(__instance, __5, null, __1, hitContext.Sequence);
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(FlyObject), nameof(FlyObject.RpcOnCollisionWithPlayerHand))]
    private static void NetworkHandContactFinished(ProjectileHandSource __state) => projectileContact = __state;

    [HarmonyPrefix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.DoDamage),
        typeof(Vector3), typeof(Vector3), typeof(RagdollHitInfo), typeof(float), typeof(InteractWeapon),
        typeof(Il2CppSystem.Nullable<Vector3>), typeof(Collider), typeof(bool), typeof(bool), typeof(bool),
        typeof(Collider), typeof(bool), typeof(uint), typeof(FullCharacterControl), typeof(FlyObject), typeof(InteractBase))]
    private static void HitStarted(AIPlayer __instance, RagdollHitInfo __2, InteractWeapon __4, Collider __6,
        bool __8, Collider __10, uint __12, FullCharacterControl __13, FlyObject __14, InteractBase __15, out DamageSnapshot __state)
    {
        __state = hitContext;
        hitContext = new(IntPtr.Zero, ++hitSequence, null, null);
        try
        {
            var local = ReactionPlayer();
            if (local == null || local.attr == null || __instance.character != local) return;
            hitContext = new(local.attr.Pointer, hitContext.Sequence, null, "unresolved-hit");
            var parentHit = __state.Sequence;
            var handShot = MatchedProjectileHand(__instance, __2, __6, __10, parentHit);
            // ApplyHitScanDamage passes these exact two colliders to ApplyDamage. ApplyDamage then calls
            // DoDamage with all three actor/projectile/item parameters cleared (0x21ad854–0x21ad867).
            var scan = scanOrigin;
            bool scanned = scan.ParentHit == parentHit && __6 != null && __10 != null &&
                scan.SourceCollider == __6 && scan.Target == __10;
            var scanShot = scanned ? scan.Source?.TryCast<FlyObject>() : null;
            var applied = appliedOrigin;
            bool fromApply = applied.ParentHit == parentHit && applied.Victim == __instance && __6 != null &&
                applied.Source == __6 && applied.Target == __10 && applied.Info != null && applied.Info.Pointer == __2?.Pointer;
            var directShot = fromApply && __6 != __10 ? AppliedProjectile(__6!, applied.Info!) : null;
            var shot = __14 ?? handShot ?? scanShot ?? directShot;
            if (shot != null && bodyHit?.Victim == local) bodyHit.Element ??= DamageElement(shot);
            if (__8 || __12 != 0) { hitContext = hitContext with { Reason = "player-source" }; return; }
            var actor = __13;
            var item = __15;
            if ((handShot != null && shot != handShot) || (scanShot != null && shot != scanShot) ||
                (directShot != null && shot != directShot))
            { hitContext = hitContext with { Reason = "conflicting-projectiles" }; return; }
            if (scanned)
            {
                hitContext = hitContext with { Reason = "unresolved-hitscan" };
                var scanItem = scan.Source?.TryCast<InteractBase>();
                if ((scanItem != null && ((item != null && item != scanItem) || shot != null)) ||
                    (scanShot != null && (__4 != null || item != null))) return;
                item ??= scanItem;
                var scanActor = scan.Source?.TryCast<FullCharacterControl>();
                if (scan.Caster != null)
                {
                    var caster = NpcOwner(scan.Caster);
                    if (caster == null || (scanActor != null && scanActor != caster)) return;
                    scanActor = caster;
                }
                if (scanActor != null && actor != null && scanActor != actor) return;
                actor ??= scanActor;
            }
            else hitContext = hitContext with { Reason = shot != null ? "unresolved-projectile" :
                __4 != null || item != null ? "unresolved-item" : actor != null ? "unresolved-actor" :
                fromApply ? "unresolved-applied-source" : collisionContext.Victim == __instance ? "unresolved-contact" : "no-attack-object" };

            var attacker = DamageMonster(__instance, __2, __6, __10, parentHit, actor, shot, __4, item);
            if (attacker == null || (scanned && !MatchingDamageCamp(scan.Camp, attacker))) return;
            if (!attacker.gameObject.activeInHierarchy || attacker.controller == null || attacker.controller.capsuleCollider == null ||
                local.capsuleCollider == null) { hitContext = hitContext with { Reason = "missing-body" }; return; }
            var view = LocalDamageView(local.GetHeadset(), CameraMgr.Instance?.GetCamera());
            if (view == null) { hitContext = hitContext with { Reason = "missing-local-headset" }; return; }
            var angle = MonsterDamageAngle(view, local.GetCentrePos(), attacker.controller.GetCentrePos());
            hitContext = hitContext with { Angle = angle, Reason = angle.HasValue ? null : "invalid-horizontal-direction" };
        }
        catch (Exception ex)
        {
            hitContext = hitContext with { Reason = "capture-error" };
            LogFailure("damage direction", ex);
        }
    }

    private static Transform? LocalDamageView(Transform? head, Camera? sceneCamera)
    {
        if (head == null || !head.gameObject.activeInHierarchy) return null;
        var attached = head.GetComponent<Camera>();
        if (attached != null && attached.isActiveAndEnabled) return attached.transform;
        if (sceneCamera != null && sceneCamera.isActiveAndEnabled && sceneCamera.transform.IsChildOf(head))
            return sceneCamera.transform;
        // InteractCharacter.OnEnable binds head to PlatformAppState.HeadsetTransform. The original
        // spells use its forward directly even when the separately rendered eye camera is in another rig.
        return head;
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.DoDamage),
        typeof(Vector3), typeof(Vector3), typeof(RagdollHitInfo), typeof(float), typeof(InteractWeapon),
        typeof(Il2CppSystem.Nullable<Vector3>), typeof(Collider), typeof(bool), typeof(bool), typeof(bool),
        typeof(Collider), typeof(bool), typeof(uint), typeof(FullCharacterControl), typeof(FlyObject), typeof(InteractBase))]
    private static void HitFinished(DamageSnapshot __state) => hitContext = __state;

    // Only the body collision whose original called this DoDamage can supply a missing physical source.
    private static bool MatchedVictimContact(AIPlayer victim, Collider? hitCol, Collider? beHitCol, long parentHit)
    {
        var body = collisionContext;
        if (hitCol == null || beHitCol == null || body.ParentHit != parentHit || body.Victim == null ||
            body.Victim.Pointer != victim.Pointer || body.Collision == null || body.Collision.contactCount == 0) return false;
        var contact = body.Collision.GetContact(0);
        return contact.thisCollider == beHitCol && (contact.otherCollider == hitCol || body.Collision.collider == hitCol);
    }

    private static FlyObject? MatchedProjectileHand(AIPlayer victim, RagdollHitInfo info, Collider hitCol,
        Collider beHitCol, long parentHit)
    {
        var projectile = projectileContact;
        if (hitCol == null || beHitCol == null || projectile.ParentHit != parentHit || projectile.Hand == null ||
            projectile.Shot == null || LocalHandPrefix(projectile.Hand) == null || projectile.Hand.character != victim.character ||
            info == null || projectile.Shot.GetRagdollHitInfo()?.Pointer != info.Pointer) return null;
        // The network form supplies the exact victim hand and repeats its collider in both ApplyDamage arguments.
        if (projectile.RpcCollider != null)
            return hitCol == projectile.RpcCollider && beHitCol == projectile.RpcCollider ? projectile.Shot : null;
        if (projectile.Collision == null || projectile.Collision.contactCount == 0) return null;
        // The projectile's callback passes the hand collider as both hitCol and beHitCol through ApplyDamage.
        var point = projectile.Collision.GetContact(0);
        if (point.thisCollider == null || point.otherCollider != beHitCol || hitCol != beHitCol ||
            projectile.Collision.collider != beHitCol) return null;
        return point.thisCollider == projectile.Shot.col ||
            (projectile.Shot.rb != null && point.thisCollider.attachedRigidbody == projectile.Shot.rb) ? projectile.Shot : null;
    }

    private static FullCharacterControl? NpcOwner(AIProxy? owner)
    {
        var npc = owner?.TryCast<AIController>();
        var actor = npc?.fc;
        return npc != null && actor != null && actor.ai == npc ? actor : null;
    }

    private static FullCharacterControl? DamageMonster(AIPlayer victim, RagdollHitInfo? info, Collider? hitCol,
        Collider? beHitCol, long parentHit, FullCharacterControl? actor, FlyObject? shot, InteractWeapon? weapon, InteractBase? item)
    {
        if (actor != null && NpcOwner(actor.ai) != actor) return null;
        if (weapon != null && item != null && weapon != item) return null;
        item ??= weapon;
        bool matched = MatchedVictimContact(victim, hitCol, beHitCol, parentHit);
        if (matched && hitCol != null)
        {
            // The native collision resolver starts at Collision.rigidbody.transform (0x21a870a–0x21a8738).
            var rb = collisionContext.Collision?.rigidbody;
            var unit = rb != null ? PhysicsUnit.GetPhysicsUnit(rb.transform, true) : null;
            unit ??= PhysicsUnit.GetPhysicsUnit(hitCol, true);
            var impact = collisionContext.Impact;
            if (impact.Item != null && impact.Source == hitCol && impact.Target == beHitCol)
            {
                collisionContext.Impact = default;
                if (impact.Info == null || info == null || impact.Info.Pointer != info.Pointer || (unit != null && unit != impact.Item) ||
                    (item != null && item != impact.Item) || shot != null ||
                    (actor != null && impact.Actor != actor) || impact.Actor == null)
                {
                    hitContext = hitContext with { Reason = (impact.Missing ?? "conflicting-npc-flight") +
                        " item=" + SlotLogField(ItemName(impact.Item)) };
                    return null;
                }
                actor = impact.Actor;
                item = impact.Item;
            }
            var contactShot = unit?.TryCast<FlyObject>();
            var contactItem = unit?.TryCast<InteractBase>();
            if ((shot != null && (contactItem != null || (contactShot != null && shot != contactShot))) ||
                (item != null && (contactShot != null || (contactItem != null && item != contactItem))))
                return UnknownPhysicalContact("conflicting-contact-object", hitCol, contactItem, contactShot);
            if (shot == null && contactShot != null)
            {
                if (info == null || (contactShot.GetRagdollHitInfo()?.Pointer != info.Pointer &&
                    RagdollHitMgr.Instance?.GetHitInfoByCol(hitCol)?.Pointer != info.Pointer))
                    return UnknownPhysicalContact("projectile-hitinfo-mismatch", hitCol, null, contactShot);
                shot = contactShot;
            }
            item ??= contactItem;
        }
        if (shot != null)
        {
            // ownerHolder is the shooter credited by the projectile. The weapon can change hands after firing.
            var shooter = NpcOwner(shot.ownerHolder);
            if (shooter != null && (actor == null || shooter == actor) && MatchingDamageCamp(shot.camp, shooter)) return shooter;
            return matched ? UnknownPhysicalContact("uncredited-projectile", hitCol, null, shot) : null;
        }
        if (item != null)
        {
            var holder = item.GetHolder();
            if (holder != null)
            {
                var npc = NpcOwner(holder);
                if (npc == null || (actor != null && actor != npc))
                    return matched ? UnknownPhysicalContact("uncredited-holder", hitCol, item, null) : null;
                return npc;
            }
            if (actor == null && matched)
                return UnknownPhysicalContact("loose-item-without-credited-flight", hitCol, item, null);
            return actor;
        }
        if (actor != null || !matched || hitCol == null) return actor;
        // Some bare-limb contacts carry only the collider. Prove that exact collider is on this NPC's ragdoll.
        var bodyOwner = CharacterMgr.Instance?.GetFullCharacterByChild(hitCol.transform);
        if (bodyOwner != null && NpcOwner(bodyOwner.ai) == bodyOwner)
        {
            var muscle = bodyOwner.ai.GetRagdoll()?.GetMuscleByCol(hitCol);
            if (muscle != null)
            {
                if (muscle.col == hitCol) return bodyOwner;
                var colliders = muscle.cols;
                if (colliders != null)
                    foreach (var collider in colliders) if (collider == hitCol) return bodyOwner;
            }
        }
        return UnknownPhysicalContact("uncredited-collider", hitCol, null, null);
    }

    private static FullCharacterControl? UnknownPhysicalContact(string reason, Collider? collider, InteractBase? item, FlyObject? shot)
    {
        if (item != null) reason += " item=" + SlotLogField(ItemName(item));
        else if (shot != null) reason += " projectile=" + SlotLogField(shot.flyObjName);
        if (collider != null) reason += " collider=" + SlotLogField(collider.name);
        hitContext = hitContext with { Reason = reason };
        return null;
    }

    private static bool MatchingDamageCamp(string? camp, FullCharacterControl actor) =>
        string.IsNullOrEmpty(camp) || camp == AIProxy.CampNone || string.Equals(camp, actor.ai.GetCamp(), StringComparison.Ordinal);

    private static float? MonsterDamageAngle(Transform view, Vector3 playerBodyCentre, Vector3 monsterBodyCentre)
    {
        if (view == null || !FiniteDirection(playerBodyCentre) || !FiniteDirection(monsterBodyCentre)) return null;
        return ContactAngle(view.forward, monsterBodyCentre - playerBodyCentre);
    }

    private static bool FiniteDirection(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

    private static float? ContactAngle(Vector3 forward, Vector3 towardSource)
    {
        if (!FiniteDirection(forward) || !FiniteDirection(towardSource)) return null;
        double fx = forward.x, fz = forward.z, sx = towardSource.x, sz = towardSource.z;
        if (fx * fx + fz * fz < 1e-8 || sx * sx + sz * sz < 1e-8)
            return null;
        double angle = Math.Atan2(fx * sz - fz * sx, fx * sx + fz * sz) * (180 / Math.PI);
        if (angle < 0) angle += 360;
        float degrees = (float)angle;
        return degrees >= 360f || degrees == 0f ? 0f : degrees;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(PlayerCombatAttr), nameof(PlayerCombatAttr.ApplyHpDelta),
        typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool))]
    private static void HealthStarted(PlayerCombatAttr __instance, float __0, bool __2, out HealthChange? __state)
    {
        __state = null;
        try
        {
            if (CrossLink.Network.VRNetworkManager.ServerOnly) return;
            var local = InteractCharacter.PlayerInstance;
            if (local == null || !local.IsInitFin || local.attr?.Pointer != __instance.Pointer) return;
            var stat = __instance.hp;
            if (stat == null) return;
            var change = new HealthChange
            {
                Parent = healthContext, Stat = stat, Before = stat.BaseValue, HitSequence = hitContext.Sequence
            };
            if (__0 > 0)
                change.Effect = "PlayerHeal";
            else if (__0 < 0 && __2)
            {
                bool sameHit = hitContext.Attribute == __instance.Pointer && healthContext?.HitSequence != hitContext.Sequence;
                bool fromSync = networkHpParentHit == hitContext.Sequence;
                change.DamageAngle = sameHit && !fromSync ? hitContext.Angle : null;
                if (!change.DamageAngle.HasValue)
                    change.UnknownReason = fromSync ? "network-hp-only" : sameHit ? hitContext.Reason :
                        healthContext != null ? "nested-hp-only" : "hp-only";
                change.Effect = DirectionalFeedback.Damage;
            }
            __state = healthContext = change;
        }
        catch (Exception ex) { LogFailure("health snapshot", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(PlayerCombatAttr), nameof(PlayerCombatAttr.ApplyHpDelta),
        typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool))]
    private static void HealthFinished(PlayerCombatAttr __instance, HealthChange? __state, Exception? __exception)
    {
        if (__state == null || !ReferenceEquals(healthContext, __state)) return;
        healthContext = __state.Parent;
        try
        {
            if (__instance.hp?.Pointer != __state.Stat.Pointer) return;
            double net = (double)__state.Stat.BaseValue - __state.Before;
            if (__state.Parent?.Stat.Pointer == __state.Stat.Pointer)
                __state.Parent.ChildDelta += net;
            double own = net - __state.ChildDelta;
            var effect = __state.Effect;
            if (__exception != null || effect == null || InteractCharacter.PlayerInstance?.attr?.Pointer != __instance.Pointer)
                return;
            if (effect == "PlayerHeal" ? own > 0 : own < 0)
            {
                if (__state.UnknownReason != null)
                {
                    try { logger?.LogInfo($"[DamageSource] hit={__state.HitSequence} reason={__state.UnknownReason}"); }
                    catch { }
                }
                ConfirmBodyHealth(__instance, effect, __state.Before, (float)(__state.Before + own), __state.DamageAngle);
            }
        }
        catch (Exception ex) { LogFailure("health result", ex); }
    }
#nullable restore

    private static string? WeaponHand(InteractBase? weapon)
    {
        if (weapon == null) return null;
        var call = skillTriggerCall;
        if (call != null && call.Trigger.interact == weapon)
            return call.Side;
        var hand = weapon.GetPrimaryHand();
        var side = LocalHandPrefix(hand);
        return side != null && HeldItem(hand) == weapon ? side : null;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.CreateFlyObj),
        typeof(string), typeof(Vector3), typeof(Vector3), typeof(float))]
    private static void ProjectileStarted(InteractTrigger __instance, out string? __state)
    {
        __state = null;
        try
        {
            var item = __instance.interact;
            if (ItemName(item) == "Wand_Ice_Spike" && WeaponHand(item) is string side)
                __state = side + "WandCast";
        }
        catch (Exception ex) { LogFailure("projectile capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.CreateFlyObj),
        typeof(string), typeof(Vector3), typeof(Vector3), typeof(float))]
    private static void ProjectileFinished(InteractTrigger __instance, FlyObject __result, string? __state)
    {
        try { if (__state != null && __result != null) PublishEvent(__state, ItemName(__instance.interact)); }
        catch (Exception ex) { LogFailure("projectile result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.NetworkCreateFlyObj),
        typeof(string), typeof(Vector3), typeof(Vector3), typeof(float), typeof(Il2CppSystem.Nullable<Vector3>), typeof(FoSpawnStates))]
    private static void NetworkProjectileStarted(InteractTrigger __instance, out string? __state)
        => ProjectileStarted(__instance, out __state);

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.NetworkCreateFlyObj),
        typeof(string), typeof(Vector3), typeof(Vector3), typeof(float), typeof(Il2CppSystem.Nullable<Vector3>), typeof(FoSpawnStates))]
    private static void NetworkProjectileFinished(InteractTrigger __instance, FlyObject __result, string? __state)
        => ProjectileFinished(__instance, __result, __state);

    // The server creates the shotgun projectile. A joining player receives its network ID.
    [HarmonyPostfix, HarmonyPatch(typeof(NetworkShotGunState), nameof(NetworkShotGunState.UserCode_RpcOnShoot__Int32), typeof(int))]
    private static void ShotgunClientFinished(NetworkShotGunState __instance, int __0)
    {
        try
        {
            if (!VRNetworkManager.ClientOnline || VRNetworkManager.ServerOnline || __instance.luaOnShoot == null)
                return;
            var weapon = __instance.networkIB?.ib;
            if (weapon == null || ItemName(weapon) != "ShotGun") return;
            var projectile = NetworkSpawnMgr.Instance?.GetNetworkFlyObject(unchecked((uint)__0))?.flyObject;
            if (projectile == null) return;
            ReportGunFire(weapon, "ShotgunFire");
        }
        catch (Exception ex) { LogFailure("shotgun client result", ex); }
    }

    // The local bow release calls OnShoot on the actual arrow. The game schedules its
    // return to the pool only on the authoritative path, giving us a completion marker.
    [HarmonyPrefix, HarmonyPatch(typeof(ArrowBase), nameof(ArrowBase.OnShoot), typeof(InteractTrigger))]
    private static void ArrowStarted(ArrowBase __instance, InteractTrigger __0, out (string? Side, int OldId) __state)
    {
        __state = default;
        try
        {
            if (__0 == null || __0.TryCast<BowBase>() == null) return;
            __state = (WeaponHand(__0.interact), __instance.giveBackId);
        }
        catch (Exception ex) { LogFailure("bow capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(ArrowBase), nameof(ArrowBase.OnShoot), typeof(InteractTrigger))]
    private static void ArrowFinished(ArrowBase __instance, (string? Side, int OldId) __state)
    {
        try
        {
            if (__state.Side != null && __instance.giveBackId != __state.OldId)
                Play(__state.Side + "BowFire");
        }
        catch (Exception ex) { LogFailure("bow result", ex); }
    }

    [ThreadStatic] private static BombThrow? activeThrow;

    private sealed class BombThrow
    {
        internal InteractBase Item = null!;
        internal InteractHand Hand = null!;
        internal string? Side;
        internal bool Released;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.ThrowIBAPI),
        typeof(InteractBase), typeof(AttachObj), typeof(Vector3), typeof(Vector3), typeof(bool))]
    private static void ThrowStarted(InteractHand __instance, InteractBase __0, Vector3 __2,
        out (BombThrow? Parent, BombThrow? Current) __state)
    {
        __state = (activeThrow, null);
        activeThrow = null;
        try
        {
            if (__0 == null || ItemName(__0) is not ("Bomb" or "Bomb_Fuzed")) return;
            var side = LocalHandPrefix(__instance);
            // The native high-speed throw branch compares the hand's input velocity to 4.5 m/s.
            if (side == null || !float.IsFinite(__2.sqrMagnitude) || __2.sqrMagnitude <= 4.5f * 4.5f) return;
            __state.Current = activeThrow = new BombThrow { Item = __0, Hand = __instance, Side = side };
        }
        catch (Exception ex) { LogFailure("throw capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnThrown),
        typeof(InteractHand), typeof(Vector3), typeof(Vector3))]
    private static void ThrownFinished(InteractBase __instance, InteractHand __0)
    {
        try
        {
            var scope = activeThrow;
            if (scope != null && scope.Hand == __0 && scope.Item == __instance)
                scope.Released = true;
        }
        catch (Exception ex) { LogFailure("throw release", ex); }
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(InteractHand), nameof(InteractHand.ThrowIBAPI),
        typeof(InteractBase), typeof(AttachObj), typeof(Vector3), typeof(Vector3), typeof(bool))]
    private static void ThrowFinished((BombThrow? Parent, BombThrow? Current) __state, Exception? __exception)
    {
        var current = __state.Current;
        activeThrow = __state.Parent;
        try
        {
            if (__exception == null && current is { Released: true } && current.Item != null &&
                current.Item.mountedSlot == null && !current.Item.IsGrabbed())
                Play(current.Side + "GrenadeThrow");
        }
        catch (Exception ex) { LogFailure("throw result", ex); }
    }

}
