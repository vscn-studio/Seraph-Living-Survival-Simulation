using System.Buffers.Binary;
using Seraph.Core.Framework;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Seraph.World;

public sealed class BlockEntityHandPump : BlockEntityWellHead
{
    private const int StrokePacket = 1001;
    private const int ReleasePacket = 1002;
    private const int StrokeMs = 1250;
    private const int PumpSoundRange = 16;
    private static readonly AssetLocation DryStrokeSound = new("vsslssmod:sounds/effect/handpump");
    private static readonly AssetLocation WetStrokeSound = new("vsslssmod:sounds/effect/handpump-water");
    private static readonly (AssetLocation Item, int Count, string Help)[] Steps = [
        (new("game:metalplate-iron"), 1, "plate"), (new("game:metalnailsandstrips-iron"), 4, "bolts"),
        (new("vsslssmod:pumpsleeve"), 1, "body"),
        (new("vsslssmod:pumphandle"), 1, "handle"), (new("vsslssmod:pumppiston"), 1, "piston")
    ];
    private int stage;
    private long nextStrokeMs;
    private long operatorId, lastHeldMs;
    private long renderedOperator, lastVisualMs;
    private bool legacyExtraSleeve;
    private MeshData? stageMesh;
    private MeshData? idleMovingParts;
    private ILoadedSound? pumpSound;
    private bool? pumpSoundWet;
    internal bool IsAssembled => stage == Steps.Length;
    protected override bool HasBucketRig => false;
    internal bool HasBody => stage >= 3;
    internal bool HasHandle => stage >= 4;

    internal void Orient(int direction)
    {
        Direction = direction;
        UpdateMesh();
        MarkDirty(true);
    }

    internal void Install(IPlayer player)
    {
        if (IsAssembled || !Api.World.Claims.TryAccess(player, Pos, EnumBlockAccessFlags.BuildOrBreak)) return;
        var hand = player.InventoryManager.ActiveHotbarSlot;
        var step = Steps[stage];
        if (hand.Itemstack?.Collectible.Code != step.Item || hand.StackSize < step.Count
            || stage == 0 && player.Entity.LeftHandItemSlot.Itemstack?.Collectible.Tool != EnumTool.Hammer) return;
        if (player.WorldData.CurrentGameMode != EnumGameMode.Creative)
        {
            hand.TakeOut(step.Count);
            hand.MarkDirty();
        }
        stage++;
        var installSound = stage switch
        {
            1 or 2 or 3 => new AssetLocation("game:sounds/effect/anvilhit1"),
            4 => new AssetLocation("game:sounds/block/planks"),
            _ => new AssetLocation("game:sounds/block/leather")
        };
        Api.World.PlaySoundAt(installSound, Pos, .92, null, false);
        MarkDirty(true);
    }

    internal bool Press(IPlayer player, bool start)
    {
        if (!IsAssembled || !player.Entity.RightHandItemSlot.Empty || !player.Entity.LeftHandItemSlot.Empty
            || !player.Entity.Alive || !Api.World.Claims.TryAccess(player, Pos, EnumBlockAccessFlags.Use)) return false;
        var time = Api.World.ElapsedMilliseconds;
        var id = player.Entity.EntityId;
        var facing = BlockFacing.HORIZONTALS[Direction];
        var dx = player.Entity.Pos.X - (Pos.X + .5 - .575 * facing.Normali.X);
        var dz = player.Entity.Pos.Z - (Pos.Z + .5 - .575 * facing.Normali.Z);
        if (dx * dx + dz * dz > 1.1 * 1.1 || Math.Abs(player.Entity.Pos.Y - Pos.Y) > 1) return false;
        if (!start && operatorId != id || operatorId != 0 && operatorId != id && time - lastHeldMs < 2000) return false;
        var continuing = operatorId == id && !start;
        operatorId = id;
        lastHeldMs = time;
        if (time < nextStrokeMs || Api is not ICoreServerAPI server) return true;
        nextStrokeMs = continuing ? Math.Max(nextStrokeMs + StrokeMs, time + StrokeMs / 2) : time + StrokeMs;
        RefreshServerState(stroke: true);
        double outflow = 0, captured = 0;
        var landing = 0f;
        if (WellComplete)
        {
            var available = WellReservoir.PumpOutflow(StorageL, CapacityL);
            var batch = StoredWater with { VolumeL = available };
            if (available > 0 && TryDraw(available))
            {
                outflow = available;
                captured = FillReceiver(player, batch, out landing);
            }
        }
        MarkDirty();
        var packet = new byte[11];
        BinaryPrimitives.WriteInt64LittleEndian(packet, id);
        packet[8] = (byte)Math.Clamp(Math.Ceiling(outflow * 50), 0, 250);
        packet[9] = float.IsFinite(landing) ? (byte)Math.Clamp(Math.Round((landing + 1) * 100), 0, 210) : byte.MaxValue;
        packet[10] = (byte)(outflow - captured > .001 ? 1 : 0);
        SendNearbyPacket(server, StrokePacket, packet);
        return true;
    }

