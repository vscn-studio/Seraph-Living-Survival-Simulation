using System.Text;
using Seraph.Client;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.World;

public sealed class BlockEntityTimberLine : BlockEntityContainer
{
    private const float SawCycle = 1.2f;
    private static readonly string[] Modes = ["alternate", "double", "straight", "left", "right"];
    private readonly InventoryGeneric stock = new(8, "timberline", "0", null);
    private readonly HashSet<string> installed = new(StringComparer.Ordinal);
    internal int Fastened { get; private set; }
    internal int FastenerCount => Station switch
    {
        TimberStation.Feedrack => 2,
        TimberStation.Delimber => 3,
        TimberStation.Crosscut => 4,
        _ => 1
    };
    private TimberDrive? drive;
    private TimberRenderer? renderer;
    private float work;
    private int mode;
    private int cursor;
    private int lastExit;
    private int nextSlot;
    private bool blocked;
    public override InventoryBase Inventory => stock;
    public override string InventoryClassName => "timberline";
    internal TimberStation Station => ((BlockTimberLine)Block).Station;
    private string[] Parts => ((BlockTimberLine)Block).Parts;
    internal bool PartsFitted => installed.Count == Parts.Length;
    internal bool IsAssembled => PartsFitted && Fastened == FastenerCount;
    private string? Cutter => Station switch
    {
        TimberStation.Delimber => "knives",
        TimberStation.Crosscut => "blade",
        _ => null
    };
    internal BlockFacing Forward => ((BlockTimberLine)Block).Output;
    internal int Gate => mode switch { 2 => 0, 3 => -1, 4 => 1, _ => lastExit };
    internal float SawHeight => 3.5f - 8.6f * Math.Clamp(work / SawCycle, 0, 1);
    internal float CycleDuration => Station switch
    {
        TimberStation.Delimber => .9f,
        TimberStation.Crosscut => SawCycle,
        _ => .36f
    };
    internal float Work => work;
    private ItemSlot Input => stock[0];
    private ItemSlot Output => stock[1];
    private ItemSlot Sticks => stock[2];
    private bool Collector => Station == TimberStation.Collector;
    private BlockFacing Turn(int offset) => BlockFacing.HORIZONTALS[(Forward.Index + offset + 4) % 4];

    private BlockPos Outlet(BlockFacing direction)
    {
        var extended = Station is TimberStation.Crosscut or TimberStation.Delimber || Station == TimberStation.Feedrack && direction.Axis == Forward.Axis;
        return Pos.AddCopy(direction, extended && direction.IsHorizontal ? 2 : 1);
    }

    public override void Initialize(ICoreAPI api)
    {
        base.Initialize(api);
        stock.SlotModified += _ => MarkDirty();
        stock.OnGetAutoPushIntoSlot = Inlet;
        stock.OnGetAutoPullFromSlot = _ =>
        {
            if (!IsAssembled) return null;
            if (Collector) return stock.FirstOrDefault(slot => !slot.Empty);
            if (!Sticks.Empty) return Sticks;
            return Output.Empty ? null : Output;
        };
        if (!Collector)
        {
            Input.MaxSlotStackSize = 1;
            Input.StorageType = (EnumItemStorageFlags)(-1);
            drive = GetBehavior<TimberDrive>();
        }
        if (api is ICoreClientAPI client) renderer = new TimberRenderer(client, this, drive);
        if (api.Side == EnumAppSide.Server) RegisterGameTickListener(TickLine, 200);
    }

    public override void OnBlockPlaced(ItemStack? byItemStack = null)
    {
        base.OnBlockPlaced(byItemStack);
        if (byItemStack?.Block is not BlockTimberLine) return;
        installed.UnionWith(Parts);
        Fastened = FastenerCount;
        renderer?.UpdateFrame();
    }

    internal bool HasPart(string code) => installed.Contains(code);
    internal ItemStack PartStack(string code) => new(Api.World.GetItem(new AssetLocation("vsslssmod", "timberpart-" + code)));

    private static string? Prerequisite(string code) => code switch
    {
        "ring" => "geartrain",
        "knives" => "ring",
        "sash" => "hoist",
        "blade" => "sash",
        "table" => "index",
        "gate" => "funnel",
        _ => null
    };

