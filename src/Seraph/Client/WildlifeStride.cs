using Seraph.Core.Framework;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace Seraph.Client;

// 1.22 reads the network animation speed only when a clip starts. Match the
// playing instance to interpolated client displacement, including native AI.
internal sealed class WildlifeStride : IDisposable
{
    private readonly ICoreClientAPI api;
    private readonly long listener;
    private readonly Dictionary<EntityAgent, Sample> animals = [];

    internal WildlifeStride(ICoreClientAPI api)
    {
        this.api = api;
        api.Event.OnEntityLoaded += Add;
        api.Event.OnEntitySpawn += Add;
        api.Event.OnEntityDespawn += Remove;
        api.Event.LeaveWorld += animals.Clear;
        listener = api.Event.RegisterGameTickListener(Tick, 100);
    }

    private void Add(Entity entity)
    {
        if (entity is EntityAgent a and not EntityPlayer && a.Code is { Domain: "game" }
            && ScentModel.FoodRole(a.Code.Path) != FoodChainRole.None)
            animals.TryAdd(a, new Sample());
    }

    private void Remove(Entity entity, EntityDespawnData reason)
    {
        if (entity is EntityAgent a) animals.Remove(a);
    }

    private void Tick(float dt)
    {
        if (api.IsGamePaused || api.World.Player?.Entity is not { } player) return;
        var now = api.World.ElapsedMilliseconds;
        foreach (var (animal, sample) in animals)
        {
            if (!animal.Alive || animal.Swimming || animal.MountedOn != null
                || animal.Pos.SquareDistanceTo(player.Pos) > 64*64
                || animal.WatchedAttributes.GetInt("generation") > 0 || animal.WatchedAttributes.GetBool("tamed")
                || !string.IsNullOrEmpty(animal.WatchedAttributes.GetString("ownerUid"))) continue;
            sample.Update(animal, now);
        }
    }

    internal static float Rate(string gait, double speed, int frames, double height)
    {
        // A cycle spans two footfalls per side in the stock wolf walk (56
        // frames), and a single bound in run/canter (24 frames). Scale the
        // nominal ground covered per cycle for differently sized animals.
        var stride = gait switch { "walk" => 1.45, "trot" => 1.7, "canter" => 2.0, _ => 2.25 };
        var length = stride * Math.Clamp(height, .55, 1.8);
        return (float)Math.Clamp(speed * frames / (30 * length), .45, 3.6);
    }

    private sealed class Sample
    {
        private double x, z, speed;
        private long at;
        private AnimationMetaData? local;

        internal void Update(EntityAgent a, long now)
        {
            var elapsed = (now - at) * .001;
            var dx = a.Pos.X - x;
            var dz = a.Pos.Z - z;
            at = now;
            x = a.Pos.X;
            z = a.Pos.Z;
            if (elapsed is <= 0 or > .6 || dx*dx + dz*dz > 25) { speed = 0; return; }
            var measured = Math.Sqrt(dx*dx + dz*dz) / elapsed;
            speed += (measured - speed) * Math.Min(1, elapsed / .28);
            if (a.AnimManager is not { Animator: { } animator, ActiveAnimationsByAnimCode: { } clips }) return;
            foreach (var (name, clip) in clips)
            {
                if (name is not ("run" or "walk" or "canter" or "trot") || clip.ClientSide
                    || animator.GetAnimationState(name) is not { Animation.QuantityFrames: > 0 } state) continue;
                if (!ReferenceEquals(local, clip))
                {
                    // The original metadata may be shared by other animals.
                    local = clip.Clone();
                    clips[name] = local;
                    if (ReferenceEquals(state.meta, clip)) state.meta = local;
                }
                local.AnimationSpeed = Rate(name, speed, state.Animation.QuantityFrames, a.SelectionBox.Y2);
                break;
            }
        }
    }

    public void Dispose()
    {
        api.Event.OnEntityLoaded -= Add;
        api.Event.OnEntitySpawn -= Add;
        api.Event.OnEntityDespawn -= Remove;
        api.Event.LeaveWorld -= animals.Clear;
        api.Event.UnregisterGameTickListener(listener);
        animals.Clear();
    }
}
