using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using Vintagestory.GameContent.Mechanics;

namespace Seraph.World;

internal enum TimberStation { Feedrack, Delimber, Crosscut, Rollers, Diverter, Collector }

// Keep the original oriented block IDs in the world. The stack passed to SetBlock
// distinguishes a newly crafted frame from a complete machine in an old inventory.
public sealed class BlockTimberFrame : Block
{
    public override bool TryPlaceBlock(IWorldAccessor world, IPlayer byPlayer, ItemStack itemstack, BlockSelection blockSel, ref string failureCode)
    {
        var machine = world.GetBlock(new AssetLocation("vsslssmod", $"timberline-{Variant["kind"]}-north"));
        return machine is BlockTimberLine line && line.TryPlaceBlock(world, byPlayer, itemstack, blockSel, ref failureCode);
    }
}

public sealed class BlockTimberLine : BlockMPBase
{
    internal TimberStation Station { get; private set; }
    internal BlockFacing Output { get; private set; } = BlockFacing.NORTH;
    internal string[] Parts { get; private set; } = [];

    public override void OnLoaded(ICoreAPI api)
    {
        base.OnLoaded(api);
        Station = Enum.Parse<TimberStation>(Variant["kind"], true);
        Output = BlockFacing.FromCode(Variant["side"]);
        Parts = Station switch
        {
            TimberStation.Feedrack => ["angle", "feedrollers", "cradle"],
            TimberStation.Delimber => ["angle", "griprollers", "geartrain", "ring", "knives"],
            TimberStation.Crosscut => ["angle", "griprollers", "crank", "hoist", "sash", "blade"],
            TimberStation.Rollers => ["angle", "rollers"],
            TimberStation.Diverter => ["index", "table"],
            TimberStation.Collector => ["funnel", "gate"],
            _ => throw new InvalidOperationException(Code.ToString())
        };
        // The multiblock proxies offset these same controller-relative boxes.
        Cuboidf[] boxes = Station switch
        {
            TimberStation.Feedrack => [new(0, 0, -1, 1, .86f, 2),
                new(0, .86f, -1, .26f, 1.3f, 2), new(.74f, .86f, -1, 1, 1.3f, 2)],
            TimberStation.Delimber => [new(-.85f, 0, -1, 1.85f, .2f, 2), new(0, .2f, -1, 1, .89f, 2),
                new(-.65f, .2f, 0, 1.65f, 1.44f, 1), new(-.25f, 1.44f, .3f, 1.25f, 1.97f, .7f),
                new(-.9f, .25f, -.36f, -.08f, 1.6f, 0), new(-.62f, .2f, 1, -.32f, .75f, 1.8f)],
            TimberStation.Crosscut => [new(-.85f, 0, -1, 1.85f, .2f, 2), new(0, .2f, -1, 1, .89f, 2),
                new(-.85f, .2f, 0, -.49f, 2.94f, .94f), new(1.49f, .2f, 0, 1.85f, 2.94f, .94f),
                new(-.49f, .88f, .15f, 1.49f, 2.8f, .88f), new(-.94f, .2f, .94f, 0, 1.55f, 1.95f)],
            _ => [new(0, 0, 0, 1, .875f, 1)]
        };
        CollisionBoxes = SelectionBoxes = boxes.Select(box => FixtureOrientation.Rotate(box, Output.Index)).ToArray();
    }

