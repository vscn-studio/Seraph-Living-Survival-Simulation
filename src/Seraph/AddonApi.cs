using Seraph.Api;
using Seraph.Application;
using Seraph.Core.Framework;
using Seraph.Core.State;
using Seraph.Server;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph;

public sealed partial class SeraphModSystem
{
    public const int DeveloperApiVersion = 1;
    private bool addonRegistrationsClosed;
    private bool addonFoodRegistrationsClosed;
    private int apiThread;
    private readonly List<(FoodProfile Profile, bool Replace)> addonFoods = [];
    private readonly Dictionary<string, WaterBatch> addonWater = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ClothingProfileV1> addonClothing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PollutionSourceV1> addonPollution = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, System.Func<IServerPlayer, EnvironmentSample, EnvironmentSample?>> addonEnvironment = new(StringComparer.Ordinal);
    private readonly HashSet<string> failedEnvironment = new(StringComparer.Ordinal);
    private bool notifyingAddons;

    private void ApiThread(bool serverOnly = false)
    {
        if (coreApi is null || apiThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Call on the game thread after Seraph.Start.");
        if (serverOnly && coreApi.Side != EnumAppSide.Server)
            throw new InvalidOperationException("This API requires the server game thread.");
    }
    private void Registration()
    {
        ApiThread();
        if (addonRegistrationsClosed) throw new InvalidOperationException("Register in Start, before Seraph.AssetsFinalize.");
    }
    private FoodCatalog ApiCatalog()
    {
        ApiThread();
        return server?.FoodProfiles ?? ClientBridge?.Foods ?? throw new InvalidOperationException("Food catalog is not ready.");
    }

    public void RegisterFoodV1(FoodProfile profile, bool replaceExisting = false)
    {
        ApiThread();
        if (addonFoodRegistrationsClosed) throw new InvalidOperationException("Register food in Start or StartServerSide, before RunGame.");
        var copy = ApiData.Profile(profile);
        if (addonFoods.Any(p => p.Profile.Codes.Intersect(copy.Codes).Any())) throw new ArgumentException("Duplicate addon food code.");
        if (server is not null) server.AddFoodProfile(copy, replaceExisting);
        addonFoods.Add((copy, replaceExisting));
    }
    internal void ApplyFoodRegistrations(ServerCoordinator coordinator)
    { foreach (var entry in addonFoods) coordinator.AddFoodProfile(entry.Profile, entry.Replace); }

    public void RegisterWaterV1(string liquidCode, WaterBatch defaults)
    {
        Registration(); ApiData.Code(liquidCode);
        ArgumentNullException.ThrowIfNull(defaults);
        if (defaults.Validate() is { } error) throw new ArgumentException(error);
        if (!addonWater.TryAdd(liquidCode, ApiData.Copy(defaults))) throw new ArgumentException("Duplicate water code.");
    }
    public void RegisterClothingV1(string itemCode, ClothingProfileV1 profile)
    {
        Registration(); ApiData.Code(itemCode);
        if (!ApiData.In(profile.InsulationClo, 0, 10) || !ApiData.In(profile.SunShade, 0, 1)) throw new ArgumentException("Invalid clothing profile.");
        if (!addonClothing.TryAdd(itemCode, profile)) throw new ArgumentException("Duplicate clothing code.");
    }
    public void RegisterPollutionSourceV1(string blockCode, PollutionSourceV1 profile)
    {
        Registration(); ApiData.Code(blockCode);
        var load = profile.Load;
        if (new[] { load.Fecal, load.Animals, load.Carrion, load.Smoke, load.Chemical }.Any(n => !ApiData.In(n, 0, 100))
            || !PathogenLoads.Valid(profile.Pathogens)) throw new ArgumentException("Invalid pollution source.");
        if (!addonPollution.TryAdd(blockCode, ApiData.Copy(profile))) throw new ArgumentException("Duplicate pollution code.");
    }
    public void RegisterEnvironmentV1(string providerCode, System.Func<IServerPlayer, EnvironmentSample, EnvironmentSample?> provider)
    {
        Registration(); ApiData.Code(providerCode); ArgumentNullException.ThrowIfNull(provider);
        if (!addonEnvironment.TryAdd(providerCode, provider)) throw new ArgumentException("Duplicate environment provider.");
    }
    internal EnvironmentSample ApplyAddonEnvironment(IServerPlayer player, EnvironmentSample environment,
        Action<string, EnvironmentSample, EnvironmentSample>? observe = null)
    {
        foreach (var entry in addonEnvironment)
        {
            if (failedEnvironment.Contains(entry.Key)) continue;
            try
            {
                var next = entry.Value(player, ApiData.Copy(environment));
                if (next is null) continue;
                if (next.Validate() is { } error) throw new ArgumentException(error);
                var accepted = ApiData.Copy(next);
                observe?.Invoke(entry.Key, environment, accepted);
                environment = accepted;
            }
            catch (Exception ex)
            {
                failedEnvironment.Add(entry.Key);
                coreApi!.Logger.Error("[vsslssmod] Disabled environment provider {0}: {1}", entry.Key, ex);
            }
        }
        return environment;
    }
    private void FinalizeAddonRegistrations(ICoreAPI api)
    {
        addonRegistrationsClosed = true;
        // AssetsFinalize precedes StartServerSide. Keep food registration open until
        // every server mod has started, then freeze the catalog before players join.
        if (api is ICoreServerAPI serverApi)
            serverApi.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () => addonFoodRegistrationsClosed = true);
        else addonFoodRegistrationsClosed = true;
        CollectibleObject Resolve(string code) => (CollectibleObject?)api.World.GetItem(new AssetLocation(code))
            ?? api.World.GetBlock(new AssetLocation(code)) ?? throw new ArgumentException("Unknown registered collectible: " + code);
        foreach (var entry in addonWater)
        {
            var collectible = Resolve(entry.Key);
            var props = BlockLiquidContainerBase.GetContainableProps(new ItemStack(collectible));
            if (props is null || !float.IsFinite(props.ItemsPerLitre) || props.ItemsPerLitre <= 0)
                throw new ArgumentException("Registered water must have valid watertightContainerProps: " + entry.Key);
            ApiData.Waters.AddOrUpdate(collectible, entry.Value);
        }
        foreach (var entry in addonClothing) ApiData.Clothing.AddOrUpdate(Resolve(entry.Key), entry.Value);
        foreach (var entry in addonPollution)
        {
            var block = api.World.GetBlock(new AssetLocation(entry.Key)) ?? throw new ArgumentException("Unknown pollution block: " + entry.Key);
            ApiData.Pollution.AddOrUpdate(block, entry.Value);
        }
    }

