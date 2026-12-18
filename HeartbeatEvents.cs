using System;
using CrossLink;
using HarmonyLib;
using UnityEngine;

namespace BattleTalent_TrueGear;

public sealed partial class Plugin
{
    private static IntPtr heartbeatOwner, heartbeatSource, heartbeatClip;
    private static bool heartbeatClipMatches;
    private static int lastHeartbeatSample = -1;

    private static void ResetHeartbeat()
    {
        heartbeatOwner = heartbeatSource = heartbeatClip = IntPtr.Zero;
        heartbeatClipMatches = false;
        lastHeartbeatSample = -1;
    }

    // The installed stereo "heartbeat" clip has two lub-dub pairs in 89,216 PCM frames at 44.1 kHz.
    // These are the four principal audible transients, measured on its decoded recording.
    private static int HeartbeatPulse(int sample) => sample switch
    {
        >= 0 and < 2961 => 0,
        >= 13845 and < 17656 => 1,
        >= 44101 and < 47263 => 2,
        >= 58226 and < 62055 => 3,
        _ => -1
    };

    // Only report the current transient. Missed beats during a stall or a seek are never replayed later.
    private static bool AdvanceHeartbeat(ref int cursor, int sample, bool loop, bool audible)
    {
        if ((uint)sample >= 89216u) return false;
        int previous = cursor;
        cursor = sample;
        if (!audible) return false;
        int beat = HeartbeatPulse(sample);
        if (beat < 0) return false;
        if (previous < 0) return beat == 0;
        if (sample < previous) return loop && previous >= 62055 && beat == 0;
        return HeartbeatPulse(previous) != beat;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(InteractCharacter), nameof(InteractCharacter.UpdateHeartBeat))]
    private static void ObserveHeartbeat(InteractCharacter __instance)
    {
        try
        {
            var player = ReactionPlayer();
            if (player == null) { if (heartbeatOwner != IntPtr.Zero) ResetHeartbeat(); return; }
            if (__instance != player) return;
            var source = player.heartbeat;
            // UpdateHeartBeat has just applied the game's low-HP condition to this AudioSource.enabled.
            if (source == null || !source.isActiveAndEnabled)
            {
                if (heartbeatOwner != IntPtr.Zero) ResetHeartbeat();
                return;
            }
            var attr = player.attr;
            float hp = attr?.hp?.BaseValue ?? 0, max = attr?.hpMax?.BaseValue ?? 0;
            if (!(hp > 0 && max > 0 && float.IsFinite(max) && hp / max < 0.25f))
            {
                if (heartbeatOwner != IntPtr.Zero) ResetHeartbeat();
                return;
            }
            var clip = source.clip;
            if (clip == null) { if (heartbeatOwner != IntPtr.Zero) ResetHeartbeat(); return; }
            if (heartbeatOwner != player.Pointer || heartbeatSource != source.Pointer || heartbeatClip != clip.Pointer)
            {
                heartbeatOwner = player.Pointer;
                heartbeatSource = source.Pointer;
                heartbeatClip = clip.Pointer;
                lastHeartbeatSample = -1;
                heartbeatClipMatches = clip.samples == 89216 && clip.frequency == 44100 && clip.channels == 2 &&
                    string.Equals(clip.name, "heartbeat", StringComparison.Ordinal);
            }
            if (!heartbeatClipMatches) return;
            int sample = source.timeSamples;
            if (!source.isPlaying)
            {
                // Stop rewinds the cursor. Pause normally leaves it at its previous position.
                if (sample == 0 && lastHeartbeatSample > 0) lastHeartbeatSample = -1;
                return;
            }
            bool audible = Time.timeScale > 0 && (!AudioListener.pause || source.ignoreListenerPause) &&
                !source.mute && source.volume > 0 && AudioListener.volume > 0 && source.pitch > 0;
            if (AdvanceHeartbeat(ref lastHeartbeatSample, sample, source.loop, audible)) Play("PlayerHeartbeat");
        }
        catch (Exception ex) { LogFailure("heartbeat audio", ex); }
    }
}
