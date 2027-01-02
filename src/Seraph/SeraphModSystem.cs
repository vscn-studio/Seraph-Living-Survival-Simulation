using Seraph.Application;
using Seraph.Client;
using Seraph.Server;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace Seraph;

public sealed partial class SeraphModSystem : ModSystem
{
    private ServerCoordinator? server;
    private ICoreAPI? coreApi;
    private World.NativeWaterTransfer? waterTransfer;
    private World.CottageWaterCompatibility? cottageWater;
    private World.TimberMillCompatibility? timberMills;
    private World.RecipeMetadataCompatibility? recipeMetadata;
    private World.NativeWaterHeating? waterHeating;
    private World.NativeWaterDistillation? waterDistillation;
    private NativePhysiologyBridge? physiologyBridge;
    private NativeCalendarBridge? calendarBridge;
    private World.SleepHooks? sleepHooks;
    private NativeFoodBridge? foodBridge;
    private NativeSanitationBridge? sanitationBridge;
    private NaturalFertilizerLatrines? animalLatrines;
    private ManureShovelCompatibility? manureShovel;
    private World.NativeCropPollution? cropPollution;
    private World.PollutionChangeBridge? pollutionChanges;
    private World.PathogenStackMerging? pathogenStackMerging;
    private World.NativeManureFertilizer? manureFertilizer;
    private World.NativeAshGeneration? ashGeneration;
    private World.LegacyFirepitMigration? legacyFirepits;
    private NativeBandageBridge? bandageBridge;
    private Server.HerbalInfusionsCompatibility? herbalInfusions;
    private NativeDownedBridge? downedBridge;
    private BleedingVisualBridge? bleedingVisualBridge;
    private NativeInjuryActionBridge? injuryActionBridge;
    private NativeLaborBridge? laborBridge;
    private NativeVehicleBridge? vehicleBridge;
    private Client.PumpHandPose? pumpHandPose;
    internal ServerCoordinator? Server => server;
    internal SeraphServerConfig InteractionConfig => server?.InteractionConfig ?? new() { Mode = "observe" };
    public SeraphClientBridge? ClientBridge { get; private set; }

    /// <summary>Optional client entry point used by the civilization core menu.</summary>
    public void OpenNutritionHandbook() => ClientBridge?.OpenNutritionHandbook();

    public override void Start(ICoreAPI api)
    {
        coreApi = api;
        manureShovel = new(api);
        sleepHooks = new();
        apiThread = Environment.CurrentManagedThreadId;
        LocalizedText.Logger = api.Logger;
        api.RegisterItemClass("vsslssmodabsorber", typeof(World.ItemOdorBag));
        api.Event.MatchesRecipe += World.ItemOdorBag.CheckIngredients;
        api.RegisterItemClass("vsslssmodmanure", typeof(World.ItemManure));
        api.RegisterEntityBehaviorClass("vsslssmodclosedeyerest", typeof(ClosedEyeRestBehavior));
        api.RegisterBlockEntityBehaviorClass("vsslssmodsaltresidue", typeof(World.SaltResidueBehavior));
        api.RegisterBlockClass("vsslssmodwellhead", typeof(World.BlockWellHead));
        api.RegisterBlockClass("vsslssmodtimberline", typeof(World.BlockTimberLine));
        api.RegisterBlockClass("vsslssmodtimberframe", typeof(World.BlockTimberFrame));
        api.RegisterBlockEntityClass("vsslssmodtimberline", typeof(World.BlockEntityTimberLine));
        api.RegisterBlockEntityBehaviorClass("vsslssmodtimberdrive", typeof(World.TimberDrive));
        api.RegisterBlockEntityClass("vsslssmodchimney", typeof(World.BlockEntityChimney));
        api.RegisterBlockClass("vsslssmodchimney", typeof(World.BlockChimney));
        api.RegisterBlockClass("vsslssmodchimneypart", typeof(World.BlockChimneyPart));
        api.RegisterBlockClass("vsslssmodbathtub", typeof(World.BlockBathtub));
        api.RegisterBlockClass("vsslssmodlatrine", typeof(World.BlockLatrine));
        api.RegisterBlockClass("vsslssmodwatertreatment", typeof(World.BlockWaterTreatment));
        api.RegisterBlockEntityClass("vsslssmodwatertreatment", typeof(World.BlockEntityWaterTreatment));
        api.RegisterBlockEntityClass("vsslssmodwellhead", typeof(World.BlockEntityWellHead));
        api.RegisterBlockClass("vsslssmodhandpump", typeof(World.BlockHandPump));
        api.RegisterBlockEntityClass("vsslssmodhandpump", typeof(World.BlockEntityHandPump));
        api.RegisterBlockEntityClass("vsslssmodwellwall", typeof(World.BlockEntityWellWall));
        api.RegisterBlockEntityClass("vsslssmodbathtub", typeof(World.BlockEntityBathtub));
        api.RegisterBlockEntityClass("vsslssmodlatrine", typeof(World.BlockEntityLatrine));
        api.RegisterMountable("vsslssmod-latrine", (world, tree) =>
            world.BlockAccessor.GetBlockEntity(new Vintagestory.API.MathTools.BlockPos(
                tree.GetInt("x"), tree.GetInt("y"), tree.GetInt("z"))) as World.BlockEntityLatrine);
        waterTransfer = new World.NativeWaterTransfer(api);
        recipeMetadata = new(api.Logger);
        pathogenStackMerging = new();
        waterHeating = new();
        waterDistillation = new();
        injuryActionBridge = new(api);
        laborBridge = new(api);
        vehicleBridge = new(api);
        manureFertilizer = new();
        ashGeneration = new();
    }

