using System;
using CrossLink;
using CrossLink.Network;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    [HarmonyPostfix, HarmonyPatch(typeof(WeaponFlyObjBase), nameof(WeaponFlyObjBase.PlayShootAction))]
    private static void NativeProjectileFired(WeaponFlyObjBase __instance, FlyObject __result)
    {
        try
        {
            if (__result == null) return;
            var item = __instance.interact;
            var side = WeaponHand(item);
            if (side == null) return;
            string? action = ItemName(item) switch
            {
                "Wand_Fire" or "Wand_MagicBall" or "Wand_TrackBall" => "WandCast",
                "Dagger_Explode" => "WeaponSkillRelease",
                _ => null
            };
            if (action != null) SkillEvent(side, action, item);
        }
        catch (Exception ex) { LogFailure("native projectile", ex); }
    }

    // The local shot and the server-authoritative client notification both finish here.
    [HarmonyPostfix, HarmonyPatch(typeof(WeaponFlyObjBase), nameof(WeaponFlyObjBase.OnShoot), typeof(FlyObject))]
    private static void LaserGunShotFinished(WeaponFlyObjBase __instance, FlyObject __0)
    {
        try
        {
            if (__0 == null) return;
            var item = __instance.interact;
            if (ItemName(item) == "Gun_Laser") ReportGunFire(item, "LaserFire");
        }
        catch (Exception ex) { LogFailure("laser gun shot", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(WandIce), nameof(WandIce.InitSpawnIB), typeof(GameObject))]
    private static void IceSwordSpawning(WandIce __instance, out IntPtr __state)
    {
        __state = IntPtr.Zero;
        try { __state = __instance.spawnedSword?.Pointer ?? IntPtr.Zero; }
        catch (Exception ex) { LogFailure("ice sword spawn capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(WandIce), nameof(WandIce.InitSpawnIB), typeof(GameObject))]
    private static void IceSwordSpawned(WandIce __instance, IntPtr __state)
    {
        try
        {
            var sword = __instance.spawnedSword;
            if (sword == null || sword.Pointer == __state) return;
            var side = WeaponHand(__instance.interact);
            if (side != null) SkillEvent(side, "WandSummon", __instance.interact);
        }
        catch (Exception ex) { LogFailure("ice sword summoned", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(WandIce), nameof(WandIce.UpdateSkill))]
    private static void IceSwordAim(WandIce __instance, out string? __state)
    {
        __state = null;
        try
        {
            if (__instance.spawnedSword != null) __state = WeaponHand(__instance.interact);
        }
        catch (Exception ex) { LogFailure("ice sword aim", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(WandIce), nameof(WandIce.UpdateSkill))]
    private static void IceSwordReleased(WandIce __instance, string? __state)
    {
        try
        {
            if (__state != null && __instance.spawnedSword == null)
                SkillEvent(__state, "WandCast", __instance.interact);
        }
        catch (Exception ex) { LogFailure("ice sword launch", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(WandIce), nameof(WandIce.OnShoot), typeof(int))]
    private static void IceSwordClientAim(WandIce __instance, out string? __state)
    {
        __state = null;
        try
        {
            if (VRNetworkManager.ClientOnline && !VRNetworkManager.ServerOnline) IceSwordAim(__instance, out __state);
        }
        catch (Exception ex) { LogFailure("client ice sword aim", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(WandIce), nameof(WandIce.OnShoot), typeof(int))]
    private static void IceSwordClientReleased(WandIce __instance, string? __state) =>
        IceSwordReleased(__instance, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(ElementalStaffOrb), nameof(ElementalStaffOrb.Shoot), typeof(Vector3), typeof(Vector3))]
    private static void StaffOrbAimed(ElementalStaffOrb __instance, out string? __state)
    {
        __state = null;
        try
        {
            // A network orb linked to a local prediction mirrors the same launch.
            if (__instance.follow != null && __instance.dummyOrb == null &&
                (__instance.ownerPlayer == null || __instance.ownerPlayer == InteractCharacter.PlayerInstance))
                __state = WeaponHand(__instance.staff?.interact);
        }
        catch (Exception ex) { LogFailure("staff orb aim", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(ElementalStaffOrb), nameof(ElementalStaffOrb.Shoot), typeof(Vector3), typeof(Vector3))]
    private static void StaffOrbReleased(ElementalStaffOrb __instance, string? __state)
    {
        try
        {
            if (__state != null && __instance.follow == null && __instance.staff?.interact != null)
                SkillEvent(__state, "WandCast", __instance.staff.interact);
        }
        catch (Exception ex) { LogFailure("staff orb release", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ElementalStaff), nameof(ElementalStaff.ChangeElement), typeof(ElementType))]
    private static void StaffElementChanging(ElementalStaff __instance, ElementType __0, out string? __state)
    {
        __state = null;
        try { if (__instance.currentState != __0) __state = WeaponHand(__instance.interact); }
        catch (Exception ex) { LogFailure("staff element capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(ElementalStaff), nameof(ElementalStaff.ChangeElement), typeof(ElementType))]
    private static void StaffElementChanged(ElementalStaff __instance, ElementType __0, string? __state)
    {
        try
        {
            if (__state != null && __instance.currentState == __0)
                PublishEvent(__state + "StaffElementChange", ItemName(__instance.interact) + " element=" + __0);
        }
        catch (Exception ex) { LogFailure("staff element change", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(ElementalStaffState), nameof(ElementalStaffState.OnKnockGroundSuccess), typeof(Vector3), typeof(InteractCharacter))]
    private static void StaffEmpowering(ElementalStaffState __instance, InteractCharacter __1, out string? __state)
    {
        __state = null;
        try
        {
            if (__1 != null && __1 == InteractCharacter.PlayerInstance &&
                (!__instance.enhancedPlayerSet || __instance.enhancedPlayer != __1))
                __state = WeaponHand(__instance.staff?.interact);
        }
        catch (Exception ex) { LogFailure("staff empower capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(ElementalStaffState), nameof(ElementalStaffState.OnKnockGroundSuccess), typeof(Vector3), typeof(InteractCharacter))]
    private static void StaffEmpowered(ElementalStaffState __instance, InteractCharacter __1, string? __state)
    {
        try
        {
            if (__state != null && __instance.enhancedPlayerSet && __instance.enhancedPlayer == __1)
                SkillEvent(__state, "StaffEmpower", __instance.staff.interact);
        }
        catch (Exception ex) { LogFailure("staff empowered", ex); }
    }
}
