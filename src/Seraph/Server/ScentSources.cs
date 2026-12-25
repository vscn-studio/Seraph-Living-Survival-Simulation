using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace Seraph.Server;

internal sealed partial class ScentCoordinator
{
    private readonly Dictionary<long, Entity> tracked = [];
    private readonly Dictionary<AssetLocation, (ScentResponse Response, bool Scavenger)> profiles = [];
    private readonly Dictionary<BlockEntity, Source[]> blocks = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<BlockEntity> refresh = new();
    private readonly Queue<BlockEntity> urgent = new();
    private readonly HashSet<BlockEntity> dirty = new(ReferenceEqualityComparer.Instance);

    private (ScentResponse Response, bool Scavenger) ProfileFor(EntityAgent animal)
    {
        if (!profiles.TryGetValue(animal.Code, out var value))
        {
            var response = ScentModel.ResponseForAnimal(animal.Code.Path);
            profiles[animal.Code] = value = (response, response != ScentResponse.Avoid && IsScavenger(animal.Code.Path));
        }
        return value;
    }

    private void TrackSources()
    {
        api.Event.OnEntityLoaded += Track;
        api.Event.OnEntitySpawn += Track;
        api.Event.OnEntityDeath += KilledPrey;
        api.Event.OnEntityDespawn += Forget;
        foreach (var entry in api.World.LoadedEntities) Track(entry.Value);
        // Also discover containers loaded before the coordinator (e.g. a late mod startup).
        if (api.WorldManager.AllLoadedChunks is { } chunks)
            foreach (var chunk in chunks.Values)
                if (chunk.BlockEntities is { } entries)
                    foreach (var block in entries.Values) ObserveBlock(block);
    }

    private void UntrackSources()
    {
        api.Event.OnEntityLoaded -= Track;
        api.Event.OnEntitySpawn -= Track;
        api.Event.OnEntityDeath -= KilledPrey;
        foreach (var id in mealGuards.Keys.ToArray()) ReleaseMeals(id);
        foreach (var id in wolfManagers.Keys.ToArray()) ReleaseWolf(id);
        api.Event.OnEntityDespawn -= Forget;
        foreach (var id in minds.Keys) ResetHead(id);
        minds.Clear();
        foreach (var guard in pigManagers.Values) guard.Dispose();
        pigManagers.Clear();
        wolfManagers.Clear();
        foreach (var id in carried.Keys.ToArray()) Drop(id);
        strides.Clear();
        strideChecks.Clear();
        gestures.Clear(); fireChecks.Clear(); fireCells.Clear();
        tracked.Clear();
        blocks.Clear();
        dirty.Clear();
        refresh.Clear();
        urgent.Clear();
    }

    private readonly Dictionary<long, PigDefence> pigManagers = [];

    private void Track(Entity entity)
    {
        if (entity is not (EntityItem or EntityAgent)) return;
        tracked[entity.EntityId] = entity;
        if (entity.WatchedAttributes.GetBool("vsslssmodCarried") && !carried.ContainsValue(entity.EntityId))
            ClearCarrier(entity);
        if (entity is EntityAgent animal && animal is not EntityPlayer)
        {
            if (PigDefence.Supported(animal)) WatchPig(animal);
            WatchWolf(animal);
            WatchMeals(animal);
        }
    }

    private void WatchPig(EntityAgent pig)
    {
        var manager = pig.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
        if (pigManagers.TryGetValue(pig.EntityId, out var old) && old.Manager == manager) return;
        ReleasePig(pig.EntityId);
        if (manager != null) pigManagers[pig.EntityId] = new PigDefence(pig, manager, pigManagers);
    }

    private void ReleasePig(long id)
    {
        if (pigManagers.Remove(id, out var guard)) guard.Dispose();
    }

    private void Forget(Entity entity, EntityDespawnData reason)
    {
        var id = entity.EntityId;
        Drop(id);
        if (entity.WatchedAttributes.GetLong("vsslssmodCarriedBy") is var carrier && carrier != 0) Drop(carrier);
        CancelMove(id);
        pendingBites.Remove(id);
        disengaged.Remove(id);
        retreats.Remove(id);
        lastStrike.Remove(id);
        recovering.Remove(id);
        // CheckStrides retires unloaded IDs when dequeued, avoiding duplicates on rapid reload.
        gestures.Remove(id);
        ecologyPositions.Remove(entity.EntityId);
        pathWalkers.Remove(entity.EntityId);
        ReleasePig(entity.EntityId);
        ReleaseWolf(entity.EntityId);
        ReleaseMeals(entity.EntityId);
        ResetHead(entity.EntityId);
        minds.Remove(entity.EntityId);
        tracked.Remove(entity.EntityId);
        visited.Remove(entity.EntityId);
        animalCooldowns.Remove(entity.EntityId);
    }

    private static void ObserveBlock(BlockEntity __instance)
    {
        if (current is not { disposed: false } server || __instance.Api?.Side != EnumAppSide.Server) return;
        if (__instance is BlockEntityTorch or BlockEntityTorchHolder || __instance.Block?.BlockMaterial == EnumBlockMaterial.Fire)
        {
            server.IndexFlame(__instance.Pos);
            return;
        }
        if (__instance is not BlockEntityContainer && __instance.GetType().FullName != "CottageIndustry.BECompostBay") return;
        if (server.dirty.Add(__instance)) server.urgent.Enqueue(__instance);
    }

    // A single main-thread queue for initial discovery and edits. The second queue
    // revisits aging food, expiry and mods which do not issue dirty notifications.
    private void RefreshBlocks()
    {
        for (var n = Math.Min(urgent.Count, 128); n > 0; n--)
        {
            var block = urgent.Dequeue();
            dirty.Remove(block);
            if (!blocks.ContainsKey(block)) refresh.Enqueue(block);
            ReadBlock(block);
        }
        for (var n = Math.Min(refresh.Count, 48); n > 0; n--)
        {
            var block = refresh.Dequeue();
            if (!blocks.ContainsKey(block)) continue;
            ReadBlock(block);
            if (blocks.ContainsKey(block)) refresh.Enqueue(block);
        }
        foreach (var (block, values) in blocks)
        {
            if (values.Length == 0 || block is BlockEntityFirepit { IsBurning: false }
                || !ReferenceEquals(api.World.BlockAccessor.GetBlockEntity(block.Pos), block)) continue;
            sources.AddRange(values);
        }
    }

    private void ReadBlock(BlockEntity block)
    {
        if (!ReferenceEquals(api.World.BlockAccessor.GetBlockEntity(block.Pos), block))
        {
            blocks.Remove(block);
            return;
        }
        var offset = sources.Count;
        try
        {
            SampleBlock(block);
            blocks[block] = offset == sources.Count ? [] : sources.GetRange(offset, sources.Count - offset).ToArray();
        }
        catch (Exception ex)
        {
            blocks[block] = [];
            WarnSource(ex);
        }
        finally { sources.RemoveRange(offset, sources.Count - offset); }
    }

    private void WarnSource(Exception ex)
    {
        if (nextWarning > api.World.ElapsedMilliseconds) return;
        nextWarning = api.World.ElapsedMilliseconds + 60000;
        api.Logger.Warning("[vsslssmod] Skipped incompatible scent source or AI: {0}", ex);
    }
}