    internal bool CanInstall(string code) => !HasPart(code) && Parts.Contains(code)
        && (Prerequisite(code) is not { } required || HasPart(required));

    private bool TakeMaterial(IPlayer player, ItemSlot hand)
    {
        if (Api.Side != EnumAppSide.Server || !Api.World.Claims.TryAccess(player, Pos, EnumBlockAccessFlags.BuildOrBreak)) return false;
        if (player.WorldData.CurrentGameMode == EnumGameMode.Creative) return true;
        if (hand.TakeOut(1) == null) return false;
        hand.MarkDirty();
        return true;
    }

    private void Fasten(IPlayer player, ItemSlot hand)
    {
        if (IsAssembled) return;
        if (!PartsFitted || player.InventoryManager.OffhandHotbarSlot?.Itemstack?.Collectible.Tool != EnumTool.Hammer)
        {
            if (Api is ICoreClientAPI client)
                client.TriggerIngameError(this, "timber-fasten", Lang.Get(PartsFitted ? "vsslssmod:timber-hammer" : "vsslssmod:timber-fitfirst"));
            return;
        }
        if (!TakeMaterial(player, hand)) return;
        Fastened++;
        Api.World.PlaySoundAt(new AssetLocation("game:sounds/effect/anvilhit1"), Pos, .6);
        MarkDirty(true);
    }

    private void Install(IPlayer player, ItemSlot hand)
    {
        if (hand.Itemstack?.Item?.Variant["part"] is not { } code) return;
        if (!CanInstall(code))
        {
            if (Api is ICoreClientAPI client)
            {
                var message = !Parts.Contains(code) ? Lang.Get("vsslssmod:timber-mismatch")
                    : HasPart(code) ? Lang.Get("vsslssmod:timber-duplicate")
                    : Lang.Get("vsslssmod:timber-requires", PartStack(Prerequisite(code)!).GetName());
                client.TriggerIngameError(this, "timber-assembly", message);
            }
            return;
        }
        if (!TakeMaterial(player, hand)) return;
        installed.Add(code);
        Api.World.PlaySoundAt(new AssetLocation(IsAssembled ? "game:sounds/effect/anvilhit1" : "game:sounds/block/planks"), Pos, .5);
        MarkDirty(true);
    }

    internal static bool IsTimber(ItemStack? item) => LoggingTrunks.IsLog(item) || LoggingTrunks.HasTimber(item)
        || item?.Collectible?.FirstCodePart() is "firewood" or "stick" or "plank" or "supportbeam" or "bark" or "halflog" or "sawdust";

    private bool Accepts(ItemStack item) => Station switch
    {
        TimberStation.Feedrack or TimberStation.Delimber => LoggingTrunks.HasTimber(item),
        TimberStation.Crosscut => LoggingTrunks.HasTimber(item) && LoggingTrunks.Branches(item) == 0,
        _ => IsTimber(item)
    };

    private ItemSlot? Inlet(BlockFacing face, ItemSlot source)
    {
        if (!IsAssembled || source?.Itemstack is not { } stack || !Accepts(stack)) return null;
        if (Collector) return stock.GetBestSuitedSlot(source).slot;
        return Input.Empty && face != Forward ? Input : null;
    }

    internal int FreeBins => IsAssembled ? stock.Count(slot => slot.Empty) : 0;

    // Reserve whole empty slots before intercepting a mill batch. Merging similar-looking
    // bark or logs directly would bypass the game's stack attributes and drying state.
    internal bool StoreBatch(ItemStack template, int amount)
    {
        var limit = template.Collectible.MaxStackSize;
        if (!Collector || amount <= 0 || limit <= 0 || amount > (long)FreeBins * limit) return false;
        foreach (var slot in stock)
        {
            if (!slot.Empty) continue;
            var stack = template.Clone();
            stack.StackSize = Math.Min(amount, limit);
            slot.Itemstack = stack;
            amount -= stack.StackSize;
            slot.MarkDirty();
            if (amount == 0) break;
        }
        MarkDirty();
        return true;
    }

