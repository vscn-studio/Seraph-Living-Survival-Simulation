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
    private const int MaximumDebugMarkers = 192;
    private readonly Dictionary<string, string> viewers = new();
    private IServerNetworkChannel? debugChannel;

    internal void SetDebug(IServerPlayer player, string mode, IServerNetworkChannel channel)
    {
        if (!player.HasPrivilege(Privilege.controlserver)) return;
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

    internal static (double Range, double HalfAngle) VisionFor(AssetLocation? code)
    {
        var path = code?.Path.ToLowerInvariant() ?? "";
        // Vanilla seeking and flee tasks commonly use short ranges of about
        // 5-20 blocks, depending on species and task. They are not pure visual
        // ranges, so use them only to set the debug overlay's in-game scale.
        // Bird acuity informs relative ordering, not a direct block conversion.
        // Dryad CSVs report eagle acuity around 140 cpd, Harris's hawk 29.3,
        // barn owl 4 and red junglefowl 8.3. Empirical Imaging also lists cat
        // acuity at 10 cpd. Lateral-eyed prey get wider horizontal coverage.
        // Sources: https://doi.org/10.5061/dryad.bzkh189g3
        // https://pmc.ncbi.nlm.nih.gov/articles/PMC4643806/
        // https://www.empiricalimaging.com/knowledge-base/list-of-animal-spatial-acuities/
        if (Contains(path, "eagle", "falcon", "hawk")) return (12, .32);
        if (Contains(path, "owl")) return (7, .38);
        if (Contains(path, "vulture")) return (9, .36);
        if (Contains(path, "bear")) return (8, .38);
        if (Contains(path, "wolf", "dog", "hyena")) return (9, .32);
        if (Contains(path, "fox")) return (7, .38);
        if (Contains(path, "lion", "tiger", "panther", "cougar", "lynx", "cat")) return (8, .30);
        if (Contains(path, "deer", "elk", "moose", "reindeer", "antelope", "gazelle", "goat", "sheep", "horse", "cow", "bison", "ox")) return (8, .50);
        if (Contains(path, "pig", "boar")) return (6, .42);
        if (Contains(path, "rabbit", "hare", "mouse", "rat", "squirrel", "marmot")) return (5, .48);
        if (Contains(path, "chicken", "hen", "rooster", "duck", "goose", "turkey")) return (6, .46);
        return (6, .38);

        static bool Contains(string value, params string[] tokens)
            => tokens.Any(token => value.Contains(token, StringComparison.Ordinal));
    }

    internal static double VisionRangeFor(double baseRange, bool moving)
        => Math.Min(12, baseRange * (moving ? 1.05 : 1));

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
            var offset = pos.InternalY - pos.Y;
            var status = "";
            var trailCount = 0;
            if (mode != "animals")
            {
                // Keep room in the administrator frame for perception links.
                // The source list itself remains capped at 64 for callers that
                // inspect it directly.
                foreach (var s in DebugSources(sources, pos, uid).Take(24))
                {
                    if (s.Kind == SourceKind.Trail) trailCount++;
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
                        SourceKind.Bait => 0xff912d, SourceKind.Downed => 0xf690cf,
                        SourceKind.LivePredator => 0xff4b9e, SourceKind.LivePrey => 0xa2ff63, _ => 0xb45238
                    };
                    var life = s.Expires > 0 ? Label("remaining", s.Expires - api.World.Calendar.TotalHours) : "";
                    markers.Add(new ScentMarker
                    {
                        X = s.X, Y = s.Y + offset + (s.Owner == "downed" ? .68 : .38), Z = s.Z, Color = ColorUtil.ToRgba(255, color >> 16, color >> 8 & 255, color & 255),
                        Self = s.Kind == SourceKind.Carrier && s.Owner == uid,
                        Kind = s.Kind.ToString().ToLowerInvariant(),
                        Range = range, WindX = wx, WindZ = wz,
                        Detail = Label("source", Kind(s.Kind), s.X, s.Y, s.Z, Math.Sqrt(s.DistanceSquared(pos)), life,
                            range, scale, range * scale, Wind(wind.X, wind.Z))
                    });
                }
                status = player.WorldData?.CurrentGameMode != EnumGameMode.Survival ? Label("survival", trailCount)
                    : !carriers.Contains(uid) || !lastNode.TryGetValue(uid, out var sample) ? Label("empty", trailCount)
                    : Label("live", trailCount, Math.Max(0, Math.Ceiling(sample.LastAt + ScentModel.DefaultTrailIntervalSeconds - seconds)));
            }
            if (mode != "trails")
            {
                var wildlife = tracked.Values.OfType<EntityAgent>()
                    .Where(a => a.Code != null && a.Pos.Dimension == pos.Dimension && a.Pos.SquareDistanceTo(pos) < 32 * 32
                        && a.Alive && a.State == EnumEntityState.Active && !a.ShouldDespawn && a.MountedOn == null
                        && a is not EntityPlayer
                        && !a.WatchedAttributes.GetBool("tamed")
                        && string.IsNullOrEmpty(a.WatchedAttributes.GetString("ownerUid")))
                    .OrderBy(a => a.Pos.SquareDistanceTo(pos)).Take(16).ToArray();
                var perceptionTargets = wildlife.Concat(api.World.AllOnlinePlayers
                        .Select(player => player.Entity)
                        .OfType<EntityAgent>())
                    .Where(target => target.Alive && target.State == EnumEntityState.Active
                        && target.Pos.Dimension == pos.Dimension && !target.ShouldDespawn
                        && target.Pos.SquareDistanceTo(pos) < 40 * 40)
                    .DistinctBy(target => target.EntityId).ToArray();
                foreach (var a in wildlife)
                {
                    var id = a.EntityId;
                    var m = minds.GetValueOrDefault(id) ?? new Mind(id);
                    var path = moves.TryGetValue(id, out var move) ? (move.Native ? "WolfTask" : "External") : "-";
                    var task = a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager?.ActiveTasksBySlot[0]?.GetType().Name ?? "-";
                    var (response, _) = ProfileFor(a);
                    // A native task or the per-tick AI budget can skip Think.
                    var airflow = api.World.BlockAccessor.GetWindSpeedAt(a.Pos.AsBlockPos);
                    var hunger = Appetite(a, api.World.Calendar.TotalHours);
                    var packRole = a.WatchedAttributes.GetString("vsslssmodPackRole", "solo");
                    var packMembers = a.WatchedAttributes.GetInt("vsslssmodPackMembers", a.HerdId > 0 ? 1 : 0);
                    var packYoung = a.WatchedAttributes.GetInt("vsslssmodPackYoung", 0);
                    var fatigue = a.WatchedAttributes.GetDouble("vsslssmodFatigue", 0);
                    var migration = a.WatchedAttributes.GetBool("vsslssmodMigrationActive")
                        ? Label("route", a.WatchedAttributes.GetFloat("vsslssmodMigrationProgress"),
                            a.WatchedAttributes.GetFloat("vsslssmodMigrationDistance"),
                            a.WatchedAttributes.GetFloat("vsslssmodMigrationPressure")) : "—";
                    var den = a.WatchedAttributes.GetString("vsslssmodDenKind", "none");
                    if (den != "none" && a.WatchedAttributes.HasAttribute("vsslssmodDenX"))
                        den += $" ({a.WatchedAttributes.GetInt("vsslssmodDenX")}, {a.WatchedAttributes.GetInt("vsslssmodDenY")}, {a.WatchedAttributes.GetInt("vsslssmodDenZ")})";
                    var attack = a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager.ActiveTasksBySlot
                        .FirstOrDefault(t => t is AiTaskMeleeAttack);
                    if (attack != null) task = attack.GetType().Name;
                    var state = task switch
                    {
                        _ when task.Contains("MeleeAttack") => "Attack",
                        _ when task.Contains("SeekFoodAndEat") => "Feeding",
                        _ when task.Contains("SeekEntity") => "Pursue",
                        _ when task.Contains("Flee") => "Flee",
                        _ when a.AnimManager?.IsAnimationActive("sleep") == true => "Rest",
                        _ => m.State
                    };
                    var activity = state is "Idle" or "Flee" or "Watch" or "Alert" or "AirSniff" or "GroundSniff"
                        or "Investigate" or "Track" or "Search" or "PackHunt" or "Feeding" or "Contested" or "NoPath"
                        or "Inspect" or "Approach" or "Withdraw" or "Attack" or "Pursue" or "Rest" or "DenFeed"
                        or "Carry" or "Drag" or "Retrieve" or "Migrate" or "Probe" or "Evade" or "Startle" ? Label("state-" + state.ToLowerInvariant())
                        : Label("native-task", ShortTaskName(task));
                    if (pigManagers.TryGetValue(id, out var guard))
                    {
                        if (guard.Striking) activity = Label("pig-strike");
                        else if (guard.Charging) activity = Label(guard.ProtectingYoung ? "pig-guard" : "pig-counter");
                        else if (guard.Withdrawing) activity = guard.Cooldown > 0
                            ? Label("pig-withdraw", guard.Cooldown) : Label("pig-distance");
                    }
                    var targetSource = m.Target;
                    if (targetSource == null && orders.TryGetValue(id, out var order)) targetSource = order.Goal;
                    var sensed = m.Score;
                    if (targetSource is { Kind: SourceKind.LivePrey } prey && tracked.GetValueOrDefault(prey.ItemId) is { } victim)
                    {
                        targetSource = At(victim, SourceKind.LivePrey) with { Range = 18 };
                        sensed = 3 / (1 + Math.Sqrt(targetSource.Value.DistanceSquared(a.Pos)) / 18);
                    }
                    var target = targetSource is { } t ? Label("target", Kind(t.Kind), t.X, t.Y, t.Z, Math.Sqrt(t.DistanceSquared(a.Pos)),
                        t.Kind == SourceKind.Search || Alarmed(id, seconds) ? t.Range : DetectionRadius(t, a.Pos, response, airflow.X, airflow.Z, hunger, m.Courage)) : "-";
                    var cd = Math.Max(0, animalCooldowns.GetValueOrDefault(id, -10) + ScentModel.DefaultAnimalCooldownSeconds - seconds);
                    markers.Add(new ScentMarker
                    {
                        AnimalId = id, X = a.Pos.X, Y = a.Pos.InternalY + a.SelectionBox.Y2 + .25, Z = a.Pos.Z,
                        Detail = Label("animal", id, a.Code, Label("response-" + response.ToString().ToLowerInvariant()), activity,
                            path == "-" ? path : Label(move!.Native ? "native" : "external"), task, double.IsFinite(sensed) && sensed > 0 ? sensed.ToString("F2") : "—", target, Wind(airflow.X, airflow.Z),
                            hunger, m.Courage, a.HerdId, m.Shared ? 1 : 0, m.Attempts, cd, m.Failures,
                            Math.Max(0, m.Retry - seconds), Math.Max(0, m.NextBite - seconds), packRole,
                            packMembers, packYoung, fatigue, migration, den,
                            a.WatchedAttributes.GetBool("vsslssmodTerritoryConflict") ? a.WatchedAttributes.GetString("vsslssmodConflictDecision", "—") : "—")
                    });

                    // Perception overlays are administrator-only because they
                    // reveal server-side detection rules. The cones are sent
                    // as lightweight geometry descriptors and projected on the
                    // client, so no entity is hidden by the debug layer.
                    // EntityPos yaw points along +sin/+cos. The previous
                    // negative vector rendered every cone behind the animal.
                    var forwardX = Math.Sin(a.Pos.Yaw + a.Pos.HeadYaw);
                    var forwardZ = Math.Cos(a.Pos.Yaw + a.Pos.HeadYaw);
                    var moving = moves.ContainsKey(id) || m.State is "Track" or "Pursue" or "Flee" or "PackHunt" or "Migrate";
                    var eyeY = a.Pos.InternalY + Math.Max(.35, a.LocalEyePos.Y);
                    void Cone(string kind, double range, double halfAngle)
                        => markers.Add(new ScentMarker
                        {
                            AnimalId = a.EntityId,
                            X = a.Pos.X, Y = eyeY, Z = a.Pos.Z,
                            Kind = kind, Range = range, DirectionX = forwardX,
                            DirectionZ = forwardZ, HalfAngle = halfAngle
                        });
                    var (baseRange, halfAngle) = VisionFor(a.Code);
                    var visionRange = VisionRangeFor(baseRange, moving);
                    Cone(moving ? "vision-moving" : "vision-static", visionRange, halfAngle);

                    var visionTarget = perceptionTargets
                        .Where(target => target != a && target.Pos.Dimension == a.Pos.Dimension)
                        .Select(target =>
                        {
                            var dx = target.Pos.X - a.Pos.X;
                            var dz = target.Pos.Z - a.Pos.Z;
                            var distance = Math.Sqrt(dx * dx + dz * dz);
                            var dot = distance < .01 ? 1 : (dx * forwardX + dz * forwardZ) / distance;
                            return (Target: target, Distance: distance, InCone: distance <= visionRange
                                && dot >= Math.Cos(halfAngle));
                        })
                        .Where(value => value.InCone)
                        .OrderBy(value => value.Distance)
                        .FirstOrDefault();
                    if (visionTarget.Target is { } visionTargetEntity)
                    {
                        var targetY = visionTargetEntity.Pos.InternalY + Math.Max(.25, visionTargetEntity.LocalEyePos.Y);
                        var blocked = !ClearPath(api.World.BlockAccessor,
                            new Vec3d(a.Pos.X, eyeY, a.Pos.Z),
                            new Vec3d(visionTargetEntity.Pos.X, targetY, visionTargetEntity.Pos.Z));
                        markers.Add(new ScentMarker
                        {
                            AnimalId = a.EntityId,
                            X = a.Pos.X, Y = eyeY, Z = a.Pos.Z,
                            EndX = visionTargetEntity.Pos.X, EndY = targetY, EndZ = visionTargetEntity.Pos.Z,
                            Color = blocked ? ColorUtil.ToRgba(230, 230, 45, 45) : ColorUtil.ToRgba(230, 45, 220, 65),
                            Kind = "vision-link", Blocked = blocked, TargetId = visionTargetEntity.EntityId,
                            Detail = ""
                        });
                    }

                }

                // Publish den positions from current ecology families. Leader
                // watched attributes can lag during a handoff and hide a valid
                // family den from administrator debug.
                foreach (var family in families.Values
                    .Where(f => f.Den is { } den && den.dimension == pos.Dimension
                        && (den.X + .5 - pos.X) * (den.X + .5 - pos.X)
                         + (den.Y - pos.Y) * (den.Y - pos.Y)
                         + (den.Z + .5 - pos.Z) * (den.Z + .5 - pos.Z) < 96 * 96)
                    .OrderBy(f => (f.Den!.X + .5 - pos.X) * (f.Den.X + .5 - pos.X)
                        + (f.Den.Y - pos.Y) * (f.Den.Y - pos.Y)
                        + (f.Den.Z + .5 - pos.Z) * (f.Den.Z + .5 - pos.Z))
                    .Take(32))
                {
                    var den = family.Den!;
                    markers.Add(new ScentMarker
                    {
                        X = den.X + .5, Y = den.Y + .55 + offset, Z = den.Z + .5,
                        Color = ColorUtil.ToRgba(255, 255, 184, 64), Kind = "den",
                        Detail = Label("den-marker", family.Kind ?? "natural", den.X, den.Y, den.Z, family.Members.Count)
                    });
                }
            }
            if (markers.Count > MaximumDebugMarkers)
                markers.RemoveRange(MaximumDebugMarkers, markers.Count - MaximumDebugMarkers);
            debugChannel.SendPacket(new ScentDebugFrame { Dimension = pos.Dimension, Markers = markers.ToArray(), Status = status }, player);
        }
    }

    internal static string ShortTaskName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "-") return "-";
        if (name.StartsWith("AiTask", StringComparison.Ordinal)) name = name[6..];
        if (name.StartsWith("EntityBehavior", StringComparison.Ordinal)) name = name[14..];
        return name.Length <= 28 ? name : name[..28];
    }
}
