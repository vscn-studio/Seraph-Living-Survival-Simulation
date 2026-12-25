using Seraph.Network;
using Seraph.Server;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Seraph.Client;

internal sealed class ScentHud(ICoreClientAPI api) : IDisposable
{
    private LoadedTexture? texture;
    private string rendered = "";
    private long nextCheck;
    private bool looking;

    internal void Render(ServerSnapshot? snapshot)
    {
        if (snapshot is not { IsSleeping: false, IsClosedEyeResting: false }
            || api.World.Player?.Entity is not { Alive: true } player) return;
        var now = api.World.ElapsedMilliseconds;
        if (now >= nextCheck || nextCheck - now > 100)
        {
            nextCheck = now + 100;
            looking = LookingAtBait(player);
        }

        var nearby = false;
        var smoke = false;
        var gas = false;
        foreach (var icon in snapshot.StatusIcons)
        {
            if (icon is not { Active: true, Available: true }) continue;
            if (icon.Key == "bait") nearby = true;
            if (icon.Key == "smoke") smoke = true;
            if (icon.Key == "chemical-gas") gas = true;
        }
        if (api.ObjectCache?.ContainsKey("seraphstatushud:publish-v1") == true) smoke = gas = false;
        if (!looking && !nearby && !smoke && !gas) return;
        var label = looking ? LocalizedText.Get("vsslssmod:bait-trap")
            : nearby ? LocalizedText.Get("vsslssmod:bait-near") : "";
        if (smoke) label += "  ≋ " + LocalizedText.Get("vsslssmod:status-icon-smoke");
        if (gas) label += "  ! " + LocalizedText.Get("vsslssmod:status-icon-chemical-gas");
        if (rendered != label)
        {
            using var font = CairoFont.WhiteSmallText().WithFontSize(15).WithOrientation(EnumTextOrientation.Center)
                .WithStroke([0, 0, 0, .9], 1);
            texture ??= new(api);
            api.Gui.TextTexture.GenOrUpdateTextTexture(label.Trim(), font, ref texture);
            rendered = label;
        }
        if (texture is null) return;
        api.Render.Render2DTexturePremultipliedAlpha(texture.TextureId, (api.Render.FrameWidth - texture.Width) / 2f,
            (float)(api.Render.FrameHeight / 2d - 62 * RuntimeEnv.GUIScale), texture.Width, texture.Height, 60);
    }

    private bool LookingAtBait(EntityPlayer player)
        => api.World.Player.CurrentBlockSelection is { } selection
            && ScentCoordinator.IsBaitedTrap(api.World.BlockAccessor.GetBlockEntity(selection.Position));

    internal static bool AimedAt(Vec3d eye, Vec3f view, Vec3d target)
    {
        var dx = target.X - eye.X;
        var dy = target.Y - eye.Y;
        var dz = target.Z - eye.Z;
        var along = dx * view.X + dy * view.Y + dz * view.Z;
        return along is > 0 and <= 6 && dx * dx + dy * dy + dz * dz - along * along <= .09;
    }

    public void Dispose() { texture?.Dispose(); texture = null; rendered = ""; }
}