    internal void Release(IPlayer player)
    {
        if (operatorId == player.Entity.EntityId) EndHold();
    }

    private void EndHold()
    {
        if (Api is ICoreServerAPI server)
        {
            var data = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(data, operatorId);
            SendNearbyPacket(server, ReleasePacket, data);
        }
        else if (renderedOperator == operatorId) StopVisual();
        operatorId = 0;
    }

    private void SendNearbyPacket(ICoreServerAPI server, int packetId, byte[] data)
    {
        foreach (var player in server.World.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            var entity = player.Entity;
            if (entity is null || !WithinSoundRange(Pos, entity.Pos.Dimension, entity.Pos.X, entity.Pos.Y, entity.Pos.Z)) continue;
            server.Network.SendBlockEntityPacket(player, Pos, packetId, data);
        }
    }

    internal static bool WithinSoundRange(BlockPos pos, int dimension, double x, double y, double z)
    {
        if (dimension != pos.dimension || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return false;
        var dx = x - (pos.X + .5);
        var dy = y - (pos.Y + .5);
        var dz = z - (pos.Z + .5);
        return dx * dx + dy * dy + dz * dz <= PumpSoundRange * PumpSoundRange;
    }

    private void StopVisual()
    {
        if (renderedOperator != 0)
        {
            Client.PumpHandPose.Unbind(renderedOperator, this);
            GetBehavior<BEBehaviorAnimatable>()?.animUtil?.StopAnimation("pump");
        }
        if (pumpSound is { IsDisposed: false, IsPlaying: true }) pumpSound.Stop();
        renderedOperator = 0;
    }

    protected override double RechargeMultiplier => WellReservoir.PumpRechargeMultiplier;
    protected override double AquiferTransfer(double naturalInflow, double capacity, double aquifer, double elapsedHours, bool stroke)
        => WellReservoir.PumpExchange(StorageL, capacity, aquifer, naturalInflow,
            operatorId == 0 ? elapsedHours : 0, stroke);

    internal double FillReceiver(IPlayer player, WaterBatch batch, out float landing)
    {
        var pos = Pos.AddCopy(BlockFacing.HORIZONTALS[Direction]);
        var accessor = Api.World.BlockAccessor;
        var block = accessor.GetBlock(pos);
        if (block.Id == 0)
        {
            pos = pos.DownCopy();
            block = accessor.GetBlock(pos);
        }
        var dy = pos.Y - Pos.Y;
        landing = block.Id == 0 ? float.NaN : dy + Math.Clamp(block.GetCollisionBoxes(accessor, pos)?.Max(b => (float?)b.Y2) ?? 0, 0, 1.1f);
        if (!Api.World.Claims.TryAccess(player, pos, EnumBlockAccessFlags.Use)) return 0;
        if (block is BlockWaterTreatment && accessor.GetBlockEntity(pos) is BlockEntityWaterTreatment treatment)
        {
            // Only the uppermost occupied half is exposed to the spout. Never
            // bypass a full filter by silently pouring into its clean outlet.
            var receiver = treatment.Slots[1].Kind == TreatmentKind.Empty ? treatment.Slots[0] : treatment.Slots[1];
            var accepted = receiver.Accept(batch);
            if (accepted > 0) treatment.Changed();
            return accepted;
        }
        if (block is BlockBathtub && BlockBathtub.GetMaster(accessor, pos) is { } bath)
        {
            var accepted = bath.AcceptInflow(player, batch);
            landing = dy + (float)(.125 + .625 * bath.WaterLitres / bath.ReservoirCapacity);
            return accepted;
        }
        if (block is not BlockLiquidContainerBase container)
            return 0;
        var barrel = accessor.GetBlockEntity(pos) as BlockEntityBarrel;
        if (barrel is { Sealed: true } || barrel is null && !container.IsTopOpened) return 0;
        var current = container.GetContent(pos);
        if (current is not null && !WaterQuality.IsWater(current)) return 0;
        var liquid = BlockEntityWaterTreatment.Liquid(Api.World, batch);
        if (liquid is null) return 0;
        var units = BlockLiquidContainerBase.GetContainableProps(liquid)!.ItemsPerLitre;
        return container.TryPutLiquid(pos, liquid, (float)batch.VolumeL) / (double)units;
    }

    internal string PumpInfo(IPlayer player)
    {
        if (!IsAssembled) return Lang.Get("vsslssmod:pump-install-" + Steps[stage].Help);
        var well = InfoText(player, showBucket: false);
        if (!WellComplete) return well;
        return well;
    }

    public override void OnBlockBroken(IPlayer byPlayer)
    {
        if (Api.Side == EnumAppSide.Server && byPlayer?.WorldData.CurrentGameMode != EnumGameMode.Creative)
        {
            foreach (var step in Steps.Take(stage))
                Api.World.SpawnItemEntity(new ItemStack(Api.World.GetItem(step.Item), step.Count), Pos.ToVec3d().Add(.5, .5, .5));
            if (legacyExtraSleeve) Api.World.SpawnItemEntity(new ItemStack(Api.World.GetItem(Steps[2].Item)), Pos.ToVec3d().Add(.5, .5, .5));
        }
        base.OnBlockBroken(byPlayer);
    }

    public override void ToTreeAttributes(ITreeAttribute tree)
    {
        base.ToTreeAttributes(tree);
        tree.SetInt("pumpStage", stage);
        tree.SetInt("pumpAssemblyVersion", 2);
        tree.SetBool("extraSleeve", legacyExtraSleeve);
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor world)
    {
        var previousStage = stage;
        var previousDir = Direction;
        stage = tree.GetInt("pumpStage");
        legacyExtraSleeve = tree.GetBool("extraSleeve");
        if (tree.GetInt("pumpAssemblyVersion", 1) == 1 && stage >= 4)
        {
            stage--;
            legacyExtraSleeve = true;
        }
        base.FromTreeAttributes(tree, world);
        if (stage < 0 || stage > Steps.Length)
            throw new InvalidDataException("Invalid hand pump state.");
        if (previousStage != stage || previousDir != Direction) UpdateMesh();
    }

    public override void Initialize(ICoreAPI api)
    {
        base.Initialize(api);
        RegisterGameTickListener(_ =>
        {
            var now = api.World.ElapsedMilliseconds;
            if (operatorId != 0 && now - lastHeldMs > 2000) EndHold();
            if (renderedOperator != 0 && now - lastVisualMs > 4000) StopVisual();
        }, 500);
        if (api.Side == EnumAppSide.Server) RegisterDelayedCallback(_ =>
        {
            // Older saves have no upper selection block. Preserve anything built above them.
            var upper = Pos.UpCopy();
            if (api.World.BlockAccessor.GetBlockEntity(Pos) == this && api.World.BlockAccessor.GetBlock(upper).Id == 0
                && api.World.GetBlock(new AssetLocation("game:multiblock-monolithic-0-p1-0")) is { } part)
                api.World.BlockAccessor.SetBlock(part.Id, upper);
        }, 20);
        UpdateMesh();
    }

    private const string ShapePath = "vsslssmod:shapes/block/handpump.json";
    internal static Shape MovingParts(ICoreAPI client)
    {
        var shape = Shape.TryGet(client, new AssetLocation(ShapePath)).Clone();
        shape.Elements = shape.Elements.Where(element => element.Name is "handle" or "piston").ToArray();
        return shape;
    }

    private void UpdateMesh()
    {
        if (Api is not ICoreClientAPI client) return;
        stageMesh = ObjectCacheUtil.GetOrCreate(client, $"vsslssmod:pumpmesh-{stage}-{Direction}", () =>
        {
            var shape = Shape.TryGet(client, new AssetLocation(ShapePath)).Clone();
            shape.Elements = shape.Elements.Where(element => element.Name switch {
                "base" => true, "plate" => stage >= 1, "bolts" => stage >= 2,
                "body" or "sleeve" or "spout" => HasBody, "handle" => HasHandle && !IsAssembled,
                _ => false
            }).ToArray();
            client.Tesselator.TesselateShape(Block, shape, out var mesh);
            return FixtureOrientation.Mesh(mesh, Direction);
        });
        idleMovingParts = IsAssembled ? ObjectCacheUtil.GetOrCreate(client, $"vsslssmod:pump-idle-parts-{Direction}", () =>
        {
            client.Tesselator.TesselateShape(Block, MovingParts(client), out var mesh);
            return FixtureOrientation.Mesh(mesh, Direction);
        }) : null;
        client.World.BlockAccessor.MarkBlockDirty(Pos);
    }

    public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tess)
    {
        if (stageMesh is null) return false;
        mesher.AddMeshData(stageMesh);
        if (idleMovingParts is not null && GetBehavior<BEBehaviorAnimatable>()?.OnTesselation(mesher, tess) != true)
            mesher.AddMeshData(idleMovingParts);
        return true;
    }

