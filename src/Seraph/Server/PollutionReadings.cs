#if HAS_MAPS_API
using ImmersiveMapsAPI;
using Vintagestory.API.Server;

namespace Seraph;

public sealed partial class SeraphModSystem
{
    private IDisposable? pollutionReadings;

    // Only the two cached aggregate levels leave this system. The API selects players and columns.
    private void RegisterPollutionReadings(ICoreServerAPI api)
    {
        var maps = api.ModLoader.GetModSystem<ImmersiveMapsApiSystem>()?.Server;
        if (maps == null || server == null || pollutionReadings != null) return;
        pollutionReadings = maps.RegisterPollutionProvider((player, x, z, dimension) =>
        {
            if (player.Entity?.Pos.Dimension != dimension ||
                server?.Pollution?.Get(new(x * 32 + 16, 0, z * 32 + 16, dimension)) is not { } sample) return null;
            var levels = World.PollutionText.Levels(sample);
            return new PollutionReading(levels.Water, levels.Air);
        });
        api.Logger.Notification("[vsslssmod] Registered cached pollution readings with Immersive Maps API.");
    }
}
#endif
