using System;
using CrossLink;
using HarmonyLib;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private const string LuaReportKey = "__BattleTalentTrueGear_Report_v1";
    private static XLua.LuaEnv? spellEnvironment;
    private static XLua.LuaTable? spellRoutes;
    private static System.Collections.Generic.List<Il2CppSystem.Action<InteractBase>>? spellCallbacks;

    [Flags]
    private enum GunHands { None = 0, Left = 1, Right = 2 }

    private static InteractBase? FirearmGrip(InteractHand? hand, InteractBase gun)
    {
        if (hand == null) return null;
        var item = HeldItem(hand);
        if (item != null || !hand.fingerGrabBuilt) return item;
        var body = hand.GetFingerGrabObj();
        if (body == null) return null;
        if (body == gun.rb) return gun;
        // Movable gun parts can have their own rigidbody. A nested item belongs to its own grip.
        return FingerGripUnit(body)?.TryCast<InteractBase>() ?? body.GetComponentInParent<InteractBase>(true);
    }

    private static GunHands GunHoldingHands(InteractBase gun)
    {
        var left = HandOnSide("LeftHand");
        var right = HandOnSide("RightHand");
        var leftItem = FirearmGrip(left, gun);
        var rightItem = FirearmGrip(right, gun);
        var hands = (leftItem == gun ? GunHands.Left : GunHands.None) |
                    (rightItem == gun ? GunHands.Right : GunHands.None);
        if (hands != GunHands.Left && hands != GunHands.Right) return hands;
        var support = hands == GunHands.Left ? right : left;
        var supportItem = hands == GunHands.Left ? rightItem : leftItem;
        if (support == null || supportItem != null || support.fingerGrabBuilt) return hands;
        try
        {
            bool holding = false;
            var grips = gun.attachList;
            for (int i = 0; grips != null && i < grips.Length; ++i)
            {
                var grip = grips[i];
                if (grip != null && grip.interact == gun && grip.attachedHand == support)
                {
                    holding = true;
                    break;
                }
            }
            if (!holding && ItemName(gun) == "ShotGun")
            {
                // The pump sets its own hand pose and joint without attaching the second hand to the gun.
                var script = gun.GetInteractTrigger()?.TryCast<InteractTriggerX>()?.script?.self;
                var stock = script?["foreststock"]?.TryCast<LuaBehaviour>()?.script?.self;
                holding = stock?["isPulling"]?.Unbox<bool>() == true &&
                          stock["usingHand"]?.TryCast<InteractHand>() == support;
            }
            if (holding) hands |= hands == GunHands.Left ? GunHands.Right : GunHands.Left;
        }
        catch (Exception ex) { LogFailure("gun support grip", ex); }
        return hands;
    }

    private static void ReportGunFire(InteractBase gun, string suffix, GunHands? atShot = null)
    {
        if (gun == null) return;
        var hands = atShot ?? GunHoldingHands(gun);
        if ((hands & GunHands.Left) != 0) SkillEvent("LeftHand", suffix, gun);
        if ((hands & GunHands.Right) != 0) SkillEvent("RightHand", suffix, gun);
    }

    private static void ReportScriptAction(InteractBase item, string suffix, string? operatingHand = null, bool sustained = false)
    {
        try
        {
            if (item == null || spellEnvironment == null) return;
            if (suffix is "PistolFire" or "ShotgunFire" or "LaserFire" or "ElementalGunFire" or "LauncherFire" or "CrossbowLaunch" ||
                (suffix == "WeaponSkillRelease" && ItemName(item) == "HammerBlaster"))
            {
                ReportGunFire(item, suffix);
                return;
            }
            string? side;
            if (ItemName(item).StartsWith("Spell_", StringComparison.Ordinal))
            {
                var slot = item.mountedSlot;
                var hand = item.GetSlotHand();
                side = slot != null && slot.mountedItem == item && hand != null && slot.body == hand.character
                    ? LocalHandPrefix(hand) : null;
            }
            else
            {
                side = WeaponHand(item);
            }
            if (side == null) return;
            if (sustained)
            {
                var hand = HandOnSide(operatingHand ?? side);
                if (hand == null || !NativeSkillAlive(hand.character)) return;
                SustainedSkillEvent(operatingHand ?? side, suffix, item);
            }
            else SkillEvent(operatingHand ?? side, suffix, item);
        }
        catch (Exception ex) { LogFailure("Lua action " + suffix, ex); }
    }

    private static void BindScriptActions(XLua.LuaEnv env)
    {
        if (spellEnvironment?.Pointer == env.Pointer) return;
        var routes = env.NewTable();
        var callbacks = new System.Collections.Generic.List<Il2CppSystem.Action<InteractBase>>();
        try
        {
            void Register(string key, string suffix, string? operatingHand = null, bool sustained = false)
            {
                // The game already instantiates this exact IL2CPP delegate for InteractBase.EnhanceEvent.
                var callback = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<InteractBase>>(
                    new System.Action<InteractBase>(item => ReportScriptAction(item, suffix, operatingHand, sustained))) ?? throw new InvalidOperationException("XLua callback conversion failed");
                callbacks.Add(callback);
                routes[key] = callback;
            }
            foreach (var suffix in ScriptObservations.Suffixes)
                Register(suffix, suffix);
            foreach (var suffix in ScriptObservations.SustainedSuffixes)
            {
                Register("__pulse" + suffix, suffix, sustained: true);
                Register("__pulseLeft" + suffix, suffix, "LeftHand", sustained: true);
                Register("__pulseRight" + suffix, suffix, "RightHand", sustained: true);
            }
            Register("__leftStretch", "WeaponSkillRelease", "LeftHand");
            Register("__rightStretch", "WeaponSkillRelease", "RightHand");
            // The scripts validate the hand operating a pump or string against the local holder's hands.
            Register("__leftPumpBack", "PumpStroke", "LeftHand");
            Register("__rightPumpBack", "PumpStroke", "RightHand");
            Register("__leftPump", "WeaponReload", "LeftHand");
            Register("__rightPump", "WeaponReload", "RightHand");
            Register("__leftDraw", "BowDraw", "LeftHand");
            Register("__rightDraw", "BowDraw", "RightHand");
            Register("__leftNock", "ArrowNock", "LeftHand");
            Register("__rightNock", "ArrowNock", "RightHand");
            env.Global[LuaReportKey] = routes;
        }
        catch { routes.Dispose(); throw; }
        // Probe the complete XLua userdata -> IL2CPP delegate -> managed trampoline with a null reference.
        // No game action is dispatched. A nil-marshalling failure is diagnostic only.
        try
        {
            bool reached = false;
            var probe = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<InteractBase>>(
                new System.Action<InteractBase>(_ => reached = true));
            if (probe != null)
            {
                routes["__probe"] = probe;
                try { env.DoString("local r=rawget(_G,'__BattleTalentTrueGear_Report_v1'); r.__probe(nil)", "BattleTalent_TrueGear.bind", null); }
                finally { routes["__probe"] = null; }
            }
            if (reached)
                logger?.LogInfo("TrueGear XLua action callback verified.");
            else
                LogFailure("probe XLua action callback", new InvalidOperationException("The Lua delegate did not call back."));
        }
        catch (Exception ex) { LogFailure("probe XLua action callback", ex); }
        spellEnvironment = env;
        spellRoutes = routes;
        spellCallbacks = callbacks;
    }

    private static void ForgetScriptActions()
    {
        var env = spellEnvironment;
        spellEnvironment = null;
        var routes = spellRoutes;
        spellRoutes = null;
        spellCallbacks = null;
        try { if (env != null) env.Global[LuaReportKey] = null; }
        catch (Exception ex) { LogFailure("remove Lua actions", ex); }
        try { routes?.Dispose(); }
        catch (Exception ex) { LogFailure("dispose Lua actions", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(XLuaMgr), nameof(XLuaMgr.CustomLoader),
        new[] { typeof(string) }, new[] { ArgumentType.Ref })]
    private static void ObserveScriptLoad(XLuaMgr __instance, string __0,
        ref Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte> __result)
    {
        try
        {
            if (__result == null) return;
            var name = ScriptObservations.ModuleName(__0);
            if (name == null) return;
            byte[]? bytes = ScriptObservations.Rewrite(name, __result);
            if (bytes == null)
            {
                LogFailure("verify Lua " + name, new InvalidOperationException("The game script hash differs from this release."));
                return;
            }
            var env = __instance.env;
            if (env == null) return;
            BindScriptActions(env);
            __result = bytes;
            logger?.LogDebug("TrueGear observed Lua module " + name);
        }
        catch (Exception ex) { LogFailure("observe Lua module " + __0, ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(XLuaMgr), nameof(XLuaMgr.Dispose), new Type[0])]
    private static void OnSpellEnvironmentDisposing(XLuaMgr __instance)
    {
        try
        {
            if (__instance.env?.Pointer == spellEnvironment?.Pointer) ForgetScriptActions();
        }
        catch (Exception ex) { LogFailure("Lua shutdown", ex); }
    }


    private sealed class NativeSkillUse
    {
        internal InteractHand Hand = null!;
        internal InteractBase Item = null!;
        internal string Side = "";
        internal FlyingKnivesControl? Control;
        internal InteractTrigger? Tool;
        internal AttachObj? Grip;
    }

    // A hand may operate its mounted spell and a physically held tool independently.
    private static readonly NativeSkillUse?[] knifeUses = new NativeSkillUse?[2];
    private static readonly NativeSkillUse?[] toolUses = new NativeSkillUse?[2];

    private static void ClearNativeSkillPulses()
    {
        Array.Clear(knifeUses, 0, knifeUses.Length);
        Array.Clear(toolUses, 0, toolUses.Length);
    }

    private static bool NativeSkillAlive(InteractCharacter? player) =>
        player != null && player.IsInitFin && player.attr?.hp is { } hp && hp.BaseValue > 0;

    private static bool SameKnifeMount(NativeSkillUse use)
    {
        var control = use.Control;
        if (control == null || control.hand != use.Hand || use.Item == null || control.Gem?.interact != use.Item) return false;
        var slot = use.Item.mountedSlot;
        return slot != null && slot.mountedItem == use.Item && slot.body == use.Hand.character &&
            use.Item.GetSlotHand() == use.Hand && LocalHandPrefix(use.Hand) == use.Side;
    }

    private static NativeSkillUse? LocalKnifeUse(FlyingKnivesControl? control)
    {
        var hand = control?.hand;
        var item = control?.Gem?.interact;
        var side = LocalHandPrefix(hand);
        if (side == null || hand == null || item == null || ItemName(item) != "Spell_FlyingKnives") return null;
        var use = new NativeSkillUse { Hand = hand, Item = item, Side = side, Control = control };
        return SameKnifeMount(use) ? use : null;
    }

    private static void ConfirmKnifeOpen(FlyingKnivesFormation formation, bool success)
    {
        try
        {
            if (!success || UnityEngine.Time.timeScale <= 0 || LocalKnifeUse(formation.Control) is not { } use ||
                !NativeSkillAlive(use.Hand.character)) return;
            var (control, hand, side, item) = (use.Control, use.Hand, use.Side, use.Item);
            int index = side == "LeftHand" ? 0 : 1;
            if (knifeUses[index] is { } old && old.Control == control && old.Hand == hand && old.Item == item) return;
            if (knifeUses[1 - index]?.Control == control) knifeUses[1 - index] = null;
            knifeUses[index] = use;
            SkillEvent(side, "SpellCast", item);
        }
        catch (Exception ex) { LogFailure("flying-knives cast", ex); }
    }

    // These are formation activations. A later attack can launch independently of the activation.
    [HarmonyPostfix, HarmonyPatch(typeof(FlyingKnivesGaunletFormation), nameof(FlyingKnivesGaunletFormation.OpenSkill))]
    private static void KnifeGauntletOpened(FlyingKnivesGaunletFormation __instance, bool __result) => ConfirmKnifeOpen(__instance, __result);

    // Both formations dispatch their individual knife state changes synchronously, also on the owning client.
    // Scope the first confirmed launch to this volley so another cast can fire even before CloseSkill.
    private sealed class KnifeVolley
    {
        internal readonly KnifeVolley? Parent;
        internal readonly FlyingKnivesControl Control;
        internal readonly FlyingKnife.State Flight;
        internal bool Reported;
        internal KnifeVolley(KnifeVolley? parent, FlyingKnivesControl control, FlyingKnife.State flight) =>
            (Parent, Control, Flight) = (parent, control, flight);
    }

    [ThreadStatic] private static KnifeVolley? activeKnifeVolley;

    private static KnifeVolley? BeginKnifeVolley(FlyingKnivesFormation formation, FlyingKnife.State flight)
    {
        try { return activeKnifeVolley = new KnifeVolley(activeKnifeVolley, formation.Control, flight); }
        catch (Exception ex) { LogFailure("knife volley capture", ex); return null; }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(FlyingKnivesCurvedFormation), nameof(FlyingKnivesCurvedFormation.OpenSkill))]
    private static void CurvedVolleyStarted(FlyingKnivesCurvedFormation __instance, out KnifeVolley? __state) =>
        __state = BeginKnifeVolley(__instance, FlyingKnife.State.ShootThenSpin);

    [HarmonyFinalizer, HarmonyPatch(typeof(FlyingKnivesCurvedFormation), nameof(FlyingKnivesCurvedFormation.OpenSkill))]
    private static Exception? CurvedVolleyEnded(KnifeVolley? __state, Exception? __exception)
    {
        if (__state != null) activeKnifeVolley = __state.Parent;
        return __exception;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(FlyingKnivesSwordFormation), nameof(FlyingKnivesSwordFormation.EnhancedStab), typeof(UnityEngine.Vector3))]
    private static void SwordVolleyStarted(FlyingKnivesSwordFormation __instance, out KnifeVolley? __state) =>
        __state = BeginKnifeVolley(__instance, FlyingKnife.State.TriggerShoot);

    [HarmonyFinalizer, HarmonyPatch(typeof(FlyingKnivesSwordFormation), nameof(FlyingKnivesSwordFormation.EnhancedStab), typeof(UnityEngine.Vector3))]
    private static Exception? SwordVolleyEnded(KnifeVolley? __state, Exception? __exception) =>
        CurvedVolleyEnded(__state, __exception);

    [HarmonyPrefix, HarmonyPatch(typeof(FlyingKnife), nameof(FlyingKnife.LocalChangeState), typeof(FlyingKnife.State))]
    private static void KnifeFlightChanging(FlyingKnife __instance, FlyingKnife.State __0, out KnifeVolley? __state)
    {
        __state = null;
        try
        {
            if (activeKnifeVolley is { Reported: false } volley && __0 == volley.Flight &&
                __instance.CurrentState != __0 && __instance.Control == volley.Control) __state = volley;
        }
        catch (Exception ex) { LogFailure("knife flight capture", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(FlyingKnife), nameof(FlyingKnife.LocalChangeState), typeof(FlyingKnife.State))]
    private static void KnifeFlightChanged(FlyingKnife __instance, KnifeVolley? __state)
    {
        try
        {
            if (__state == null || __state.Reported || __instance.CurrentState != __state.Flight ||
                LocalKnifeUse(__state.Control) is not { } use) return;
            __state.Reported = true;
            SkillEvent(use.Side, "SpellCast", use.Item);
        }
        catch (Exception ex) { LogFailure("knife volley result", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(FlyingKnivesSpikeFormation), nameof(FlyingKnivesSpikeFormation.OpenSkill))]
    private static void KnifeDrillOpened(FlyingKnivesSpikeFormation __instance, bool __result) => ConfirmKnifeOpen(__instance, __result);

    [HarmonyPostfix, HarmonyPatch(typeof(FlyingKnivesShieldFormation), nameof(FlyingKnivesShieldFormation.OpenSkill))]
    private static void KnifeShieldOpened(FlyingKnivesShieldFormation __instance, bool __result) => ConfirmKnifeOpen(__instance, __result);

    [HarmonyPostfix, HarmonyPatch(typeof(FlyingKnivesSwordFormation), nameof(FlyingKnivesSwordFormation.OpenSkill))]
    private static void KnifeSwordOpened(FlyingKnivesSwordFormation __instance, bool __result) => ConfirmKnifeOpen(__instance, __result);

    private static void ForgetKnifeControl(FlyingKnivesControl control)
    {
        for (int i = 0; i < knifeUses.Length; i++)
            if (knifeUses[i]?.Control == control) knifeUses[i] = null;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(FlyingKnivesControl), nameof(FlyingKnivesControl.CloseSkill))]
    private static void KnifeInputClosed(FlyingKnivesControl __instance) => ForgetKnifeControl(__instance);

    [HarmonyPrefix, HarmonyPatch(typeof(FlyingKnivesControl), nameof(FlyingKnivesControl.LocalSetHand), typeof(InteractHand))]
    private static void KnifeBindingChanges(FlyingKnivesControl __instance, InteractHand __0)
    {
        try { if (__instance.hand != __0) ForgetKnifeControl(__instance); }
        catch (Exception ex) { LogFailure("flying-knives hand", ex); }
    }

    private static NativeSkillUse? ArmNativeTool(InteractTrigger tool, InteractHand? hand)
    {
        if (hand == null || UnityEngine.Time.timeScale <= 0 || !NativeSkillAlive(hand.character)) return null;
        var item = tool.interact;
        var side = LocalHandPrefix(hand);
        if (side == null || item == null || HeldItem(hand) != item) return null;
        int index = side == "LeftHand" ? 0 : 1;
        if (toolUses[index] is { } old && old.Tool == tool && old.Hand == hand && old.Item == item) return null;
        if (toolUses[1 - index]?.Tool == tool) toolUses[1 - index] = null;
        return toolUses[index] = new NativeSkillUse { Tool = tool, Item = item, Hand = hand, Grip = hand.attachTo,
            Side = side };
    }

    private static void ForgetNativeTool(InteractTrigger tool)
    {
        for (int i = 0; i < toolUses.Length; i++)
            if (toolUses[i]?.Tool == tool) toolUses[i] = null;
    }

    private static bool BlueFlameActive(BlueFireTorch torch)
    {
        var fire = torch.fireCollider;
        return torch.IsFireSourceActive && fire != null && fire.enabled && fire.gameObject.activeInHierarchy;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(BlueFireTorch), nameof(BlueFireTorch.OpenSkill), typeof(AttachObj))]
    private static void BlueFlameOpened(BlueFireTorch __instance, AttachObj __0)
    {
        try
        {
            if (__instance.opened && BlueFlameActive(__instance) && __0 != null && __0.interact == __instance.interact &&
                ArmNativeTool(__instance, __0.attachedHand) is { } use) SkillEvent(use.Side, "ItemUse", use.Item);
        }
        catch (Exception ex) { LogFailure("blue torch ignition", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(BlueFireTorch), nameof(BlueFireTorch.CloseSkill))]
    private static void BlueFlameClosed(BlueFireTorch __instance) => ForgetNativeTool(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.LateUpdate))]
    private static void ClearInvalidNativeSkillUses(InteractCharacter __instance)
    {
        if (toolUses[0] == null && toolUses[1] == null && knifeUses[0] == null && knifeUses[1] == null) return;
        try
        {
            if (__instance != InteractCharacter.PlayerInstance) return;
            if (!NativeSkillAlive(__instance)) { ClearNativeSkillPulses(); return; }
            for (int i = 0; i < toolUses.Length; i++)
            {
                var knife = knifeUses[i];
                if (knife != null && (knife.Hand == null || !SameKnifeMount(knife))) knifeUses[i] = null;
                var use = toolUses[i];
                if (use == null) continue;
                if (use.Hand == null || use.Hand.character != __instance || use.Tool == null || !use.Tool.opened ||
                    use.Item == null || HeldItem(use.Hand) != use.Item || LocalHandPrefix(use.Hand) != use.Side)
                {
                    toolUses[i] = null;
                    continue;
                }
                var torch = use.Tool.TryCast<BlueFireTorch>();
                if (torch != null && !BlueFlameActive(torch)) toolUses[i] = null;
            }
        }
        catch (Exception ex) { LogFailure("active native skill", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractBase), nameof(InteractBase.OnUnSlot))]
    private static void ClearUnmountedKnife(InteractBase __instance)
    {
        try
        {
            for (int i = 0; i < knifeUses.Length; i++)
                if (knifeUses[i] is { } use && use.Item == __instance && !SameKnifeMount(use)) knifeUses[i] = null;
        }
        catch (Exception ex) { LogFailure("unmounted flying knives", ex); }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(AttachObj), nameof(AttachObj.UnGrab), typeof(InteractHand))]
    private static void ClearReleasedNativeTool(AttachObj __instance, InteractHand __0)
    {
        if (toolUses[0] == null && toolUses[1] == null) return;
        try
        {
            for (int i = 0; i < toolUses.Length; i++)
                if (toolUses[i] is { } use && use.Hand == __0 && use.Grip == __instance &&
                    (__instance.attachedHand != __0 || __0.attachTo != __instance))
                    toolUses[i] = null;
        }
        catch (Exception ex) { LogFailure("released native skill", ex); }
    }
}