    public override void OnReceivedServerPacket(int packetid, byte[] data)
    {
        if (packetid == ReleasePacket)
        {
            if (data.Length == 8 && renderedOperator == BinaryPrimitives.ReadInt64LittleEndian(data)) StopVisual();
            return;
        }
        if (packetid != StrokePacket) { base.OnReceivedServerPacket(packetid, data); return; }
        if (Api is not ICoreClientAPI client || data.Length != 11) return;
        var anim = GetBehavior<BEBehaviorAnimatable>().animUtil;
        if (anim.animator is null)
            anim.InitializeAnimator("vsslssmod-handpump", MovingParts(client),
                rotationDeg: new Vec3f(0, -90 * Direction, 0));
        var id = BinaryPrimitives.ReadInt64LittleEndian(data);
        lastVisualMs = client.World.ElapsedMilliseconds;
        if (renderedOperator != id)
        {
            StopVisual();
            renderedOperator = id;
            anim.StartAnimation(new AnimationMetaData { Code = "pump", Animation = "pump", AnimationSpeed = 2, EaseInSpeed = 100, EaseOutSpeed = 100 }.Init());
            Client.PumpHandPose.Bind(id, this, anim);
        }
        EnsurePumpSound(client, data[8] > 0);
        if (pumpSound is { IsReady: true, IsDisposed: false, IsPlaying: false }) pumpSound.Start();
        if (data[8] > 0)
        {
            SpawnWaterDrops(client, data[8] / 250f, data[9] == byte.MaxValue ? float.NaN : data[9] / 100f - 1, data[10] != 0);
        }
    }