    public override void AssetsFinalize(ICoreAPI api)
    {
        FinalizeAddonRegistrations(api);
        FoodCalibration.Apply(api);
        vehicleBridge?.ResolveOptional();
        server?.ReportRuntimeCompatibility();
        BleedingVisualBridge.AttachParticles(api);
        waterTransfer?.RegisterBlocks();
        cottageWater ??= new World.CottageWaterCompatibility(api);
        if (api.Side == EnumAppSide.Server) timberMills ??= new World.TimberMillCompatibility(api);
        if (api.Side == EnumAppSide.Client)
        {
            // Cannot narrow attachment at AssetsFinalize: server-synced foods.json,
            // StartServerSide RegisterFoodV1, per-stack CraftedFoodNutrition, and
            // virtual GetNutritionProperties overrides can apply to any collectible.
            AttachFoodInfo(api.World.Items);
            AttachFoodInfo(api.World.Blocks);
        }
    }

    private static void AttachFoodInfo<T>(IList<T> collectibles) where T : CollectibleObject
    {
        for (var i = 0; i < collectibles.Count; i++)
        {
            var collectible = collectibles[i];
            if (collectible?.Code is null) continue;
            var behaviors = collectible.CollectibleBehaviors;
            if (behaviors is null || behaviors.Length == 0)
            {
                collectible.CollectibleBehaviors = [new FoodInfoBehavior(collectible)];
                continue;
            }
            var hasBehavior = false;
            for (var j = 0; j < behaviors.Length; j++)
            {
                if (behaviors[j] is FoodInfoBehavior) { hasBehavior = true; break; }
            }
            if (hasBehavior) continue;
            var next = new CollectibleBehavior[behaviors.Length + 1];
            Array.Copy(behaviors, next, behaviors.Length);
            next[behaviors.Length] = new FoodInfoBehavior(collectible);
            collectible.CollectibleBehaviors = next;
        }
    }

    internal void DrinkFromContainer(IServerPlayer player, ItemSlot slot, Vintagestory.GameContent.BlockLiquidContainerBase container) =>
        server?.DrinkFromContainer(player, slot, container);

    public override void StartPre(ICoreAPI api)
    {
        // Reflection reads the loaded game's constant; a direct const access would inline the build version.
        var runtimeVersion = typeof(GameVersion).GetField(nameof(GameVersion.ShortGameVersion))?.GetRawConstantValue() as string;
        if (!TargetVersion.IsSupported(runtimeVersion))
            throw new NotSupportedException($"vsslssmod 需要 Vintage Story 1.22.x；当前加载版本：{runtimeVersion ?? "未知"}。 / vsslssmod targets Vintage Story 1.22.x; loaded {runtimeVersion ?? "unknown"}.");
        api.Logger.Notification("[vsslssmod] {0} / HansJack / MIT / VS {1}. Release.", Seraph.Core.BuildInfo.Version, runtimeVersion);
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        legacyFirepits = World.LegacyFirepitMigration.Attach(api.World);
        server = new ServerCoordinator(api) { AddonOwner = this };
        server.Start();
#if HAS_MAPS_API
        if (api.ModLoader.IsModEnabled("immersivemapsapi"))
            api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () => RegisterPollutionReadings(api));
#endif
        downedBridge = new(api);
        physiologyBridge = new(api);
        calendarBridge = new(server);
        foodBridge = new(api);
        sanitationBridge = new(server);
        animalLatrines = new(api);
        cropPollution = new();
        pollutionChanges = new();
        bandageBridge = new();
        herbalInfusions = new(api);
        bleedingVisualBridge = new(false, api);
        server.ReportRuntimeCompatibility();
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        pumpHandPose = new();
        bleedingVisualBridge = new(true, api);
        ClientBridge = new SeraphClientBridge(api);
    }

    public override void Dispose()
    {
        PlayerStateChangedV1 = null;
        if (coreApi != null) coreApi.Event.MatchesRecipe -= World.ItemOdorBag.CheckIngredients;
        pumpHandPose?.Dispose();
        addonEnvironment.Clear();
        ClientBridge?.Dispose();
        physiologyBridge?.Dispose();
        calendarBridge?.Dispose();
        sleepHooks?.Dispose();
        foodBridge?.Dispose();
        sanitationBridge?.Dispose();
        animalLatrines?.Dispose();
        manureShovel?.Dispose();
        cropPollution?.Dispose();
        pollutionChanges?.Dispose();
        pathogenStackMerging?.Dispose();
        manureFertilizer?.Dispose();
        ashGeneration?.Dispose();
        legacyFirepits?.Dispose();
        bandageBridge?.Dispose();
        herbalInfusions?.Dispose();
        downedBridge?.Dispose();
        bleedingVisualBridge?.Dispose();
        injuryActionBridge?.Dispose();
        laborBridge?.Dispose();
        vehicleBridge?.Dispose();
#if HAS_MAPS_API
        pollutionReadings?.Dispose();
        pollutionReadings = null;
#endif
        server?.Dispose();
        waterTransfer?.Dispose();
        cottageWater?.Dispose();
        timberMills?.Dispose();
        recipeMetadata?.Dispose();
        waterHeating?.Dispose();
        waterDistillation?.Dispose();
    }
}
