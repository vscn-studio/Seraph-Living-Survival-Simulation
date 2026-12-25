using Seraph.Core.Framework;
using Seraph.Network;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private readonly Dictionary<string, string> viewers = new();
    private IServerNetworkChannel? debugChannel;

    internal void SetDebug(IServerPlayer player, string mode, IServerNetworkChannel channel)
    {
        debugChannel = channel;
        if (mode is "off" or "clear")
        {
            viewers.Remove(player.PlayerUID);
            channel.SendPacket(new ScentDebugFrame(), player);
        }
        else viewers[player.PlayerUID] = mode;
    }

    internal static IEnumerable<Source> DebugSources(IEnumerable<Source> all, EntityPos pos, string uid)
        => all.Where(s => s.Dimension == pos.Dimension && s.DistanceSquared(pos) < 96 * 96)
            .OrderBy(s => s.Owner == uid && s.Kind is SourceKind.Trail or SourceKind.Carrier ? 0 : 1)
            .ThenBy(s => s.DistanceSquared(pos)).Take(64)
            .OrderBy(s => s.Kind == SourceKind.Carrier ? double.MaxValue : s.Created);

    // +X is east and +Z is south. Stock weather writes only X. Preserve
    // both components for weather mods and describe travel, not origin.
    internal static string WindDirection(double x, double z)
    {
        if (x*x + z*z < .000025) return "calm";
        return ((int)Math.Round(Math.Atan2(z, x) * 4 / Math.PI) & 7) switch {
            0 => "e", 1 => "se", 2 => "s", 3 => "sw", 4 => "w", 5 => "nw", 6 => "n", _ => "ne" };
    }

    private void PublishDebug(double seconds)
    {
        if (debugChannel == null || viewers.Count == 0) return;
        foreach (var (uid, mode) in viewers.ToArray())
        {
            var player = api.World.AllOnlinePlayers.FirstOrDefault(p => p.PlayerUID == uid) as IServerPlayer;
            if (player?.Entity == null || !player.HasPrivilege(Privilege.controlserver))
            { viewers.Remove(uid); continue; }
            string Label(string key, params object[] args) => LocalizedText.GetL(player.LanguageCode, "vsslssmod:scent-debug-" + key, args);
            string Kind(SourceKind kind) => Label("kind-" + kind.ToString().ToLowerInvariant());
            string Wind(double x, double z) => Label("wind", Label("wind-" + WindDirection(x,z)), Math.Sqrt(x*x + z*z), x, z);
            var pos = player.Entity.Pos;
            var markers = new List<ScentMarker>();
            var previous = new Dictionary<string, int>();
            var offset = pos.InternalY - pos.Y;
            var status = "";
            var count = 0;
            if (mode != "animals")
            {
                foreach (var s in DebugSources(sources, pos, uid))
                {
                    if (s.Kind == SourceKind.Trail) count++;
                    var wind = api.World.BlockAccessor.GetWindSpeedAt(new BlockPos((int)s.X, (int)s.Y, (int)s.Z, s.Dimension));
                    var fixedRadius = s.Kind == SourceKind.Chemical;
                    var wx = fixedRadius ? 0 : wind.X;
                    var wz = fixedRadius ? 0 : wind.Z;
                    var range = s.Kind == SourceKind.Chemical ? 6 : s.Range;
                    var scale = ScentModel.WindMultiplier(pos.X - s.X, pos.Z - s.Z, wx, wz);
                    var color = s.Kind switch
                    {
                        SourceKind.Carrier => 0x50ffdc, SourceKind.Trail => 0xffd64a,
                        SourceKind.Blood => 0xff3838, SourceKind.Fire => 0x399eff,
                        SourceKind.Chemical => 0x7aff61, SourceKind.Waste => 0xc568ff,
                        SourceKind.Stored => 0x72d8ff, SourceKind.Trap => 0xff659d,
                        SourceKind.Bait => 0xff912d, SourceKind.Downed => 0xf690cf, _ => 0xb45238
                    };
                    var life = s.Expires > 0 ? Label("remaining", s.Expires - api.World.Calendar.TotalHours) : "";
                    var link = 0;
                    if (s.Kind is SourceKind.Trail or SourceKind.Carrier && s.Owner != null)
                    {
                        previous.TryGetValue(s.Owner, out link);
                        // Show the live sampling interval before the first saved node.
                        // This anchor exists only on the debug channel and cannot attract wildlife.
                        if (link == 0 && s.Kind == SourceKind.Carrier && s.Owner == uid
                            && lastNode.TryGetValue(uid, out var anchor) && anchor.Position.AsBlockPos.dimension == pos.Dimension
                            && anchor.Position.SquareDistanceTo(pos.XYZ) is >= .25f and <= 4096)
                        {
                            markers.Add(new ScentMarker { X = anchor.Position.X, Y = anchor.Position.Y + .38,
                                Z = anchor.Position.Z, Detail = Label("preview"), Color = ColorUtil.ToRgba(255, 80, 255, 220) });
                            link = markers.Count;
                        }
                        previous[s.Owner] = markers.Count + 1;
                    }
                    markers.Add(new ScentMarker
                    {
                        X = s.X, Y = s.Y + offset + (s.Owner == "downed" ? .68 : .38), Z = s.Z, Color = ColorUtil.ToRgba(255, color >> 16, color >> 8 & 255, color & 255),
                        Self = s.Kind == SourceKind.Carrier && s.Owner == uid,
                        Previous = link, Range = range, WindX = wx, WindZ = wz,
                        Detail = Label("source", Kind(s.Kind), s.X, s.Y, s.Z, Math.Sqrt(s.DistanceSquared(pos)), life,
                            range, scale, range * scale, Wind(wind.X, wind.Z))
                    });
                }
                status = player.WorldData?.CurrentGameMode != EnumGameMode.Survival ? Label("survival", count)
                    : !carriers.Contains(uid) || !lastNode.TryGetValue(uid, out var sample) ? Label("empty", count)
                    : Label("live", count, Math.Max(0, Math.Ceiling(sample.LastAt + ScentModel.DefaultTrailIntervalSeconds - seconds)));
            }
            if (mode != "trails")
            {
                foreach (var a in animals.Where(a => a.Pos.Dimension == pos.Dimension && a.Pos.SquareDistanceTo(pos) < 48 * 48)
                    .OrderBy(a => a.Pos.SquareDistanceTo(pos)).Take(12))
                {
                    var id = a.EntityId;
                    var m = minds.GetValueOrDefault(id) ?? new Mind(id);
                    var path = moves.TryGetValue(id, out var move) ? (move.Native ? "WolfTask" : "External") : "-";
                    var task = a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager?.ActiveTasksBySlot[0]?.GetType().Name ?? "-";
                    var response = ProfileFor(a).Response;
                    // A native task or the per-tick AI budget can skip Think.
                    var airflow = api.World.BlockAccessor.GetWindSpeedAt(a.Pos.AsBlockPos);
                    var hunger = Appetite(a, api.World.Calendar.TotalHours);
                    var state = m.State switch
                    {
                        "Idle" or "Flee" or "Watch" or "Alert" or "AirSniff" or "GroundSniff" or "Investigate"
                            or "Track" or "Search" or "PackHunt" or "Feeding" or "Contested" or "NoPath"
                            or "Inspect" or "Approach" or "Withdraw" => m.State,
                        _ when task.Contains("SeekFoodAndEat") => "Feeding",
                        _ when task.Contains("MeleeAttack") => "Attack",
                        _ when task.Contains("SeekEntity") => "Pursue",
                        _ when task.Contains("Flee") => "Flee",
                        _ => "Other"
                    };
                    var activity = Label("state-" + state.ToLowerInvariant());
                    if (pigManagers.TryGetValue(id, out var guard))
                    {
                        if (guard.Striking) activity = Label("pig-strike");
                        else if (guard.Charging) activity = Label(guard.ProtectingYoung ? "pig-guard" : "pig-counter");
                        else if (guard.Withdrawing) activity = guard.Cooldown > 0
                            ? Label("pig-withdraw", guard.Cooldown) : Label("pig-distance");
                    }
                    var target = m.Target is { } t ? Label("target", Kind(t.Kind), t.X, t.Y, t.Z, Math.Sqrt(t.DistanceSquared(a.Pos)),
                        t.Kind == SourceKind.Search ? t.Range : DetectionRadius(t, a.Pos, response, airflow.X, airflow.Z, hunger, m.Courage)) : "-";
                    var cd = Math.Max(0, animalCooldowns.GetValueOrDefault(id, -10) + ScentModel.DefaultAnimalCooldownSeconds - seconds);
                    markers.Add(new ScentMarker
                    {
                        AnimalId = id, X = a.Pos.X, Y = a.Pos.InternalY + a.SelectionBox.Y2 + .25, Z = a.Pos.Z,
                        Detail = Label("animal", id, a.Code, Label("response-" + response.ToString().ToLowerInvariant()), activity,
                            path == "-" ? path : Label(move!.Native ? "native" : "external"), task, m.Score, target, Wind(airflow.X, airflow.Z),
                            hunger, m.Courage, a.HerdId, m.Shared ? 1 : 0, m.Attempts, cd, m.Failures,
                            Math.Max(0, m.Retry - seconds), Math.Max(0, m.NextBite - seconds))
                    });
                }
            }
            debugChannel.SendPacket(new ScentDebugFrame { Dimension = pos.Dimension, Markers = markers.ToArray(), Status = status }, player);
        }
    }
}
