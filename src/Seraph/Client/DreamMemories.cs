using System.Globalization;
using OpenTK.Graphics.OpenGL4;
using Seraph.Network;
using Vintagestory.API.Client;
using Vintagestory.API.Config;

namespace Seraph.Client;

// The calendar controls frequency. Only measure a short stretch of actual frame
// times when a clip is due, so loading screens and paused time never count.
internal sealed class DreamCaptureSchedule
{
    internal double DueDay { get; private set; }
    private double seconds;
    private int frames;
    private bool ready;

    internal void Restore(double today, double? saved)
    {
        DueDay = saved is double day && double.IsFinite(day) ? Math.Min(day, today + 7) : today;
        ResetWindow();
    }

    internal void Complete(double today, int interval)
    {
        DueDay = today + Math.Clamp(interval, 1, 7);
        ResetWindow();
    }

    internal void ResetWindow() { seconds = 0; frames = 0; ready = false; }

    internal bool CanSample(double today, float dt)
    {
        if (!double.IsFinite(today) || today < DueDay || !float.IsFinite(dt) || dt <= 0 || dt > .05f)
        { ResetWindow(); return false; }
        seconds += dt;
        frames++;
        if (seconds < (ready ? .5 : 2)) return ready;
        ready = frames + .001 >= 30 * seconds;
        seconds = 0; frames = 0;
        return ready;
    }
}

// Sample the world pass before the GUI. Each memory stays entirely on the GPU.
// No replay entities, world edits, file writes, network traffic or changes to the camera.
internal sealed class DreamMemories : IRenderer
{
    private readonly ICoreClientAPI api;
    private readonly Func<ServerSnapshot?> snapshot;
    // Three complete clips and one write slot. Under 12 MiB at 16:9.
    private const int Clips = 4, Frames = 9;
    private readonly int[] textures = new int[Clips * Frames], viewport = new int[4];
    private int frame;
    private double lastPitch, lastYaw, lastFrameDay;
    private int framebuffer, next, count, dimension;
    private long life;
    private string? epoch;
    private double wait;
    private readonly DreamCaptureSchedule schedule = new();
    private string? deadlineKey;
    private bool failed, manual;
    public double RenderOrder => .96;
    public int RenderRange => 0;

    internal DreamMemories(ICoreClientAPI api, Func<ServerSnapshot?> snapshot)
    {
        this.api = api;
        this.snapshot = snapshot;
        api.Event.RegisterRenderer(this, EnumRenderStage.AfterBlit, "vsslssmod-dreams");
    }

    internal (int First, int Second, float Blend) Recall(ServerSnapshot state, double asleep)
    {
        if (count == 0 || state.SessionEpoch != epoch || state.LifeGeneration != life
            || api.World.Player?.Entity.Pos.Dimension != dimension) return default;
        var episode = (int)(asleep / ClosedEyeRestDisplay.DreamPeriod);
        var clip = (next + Clips - 1 - episode % count) % Clips;
        var phase = Math.Clamp((asleep % ClosedEyeRestDisplay.DreamPeriod - 1.5) / 11, 0, 1) * (Frames - 1);
        var index = Math.Min(Frames - 2, (int)phase);
        var slot = clip * Frames + index;
        return (textures[slot], textures[slot + 1], (float)(phase - index));
    }

    private void Bind(ServerSnapshot state, int currentDimension, double today)
    {
        if (epoch == state.SessionEpoch && life == state.LifeGeneration && dimension == currentDimension) return;
        Cancel();
        count = next = 0;
        epoch = state.SessionEpoch; life = state.LifeGeneration; dimension = currentDimension;
        // Only the deadline survives reconnects. Never persist frames or camera positions.
        var key = $"vsslssmod-dream-{api.World.SavegameIdentifier}-{api.World.Player.PlayerUID}";
        if (deadlineKey == key) return;
        deadlineKey = key;
        var stored = api.Settings?.String.Get(key, "");
        schedule.Restore(today, double.TryParse(stored, CultureInfo.InvariantCulture, out var day) ? day : null);
    }

    internal bool RequestSample(ServerSnapshot state)
    {
        if (failed || manual || api.IsGamePaused || state.IsSleeping || state.IsClosedEyeResting
            || api.World.Player?.Entity is not { Alive: true } player || SymptomRegions.HasMenu(api)) return false;
        var today = api.World.Calendar.TotalDays;
        if (!double.IsFinite(today)) return false;
        Bind(state, player.Pos.Dimension, today);
        frame = 0; wait = 0; manual = true;
        return true;
    }

    private void Cancel()
    {
        // Avoid repeatedly starting GPU copies when turns or stutters interrupt
        // the same attempt. Keep all completed clips and retry on a later day.
        if (!manual && frame > 0) ScheduleNext(lastFrameDay, 1);
        frame = 0; wait = 0;
        schedule.ResetWindow();
        FinishManual(false);
    }

