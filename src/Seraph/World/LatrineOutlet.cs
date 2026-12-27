using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.World;

// Keep the destination fixed during the action. Removing a barrel must never redirect a pending deposit.
internal sealed class LatrineOutlet
{
    private readonly BlockPos origin;
    private readonly LatrineWasteStorage? barrel;
    private readonly ManureGroundStorage? ground;
    private readonly BlockEntity? pile;
    private readonly int originalBlock;
    private readonly int quantity;
    internal BlockPos Position { get; }
    internal int AvailablePortions => barrel?.AvailablePortions ?? ground!.Capacity - quantity;
    internal string FullMessage => barrel is null ? "latrine-ground-full" : "latrine-full";

    private LatrineOutlet(BlockPos origin, LatrineWasteStorage barrel)
    {
        this.origin = origin.Copy();
        this.barrel = barrel;
        Position = barrel.Position;
    }

    private LatrineOutlet(BlockPos origin, BlockPos position, ManureGroundStorage ground, BlockEntity? pile, int quantity)
    {
        this.origin = origin.Copy();
        Position = position;
        this.ground = ground;
        this.pile = pile;
        originalBlock = pile is null ? 0 : ground.BlockId;
        this.quantity = quantity;
    }

    // The plate is only two voxels high, so feet normally occupy the latrine cell itself.
    internal static BlockEntityLatrine? UnderFeet(IBlockAccessor blocks, BlockPos feet)
        => blocks.GetBlockEntity(feet) as BlockEntityLatrine
            ?? blocks.GetBlockEntity(feet.DownCopy()) as BlockEntityLatrine;

    internal static LatrineOutlet? Resolve(IWorldAccessor world, BlockPos origin, ManureGroundStorage? ground)
    {
        if (LatrineWasteStorage.FindBottom(world, origin) is not { } bottom) return null;
        var blocks = world.BlockAccessor;
        var block = blocks.GetBlock(bottom, BlockLayersAccess.Solid);
        if (block is BlockBarrel)
            return LatrineWasteStorage.ReadAt(world, origin, bottom) is { } barrel ? new(origin, barrel) : null;
        if (ground is null) return null;
        if (block.Id == ground.BlockId)
        {
            var support = bottom.DownCopy();
            if (blocks.GetChunkAtBlockPos(support) is null || !blocks.GetBlock(support).SideSolid[BlockFacing.UP.Index]
                || !ground.TryRead(world, bottom, out var quantity)) return null;
            return new(origin, bottom, ground, blocks.GetBlockEntity(bottom), quantity);
        }
        if (!block.SideSolid[BlockFacing.UP.Index]) return null;
        return new(origin, bottom.UpCopy(), ground, null, 0);
    }

    internal bool CanUse(IWorldAccessor world, IPlayer player)
        => world.Claims.TryAccess(player, origin, EnumBlockAccessFlags.Use)
            && world.Claims.TryAccess(player, origin.DownCopy(), EnumBlockAccessFlags.Use)
            && world.Claims.TryAccess(player, Position, barrel is null ? EnumBlockAccessFlags.BuildOrBreak : EnumBlockAccessFlags.Use);

    internal bool Matches(IWorldAccessor world)
    {
        if (barrel is not null) return barrel.Matches(world);
        var current = Resolve(world, origin, ground);
        return current is { barrel: null } && current.Position.Equals(Position)
            && ReferenceEquals(current.pile, pile) && current.quantity == quantity;
    }

    internal bool TryAdd(IWorldAccessor world, int count, IReadOnlyDictionary<string, double> pathogens, double massG)
    {
        if (barrel is not null) return barrel.TryAdd(world, count, pathogens, massG);
        try
        {
            if (count < 1 || count > AvailablePortions || !Matches(world)) return false;
            // A flush floor leaves no empty cell for a pile. Drop the items in the opening instead.
            if (Position.Equals(origin)) return ground!.Drop(world, Position, count, massG, pathogens);
            ground!.Add(world, Position, originalBlock, quantity, count, pathogens, massG);
            WaterQuality.Invalidate(world, Position);
            return true;
        }
        catch (Exception ex)
        {
            world.Logger.Error("[vsslssmod] Latrine ground deposit failed at {0}: {1}", Position, ex);
            return false;
        }
    }
}
