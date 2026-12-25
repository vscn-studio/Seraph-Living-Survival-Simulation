using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    // A brief inspection, never a combat target or a meal. Downed owns aggro,
    // revival and damage rules. Nothing here changes its player attributes.
    private sealed class Fallen(EntityPlayer player, double now)
    {
        internal readonly EntityPlayer Player = player;
        internal readonly int Dimension = player.Pos.Dimension;
        internal double Seen = now, Until = now + 12;
        internal long Visitor;
        internal double Arrived = -1;
    }
    private readonly Dictionary<string, Fallen> fallen = [];
    private readonly HashSet<Source> rescueArea = [];

    private bool ObserveFall(string uid, EntityPlayer player, double seconds)
    {
        if (!player.WatchedAttributes.GetBool("downed") || !api.ModLoader.IsModEnabled("downed")) return false;
        if (!fallen.TryGetValue(uid, out var site) || site.Player != player || site.Dimension != player.Pos.Dimension)
        {
            if (site != null) ReleaseVisitor(site);
            fallen[uid] = site = new Fallen(player, seconds);
        }
        site.Seen = seconds;
        var attrs = player.WatchedAttributes;
        if (attrs.GetBool("dragged") || attrs.GetBool("carried") || attrs.GetBool("stowed") || player.MountedOn != null)
            site.Until = seconds;
        return true;
    }

    private void ReleaseVisitor(Fallen site)
    {
        if (site.Visitor == 0 || !minds.TryGetValue(site.Visitor, out var m) || m.Target?.Kind != SourceKind.Downed) return;
        CancelMove(site.Visitor);
        ResetHead(site.Visitor);
        m.Target = m.Last = null;
        m.State = "Idle";
        m.Score = 0;
        m.InspectUntil = 0;
    }

    private void SampleFalls(double seconds)
    {
        if (fallen.Count == 0) return;
        foreach (var (uid, site) in fallen.ToArray())
        {
            if (site.Seen != seconds)
            {
                ReleaseVisitor(site);
                fallen.Remove(uid);
                continue;
            }
            var pos = site.Player.Pos;
            foreach (var other in playerPositions)
                if (other != pos && other.Dimension == pos.Dimension && other.SquareDistanceTo(pos) <= 4 * 4)
                    site.Until = seconds;
            if (seconds >= site.Until) { ReleaseVisitor(site); continue; }
            sources.Add(new(pos.X, pos.Y, pos.Z, pos.Dimension, SourceKind.Downed, 12, Owner: uid));
        }
    }

    private bool NearFall(Source s)
    {
        if (fallen.Count == 0 || s.Kind is SourceKind.Downed or SourceKind.Fire) return false;
        if (s.Kind is SourceKind.Carrier or SourceKind.Trail or SourceKind.Blood && s.Owner != null && fallen.ContainsKey(s.Owner)) return true;
        foreach (var site in fallen.Values)
            if (s.Dimension == site.Dimension && s.DistanceSquared(site.Player.Pos) <= 5 * 5) return true;
        return false;
    }

    private void InspectFall(EntityAgent a, Mind m, Source s, double seconds, ref int starts)
    {
        var site = fallen[s.Owner!];
        var id = a.EntityId;
        var distance = s.DistanceSquared(a.Pos);
        var approaching = m.Target is { Kind: SourceKind.Downed } prior && prior.Owner == s.Owner;

        if (site.Visitor == 0 && distance > 3.5 * 3.5 && starts <= 0) return;
        if (!approaching) CancelMove(id);
        site.Visitor = id;
        m.Target = s;
        m.Last = null;
        m.Shared = false;
        m.State = "Approach";
        if (distance > 3.5 * 3.5 && site.Arrived < 0)
        {
            if (!moves.ContainsKey(id) && starts > 0)
            {
                starts--;
                if (!StartMove(a, s, ScentResponse.Aggressive, seconds)) site.Visitor = 0;
            }
            return;
        }
        CancelMove(id);
        if (site.Arrived < 0)
        {
            site.Arrived = seconds;
            m.InspectUntil = seconds + 4;
            if (a.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is { } manager
                && manager.ActiveTasksBySlot[0] is { } task && Movement.Ambient(task)) manager.StopTask(0);
            Face(a, s);
            Sniff(a, m, true, seconds);
            var path = a.Code.Path;
            if (!path.StartsWith("bear-") && a.AnimManager is { } anim && !anim.IsAnimationActive("sniff"))
            {
                var clip = new AnimationMetaData { Code = "sniff", Animation = "sniff", AnimationSpeed = 1 }.Init();
                if (anim.StartAnimation(clip)) m.Animation = clip;
            }
            var sound = path.StartsWith("wolf-") ? "wolf/growl1" : path.StartsWith("bear-") ? "bear/growl1" : "hyena/growl";
            a.World.PlaySoundAt(new AssetLocation("game:sounds/creature/" + sound), a, null, true, 16, .55f);
        }
        var elapsed = seconds - site.Arrived;
        if (elapsed < 4 && distance <= 5 * 5)
        {
            Face(a, s);
            if (elapsed >= 2 && m.NextSniff <= site.Arrived + 8)
                Sniff(a, m, false, seconds);
            m.State = elapsed < 2 ? "Inspect" : "Watch";
            return;
        }
        site.Until = seconds;
        site.Visitor = 0;
        m.InspectUntil = 0;
        m.Target = null;
        m.State = "Withdraw";
        m.WithdrawUntil = seconds + 4;
        if (starts > 0 && distance < 6 * 6)
        {
            starts--;
            StartMove(a, s with { Range = 4 }, ScentResponse.Avoid, seconds);
        }
    }
}