    public FoodProfile? GetFoodProfileV1(ItemStack stack) => ApiCatalog().Find(stack.Clone()) is { } p ? ApiData.Copy(p) : null;
    /// <summary>Items or litres; containers must be unwrapped. Use GetMealNutritionV1 for meals/pies.</summary>
    public FoodInfoV1 GetFoodNutritionV1(ItemStack stack, double quantity = 1, bool litres = false)
        => ApiData.Info(ApiFoodDose(stack, quantity, litres));
    private FoodDose ApiFoodDose(ItemStack stack, double quantity, bool litres, bool meal = false)
    {
        var catalog = ApiCatalog(); ApiData.Amount(quantity);
        if (meal && litres) throw new ArgumentException("Meal quantities use servings.");
        if (meal) return ApiMealDose(stack, quantity);
        ApiData.LiquidUnits(stack, litres);
        return catalog.Composition(stack.Clone(), quantity, litres, coreApi!.World);
    }
    public FoodInfoV1 GetMealNutritionV1(ItemStack meal, double servings = 1)
        => ApiData.Info(ApiMealDose(meal, servings));
    private FoodDose ApiMealDose(ItemStack meal, double servings)
    {
        var catalog = ApiCatalog(); ApiData.Amount(servings);
        var copy = meal.Clone();
        if (copy.Block is not BlockMeal block) throw new ArgumentException("Expected a native meal or pie.");
        var world = coreApi!.World;
        var available = FoodCatalog.MealServings(block, world, copy);
        if (!float.IsFinite(available) || available < servings) throw new ArgumentException("Not enough meal servings.");
        var dose = new FoodDose();
        dose.Add(catalog.MealComposition(world, copy, block.GetNonEmptyContents(world, copy),
            world.Api.GetCookingRecipe(copy.Attributes.GetString("recipeCode")) is null), servings);
        return dose;
    }
    /// <summary>Writes a per-item physical composition; does not consume ingredients or create output items.</summary>
    public void SetFoodCompositionV1(ItemStack output, FoodProfile profile)
    {
        ApiThread(true);
        var copy = ApiData.Profile(profile);
        if (copy.Codes.Length != 1 || copy.Codes[0] != output.Collectible.Code.ToString()) throw new ArgumentException("Output code mismatch.");
        CraftedFoodNutrition.Write(output, copy);
    }
    public FoodProfile ComposeFoodV1(ItemStack output, IReadOnlyList<FoodIngredientV1> ingredients, FoodProcessingV1? processing = null)
        => ApiFoodProcessing.Compose(ApiCatalog(), output, ingredients, processing ?? new());
    public void SetFoodIngredientsV1(ItemStack output, IReadOnlyList<FoodIngredientV1> ingredients, FoodProcessingV1? processing = null)
    {
        ApiThread(true);
        SetFoodCompositionV1(output, ComposeFoodV1(output, ingredients, processing));
    }

