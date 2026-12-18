using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BattleTalent_TrueGear;

internal static class ScriptObservations
{
    private sealed class Edit
    {
        public string Find { get; set; } = "";
        public string Replace { get; set; } = "";
    }

    private sealed class Module
    {
        public string ModuleName { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public Edit[] Edits { get; set; } = Array.Empty<Edit>();
    }

    private static readonly Dictionary<string, Module> Modules = Load();
    internal static readonly string[] SustainedSuffixes = Modules.Values.SelectMany(module => module.Edits)
        .SelectMany(edit => Regex.Matches(edit.Replace, @"\bbt(?:SustainReport\(\s*self|HandPulse\(\s*self\s*,\s*\w+)\s*,\s*['""]([A-Za-z0-9]+)['""](?:\s*,\s*self\.ib)?\s*\)"))
        .Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();
    internal static readonly string[] Suffixes = Modules.Values
        .SelectMany(module => module.Edits)
        .SelectMany(edit => Regex.Matches(edit.Replace, @"\bbt(?:(?:Sustain)?Report\(\s*self|HandPulse\(\s*self\s*,\s*\w+)\s*,\s*['""]([A-Za-z0-9]+)['""](?:\s*,\s*self\.ib)?\s*\)"))
        .Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();

    private static Dictionary<string, Module> Load()
    {
        using var stream = typeof(ScriptObservations).Assembly.GetManifestResourceStream("BattleTalent_TrueGear.ScriptObservations.json")
            ?? throw new InvalidDataException("Missing embedded script observation rules");
        using var json = JsonDocument.Parse(stream);
        var modules = new Dictionary<string, Module>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in json.RootElement.EnumerateArray())
        {
            var name = entry.GetProperty("module").GetString()!;
            var edits = entry.GetProperty("edits").EnumerateArray().Select(e => new Edit {
                Find = e.GetProperty("find").GetString()!, Replace = e.GetProperty("replace").GetString()!
            }).ToArray();
            modules.Add(name, new Module { ModuleName = name, Sha256 = entry.GetProperty("sha256").GetString()!, Edits = edits });
        }
        return modules;
    }

    internal static string? ModuleName(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var name = path.Replace('\\', '/');
        if (name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.EndsWith(".bytes", StringComparison.OrdinalIgnoreCase)) name = name[..^6];
        if (name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        name = name[(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('.')) + 1)..];
        return Modules.TryGetValue(name, out var module) ? module.ModuleName : null;
    }

    // Lua's own pcall encloses all plugin bookkeeping. The original action runs outside this function.
    private const string Reporter =
        "local function btReport(self, action, source)\n" +
        "    pcall(function()\n" +
        "        local routes = rawget(_G, '__BattleTalentTrueGear_Report_v1')\n" +
        "        local item = source or (self and self.host and self.host.interact)\n" +
        "        if routes and routes[action] and item then\n" +
        "            routes[action](item)\n" +
        "        end\n" +
        "    end)\n" +
        "end\n";

