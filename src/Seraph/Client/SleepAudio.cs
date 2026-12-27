using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace Seraph.Client;

// One quiet, locally audible breath per cycle. Resting with eyes closed is not sleep.
internal sealed class SleepAudio : IDisposable
{
    private readonly ICoreClientAPI api;
    private readonly Func<ServerSnapshot?> snapshot;
    private readonly long listener;
    private ILoadedSound? sound;
    private bool failed, sleeping;
    private double remaining;
    private string? epoch;
    private long life;

    internal SleepAudio(ICoreClientAPI api, Func<ServerSnapshot?> snapshot)
    {
        this.api = api;
        this.snapshot = snapshot;
        listener = api.Event.RegisterGameTickListener(Tick, 100);
    }

    private void Tick(float dt)
    {
        if (failed) return;
        var state = snapshot();
        if (api.IsGamePaused || api.World.Player?.Entity.Alive != true || state is not { IsSleeping: true })
        {
            if (sleeping) Stop();
            return;
        }
        try
        {
            if (!sleeping || epoch != state.SessionEpoch || life != state.LifeGeneration)
            {
                Stop();
                epoch = state.SessionEpoch;
                life = state.LifeGeneration;
                sleeping = true;
                remaining = 2.4;
                sound ??= api.World.LoadSound(new SoundParams(new AssetLocation("vsslssmod:sounds/body/softsnore.ogg"))
                    { RelativePosition = true, ShouldLoop = false, DisposeOnFinish = false, Volume = .16f });
            }
            remaining -= float.IsFinite(dt) ? Math.Clamp(dt, 0, .5f) : 0;
            if (remaining > 0 || sound is not { IsReady: true, IsDisposed: false, IsPlaying: false }) return;
            sound.SetPitch(.94f + .12f * Random.Shared.NextSingle());
            sound.SetVolume(.12f + .06f * Random.Shared.NextSingle());
            sound.Start();
            remaining = 4.3 + Random.Shared.NextDouble() * 1.4;
        }
        catch (Exception ex)
        {
            failed = true;
            api.Logger.Warning("[vsslssmod] Sleep sound unavailable: {0}", ex.Message);
        }
    }

    private void Stop()
    {
        if (sound is { IsDisposed: false, IsPlaying: true }) sound.Stop();
        sleeping = false;
    }

    public void Dispose()
    {
        api.Event.UnregisterGameTickListener(listener);
        Stop();
        sound?.Dispose();
    }
}