    private void FinishManual(bool success)
    {
        if (!manual) return;
        manual = false;
        // Report command results outside of the world rendering pass.
        api.Event.EnqueueMainThreadTask(() => api.ShowChatMessage(Lang.Get(success
            ? "vsslssmod:dreamsample-complete" : "vsslssmod:dreamsample-unavailable")), "vsslssmod-dreamsample-result");
    }

    private void ScheduleNext(double today, int days)
    {
        schedule.Complete(today, days);
        api.Settings?.String.Set(deadlineKey!, schedule.DueDay.ToString("R", CultureInfo.InvariantCulture), false);
    }

    public void OnRenderFrame(float dt, EnumRenderStage stage)
    {
        if (failed) return;
        if (api.IsGamePaused) { Cancel(); return; }
        if (api.World.Player?.Entity is not { Alive: true } player)
        { count = next = 0; Cancel(); return; }
        // A long server tick can temporarily expire the visual snapshot. Discard
        // only the unfinished clip. Recall rechecks the session, life and dimension.
        if (snapshot() is not { } state) { Cancel(); return; }
        var today = api.World.Calendar.TotalDays;
        if (!double.IsFinite(today)) { Cancel(); return; }
        Bind(state, player.Pos.Dimension, today);
        if (state.IsSleeping || state.IsClosedEyeResting) { Cancel(); return; }
        if (!manual && !schedule.CanSample(today, dt))
        {
            if (frame > 0) Cancel();
            return;
        }
        if (float.IsFinite(dt)) wait -= Math.Clamp(dt, 0, .25f);
        if (wait > 0) return;
        // Skip the floor, menus and abrupt turns. Partial clips never replace a complete one.
        var pitch = api.Input.MousePitch; var yaw = api.Input.MouseYaw;
        if (SymptomRegions.HasMenu(api) || !manual && (Math.Sin(pitch) < -.82
            || frame > 0 && (Math.Abs(Math.IEEERemainder(yaw - lastYaw, Math.Tau)) > .25
                || Math.Abs(pitch - lastPitch) > .22)))
        { Cancel(); return; }
        lastPitch = pitch; lastYaw = yaw;
        wait = .20;
        try
        {
            if (!Remember()) { Cancel(); return; }
            lastFrameDay = today;
            if (++frame < Frames) return;
            frame = 0;
            next = (next + 1) % Clips;
            count = Math.Min(count + 1, Clips - 1);
            ScheduleNext(today, Random.Shared.Next(1, 8));
            FinishManual(true);
        }
        catch (Exception ex)
        {
            failed = true;
            Cancel();
            api.Logger.Warning("[vsslssmod] Dream memories unavailable: {0}", ex.Message);
        }
    }

    private bool Remember()
    {
        GL.GetInteger(GetPName.Viewport, viewport);
        if (viewport[2] < 32 || viewport[3] < 32 || GL.GetInteger(GetPName.Samples) > 1) return false;
        var read = GL.GetInteger(GetPName.ReadFramebufferBinding);
        var draw = GL.GetInteger(GetPName.DrawFramebufferBinding);
        var buffer = GL.GetInteger(GetPName.ReadBuffer);
        var previous = GL.GetInteger(GetPName.TextureBinding2D);
        var scissor = GL.IsEnabled(EnableCap.ScissorTest);
        try
        {
            if (framebuffer == 0) framebuffer = GL.GenFramebuffer();
            // Allocate at most one texture per frame. A window resize must not
            // reallocate the whole ring or invalidate earlier dreams.
            ref var texture = ref textures[next * Frames + frame];
            const int w = 384, h = 216;
            if (texture == 0)
            {
                texture = GL.GenTexture();
                GL.BindTexture(TextureTarget.Texture2D, texture);
                GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, w, h, 0,
                    PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            }
            GL.Disable(EnableCap.ScissorTest);
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, draw);
            GL.ReadBuffer(draw == 0 ? ReadBufferMode.Back : ReadBufferMode.ColorAttachment0);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, framebuffer);
            GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0,
                TextureTarget.Texture2D, texture, 0);
            if (GL.CheckFramebufferStatus(FramebufferTarget.DrawFramebuffer) != FramebufferErrorCode.FramebufferComplete)
                throw new InvalidOperationException("Incomplete memory framebuffer.");
            GL.BlitFramebuffer(viewport[0], viewport[1], viewport[0] + viewport[2], viewport[1] + viewport[3],
                0, 0, w, h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
            return true;
        }
        finally
        {
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, draw);
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, read);
            GL.ReadBuffer((ReadBufferMode)buffer);
            GL.BindTexture(TextureTarget.Texture2D, previous);
            if (scissor) GL.Enable(EnableCap.ScissorTest);
        }
    }

    public void Dispose()
    {
        api.Event.UnregisterRenderer(this, EnumRenderStage.AfterBlit);
        if (framebuffer == 0) return;
        GL.DeleteFramebuffer(framebuffer);
        GL.DeleteTextures(textures.Length, textures);
        framebuffer = 0;
    }
}