    private void EnsurePumpSound(ICoreClientAPI client, bool wet)
    {
        if (pumpSound is { IsDisposed: false } && pumpSoundWet == wet) return;
        DisposePumpSound();
        pumpSound = client.World.LoadSound(PumpSoundParams(Pos, wet));
        pumpSoundWet = wet;
    }

    internal static SoundParams PumpSoundParams(BlockPos pos, bool wet) => new(wet ? WetStrokeSound : DryStrokeSound)
    {
        Position = new Vec3f(pos.X + .5f, pos.Y + .5f, pos.Z + .5f),
        RelativePosition = false,
        ShouldLoop = true,
        DisposeOnFinish = false,
        Volume = .8f,
        SoundType = EnumSoundType.Sound,
        Range = PumpSoundRange,
        ReferenceDistance = 2
    };

    private void DisposePumpSound()
    {
        if (pumpSound is not { IsDisposed: false } sound) return;
        sound.Stop();
        sound.Dispose();
        pumpSound = null;
        pumpSoundWet = null;
    }

    private void SpawnWaterDrops(ICoreClientAPI client, float flow, float landing, bool spill)
    {
        var face = BlockFacing.HORIZONTALS[Direction].Normali;
        var mouth = Pos.ToVec3d().Add(.5 + .4 * face.X, 1.24, .5 + .4 * face.Z);
        var speed = .8f + .6f * flow;
        var drops = new SimpleParticleProperties(1, 1 + 2 * flow, ColorUtil.WhiteArgb, mouth, mouth.AddCopy(.025, .015, .025),
            new Vec3f(face.X * speed - .07f, -.35f, face.Z * speed - .07f),
            new Vec3f(face.X * speed + .07f, -.15f, face.Z * speed + .07f),
            .8f, 1, .12f, .23f, EnumParticleModel.Cube)
        {
            ClimateColorMap = "climateWaterTint",
            SizeEvolve = new EvolvingNatFloat(EnumTransformFunction.LINEAR, -.7f),
            WithTerrainCollision = true
        };
        var bursts = Math.Clamp((int)Math.Ceiling(6 * flow), 1, 6);
        for (int i = 0; i < bursts; i++)
            RegisterDelayedCallback(_ => client.World.SpawnParticles(drops), 1 + i * 85);
        if (!float.IsFinite(landing)) return;
        var impact = Pos.ToVec3d().Add(.5 + .96 * face.X, landing + .025, .5 + .96 * face.Z);
        RegisterDelayedCallback(_ => client.World.SpawnParticles(new WaterSplashParticles {
            BasePos = impact, AddPos = new Vec3d(.04, .02, .04), AddVelocity = new Vec3f(0, -1.5f, 0),
            QuantityMul = Math.Max(.034f, flow * (spill ? .23f : .13f))
        }), (int)(220 * Math.Sqrt(1.24 - landing)));
    }

    public override void OnBlockRemoved() { StopVisual(); DisposePumpSound(); base.OnBlockRemoved(); }
    public override void OnBlockUnloaded() { StopVisual(); DisposePumpSound(); base.OnBlockUnloaded(); }
}
