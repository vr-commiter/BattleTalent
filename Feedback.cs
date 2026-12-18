using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;
using TrueGearSDK;

namespace BattleTalent_TrueGear;

internal sealed class Feedback
{
    private const int StatusIntervalMs = 5000;
    private const int MaxRequestAgeMs = 250;
    private const int HeartbeatPulseMs = 75;
    private const int MaxSustainedAgeMs = (int)(Plugin.SustainedSkillInterval * 1000 / 2);
    private readonly ManualLogSource log;
    private readonly BlockingCollection<(string Name, float? DamageAngle, long At, int MaxAgeMs)> pending = new(64);
    private readonly CancellationTokenSource stopping = new();
    private volatile bool ready;

    private static readonly EffectObject HeartbeatPulse = new()
    {
        name = "PlayerHeartbeat", uuid = "PlayerHeartbeat", keep = false,
        trackList = new[]
        {
            new TrackObject
            {
                action_type = ActionType.Shake, index = new[] { 5, 9 }, start_time = 0, end_time = HeartbeatPulseMs,
                start_intensity = 28, end_intensity = 28, intensity_mode = IntensityMode.Const, stopName = ""
            }
        }
    };
    private readonly ConditionalWeakTable<EffectObject, EffectObject> meleeTemplates = new();

    internal Feedback(ManualLogSource log) => this.log = log;
    internal void Start() => _ = Task.Run(Run);

    internal void Send(string effect) => Send(effect, null);

    internal void Send(string effect, float? damageAngle) =>
        QueueRequest(effect, damageAngle, effect == "PlayerHeartbeat" ? HeartbeatPulseMs : MaxRequestAgeMs);

    internal void SendSustained(string effect) => QueueRequest(effect, null, MaxSustainedAgeMs);

    private void QueueRequest(string effect, float? damageAngle, int maxAgeMs)
    {
        if (ready && !stopping.IsCancellationRequested)
            pending.TryAdd((effect, damageAngle, Environment.TickCount64, maxAgeMs));
    }

    internal void Stop()
    {
        ready = false;
        stopping.Cancel();
    }

    private void Run()
    {
        var token = stopping.Token;
        bool? lastStatus = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var player = new TrueGearPlayer("1331510", "Battle Talent");
                    var directional = new DirectionalFeedback(player, message => log.LogWarning(message));
                    player.PreSeekEffect("PlayerHeartbeat");
                    player.PreSeekEffect("LeftHandMeleeHit");
                    player.PreSeekEffect("RightHandMeleeHit");
                    player.Start();
                    long nextCheck = 0;
                    while (!token.IsCancellationRequested)
                    {
                        var now = Environment.TickCount64;
                        if (now >= nextCheck)
                        {
                            bool connected = player.GetStatus();
                            if (token.IsCancellationRequested) return;
                            ready = connected;
                            if (lastStatus != connected)
                                log.LogInfo(connected ? "TrueGear client connected (1331510)." : "Waiting for the TrueGear client.");
                            lastStatus = connected;
                            if (!connected) break;
                            nextCheck = Environment.TickCount64 + StatusIntervalMs;
                        }
                        int wait = (int)Math.Clamp(nextCheck - Environment.TickCount64, 0, StatusIntervalMs);
                        if (pending.TryTake(out var request, wait, token) && !token.IsCancellationRequested)
                        {
                            if (Environment.TickCount64 - request.At > request.MaxAgeMs) continue;
                            PlayRequest(player, directional, request.Name, request.DamageAngle);
                            log.LogDebug($"TrueGear request {request.Name}");
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (lastStatus != false) log.LogWarning($"TrueGear unavailable: {ex.Message}");
                    lastStatus = false;
                }
                ready = false;
                while (pending.TryTake(out _)) { }
                if (token.WaitHandle.WaitOne(StatusIntervalMs)) break;
            }
        }
        finally { ready = false; }
    }

    private void PlayRequest(TrueGearPlayer player, DirectionalFeedback directional, string name, float? angle)
    {
        if (name == "PlayerHeartbeat")
        {
            var template = player.FindEffectByUuid(name);
            if (template is { keep: false, trackList.Length: > 0 }) player.SendPlay(name);
            else player.SendPlayEffectByContent(HeartbeatPulse);
            return;
        }
        if (name is "LeftHandMeleeHit" or "RightHandMeleeHit")
        {
            var original = player.FindEffectByUuid(name);
            if (original != null)
            {
                var pulse = meleeTemplates.GetValue(original, StockMeleePulse);
                if (!ReferenceEquals(pulse, original))
                {
                    player.SendPlayEffectByContent(pulse);
                    return;
                }
            }
        }
        directional.Play(name, angle);
    }

    private static EffectObject StockMeleePulse(EffectObject original)
    {
        // Compare the SDK's encoding of the shipped r1 templates before dropping their 45 ms aftershock.
        // Edited client effects keep their authored timing and named playback.
        if (original.trackList is not { Length: 3 } ||
            Array.Exists(original.trackList, track => track == null || track.index == null)) return original;
        string fingerprint;
        try
        {
            string json = original.ToJsonObject().ToString();
            fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }
        catch (Exception) { return original; }
        if (fingerprint is not ("AD77A51DE977F0177059C13FFC5077563E54BDDEF12D14C98254E72574B37D31" or
            "4792DD3CA0A27A0E23032B6E29FAE5DF02F488E76C92B1394DD49E75B7661011")) return original;
        return new EffectObject
        {
            name = original.name, uuid = original.uuid, keep = false,
            trackList = new[] { original.trackList[0], original.trackList[2] }
        };
    }
}