    public PlayerStateV1? GetPlayerStateV1(IServerPlayer player) { ApiThread(true); return server?.AddonState(player); }
    /// <summary>Local player's last synchronized display state; null before handshake.</summary>
    public Network.ServerSnapshot? GetClientSnapshotV1()
    {
        ApiThread();
        if (coreApi!.Side != EnumAppSide.Client) throw new InvalidOperationException("Client only.");
        return ClientBridge?.Snapshot is { } snapshot ? ApiData.Copy(snapshot) : null;
    }
    public SeraphServerConfig GetServerConfigV1() { ApiThread(true); return ApiData.Copy(InteractionConfig); }
    public IReadOnlyList<NutrientDefinition> GetNutrientsV1() => Array.AsReadOnly(Nutrients.All.Where(n => n.Id is not ("d" or "k")).ToArray());
    public IReadOnlyDictionary<string, DiseaseDefinition> GetDiseasesV1() => ApiData.Copy(Pathogens.Definitions);
    /// <summary>Server notification at the normal snapshot cadence, not every simulation substep.</summary>
    public event Action<PlayerStateV1>? PlayerStateChangedV1;
    internal void NotifyAddonState(IServerPlayer player)
    {
        if (notifyingAddons || PlayerStateChangedV1 is null) return;
        notifyingAddons = true;
        try
        {
            foreach (Action<PlayerStateV1> handler in PlayerStateChangedV1.GetInvocationList())
                try { if (server?.AddonState(player) is { } state) handler(state); }
                catch (Exception ex) { coreApi!.Logger.Error("[vsslssmod] Addon state listener failed: {0}", ex); }
        }
        finally { notifyingAddons = false; }
    }

