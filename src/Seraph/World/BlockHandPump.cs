using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.World;

public sealed class BlockHandPump : Block, IMultiBlockColSelBoxes
{
    private static readonly Cuboidf BaseBox = new(0, 0, 0, 1, .75f, 1);
    private static readonly Cuboidf BodyBox = new(.28f, .75f, .275f, .72f, 1.60f, .715f);
    internal static readonly Cuboidf GripBox = new(.42f, 1.10f, .715f, .58f, 1.83f, 1.365f);
    private static readonly Cuboidf[][] WithBody = FixtureOrientation.Boxes([BaseBox, BodyBox]);
    private static readonly Cuboidf[][] WithGrip = FixtureOrientation.Boxes([BaseBox, BodyBox, GripBox]);
    private static readonly Cuboidf[][] UpperBody = Upper(WithBody), UpperGrip = Upper(WithGrip);
    private static Cuboidf[][] Upper(Cuboidf[][] boxes) => boxes.Select(set => set.Select(box => box.Clone().Translate(0, -1, 0)).ToArray()).ToArray();

    public override bool DoPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ItemStack itemstack)
    {
        var pos = byPlayer.Entity.Pos;
        var ahead = pos.HorizontalAheadCopy(1);
        var dx = ahead.X - pos.X;
        var dz = ahead.Z - pos.Z;
        var direction = Math.Abs(dx) > Math.Abs(dz) ? dx > 0 ? 1 : 3 : dz > 0 ? 2 : 0;
        if (!base.DoPlaceBlock(world, byPlayer, blockSel, itemstack)) return false;
        if (world.BlockAccessor.GetBlockEntity(blockSel.Position) is BlockEntityHandPump pump)
        {
            pump.Orient(direction);
        }
        return true;
    }

    public override Cuboidf[] GetCollisionBoxes(IBlockAccessor accessor, BlockPos pos)
        => accessor.GetBlockEntity(pos) is BlockEntityHandPump { HasBody: true } pump ? WithBody[pump.Direction] : CollisionBoxes;

    public override Cuboidf[] GetSelectionBoxes(IBlockAccessor accessor, BlockPos pos)
        => accessor.GetBlockEntity(pos) is BlockEntityHandPump { HasHandle: true } pump ? WithGrip[pump.Direction] : GetCollisionBoxes(accessor, pos);

    public Cuboidf[] MBGetCollisionBoxes(IBlockAccessor accessor, BlockPos pos, Vec3i offset)
        => accessor.GetBlockEntity(pos.AddCopy(offset)) is BlockEntityHandPump { HasBody: true } p ? UpperBody[p.Direction] : [];
    public Cuboidf[] MBGetSelectionBoxes(IBlockAccessor accessor, BlockPos pos, Vec3i offset)
        => accessor.GetBlockEntity(pos.AddCopy(offset)) is BlockEntityHandPump { HasHandle: true } p ? UpperGrip[p.Direction] : MBGetCollisionBoxes(accessor, pos, offset);

    public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
    {
        if (world.BlockAccessor.GetBlockEntity(blockSel.Position) is not BlockEntityHandPump pump) return false;
        if (!pump.IsAssembled)
        {
            if (world.Side == EnumAppSide.Server) pump.Install(byPlayer);
            return true;
        }
        return blockSel.SelectionBoxIndex == 2 && pump.Press(byPlayer, start: true);
    }

    public override bool OnBlockInteractStep(float secondsUsed, IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        => blockSel != null && world.BlockAccessor.GetBlockEntity(blockSel.Position) is BlockEntityHandPump pump && pump.Press(byPlayer, start: false);

    public override void OnBlockInteractStop(float secondsUsed, IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        => (world.BlockAccessor.GetBlockEntity(blockSel.Position) as BlockEntityHandPump)?.Release(byPlayer);

    public override bool OnBlockInteractCancel(float secondsUsed, IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, EnumItemUseCancelReason cancelReason)
    {
        if (blockSel != null) OnBlockInteractStop(secondsUsed, world, byPlayer, blockSel);
        return true;
    }

    public override string GetPlacedBlockName(IWorldAccessor world, BlockPos pos)
        => world.BlockAccessor.GetBlockEntity(pos) is BlockEntityHandPump { IsAssembled: true }
            ? Lang.Get("vsslssmod:handpump-name") : base.GetPlacedBlockName(world, pos);

    public override string GetPlacedBlockInfo(IWorldAccessor world, BlockPos pos, IPlayer forPlayer)
        => world.BlockAccessor.GetBlockEntity(pos) is BlockEntityHandPump pump ? pump.PumpInfo(forPlayer) : base.GetPlacedBlockInfo(world, pos, forPlayer);
}
