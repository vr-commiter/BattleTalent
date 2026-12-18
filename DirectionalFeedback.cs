using System;
using System.Collections.Generic;
using TrueGearSDK;
using TrueGearSDK.SimpleJSON;

namespace BattleTalent_TrueGear;

internal sealed class DirectionalFeedback
{
    internal const string Damage = "PlayerDamage";
    private readonly TrueGearPlayer player;
    private readonly Action<string>? warn;
    private bool warned;

    internal DirectionalFeedback(TrueGearPlayer player, Action<string>? warn = null)
    {
        this.player = player;
        this.warn = warn;
        player.PreSeekEffect(Damage);
    }

    internal void Play(string effect, float? angle, float vertical = 0f)
    {
        if (effect != Damage || angle is not float degrees || !float.IsFinite(degrees))
        {
            player.SendPlay(effect);
            return;
        }

        EffectObject content;
        try
        {
            var template = player.FindEffectByUuid(Damage);
            if (template?.uuid != Damage || template.trackList is not { Length: > 0 })
                throw new InvalidOperationException("PlayerDamage template unavailable");
            content = EffectObject.ToObject((JSONObject)template.ToJsonObject().Clone());
            double bearing = degrees % 360d;
            if (bearing < 0) bearing += 360d;
            // The supplied mapping includes exactly 22.5 degrees in front. Treat zero and a full turn alike.
            int steps = bearing <= 22.5 || bearing >= 337.5 ? 0 : (int)((bearing + 22.5) / 45);
            int rows = vertical > 0.1f ? -1 : vertical < -0.5f ? 2 : 0;
            var active = new List<TrackObject>(content.trackList.Length);
            foreach (var track in content.trackList)
            {
                if (track.index is not { Length: > 0 }) continue;
                if (track.action_type == ActionType.Shake)
                    track.index = RotateMotors(track.index, steps, rows);
                else if (track.action_type == ActionType.Electrical)
                    track.index = steps switch
                    {
                        2 or 3 => new[] { 0 },
                        6 or 7 => new[] { 100 },
                        _ => new[] { 0, 100 }
                    };
                if (track.index.Length != 0) active.Add(track);
            }
            if (active.Count == 0) throw new InvalidOperationException("No addressable PlayerDamage tracks");
            content.trackList = active.ToArray();
        }
        catch (Exception ex)
        {
            if (!warned)
            {
                warned = true;
                try { warn?.Invoke($"Directional PlayerDamage unavailable, using named feedback: {ex.Message}"); }
                catch (Exception) { /* A log listener must not cancel the fallback. */ }
            }
            player.SendPlay(Damage);
            return;
        }
        // A transport error can happen after submission. Never send a second hit for that same request.
        player.SendPlayEffectByContent(content);
    }

    private static int[] RotateMotors(int[] motors, int steps, int rows)
    {
        var mapped = new List<int>(motors.Length);
        foreach (int motor in motors)
        {
            bool back = motor >= 100;
            int index = back ? motor - 100 : motor;
            if (index < 0 || index >= 20) continue;
            int row = index / 4 + rows;
            if (row < 0 || row >= 5) continue;
            // Each row wraps front 0,1,2,3 then back 103,102,101,100.
            int column = index % 4;
            int ring = ((back ? 7 - column : column) - steps) & 7;
            mapped.Add(row * 4 + (ring < 4 ? ring : 100 + 7 - ring));
        }
        return mapped.ToArray();
    }
}