    public double GetFoodCapacityV1(IServerPlayer player, ItemStack food, double quantity = 1, bool litres = false, bool meal = false)
    {
        ApiThread(true);
        var dose = ApiFoodDose(food, quantity, litres, meal);
        return server?.AddonFoodCapacity(player, dose) ?? 0;
    }
    /// <summary>For custom consumption only. Caller preflights capacity, consumes inventory, then reports once.</summary>
    public ApiResultV1 RecordFoodIntakeV1(IServerPlayer player, ActionReceiptV1 receipt, ItemStack consumed,
        double quantity = 1, bool litres = false, bool meal = false)
    {
        ApiThread(true);
        var dose = ApiFoodDose(consumed, quantity, litres, meal);
        return server?.AddonFood(player, receipt, dose) ?? new(false, "unavailable");
    }
    public ApiResultV1 RecordWorkV1(IServerPlayer player, ActionReceiptV1 receipt, ExertionKind activity, double realSeconds)
    {
        ApiThread(true); ApiData.Amount(realSeconds, 60);
        if (!Enum.IsDefined(activity)) throw new ArgumentException("Invalid activity.");
        return server?.AddonWork(player, receipt, activity, realSeconds) ?? new(false, "unavailable");
    }
    public ApiResultV1 RecordExposureV1(IServerPlayer player, ActionReceiptV1 receipt, ExposureRoute route,
        IReadOnlyDictionary<string, double> hazard)
    {
        ApiThread(true);
        if (route is not (ExposureRoute.Ingestion or ExposureRoute.Skin or ExposureRoute.Airborne) || !PathogenLoads.Valid(hazard))
            throw new ArgumentException("Expected ingestion, skin or airborne hazards with known disease IDs.");
        return server?.AddonExposure(player, receipt, route, new Dictionary<string, double>(hazard)) ?? new(false, "unavailable");
    }
    public ApiResultV1 RecordInjuryV1(IServerPlayer player, ActionReceiptV1 receipt, InjuryV1 injury)
    {
        ApiThread(true);
        if (!Enum.IsDefined(injury.Kind) || !Enum.IsDefined(injury.Evidence) || !Anatomy.Known(injury.Region)
            || !ApiData.In(injury.Severity, 0, 1) || !ApiData.In(injury.BleedLps, 0, .01)) throw new ArgumentException("Invalid injury.");
        return server?.AddonInjury(player, receipt, injury) ?? new(false, "unavailable");
    }
    public WaterBatch? ReadWaterV1(ItemStack liquid, double ambientC = 15)
    {
        ApiThread();
        if (!ApiData.In(ambientC, -80, 110)) throw new ArgumentOutOfRangeException(nameof(ambientC));
        return World.WaterQuality.ReadLiquidAt(coreApi!.World, liquid.Clone(), ambientC, InteractionConfig) is { } water ? ApiData.Copy(water) : null;
    }
    /// <summary>Transactional custom reservoir drinking. Take removes exactly the requested litres; restore must undo that removal.</summary>
    public ApiResultV1 TryDrinkWaterV1(IServerPlayer player, ActionReceiptV1 receipt, WaterBatch available,
        double servingL, System.Func<double, bool> take, Action restore)
    {
        ApiThread(true); ApiData.Amount(servingL, 10);
        ArgumentNullException.ThrowIfNull(take); ArgumentNullException.ThrowIfNull(restore);
        if (available.Validate() is { } error) throw new ArgumentException(error);
        return server?.AddonDrink(player, receipt, ApiData.Copy(available), servingL, take, restore) ?? new(false, "unavailable");
    }
    /// <summary>Plan a server-side pour in whole liquid items. Neither input is mutated.
    /// The owner must debit movedUnits once and install the returned stack together.</summary>
    public bool TryPrepareWaterTransferV1(ItemStack? stored, ItemStack source, int requestedUnits, int capacityUnits,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ItemStack? result, out int movedUnits, double ambientC = 15)
    {
        ApiThread(true);
        ArgumentNullException.ThrowIfNull(source);
        if (!ApiData.In(ambientC, -80, 110)) throw new ArgumentOutOfRangeException(nameof(ambientC));
        result = World.WaterTransfer.Pour(coreApi!.World, InteractionConfig, stored, source, requestedUnits,
            capacityUnits, ambientC, out movedUnits);
        return result is not null;
    }

    public void WriteWaterV1(ItemStack liquid, WaterBatch water)
    {
        ApiThread(true);
        var actual = ReadWaterV1(liquid) ?? throw new ArgumentException("Expected a registered water portion stack.");
        if (water.Validate() is { } error) throw new ArgumentException(error);
        if (Math.Abs(actual.VolumeL - water.VolumeL) > 1e-6) throw new ArgumentException("Water volume must match the physical stack.");
        World.WaterMetadata.WriteAt(coreApi!.World, liquid, ApiData.Copy(water));
    }
    public WaterBatch? GetWorldWaterV1(BlockPos position)
    {
        ApiThread(true);
        return World.WaterQuality.WorldSource(coreApi!.World, position, InteractionConfig) is { } water ? ApiData.Copy(water) : null;
    }
    public PollutionLoad GetPollutionV1(BlockPos position) { ApiThread(true); return World.WaterQuality.PollutionAt(coreApi!.World, position); }
    public void NotifyWorldChangedV1(BlockPos position) { ApiThread(true); World.WaterQuality.Invalidate(coreApi!.World, position); }
    public IReadOnlyDictionary<string, double> ReadPathogensV1(ItemStack stack) => new Dictionary<string, double>(World.PathogenMetadata.Read(stack));
    public void WritePathogensV1(ItemStack stack, IReadOnlyDictionary<string, double> perItem)
    { ApiThread(true); World.PathogenMetadata.Write(stack, perItem); }
}