    // Only confirmed ongoing actions install this code. Each Lua component owns its physical source
    // and original operating hand. Ordinary projectile and melee reports do not enter this clock.
    private static readonly string SustainedReporter = @"
local btInterval = INTERVAL
local function btSustainReport(self, action)
    btReport(self, '__pulse' .. action)
end
local function btEnd(self, key)
    local states = self.btTgContinuous
    if not states then return end
    local state = states[key]
    states[key] = nil
    if state and state.job then pcall(function() state.job:Stop() end) end
end
local function btSourceHand(item, slotted, operatingHand)
    if IsNullOrDestroyed(item) or (item.gameObject and not item.gameObject.activeInHierarchy) then return end
    local hand
    if slotted then
        hand = item:GetSlotHand()
        local slot = item.mountedSlot
        if IsNullOrDestroyed(hand) or IsNullOrDestroyed(slot) or slot.mountedItem ~= item or slot.body ~= hand.character then return end
    elseif operatingHand then
        if item:GetPrimaryHand() ~= operatingHand and item:GetSecondaryHand() ~= operatingHand then return end
        hand = operatingHand
    else
        hand = item:GetPrimaryHand()
    end
    if not IsNullOrDestroyed(hand) and not IsNullOrDestroyed(hand.character) and hand.character.IsLocalPlayer then
        local attr = hand.character.attr
        if attr and attr.hp and attr.hp.BaseValue <= 0 then return end
        return hand
    end
end
local function btRelease(self, attach)
    pcall(function()
        local state = self.btTgContinuous and self.btTgContinuous.active
        if not state then return end
        local hand = not IsNullOrDestroyed(attach) and attach.attachedHand
        if not hand or hand == state.hand or btSourceHand(self.host.interact, false) ~= state.hand then
            btEnd(self, 'active')
        end
    end)
end
local function btAdvance(self, state)
    if UE.Time.timeScale <= 0 then return end
    local now = UE.Time.unscaledTimeAsDouble or UE.Time.unscaledTime
    local due = state.due
    if due and now < due then return end
    state.due = ((not due or now - due >= btInterval / 2) and now or due) + btInterval
    state.emit(self, state.hand)
end
local function btOnce(self, key, token, slotted, emit, valid, operatingHand)
    pcall(function()
        if not token or UE.Time.timeScale <= 0 then return end
        local states = self.btTgContinuous
        local previous = states and states[key]
        local hand = btSourceHand(self.host.interact, slotted, operatingHand)
        if previous and previous.token == token and previous.hand == hand then return end
        if not hand or (valid and not valid(self, token)) then return end
        states = states or {}
        self.btTgContinuous = states
        states[key] = { token = token, hand = hand }
        emit(self, hand)
    end)
end
local function btHandSide(hand)
    if IsNullOrDestroyed(hand) or IsNullOrDestroyed(hand.character) or not hand.character.IsLocalPlayer then return end
    local hands = hand.character.hands
    if hands[0] == hand then return 'Right' end
    if hands[1] == hand then return 'Left' end
end
local function btHandPulse(self, hand, action, source)
    local side = btHandSide(hand)
    if side then btReport(self, '__pulse' .. side .. action, source) end
end
local function btEndController(self, key)
    btEnd(self, key .. 'Left')
    btEnd(self, key .. 'Right')
end
local function btReleasePull(self, attach)
    pcall(function()
        local states = self and self.btTgContinuous
        if not states then return end
        local released = not IsNullOrDestroyed(attach) and attach.attachedHand
        for _,key in ipairs({'PullMotionLeft','PullMotionRight'}) do
            local state = states[key]
            if state and (not released or released == state.hand or released == state.owner
                or btSourceHand(state.item, false) ~= state.owner) then btEnd(self,key) end
        end
    end)
end
-- Renew only the interval the controller was actually asked to play. Scalar calls carry no duration.
local function btControllerPulse(self, hand, key, emit, duration, valid, source)
    pcall(function()
        local side = btHandSide(hand)
        if not side or UE.Time.timeScale <= 0 then return end
        local item = source or self.host.interact
        local slotted = item.mountedSlot and item.mountedSlot.mountedItem == item
        local owner = btSourceHand(item, slotted)
        if not owner or owner.character ~= hand.character or (valid and not valid(self,hand)) then return end
        key = key .. side
        local states = self.btTgContinuous or {}
        self.btTgContinuous = states
        local state = states[key]
        if state and (state.hand ~= hand or state.owner ~= owner or state.item ~= item) then btEnd(self,key); state = nil end
        if not state then
            state = { hand = hand, owner = owner, item = item, emit = emit }
            states[key] = state
        end
        if duration > 0 then
            state.expires = (UE.Time.unscaledTimeAsDouble or UE.Time.unscaledTime) + duration
            if not state.job then
                state.job = CL.Scheduler.Create(item, function(job)
                    local ok, keep = pcall(function()
                        if states[key] ~= state or (UE.Time.unscaledTimeAsDouble or UE.Time.unscaledTime) >= state.expires
                            or (source and self.ib ~= item)
                            or btSourceHand(item, slotted) ~= owner or btHandSide(hand) ~= side
                            or (valid and not valid(self,hand)) then return false end
                        btAdvance(self,state)
                        return true
                    end)
                    if not ok or not keep then
                        if states[key] == state then states[key] = nil end
                        job:Stop()
                    end
                end, 0, -1)
            end
        end
        btAdvance(self,state)
    end)
end
local function btObserve(self, key, token, slotted, emit, valid, operatingHand)
    pcall(function()
        local item = self.host.interact
        local states = self.btTgContinuous
        local state = states and states[key]
        if state and state.token == token and valid and state.job then return end
        local hand = btSourceHand(item, slotted, operatingHand)
        if not hand then btEnd(self, key); return end
        if state and (state.hand ~= hand or state.token ~= token) then btEnd(self, key); state = nil end
        if not state then
            if valid and not valid(self, token) then return end
            states = states or {}
            self.btTgContinuous = states
            state = { token = token, hand = hand, emit = emit }
            states[key] = state
        end
        if valid and not state.job then
            if not valid(self, token) then return end
            state.job = CL.Scheduler.Create(item, function(job)
                local ok, keep = pcall(function()
                    if states[key] ~= state or IsNullOrDestroyed(self.host) or self.host.interact ~= item
                        or btSourceHand(item, slotted, operatingHand) ~= hand or not valid(self, token) then return false end
                    btAdvance(self, state)
                    return true
                end)
                if not ok or not keep then
                    if states[key] == state then states[key] = nil end
                    job:Stop()
                end
            end, 0, -1)
        end
        btAdvance(self, state)
    end)
end
".Replace("INTERVAL", Plugin.SustainedSkillInterval.ToString("R", CultureInfo.InvariantCulture));

    internal static byte[]? Rewrite(string name, byte[] bytes)
    {
        var module = Modules[name];
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), module.Sha256, StringComparison.OrdinalIgnoreCase))
            return null;
        string source = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Replace("\r\n", "\n");
        foreach (var edit in module.Edits)
        {
            var at = source.IndexOf(edit.Find, StringComparison.Ordinal);
            if (edit.Find.Length == 0 || at < 0 || source.IndexOf(edit.Find, at + edit.Find.Length, StringComparison.Ordinal) >= 0)
                throw new InvalidDataException("Non-unique or missing observation anchor in " + module.ModuleName);
            source = source.Remove(at, edit.Find.Length).Insert(at, edit.Replace);
        }
        bool sustained = module.Edits.Any(edit => edit.Replace.Contains("btObserve(", StringComparison.Ordinal) ||
            edit.Replace.Contains("btOnce(", StringComparison.Ordinal) || edit.Replace.Contains("btControllerPulse(", StringComparison.Ordinal) ||
            edit.Replace.Contains("btEnd(", StringComparison.Ordinal) || edit.Replace.Contains("btReleasePull(", StringComparison.Ordinal));
        return Encoding.UTF8.GetBytes(Reporter + (sustained ? SustainedReporter : "") + source);
    }
}