    internal bool Interact(IPlayer player)
    {
        var hand = player.InventoryManager.ActiveHotbarSlot;
        var controls = player.Entity.Controls;
        if (hand.Itemstack?.Item is { Code.Domain: "game" } itemNails && itemNails.FirstCodePart() == "metalnailsandstrips")
        {
            Fasten(player, hand);
            return true;
        }
        if (hand.Itemstack?.Item?.Code is { Domain: "vsslssmod" } code && code.Path.StartsWith("timberpart-", StringComparison.Ordinal))
        {
            Install(player, hand);
            return true;
        }
        if (hand.Empty && controls.CtrlKey)
        {
            if (Api.Side == EnumAppSide.Server)
            {
                var slot = stock.FirstOrDefault(s => !s.Empty);
                if (slot != null)
                {
                    var taken = slot.TakeOutWhole();
                    if (!player.InventoryManager.TryGiveItemstack(taken))
                        Api.World.SpawnItemEntity(taken, Pos.ToVec3d().Add(.5, 1.1, .5));
                    if (slot == Input) work = 0;
                    blocked = false;
                    slot.MarkDirty();
                    MarkDirty();
                }
                else if (Cutter is { } cutter && Api.World.Claims.TryAccess(player, Pos, EnumBlockAccessFlags.BuildOrBreak)
                    && installed.Remove(cutter))
                {
                    var part = PartStack(cutter);
                    if (!player.InventoryManager.TryGiveItemstack(part))
                        Api.World.SpawnItemEntity(part, Pos.ToVec3d().Add(.5, 1.1, .5));
                    work = 0;
                    blocked = false;
                    MarkDirty(true);
                }
            }
            return true;
        }
        if (!IsAssembled) return true;
        if (Station == TimberStation.Diverter && hand.Empty)
        {
            if (Api.Side == EnumAppSide.Server)
            {
                mode = (mode + 1) % Modes.Length;
                cursor = 0;
                MarkDirty();
            }
            return true;
        }
        if (hand.Empty && Station is TimberStation.Feedrack or TimberStation.Delimber or TimberStation.Crosscut)
            hand = LoggingTrunks.CarriedTrunk(player);
        if (hand?.Itemstack is not { } item || !Accepts(item)) return false;
        if (Api.Side == EnumAppSide.Server && Inlet(BlockFacing.UP, hand) is { } target)
        {
            if (LoggingTrunks.IsTrunk(item) && target.Empty)
            {
                target.Itemstack = hand.TakeOut(1);
                target.MarkDirty();
                hand.MarkDirty();
            }
            else hand.TryPutInto(Api.World, target, Collector ? hand.StackSize : 1);
            MarkDirty();
        }
        return true;
    }

    private void TickLine(float dt)
    {
        if (!IsAssembled) return;
        if (Collector)
        {
            FlushCollector();
            return;
        }
        if (drive == null || drive.Speed < .001f) return;
        if (!Sticks.Empty && !Send(Sticks, Turn(1))) Send(Sticks, Turn(-1));
        if (!Output.Empty)
        {
            SetBlocked(!Dispatch(Output));
            if (!Output.Empty) return;
        }
        if (Input.Empty && Station == TimberStation.Feedrack)
        {
            var behind = Outlet(Forward.Opposite);
            if (Api.World.BlockAccessor.GetBlock(behind) is BlockMultiblock part)
                behind = part.GetControlBlockPos(behind);
            var rack = Api.World.BlockAccessor.GetBlockEntity(behind);
            if (rack != null && LoggingTrunks.SameClaims(Api.World, Pos, behind) && LoggingTrunks.PullFromRack(rack) is { } trunk)
            {
                Input.Itemstack = trunk;
                Input.MarkDirty();
                MarkDirty();
            }
        }
        if (Input.Empty) return;
        var duration = CycleDuration;
        work = Math.Min(duration, work + drive.WorkingSpeed * Math.Min(dt, .5f));
        if (work < duration)
        {
            if (Station is TimberStation.Crosscut or TimberStation.Delimber or TimberStation.Feedrack) MarkDirty();
            return;
        }
        if (!Process()) { SetBlocked(true); return; }
        work = 0;
        Input.MarkDirty();
        Output.MarkDirty();
        MarkDirty();
        SetBlocked(!Output.Empty && !Dispatch(Output));
    }

