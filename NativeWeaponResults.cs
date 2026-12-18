using System;
using CrossLink;
using CrossLink.Network;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private enum WeaponResultMark { Dash, Saber, Excalibur, Shadow, WindBlade, LightSaber, IceStab }
    private readonly record struct WeaponResultState(string? Side, InteractBase? Item, double Before, InteractCharacter? Dasher);
    private static double ReadWeaponResult(InteractTrigger trigger, WeaponResultMark mark, InteractCharacter? dasher)
    {
        switch (mark)
        {
            case WeaponResultMark.Dash:
                return dasher!.dashActId;
            case WeaponResultMark.Saber:
                return trigger.Cast<SwordSaber>().scaleActId;
            case WeaponResultMark.Excalibur:
                return trigger.Cast<Excalibur>().bladePlusActive ? 1 : 0;
            case WeaponResultMark.Shadow:
                var shadow = trigger.Cast<Fademoon>();
                return (shadow.IsSKillActivate ? 1 : 0) | (shadow.Dashing ? 2 : 0);
            case WeaponResultMark.WindBlade:
                return trigger.Cast<SwordWind>().slashActive ? 1 : 0;
            case WeaponResultMark.LightSaber:
                return trigger.Cast<MageSlayer>().lightSabers.Count;
            case WeaponResultMark.IceStab:
                return trigger.Cast<SwordIce>().breakActId;
            default: throw new ArgumentOutOfRangeException(nameof(mark));
        }
    }

    private static WeaponResultState BeforeWeaponResult(InteractTrigger trigger, WeaponResultMark mark)
    {
        try
        {
            var item = trigger.interact;
            var side = WeaponHand(item);
            if (side == null) return default;
            var dasher = mark == WeaponResultMark.Dash ? item.GetPrimaryHand().character : null;
            return new(side, item, ReadWeaponResult(trigger, mark, dasher), dasher);
        }
        catch (Exception ex) { LogFailure("capture " + mark, ex); return default; }
    }

    private static void AfterWeaponResult(InteractTrigger trigger, WeaponResultMark mark, WeaponResultState before)
    {
        if (before.Side == null || before.Item == null) return;
        try
        {
            double now = ReadWeaponResult(trigger, mark, before.Dasher);
            bool released = mark switch
            {
                WeaponResultMark.Dash or WeaponResultMark.Saber or WeaponResultMark.IceStab => now >= 0 && now != before.Before,
                WeaponResultMark.Excalibur or WeaponResultMark.WindBlade => before.Before == 0 && now == 1,
                WeaponResultMark.Shadow => (((int)now & ~(int)before.Before) & 3) != 0,
                WeaponResultMark.LightSaber => now > before.Before,
                _ => false
            };
            if (released) SkillEvent(before.Side, "WeaponSkillRelease", before.Item);
        }
        catch (Exception ex) { LogFailure("confirm " + mark, ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DaggerDash), "UpdateSkill", new Type[0])]
    private static void DaggerDashResultStarted(DaggerDash __instance, out WeaponResultState __state)
        => __state = BeforeWeaponResult(__instance, WeaponResultMark.Dash);

    [HarmonyPostfix, HarmonyPatch(typeof(DaggerDash), "UpdateSkill", new Type[0])]
    private static void DaggerDashResultFinished(DaggerDash __instance, WeaponResultState __state)
        => AfterWeaponResult(__instance, WeaponResultMark.Dash, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(DemonSaber), "DoScale", typeof(bool))]
    private static void DemonSaberResultStarted(DemonSaber __instance, bool __0, out WeaponResultState __state)
        => __state = !__0 ? default : BeforeWeaponResult(__instance, WeaponResultMark.Saber);

    [HarmonyPostfix, HarmonyPatch(typeof(DemonSaber), "DoScale", typeof(bool))]
    private static void DemonSaberResultFinished(DemonSaber __instance, WeaponResultState __state)
        => AfterWeaponResult(__instance, WeaponResultMark.Saber, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(SwordSaber), "DoScale", typeof(bool))]
    private static void SwordSaberResultStarted(SwordSaber __instance, bool __0, out WeaponResultState __state)
        => __state = !__0 ? default : BeforeWeaponResult(__instance, WeaponResultMark.Saber);

    [HarmonyPostfix, HarmonyPatch(typeof(SwordSaber), "DoScale", typeof(bool))]
    private static void SwordSaberResultFinished(SwordSaber __instance, WeaponResultState __state)
        => AfterWeaponResult(__instance, WeaponResultMark.Saber, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(Excalibur), "LocalSetBladePlus", typeof(bool))]
    private static void ExcaliburResultStarted(Excalibur __instance, bool __0, out WeaponResultState __state)
        => __state = !__0 ? default : BeforeWeaponResult(__instance, WeaponResultMark.Excalibur);

    [HarmonyPostfix, HarmonyPatch(typeof(Excalibur), "LocalSetBladePlus", typeof(bool))]
    private static void ExcaliburResultFinished(Excalibur __instance, WeaponResultState __state)
        => AfterWeaponResult(__instance, WeaponResultMark.Excalibur, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(Fademoon), "DoOpenSkill", new Type[0])]
    private static void FademoonResultStarted(Fademoon __instance, out WeaponResultState __state)
        => __state = BeforeWeaponResult(__instance, WeaponResultMark.Shadow);

    [HarmonyPostfix, HarmonyPatch(typeof(Fademoon), "DoOpenSkill", new Type[0])]
    private static void FademoonResultFinished(Fademoon __instance, WeaponResultState __state)
        => AfterWeaponResult(__instance, WeaponResultMark.Shadow, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(SpearSprint), "OpenSkill", typeof(AttachObj))]
    private static void SpearSprintResultStarted(SpearSprint __instance, AttachObj __0,
        out (float Start, bool WasOpen, InteractHand? Hand) __state)
    {
        __state = default;
        try { if (__0 != null && __0.interact == __instance.interact) __state = (__instance.startTime, __instance.opened, __0.attachedHand); }
        catch (Exception ex) { LogFailure("sprint spear capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(SpearSprint), "OpenSkill", typeof(AttachObj))]
    private static void SpearSprintResultFinished(SpearSprint __instance, (float Start, bool WasOpen, InteractHand? Hand) __state)
    {
        try
        {
            if (!__instance.opened || (__state.WasOpen && __instance.startTime == __state.Start) ||
                ArmNativeTool(__instance, __state.Hand) is not { } use) return;
            SkillEvent(use.Side, "WeaponSkillRelease", use.Item);
        }
        catch (Exception ex) { LogFailure("sprint spear start", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(SpearSprint), nameof(SpearSprint.CloseSkill))]
    private static void SpearSprintClosed(SpearSprint __instance) => ForgetNativeTool(__instance);

    [HarmonyPrefix, HarmonyPatch(typeof(SwordWind), "set_slashActive", typeof(bool))]
    private static void SwordWindResultStarted(SwordWind __instance, bool __0, out WeaponResultState __state)
        => __state = !__0 ? default : BeforeWeaponResult(__instance, WeaponResultMark.WindBlade);

    [HarmonyPostfix, HarmonyPatch(typeof(SwordWind), "set_slashActive", typeof(bool))]
    private static void SwordWindResultFinished(SwordWind __instance, WeaponResultState __state)
        => AfterWeaponResult(__instance, WeaponResultMark.WindBlade, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(MageSlayer), "SummonLightSaberInit", typeof(JointSlot), typeof(FlyObject))]
    private static void MageSlayerResultStarted(MageSlayer __instance, out WeaponResultState __state)
        => __state = BeforeWeaponResult(__instance, WeaponResultMark.LightSaber);

    [HarmonyPostfix, HarmonyPatch(typeof(MageSlayer), "SummonLightSaberInit", typeof(JointSlot), typeof(FlyObject))]
    private static void MageSlayerResultFinished(MageSlayer __instance, WeaponResultState __state)
        => AfterWeaponResult(__instance, WeaponResultMark.LightSaber, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(SwordIce), "OnStab", typeof(StabObject.StabInfo))]
    private static void SwordIceResultStarted(SwordIce __instance, out WeaponResultState __state)
        => __state = BeforeWeaponResult(__instance, WeaponResultMark.IceStab);

    [HarmonyPostfix, HarmonyPatch(typeof(SwordIce), "OnStab", typeof(StabObject.StabInfo))]
    private static void SwordIceResultFinished(SwordIce __instance, WeaponResultState __state)
        => AfterWeaponResult(__instance, WeaponResultMark.IceStab, __state);

    [HarmonyPrefix, HarmonyPatch(typeof(GunStorm), nameof(GunStorm.PlayShootAction), new Type[0])]
    private static void StormShotStarted(GunStorm __instance, out GunHands __state)
    {
        __state = GunHands.None;
        try { if (__instance.interact != null) __state = GunHoldingHands(__instance.interact); }
        catch (Exception ex) { LogFailure("storm gun hand", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(GunStorm), nameof(GunStorm.PlayShootAction), new Type[0])]
    private static void StormShotFinished(GunStorm __instance, FlyObject __result, GunHands __state)
    {
        try
        {
            if (__result != null) ReportGunFire(__instance.interact, "StormGunFire", __state);
        }
        catch (Exception ex) { LogFailure("storm gun shot", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(LimitsGreatsword), nameof(LimitsGreatsword.RecordLastShotBullet), typeof(LimitsGreatswordBullet))]
    private static void BloodBulletStarted(LimitsGreatsword __instance, LimitsGreatswordBullet __0, out string? __state)
    {
        __state = null;
        try
        {
            if (__0 != null && (__instance.lastShotBullet != __0 || __instance.lastShotBulletSpawnId != __0.SpawnId))
                __state = WeaponHand(__instance.interact);
        }
        catch (Exception ex) { LogFailure("blood bullet hand", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(LimitsGreatsword), nameof(LimitsGreatsword.RecordLastShotBullet), typeof(LimitsGreatswordBullet))]
    private static void BloodBulletFinished(LimitsGreatsword __instance, LimitsGreatswordBullet __0, string? __state)
    {
        try
        {
            if (__state != null && __0 != null && __instance.lastShotBullet == __0 && __instance.lastShotBulletSpawnId == __0.SpawnId)
                SkillEvent(__state, "WeaponSkillRelease", __instance.interact);
        }
        catch (Exception ex) { LogFailure("blood bullet result", ex); }
    }

    [ThreadStatic] private static WeaponVolley? currentWeaponVolley;

    private sealed class WeaponVolley
    {
        internal WeaponVolley? Parent;
        internal InteractBase? Item;
        internal string? Side;
        internal string? First;
        internal string? Second;
        internal bool IsKatana;
        internal bool Spawned;
    }

    private static void BeginWeaponVolley(InteractTrigger trigger, out WeaponVolley state)
    {
        state = new WeaponVolley { Parent = currentWeaponVolley };
        currentWeaponVolley = state;
        try
        {
            state.Item = trigger.interact;
            state.Side = WeaponHand(state.Item);
            if (state.Side == null) return;
            var katana = trigger.TryCast<KatanaSlash>();
            if (katana != null)
            {
                state.IsKatana = true;
                state.First = katana.flyObj;
                state.Second = katana.enhanceFlyObj;
            }
            else
            {
                state.First = SpearThunder.FlyObj;
            }
        }
        catch (Exception ex) { LogFailure("weapon volley hand", ex); }
    }

    private static void EndWeaponVolley(WeaponVolley? state, Exception? error)
    {
        if (state == null || !ReferenceEquals(currentWeaponVolley, state)) return;
        currentWeaponVolley = state.Parent;
        try
        {
            if (error != null || !state.Spawned || state.Item == null || state.Side == null) return;
            if (state.Parent != null && state.Parent.IsKatana == state.IsKatana && state.Parent.Item == state.Item)
            {
                state.Parent.Spawned = true;
                return;
            }
            SkillEvent(state.Side, "WeaponSkillRelease", state.Item);
        }
        catch (Exception ex) { LogFailure("weapon volley result", ex); }
    }

    private static void RecordWeaponVolley(InteractBase? owner, string projectileName, FlyObject? projectile)
    {
        try
        {
            var volley = currentWeaponVolley;
            if (volley?.Side != null && owner == volley.Item && projectile != null && !string.IsNullOrEmpty(projectileName)
                && (projectileName == volley.First || projectileName == volley.Second))
                volley.Spawned = true;
        }
        catch (Exception ex) { LogFailure("weapon volley projectile", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(FlyObject), nameof(FlyObject.CreateFlyObj), typeof(string), typeof(InteractBase),
        typeof(Vector3), typeof(Vector3), typeof(float), typeof(string))]
    private static void NativeVolleyProjectile(InteractBase __1, string __0, FlyObject __result)
    {
        if (currentWeaponVolley != null) RecordWeaponVolley(__1, __0, __result);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractTrigger), nameof(InteractTrigger.NetworkCreateFlyObj), typeof(string), typeof(Vector3),
        typeof(Vector3), typeof(float), typeof(Il2CppSystem.Nullable<Vector3>), typeof(FoSpawnStates))]
    private static void NetworkVolleyProjectile(InteractTrigger __instance, string __0, FlyObject __result)
    {
        if (currentWeaponVolley == null) return;
        try { RecordWeaponVolley(__instance.interact, __0, __result); }
        catch (Exception ex) { LogFailure("network weapon volley", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(KatanaSlash), nameof(KatanaSlash.CloseSkill), new Type[0])]
    private static void KatanaSlashCloseSkillVolleyStarted(KatanaSlash __instance, out WeaponVolley __state) => BeginWeaponVolley(__instance, out __state);

    [HarmonyFinalizer, HarmonyPatch(typeof(KatanaSlash), nameof(KatanaSlash.CloseSkill), new Type[0])]
    private static void KatanaSlashCloseSkillVolleyFinished(WeaponVolley? __state, Exception? __exception) => EndWeaponVolley(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(SpearThunder), nameof(SpearThunder.OnActivateBegin), new Type[0])]
    private static void SpearThunderOnActivateBeginVolleyStarted(SpearThunder __instance, out WeaponVolley __state) => BeginWeaponVolley(__instance, out __state);

    [HarmonyFinalizer, HarmonyPatch(typeof(SpearThunder), nameof(SpearThunder.OnActivateBegin), new Type[0])]
    private static void SpearThunderOnActivateBeginVolleyFinished(WeaponVolley? __state, Exception? __exception) => EndWeaponVolley(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(SpearThunder), nameof(SpearThunder.ApplyEffectOnFC), typeof(FullCharacterControl))]
    private static void SpearThunderApplyEffectOnFCVolleyStarted(SpearThunder __instance, out WeaponVolley __state) => BeginWeaponVolley(__instance, out __state);

    [HarmonyFinalizer, HarmonyPatch(typeof(SpearThunder), nameof(SpearThunder.ApplyEffectOnFC), typeof(FullCharacterControl))]
    private static void SpearThunderApplyEffectOnFCVolleyFinished(WeaponVolley? __state, Exception? __exception) => EndWeaponVolley(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(SpearThunder), nameof(SpearThunder.ApplyEffectOnCharacter), typeof(InteractCharacter))]
    private static void SpearThunderApplyEffectOnCharacterVolleyStarted(SpearThunder __instance, out WeaponVolley __state) => BeginWeaponVolley(__instance, out __state);

    [HarmonyFinalizer, HarmonyPatch(typeof(SpearThunder), nameof(SpearThunder.ApplyEffectOnCharacter), typeof(InteractCharacter))]
    private static void SpearThunderApplyEffectOnCharacterVolleyFinished(WeaponVolley? __state, Exception? __exception) => EndWeaponVolley(__state, __exception);

    private enum SpecialContact { MindControl, ScabbardPower, Rapier, Mace, Shadow, Eject }

    private sealed class SpecialContactScope
    {
        internal SpecialContactScope? Parent;
        internal SpecialContact Kind;
        internal InteractTrigger? Trigger;
        internal InteractBase? Item;
        internal string? Side;
        internal int Before;
        internal bool Complete;
    }

    [ThreadStatic] private static SpecialContactScope? activeSpecialContact;

    private static SpecialContactScope OpenSpecialContact(InteractTrigger trigger, SpecialContact kind, AttachObj? attach = null)
    {
        var state = new SpecialContactScope { Parent = activeSpecialContact, Trigger = trigger, Kind = kind };
        activeSpecialContact = state;
        try
        {
            state.Item = trigger.interact;
            state.Side = attach != null ? SkillSide(state.Item, attach) : WeaponHand(state.Item);
            if (state.Side == null) return state;
            switch (kind)
            {
                case SpecialContact.MindControl: state.Before = trigger.Cast<DaggerMind>().controlList.Count; break;
                case SpecialContact.ScabbardPower: state.Before = trigger.Cast<ExcaliburScabbard>().inEnhanceMode ? 1 : 0; break;
                case SpecialContact.Rapier: state.Before = state.Item.GetStabObject().GetStabingCount(); break;
            }
        }
        catch (Exception ex) { state.Side = null; LogFailure("capture " + kind, ex); }
        return state;
    }

    private static void CloseSpecialContact(SpecialContactScope? state, Exception? error)
    {
        if (state == null || !ReferenceEquals(activeSpecialContact, state)) return;
        activeSpecialContact = state.Parent;
        if (error != null || state.Side == null || state.Item == null || state.Trigger == null) return;
        try
        {
            bool released = state.Kind switch
            {
                SpecialContact.MindControl => state.Trigger.Cast<DaggerMind>().controlList.Count > state.Before,
                SpecialContact.ScabbardPower => state.Before == 0 && state.Trigger.Cast<ExcaliburScabbard>().inEnhanceMode,
                SpecialContact.Rapier => state.Complete || (state.Before > 0 && state.Item.GetStabObject().GetStabingCount() < state.Before),
                _ => state.Complete
            };
            if (released) SkillEvent(state.Side, "WeaponSkillRelease", state.Item);
        }
        catch (Exception ex) { LogFailure("confirm " + state.Kind, ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(WeaponFlyObjBase), nameof(WeaponFlyObjBase.PlayShootAction), new Type[0])]
    private static void MarkRapierProjectile(WeaponFlyObjBase __instance, FlyObject __result)
    {
        if (activeSpecialContact is not { Kind: SpecialContact.Rapier, Side: not null } state) return;
        try { if (state.Trigger == __instance && __result != null) state.Complete = true; }
        catch (Exception ex) { LogFailure("rapier projectile", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(PhysicsUnit), nameof(PhysicsUnit.QueryLogicTargetInRadiusTemp), typeof(Vector3), typeof(float))]
    private static void MarkMaceSlam(float __1, Il2CppSystem.Collections.Generic.List<PhysicsUnit> __result)
    {
        if (activeSpecialContact is not { Kind: SpecialContact.Mace, Side: not null } state) return;
        try { if (__result != null && state.Trigger!.Cast<MaceStrong>().hitGroundRadius == __1) state.Complete = true; }
        catch (Exception ex) { LogFailure("mace ground area", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(SpearReturn), nameof(SpearReturn.ExplodeShadow), typeof(string))]
    private static void ShadowExplosionStarted(SpearReturn __instance, out SpecialContactScope? __state)
    {
        __state = null;
        if (activeSpecialContact is not { Kind: SpecialContact.Shadow, Side: not null } state) return;
        try
        {
            var origin = state.Trigger!.Cast<SpearReturn>();
            if (__instance.ShadowOn && (origin == __instance || (origin.Pool != null && origin.Pool == __instance.Pool)))
                __state = state;
        }
        catch (Exception ex) { LogFailure("spear shadow", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(SpearReturn), nameof(SpearReturn.ExplodeShadow), typeof(string))]
    private static void ShadowExplosionFinished(SpecialContactScope? __state)
    {
        if (__state != null) __state.Complete = true;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Excalibur), nameof(Excalibur.ActivatePopEffect), new Type[0])]
    private static void MarkScabbardEject(Excalibur __instance)
    {
        if (activeSpecialContact is not { Kind: SpecialContact.Eject, Side: not null } state) return;
        try { if (__instance == state.Trigger) state.Complete = true; }
        catch (Exception ex) { LogFailure("Excalibur eject", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(SpearReturn), nameof(SpearReturn.OnThrown), typeof(InteractHand), typeof(Vector3), typeof(Vector3))]
    private static void ReturnSpearThrowStarted(SpearReturn __instance, InteractHand __0, out string? __state)
    {
        __state = null;
        try { if (__0 != null && __instance.CurrentState != SpearReturn.State.Thrown) __state = LocalHandPrefix(__0); }
        catch (Exception ex) { LogFailure("return spear throw hand", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(SpearReturn), nameof(SpearReturn.OnThrown), typeof(InteractHand), typeof(Vector3), typeof(Vector3))]
    private static void ReturnSpearThrowFinished(SpearReturn __instance, string? __state)
    {
        try
        {
            if (__state != null && __instance.CurrentState == SpearReturn.State.Thrown)
                SkillEvent(__state, "WeaponSkillRelease", __instance.interact);
        }
        catch (Exception ex) { LogFailure("return spear throw", ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DaggerMind), nameof(DaggerMind.OnActivateBegin), new Type[0])]
    private static void DaggerMindOnActivateBeginContactStarted(DaggerMind __instance, out SpecialContactScope __state)
        => __state = OpenSpecialContact(__instance, SpecialContact.MindControl);

    [HarmonyFinalizer, HarmonyPatch(typeof(DaggerMind), nameof(DaggerMind.OnActivateBegin), new Type[0])]
    private static void DaggerMindOnActivateBeginContactFinished(SpecialContactScope? __state, Exception? __exception)
        => CloseSpecialContact(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(DaggerMind), nameof(DaggerMind.OnStabEnter), typeof(StabObject.StabInfo))]
    private static void DaggerMindOnStabEnterContactStarted(DaggerMind __instance, out SpecialContactScope __state)
        => __state = OpenSpecialContact(__instance, SpecialContact.MindControl);

    [HarmonyFinalizer, HarmonyPatch(typeof(DaggerMind), nameof(DaggerMind.OnStabEnter), typeof(StabObject.StabInfo))]
    private static void DaggerMindOnStabEnterContactFinished(SpecialContactScope? __state, Exception? __exception)
        => CloseSpecialContact(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(ExcaliburScabbard), nameof(ExcaliburScabbard.EnterEnhanceMode), new Type[0])]
    private static void ExcaliburScabbardEnterEnhanceModeContactStarted(ExcaliburScabbard __instance, out SpecialContactScope __state)
        => __state = OpenSpecialContact(__instance, SpecialContact.ScabbardPower);

    [HarmonyFinalizer, HarmonyPatch(typeof(ExcaliburScabbard), nameof(ExcaliburScabbard.EnterEnhanceMode), new Type[0])]
    private static void ExcaliburScabbardEnterEnhanceModeContactFinished(SpecialContactScope? __state, Exception? __exception)
        => CloseSpecialContact(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(RapierLight), nameof(RapierLight.UpdateSkill), new Type[0])]
    private static void RapierLightUpdateSkillContactStarted(RapierLight __instance, out SpecialContactScope __state)
        => __state = OpenSpecialContact(__instance, SpecialContact.Rapier);

    [HarmonyFinalizer, HarmonyPatch(typeof(RapierLight), nameof(RapierLight.UpdateSkill), new Type[0])]
    private static void RapierLightUpdateSkillContactFinished(SpecialContactScope? __state, Exception? __exception)
        => CloseSpecialContact(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(MaceStrong), nameof(MaceStrong.OnCollisionEnter), typeof(Collision))]
    private static void MaceStrongOnCollisionEnterContactStarted(MaceStrong __instance, out SpecialContactScope __state)
        => __state = OpenSpecialContact(__instance, SpecialContact.Mace);

    [HarmonyFinalizer, HarmonyPatch(typeof(MaceStrong), nameof(MaceStrong.OnCollisionEnter), typeof(Collision))]
    private static void MaceStrongOnCollisionEnterContactFinished(SpecialContactScope? __state, Exception? __exception)
        => CloseSpecialContact(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(SpearReturn), nameof(SpearReturn.OpenSkill), typeof(AttachObj))]
    private static void SpearReturnOpenSkillContactStarted(SpearReturn __instance, AttachObj __0, out SpecialContactScope __state)
        => __state = OpenSpecialContact(__instance, SpecialContact.Shadow, __0);

    [HarmonyFinalizer, HarmonyPatch(typeof(SpearReturn), nameof(SpearReturn.OpenSkill), typeof(AttachObj))]
    private static void SpearReturnOpenSkillContactFinished(SpecialContactScope? __state, Exception? __exception)
        => CloseSpecialContact(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(Excalibur), nameof(Excalibur.OpenSkill), typeof(AttachObj))]
    private static void ExcaliburOpenSkillContactStarted(Excalibur __instance, AttachObj __0, out SpecialContactScope __state)
        => __state = OpenSpecialContact(__instance, SpecialContact.Eject, __0);

    [HarmonyFinalizer, HarmonyPatch(typeof(Excalibur), nameof(Excalibur.OpenSkill), typeof(AttachObj))]
    private static void ExcaliburOpenSkillContactFinished(SpecialContactScope? __state, Exception? __exception)
        => CloseSpecialContact(__state, __exception);
}
