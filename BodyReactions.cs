using System;
using CrossLink;
using CrossLink.Network;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private static InteractCharacter? ReactionPlayer()
    {
        if (VRNetworkManager.ServerOnly) return null;
        var player = InteractCharacter.PlayerInstance;
        return player != null && player.IsInitFin ? player : null;
    }

    private static bool LocalBody(InteractCharacter? player) => player != null && player == ReactionPlayer();

    // A single original DoDamage may change HP, shield, movement and control.
    // Its physical consequences share one feedback request. Independent hits keep their own scope.
    private sealed class BodyHit
    {
        internal BodyHit? Parent;
        internal InteractCharacter? Victim;
        internal HealthChange? HealthAtEntry;
        internal string? Element, Event, Source;
        internal float? DamageAngle;
        internal int Priority;
    }

    [ThreadStatic] private static BodyHit? bodyHit;

    private static string? DamageElement(FlyObject? shot)
    {
        if (shot == null) return null;
        if (shot.TryCast<FlyFlamePoison>() != null) return null; // its separately applied poison has its own result
        if (shot.TryCast<FlyFlame>() != null) return "PlayerFireHit";
        if (shot.TryCast<FlyThunder>() != null || shot.TryCast<FlyThunderStraight>() != null) return "PlayerElectricHit";
        // Serialized FlyObjectX bindings from this build.
        return shot.flyObjName?.ToLowerInvariant() switch
        {
            "flyfireballcluster" or "flyflameball" or "flyflame_track" or "elementbullet_fire"
                or "zone_fire" or "zone_fire_small" or "zone_fire_small_short" or "zone_fire_small_short_spread"
                or "zone_fire_small_short_toplayer" => "PlayerFireHit",
            "flylightning" or "flylightning_light" or "flylightningball" or "flythunderx" or "flythunderx_aimplayer"
                or "flythunderx_shootable" or "elementbullet_thunder" => "PlayerElectricHit",
            _ => null
        };
    }

    [HarmonyPrefix, HarmonyPriority(Priority.First), HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.DoDamage))]
    private static void BeginBodyHit(AIPlayer __instance, FlyObject __14)
    {
        var parent = bodyHit;
        InteractCharacter? victim = null;
        try
        {
            var character = __instance.character;
            if (LocalBody(character)) victim = character;
        }
        catch (Exception ex) { LogFailure("body hit capture", ex); }
        if (victim == null && parent == null) return;
        var hit = new BodyHit { Parent = parent, HealthAtEntry = healthContext, Victim = victim };
        bodyHit = hit;
        try { if (victim != null) hit.Element = DamageElement(__14); }
        catch (Exception ex) { LogFailure("body hit element", ex); }
    }

    [HarmonyFinalizer, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.DoDamage))]
    private static void FinishBodyHit(Exception? __exception)
    {
        var hit = bodyHit;
        if (hit == null) return;
        bodyHit = hit.Parent;
        try
        {
            if (__exception == null && hit.Event != null && LocalBody(hit.Victim))
                SendBodyReaction(hit.Event, hit.Source, hit.DamageAngle);
        }
        catch (Exception ex) { LogFailure("body hit result", ex); }
    }

    private static void SendBodyReaction(string name, string? source, float? damageAngle = null)
        => PublishBodyEvent(name, source, name is "PlayerHeal" or "PlayerRevive" ? null : damageAngle);

    private static void BodyReaction(InteractCharacter player, string name, int priority, string? source = null)
    {
        var hit = bodyHit;
        if (hit?.Victim != player)
        {
            SendBodyReaction(name, source);
            return;
        }
        if (source != null && (hit.Source == null || priority > hit.Priority))
            hit.Source = source;
        if (priority <= hit.Priority) return;
        hit.Event = name;
        hit.Priority = priority;
    }

    // UpdateHeartBeat compares positive HP / maximum HP strictly below 0.25 in this build.
    // Sample the crossing on actual HP changes so standing at low HP never repeats the warning.
    private static string? LifeEdge(PlayerCombatAttr attr, float before, float after)
    {
        if (!float.IsFinite(before) || !float.IsFinite(after)) return null;
        if (before > 0 && after <= 0) return "PlayerDeath";
        if (before <= 0 && after > 0) return "PlayerRevive";
        float max = attr.hpMax?.BaseValue ?? 0;
        return max > 0 && float.IsFinite(max) && before / max >= 0.25f && after > 0 && after / max < 0.25f
            ? "PlayerLowHealth" : null;
    }

    private static void ConfirmBodyHealth(PlayerCombatAttr attr, string original, float before, float after, float? damageAngle)
    {
        var player = ReactionPlayer();
        if (player == null || player.attr?.Pointer != attr.Pointer) return;
        var edge = LifeEdge(attr, before, after);
        // HealthFinished has popped its own call. A different parent means a separate nested HP write.
        // A nested DoDamage has its own frame and still owns its own elemental attribution.
        if (bodyHit?.Victim == player && !ReferenceEquals(bodyHit.HealthAtEntry, healthContext))
        {
            SendBodyReaction(edge ?? original, original, damageAngle);
            return;
        }
        // Only a measured HP loss transfers the attacker's bearing to the winning reaction. Shield-only and control-only
        // results keep their existing named feedback without inheriting a direction from the surrounding call.
        if (bodyHit?.Victim == player && after < before && damageAngle.HasValue)
            bodyHit.DamageAngle = damageAngle;
        if (edge != null)
        {
            BodyReaction(player, edge, edge == "PlayerLowHealth" ? 95 : 120, original);
            return;
        }
        var element = original == DirectionalFeedback.Damage && bodyHit?.Victim == player
            ? bodyHit.Element : null;
        BodyReaction(player, element ?? original, element != null ? 85 : 70, original);
    }

    private readonly record struct VitalSample(InteractCharacter? Player, float Before, IntPtr Stat);

    private static VitalSample CaptureDirectHp(CombatAttr attr)
    {
        try
        {
            var player = ReactionPlayer();
            if (player == null || player.attr?.Pointer != attr.Pointer || attr.hp == null) return default;
            // The existing signed HP route will report this same write when its enclosing call completes.
            if (healthContext?.Stat.Pointer == attr.hp.Pointer && healthContext.Effect != null) return default;
            return new(player, attr.hp.BaseValue, attr.hp.Pointer);
        }
        catch (Exception ex) { LogFailure("life capture", ex); return default; }
    }

    private static void FinishDirectHp(CombatAttr attr, VitalSample snapshot)
    {
        try
        {
            if (!LocalBody(snapshot.Player) || attr.hp?.Pointer != snapshot.Stat ||
                snapshot.Player!.attr?.Pointer != attr.Pointer) return;
            var edge = LifeEdge(snapshot.Player.attr, snapshot.Before, attr.hp.BaseValue);
            if (edge != null) BodyReaction(snapshot.Player, edge, edge == "PlayerLowHealth" ? 95 : 120);
        }
        catch (Exception ex) { LogFailure("life result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(CombatAttr), nameof(CombatAttr.UpdateHp), typeof(float))]
    private static void DirectHpBegin(CombatAttr __instance, out VitalSample __state) => __state = CaptureDirectHp(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(CombatAttr), nameof(CombatAttr.UpdateHp), typeof(float))]
    private static void DirectHpEnd(CombatAttr __instance, VitalSample __state) => FinishDirectHp(__instance, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(CombatAttr), nameof(CombatAttr.Relive), new Type[0])]
    private static void DirectReviveBegin(CombatAttr __instance, out VitalSample __state) => __state = CaptureDirectHp(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(CombatAttr), nameof(CombatAttr.Relive), new Type[0])]
    private static void DirectReviveEnd(CombatAttr __instance, VitalSample __state) => FinishDirectHp(__instance, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(PlayerCombatAttr), nameof(PlayerCombatAttr.AddShield), typeof(float), typeof(bool), typeof(bool))]
    private static void ShieldBefore(PlayerCombatAttr __instance, float __0, out VitalSample __state)
    {
        __state = default;
        try
        {
            if (__0 >= 0) return;
            var player = ReactionPlayer();
            var stat = __instance.shield;
            if (player != null && player.attr?.Pointer == __instance.Pointer && stat != null)
                __state = new(player, stat.BaseValue, stat.Pointer);
        }
        catch (Exception ex) { LogFailure("shield capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(PlayerCombatAttr), nameof(PlayerCombatAttr.AddShield), typeof(float), typeof(bool), typeof(bool))]
    private static void ShieldAfter(PlayerCombatAttr __instance, VitalSample __state)
    {
        try
        {
            if (!LocalBody(__state.Player) || __state.Player!.attr?.Pointer != __instance.Pointer ||
                __instance.shield?.Pointer != __state.Stat || !(__state.Before > 0)) return;
            float now = __instance.shield.BaseValue;
            if (float.IsFinite(now) && now < __state.Before)
                BodyReaction(__state.Player, now <= 0 ? "PlayerShieldBreak" : "PlayerShieldHit", now <= 0 ? 90 : 60);
        }
        catch (Exception ex) { LogFailure("shield result", ex); }
    }

    private enum BodyControl { Freeze, Posture, Slow }

    private static bool ControlActive(AIPlayer player, BodyControl control) => control switch
    {
        BodyControl.Freeze => player.IsFreeze(),
        BodyControl.Posture => player.IsPostureBreak(),
        _ => player.IsSlowDisablesTrigger()
    };

    private static bool? BeforeControl(AIPlayer player, BodyControl control)
    {
        try { return LocalBody(player.character) ? ControlActive(player, control) : null; }
        catch (Exception ex) { LogFailure("control capture " + control, ex); return null; }
    }

    private static void AfterControl(AIPlayer player, BodyControl control, bool? before)
    {
        if (before == null) return;
        try
        {
            if (!LocalBody(player.character)) return;
            bool now = ControlActive(player, control);
            if (now == before.Value) return;
            if (control == BodyControl.Freeze) BodyReaction(player.character, now ? "PlayerFreeze" : "PlayerThaw", 100);
            else if (now && control == BodyControl.Posture) BodyReaction(player.character, "PlayerPostureBreak", 98);
            else if (now) BodyReaction(player.character, "PlayerSlowed", 80);
        }
        catch (Exception ex) { LogFailure("control result " + control, ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.EnableFreeze), typeof(bool))]
    private static void BeforeFreeze(AIPlayer __instance, out bool? __state) => __state = BeforeControl(__instance, BodyControl.Freeze);

    [HarmonyPostfix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.EnableFreeze), typeof(bool))]
    private static void AfterFreeze(AIPlayer __instance, bool? __state) => AfterControl(__instance, BodyControl.Freeze, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.SetPostureBreak), typeof(float))]
    private static void BeforePostureBreak(AIPlayer __instance, out bool? __state) => __state = BeforeControl(__instance, BodyControl.Posture);

    [HarmonyPostfix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.SetPostureBreak), typeof(float))]
    private static void AfterPostureBreak(AIPlayer __instance, bool? __state) => AfterControl(__instance, BodyControl.Posture, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.ApplySlowDown), typeof(Vector3), typeof(Vector3), typeof(bool))]
    private static void BeforeSlow(AIPlayer __instance, out bool? __state) => __state = BeforeControl(__instance, BodyControl.Slow);

    [HarmonyPostfix, HarmonyPatch(typeof(AIPlayer), nameof(AIPlayer.ApplySlowDown), typeof(Vector3), typeof(Vector3), typeof(bool))]
    private static void AfterSlow(AIPlayer __instance, bool? __state) => AfterControl(__instance, BodyControl.Slow, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.SetPushback), typeof(Vector3), typeof(bool))]
    private static void BeforePushback(InteractCharacter __instance, Vector3 __0, out bool __state)
    {
        __state = false;
        try
        {
            // The original removes the vertical component before accepting this impulse.
            if (float.IsFinite(__0.x) && float.IsFinite(__0.z) && (__0.x != 0 || __0.z != 0))
                __state = LocalBody(__instance) && __instance.enablePushback && !__instance.IsPushbacking();
        }
        catch (Exception ex) { LogFailure("pushback capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.SetPushback), typeof(Vector3), typeof(bool))]
    private static void AfterPushback(InteractCharacter __instance, bool __state)
    {
        try { if (__state && LocalBody(__instance) && __instance.IsPushbacking()) BodyReaction(__instance, "PlayerKnockback", 55); }
        catch (Exception ex) { LogFailure("pushback result", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.ApplyPlayerLaunch), typeof(Vector3))]
    private static void BeforePlayerLaunch(InteractCharacter __instance, out IntPtr? __state)
    {
        __state = null;
        try { if (LocalBody(__instance)) __state = __instance.playerLaunchRecoveryCoroutine?.Pointer ?? IntPtr.Zero; }
        catch (Exception ex) { LogFailure("player launch capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.ApplyPlayerLaunch), typeof(Vector3))]
    private static void AfterPlayerLaunch(InteractCharacter __instance, IntPtr? __state)
    {
        try
        {
            if (__state == null || !LocalBody(__instance)) return;
            var recovery = __instance.playerLaunchRecoveryCoroutine;
            if (recovery != null && recovery.Pointer != __state.Value) BodyReaction(__instance, "PlayerLaunched", 82);
        }
        catch (Exception ex) { LogFailure("player launch result", ex); }
    }

    private static string? BodyBuff(string? id) => id switch
    {
        "Player_Bleed_Mild" or "Role_Bleed" or "Role_Bleed_Mild" or "Role_Bleed_Short" => "PlayerBleeding",
        "Role_Poison" => "PlayerPoisoned",
        _ => null
    };

    [HarmonyPrefix, HarmonyPatch(typeof(BuffMgr), nameof(BuffMgr.AddBuff), typeof(ValueProvider), typeof(string), typeof(float), typeof(bool))]
    private static void BeforeBodyBuff(BuffMgr __instance, ValueProvider __0, string __1, out string? __state)
    {
        __state = null;
        try
        {
            var name = BodyBuff(__1);
            if (name == null || __0 == null || ReactionPlayer()?.attr?.Pointer != __0.Pointer) return;
            var buffs = __instance.GetBuffList(__0);
            for (int index = 0; buffs != null && index < buffs.Count; ++index)
                if (BodyBuff(buffs[index]?.config?.Name) == name) return;
            __state = name;
        }
        catch (Exception ex) { LogFailure("body buff capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(BuffMgr), nameof(BuffMgr.AddBuff), typeof(ValueProvider), typeof(string), typeof(float), typeof(bool))]
    private static void AfterBodyBuff(BuffMgr __instance, ValueProvider __0, BuffBase __result, string? __state)
    {
        if (__state == null) return;
        try
        {
            var player = ReactionPlayer();
            if (player?.attr == null || __0 == null || player.attr.Pointer != __0.Pointer || __result == null ||
                __result.origin?.Pointer != __0.Pointer || BodyBuff(__result.config?.Name) != __state) return;
            if (__instance.GetBuffList(__0)?.Contains(__result) == true)
                BodyReaction(player, __state, 88);
        }
        catch (Exception ex) { LogFailure("body buff result", ex); }
    }
}