    private bool Process()
    {
        var trunk = Input.Itemstack;
        if (trunk == null || !Accepts(trunk)) return false;
        switch (Station)
        {
            case TimberStation.Delimber:
                int count = Math.Min(12, LoggingTrunks.Branches(trunk));
                if (count == 0) break;
                var stick = Api.World.GetItem(new AssetLocation("game:stick"));
                if (stick == null || Sticks.StackSize + count > stick.MaxStackSize) return false;
                var trimmed = LoggingTrunks.Unbranched(Api.World, trunk, count);
                if (trimmed == null) return false;
                Sticks.Itemstack = new ItemStack(stick, Sticks.StackSize + count);
                Sticks.MarkDirty();
                Input.Itemstack = trimmed;
                if (LoggingTrunks.Logs(trimmed) is { } wood && wood.ResolveBlockOrItem(Api.World))
                    EmitChips(wood, 1.16, Math.Min(count, 6));
                if (LoggingTrunks.Branches(trimmed) > 0) return true;
                break;
            case TimberStation.Crosscut:
                if (!LoggingTrunks.Cut(Api.World, trunk, out var remaining, out var log) || log == null) return false;
                Input.Itemstack = remaining;
                Output.Itemstack = log;
                EmitChips(log, .94, 8);
                return true;
        }
        Output.Itemstack = Input.TakeOutWhole();
        return true;
    }

    private void EmitChips(ItemStack wood, double height, int quantity)
    {
        var point = Pos.ToVec3d().Add(.5, height, .5);
        Api.World.SpawnCubeParticles(point, wood, .38f, quantity, .24f);
    }

    private bool Dispatch(ItemSlot slot)
    {
        if (Station != TimberStation.Diverter) return Send(slot, Forward);
        ReadOnlySpan<int> route = mode switch
        {
            1 => [0, -1, 0, 1], 2 => [0], 3 => [-1], 4 => [1], _ => [0, -1, 1]
        };
        for (int attempt = 0; attempt < route.Length; attempt++)
        {
            var index = (cursor + attempt) % route.Length;
            if (!Send(slot, Turn(route[index]))) continue;
            lastExit = route[index];
            cursor = (index + 1) % route.Length;
            MarkDirty();
            return true;
        }
        return false;
    }

    private void FlushCollector()
    {
        if (stock.Empty) return;
        for (var i = 0; i < stock.Count; i++)
        {
            var slot = stock[nextSlot];
            nextSlot = (nextSlot + 1) % stock.Count;
            if (slot.Empty) continue;
            SetBlocked(!Send(slot, Forward) && !Send(slot, BlockFacing.DOWN));
            return;
        }
    }

    private bool Send(ItemSlot source, BlockFacing direction)
    {
        var target = Outlet(direction);
        var face = direction.Opposite;
        var access = Api.World.BlockAccessor;
        // A roller can drop off its end onto the top feed cell of an IW multiblock.
        if (direction.IsHorizontal && access.GetBlock(target).Id == 0)
        {
            target.Down();
            face = BlockFacing.UP;
        }
        if (access.GetBlock(target) is BlockMultiblock part)
        {
            target = part.GetControlBlockPos(target);
            if (access.GetBlock(target) is not BlockTimberLine) return false;
        }
        if (access.GetBlockEntity(target) is not BlockEntityContainer destination || destination.Api == null || destination == this) return false;
        if (!LoggingTrunks.SameClaims(Api.World, Pos, target)) return false;
        var into = destination.Inventory.GetAutoPushIntoSlot(face, source);
        if (into == null || source.TryPutInto(Api.World, into, source.StackSize) <= 0) return false;
        destination.MarkDirty();
        MarkDirty();
        return true;
    }

    private void SetBlocked(bool value)
    {
        if (blocked == value) return;
        blocked = value;
        MarkDirty();
    }