    public override bool CanPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ref string failureCode)
    {
        if (!base.CanPlaceBlock(world, byPlayer, blockSel, ref failureCode)) return false;
        var allowed = true;
        GetBehavior<BlockBehaviorMultiblock>()?.IterateOverEach(blockSel.Position, pos =>
            allowed = world.Claims.TryAccess(byPlayer, pos, EnumBlockAccessFlags.BuildOrBreak));
        if (!allowed) failureCode = "claimed";
        return allowed;
    }

    public override bool HasMechPowerConnectorAt(IWorldAccessor world, BlockPos pos, BlockFacing face, BlockMPBase forBlock)
        => Station != TimberStation.Collector && face == BlockFacing.DOWN;

    public override void DidConnectAt(IWorldAccessor world, BlockPos pos, BlockFacing face) { }

    public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos)
        => new(world.GetBlock(new AssetLocation("vsslssmod", "timberframe-" + Variant["kind"])));

    public override string GetPlacedBlockName(IWorldAccessor world, BlockPos pos)
        => world.BlockAccessor.GetBlockEntity(pos) is BlockEntityTimberLine { IsAssembled: true }
            ? new ItemStack(this).GetName() : base.GetPlacedBlockName(world, pos);

    public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1)
    {
        var frame = OnPickBlock(world, pos);
        if (world.BlockAccessor.GetBlockEntity(pos) is not BlockEntityTimberLine line) return [frame];
        return [frame, .. Parts.Where(line.HasPart).Select(line.PartStack)];
    }

    public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer)
    {
        if (world.BlockAccessor.GetBlockEntity(selection.Position) is not BlockEntityTimberLine { IsAssembled: false } line)
            return base.GetPlacedBlockInteractionHelp(world, selection, forPlayer);
        if (line.PartsFitted)
            return [new WorldInteraction
            {
                ActionLangCode = "vsslssmod:timber-drive-nails",
                MouseButton = EnumMouseButton.Right,
                Itemstacks = [new ItemStack(world.GetItem(new AssetLocation("game:metalnailsandstrips-iron")))]
            }];
        return [new WorldInteraction
        {
            ActionLangCode = "vsslssmod:timber-install",
            MouseButton = EnumMouseButton.Right,
            Itemstacks = Parts.Where(line.CanInstall).Select(line.PartStack).ToArray()
        }];
    }

    public override bool TryPlaceBlock(IWorldAccessor world, IPlayer byPlayer, ItemStack itemstack, BlockSelection blockSel, ref string failureCode)
    {
        if (!base.TryPlaceBlock(world, byPlayer, itemstack, blockSel, ref failureCode)) return false;
        if (Station != TimberStation.Collector) tryConnect(world, byPlayer, blockSel.Position, BlockFacing.DOWN);
        return true;
    }

    public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
    {
        if (byPlayer.Entity.Controls.ShiftKey && byPlayer.InventoryManager.ActiveHotbarSlot.Itemstack?.Block != null)
            return false;
        if (!world.Claims.TryAccess(byPlayer, blockSel.Position, EnumBlockAccessFlags.Use)) return false;
        return world.BlockAccessor.GetBlockEntity(blockSel.Position) is BlockEntityTimberLine line && line.Interact(byPlayer);
    }
}

// A terminal load, like the vanilla mill. The individual shafts have different axes and
// pivots, so the client renders them separately instead of spinning the complete block.
public sealed class TimberDrive(BlockEntity entity) : BEBehaviorMPBase(entity)
{
    // Both cutter drives use a 12-tooth wheel, a transfer gear and an 8-tooth pinion.
    internal const float StepUp = 12f / 8;
    private const float RatedSpeed = 2f;
    private bool Geared => ((BlockTimberLine)Block).Station is TimberStation.Crosscut or TimberStation.Delimber;
    protected override CompositeShape GetShape() => null!;
    public override MechPowerPath[] GetMechPowerExits(MechPowerPath fromExitTurnDir) => [];
    public float Speed => Math.Abs((Network?.Speed ?? 0) * GearedRatio);
    internal float WorkingSpeed => Geared ? Speed * StepUp : Speed;
    internal bool Overspeed => Geared && WorkingSpeed > RatedSpeed;
    public override float GetResistance() => Blockentity is not BlockEntityTimberLine { IsAssembled: true } ? 0 : ((BlockTimberLine)Block).Station switch
    {
        TimberStation.Crosscut => .075f * StepUp,
        TimberStation.Delimber => .055f * StepUp,
        _ => .008f
    };
}
