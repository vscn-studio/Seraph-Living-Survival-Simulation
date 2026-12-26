using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace Seraph.Client;

// Snap only for drawing. Never send a jaw transform back to physics or to the server.
internal sealed class CarcassPose : IRenderer
{
    private readonly ICoreClientAPI api;
    private readonly HashSet<Entity> attached = [];
    private readonly List<(Entity Body, double X, double Y, double Z)> originals = [];
    private readonly List<(EntityAgent Wolf, float Yaw, float HeadYaw, float Pitch)> pulling = [];
    public double RenderOrder => .32;
    public int RenderRange => 48;

    internal CarcassPose(ICoreClientAPI api)
    {
        this.api = api;
        api.Event.OnEntityLoaded += Listen;
        api.Event.OnEntitySpawn += Listen;
        api.Event.OnEntityDespawn += Forget;
        api.Event.RegisterRenderer(this, EnumRenderStage.Before, "vsslssmod-carry");
        api.Event.RegisterRenderer(this, EnumRenderStage.AfterFinalComposition, "vsslssmod-release");
    }

    private void Listen(Entity entity)
    {
        if (entity is not (EntityAgent or EntityItem) || entity is EntityPlayer) return;
        void Changed()
        {
            if (entity.WatchedAttributes.GetLong("vsslssmodCarriedBy") > 0) attached.Add(entity);
            else attached.Remove(entity);
        }
        entity.WatchedAttributes.RegisterModifiedListener("vsslssmodCarriedBy", Changed);
        Changed();
    }

    private void Forget(Entity entity, EntityDespawnData reason) => attached.Remove(entity);

    private static Vector3 Mouth(EntityAgent wolf)
    {
        var pos = wolf.Pos;
        if (wolf.AnimManager?.Animator?.GetPosebyName("Jaw") is { AnimModelMatrix: { Length: 16 } m } jaw
            && jaw.ForElement.From is { } from && jaw.ForElement.To is { } to)
        {
            var tip = new Vector3((float)(to[0] - from[0]) * .2f, (float)(to[1] - from[1]), (float)(to[2] - from[2]) * .5f) / 16;
            var model = new Matrix4x4(m[0],m[1],m[2],m[3],m[4],m[5],m[6],m[7],m[8],m[9],m[10],m[11],m[12],m[13],m[14],m[15]);
            var v = (Vector3.Transform(tip, model) - new Vector3(.5f, 0, .5f)) * wolf.Properties.Client.Size;
            if (v.LengthSquared() is > .18f and < 4)
                return Vector3.Transform(v, Matrix4x4.CreateRotationY(pos.Yaw + MathF.PI / 2));
        }
        // Match the server anchor. Looking around must not move the carcass
        // away from the animal's mouth.
        var yaw = pos.Yaw;
        return new Vector3(MathF.Sin(yaw) * .94f, .72f, MathF.Cos(yaw) * .94f);
    }

    public void OnRenderFrame(float dt, EnumRenderStage stage)
    {
        Restore();
        if (stage != EnumRenderStage.Before || attached.Count == 0 || api.World.Player?.Entity is not { } player) return;
        foreach (var body in attached)
        {
            if (api.World.GetEntityById(body.WatchedAttributes.GetLong("vsslssmodCarriedBy")) is not EntityAgent { Alive: true } wolf
                || wolf.Pos.Dimension != player.Pos.Dimension || wolf.Pos.SquareDistanceTo(player.Pos) > 48*48
                || wolf.Pos.Dimension != body.Pos.Dimension || body.Pos.SquareDistanceTo(wolf.Pos) > 16) continue;
            if (body.WatchedAttributes.GetBool("vsslssmodDragging"))
            {
                // The traverser moves towards home, but the animal backs up
                // facing its load. The carcass retains its physical floor height.
                var p = wolf.Pos;
                pulling.Add((wolf, p.Yaw, p.HeadYaw, p.HeadPitch));
                p.Yaw = (float)Math.Atan2(body.Pos.X - p.X, body.Pos.Z - p.Z);
                p.HeadYaw = 0;
                p.HeadPitch = -.55f;
                continue;
            }
            var offset = Mouth(wolf);
            var pos = body.Pos;
            originals.Add((body, pos.X, pos.InternalY, pos.Z));
            pos.SetPos(wolf.Pos.X + offset.X, wolf.Pos.InternalY + offset.Y - (body is EntityItem ? .12 : .32), wolf.Pos.Z + offset.Z);
        }
    }

    private void Restore()
    {
        foreach (var (body, x, y, z) in originals) body.Pos.SetPos(x, y, z);
        originals.Clear();
        foreach (var (wolf, yaw, headYaw, pitch) in pulling)
        {
            wolf.Pos.Yaw = yaw;
            wolf.Pos.HeadYaw = headYaw;
            wolf.Pos.HeadPitch = pitch;
        }
        pulling.Clear();
    }

    public void Dispose()
    {
        Restore();
        api.Event.OnEntityLoaded -= Listen;
        api.Event.OnEntitySpawn -= Listen;
        api.Event.OnEntityDespawn -= Forget;
        api.Event.UnregisterRenderer(this, EnumRenderStage.Before);
        api.Event.UnregisterRenderer(this, EnumRenderStage.AfterFinalComposition);
        attached.Clear();
    }
}