    public override void ToTreeAttributes(ITreeAttribute tree)
    {
        base.ToTreeAttributes(tree);
        var assembly = new TreeAttribute();
        foreach (var code in installed) assembly.SetBool(code, true);
        tree["timberAssembly"] = assembly;
        tree.SetInt("timberFastened", Fastened);
        tree.SetFloat("timberWork", work);
        tree.SetInt("timberMode", mode);
        tree.SetInt("timberCursor", cursor);
        tree.SetInt("timberExit", lastExit);
        tree.SetBool("timberBlocked", blocked);
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor world)
    {
        base.FromTreeAttributes(tree, world);
        var assembly = tree.GetTreeAttribute("timberAssembly");
        // Pre-assembly saves always wrote timberWork, including idle machines.
        installed.Clear();
        if (assembly != null)
        {
            foreach (var code in Parts)
                if (assembly.GetBool(code)) installed.Add(code);
        }
        else if (tree.HasAttribute("timberWork")) installed.UnionWith(Parts);
        // A cutter may have been removed from an already fixed frame.
        var previouslyBuilt = PartsFitted || (Cutter != null && Parts.All(code => code == Cutter || HasPart(code)));
        Fastened = Math.Clamp(tree.GetInt("timberFastened", previouslyBuilt ? FastenerCount : 0), 0, FastenerCount);
        renderer?.UpdateFrame();
        work = tree.GetFloat("timberWork");
        mode = Math.Clamp(tree.GetInt("timberMode"), 0, Modes.Length - 1);
        cursor = Math.Clamp(tree.GetInt("timberCursor"), 0, 3);
        lastExit = tree.GetInt("timberExit");
        blocked = tree.GetBool("timberBlocked");
    }

    public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
    {
        base.GetBlockInfo(forPlayer, dsc);
        if (!IsAssembled)
        {
            dsc.AppendLine(Lang.Get("vsslssmod:timber-progress", installed.Count, Parts.Length));
            if (!PartsFitted)
            {
                var missing = Parts.Where(code => !HasPart(code)).Select(code => PartStack(code).GetName());
                dsc.AppendLine(Lang.Get("vsslssmod:timber-missing", string.Join(", ", missing)));
            }
            if (Fastened < FastenerCount) dsc.AppendLine(Lang.Get("vsslssmod:timber-fasten", Fastened, FastenerCount));
            return;
        }
        if (Station == TimberStation.Diverter) dsc.AppendLine(Lang.Get("vsslssmod:timber-" + Modes[mode]));
        if (!Collector && drive?.Speed is not > .001f) dsc.AppendLine(Lang.Get("vsslssmod:timber-power"));
        else if (blocked) dsc.AppendLine(Lang.Get("vsslssmod:timber-blocked"));
        if (drive is { Speed: > .001f } && Station is TimberStation.Crosscut or TimberStation.Delimber)
        {
            dsc.AppendLine(Lang.Get("vsslssmod:timber-speed", drive.Speed.ToString("0.00"), drive.WorkingSpeed.ToString("0.00")));
            if (drive.Overspeed) dsc.AppendLine(Lang.Get("vsslssmod:timber-overspeed"));
        }
        for (int index = 0; index < stock.Count; index++)
        {
            var slot = stock[index];
            if (slot.Empty) continue;
            var item = slot.Itemstack;
            var label = Collector ? "bin" : index switch { 0 => "input", 1 => "output", _ => "side" };
            dsc.AppendLine(Lang.Get("vsslssmod:timber-" + label, item.StackSize, item.GetName()));
            if (LoggingTrunks.HasTimber(item))
                dsc.AppendLine(Lang.Get("vsslssmod:timber-trunk", LoggingTrunks.Logs(item)!.StackSize, LoggingTrunks.Branches(item)));
        }
        dsc.AppendLine(Lang.Get(stock.Empty && Cutter != null ? "vsslssmod:timber-unfit" : "vsslssmod:timber-take"));
    }

    public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tess)
    {
        if (renderer is not { } visual) return false;
        mesher.AddMeshData(visual.Frame);
        return true;
    }

    public override void OnBlockRemoved()
    {
        renderer?.Dispose();
        renderer = null;
        base.OnBlockRemoved();
    }

    public override void OnBlockUnloaded()
    {
        renderer?.Dispose();
        renderer = null;
        base.OnBlockUnloaded();
    }
}
