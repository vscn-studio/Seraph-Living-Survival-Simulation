using HarmonyLib;
using Seraph.Core.Framework;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent.Mechanics;

namespace Seraph.Server;

internal sealed partial class NativeLaborBridge
{
    private sealed record WheelUse(BlockEntity Wheel, IServerPlayer Player);
    [ThreadStatic] private static WheelUse? wheelUse;

    private static void InstallPottersWheel(ICoreAPI? api)
    {
        if (api is not null && !api.ModLoader.IsModEnabled("potterwheelfork")) return;
        var type = AccessTools.TypeByName("PotterWheelFork.PottersWheelEntity");
        if (type is null && api is null) return;
        try
        {
            if (type is null || !type.IsSubclassOf(typeof(BlockEntity))
                || AccessTools.DeclaredMethod(type, "OnReceivedClientPacket", [typeof(IPlayer), typeof(int), typeof(byte[])]) is not { } packet
                || AccessTools.DeclaredMethod(type, "AddClay", [typeof(Vec3i[])]) is not { } add
                || add.ReturnType != typeof(void) || AccessTools.Field(type, "AvailableVoxels")?.FieldType != typeof(int)
                || AccessTools.Field(type, "automated")?.FieldType != typeof(bool)
                || AccessTools.Field(type, "mpc")?.FieldType != typeof(BEBehaviorMPConsumer))
                throw new MissingMethodException("Unsupported PotterWheelFork clay operation.");
            harmony.Patch(packet, prefix: new(typeof(NativeLaborBridge), nameof(WheelPacket)),
                finalizer: new(typeof(NativeLaborBridge), nameof(WheelDone)));
            harmony.Patch(add, prefix: new(typeof(NativeLaborBridge), nameof(ClayStart)),
                postfix: new(typeof(NativeLaborBridge), nameof(ClayAdded)));
            api?.Logger.Notification("[vsslssmod] Potter's Wheel clay labor enabled.");
        }
        catch (Exception ex)
        {
            api?.Logger.Warning("[vsslssmod] Potter's Wheel labor unavailable: {0}", ex.GetBaseException().Message);
        }
    }

    // AddClay has no player argument. Scope the sender to the synchronous server
    // call and always return control to the wheel so it can acknowledge the packet.
    private static void WheelPacket(BlockEntity __instance, IPlayer __0, out WheelUse? __state)
    {
        __state = wheelUse;
        wheelUse = __0 is IServerPlayer player ? new(__instance, player) : null;
    }

    private static void WheelDone(WheelUse? __state) => wheelUse = __state;

    private static bool ClayStart(BlockEntity __instance, int ___AvailableVoxels, out int? __state)
    {
        __state = null;
        if (wheelUse is not { } use || !ReferenceEquals(use.Wheel, __instance)) return true;
        if (!DiscreteAllowed(use.Player.Entity)) return false;
        __state = ___AvailableVoxels;
        return true;
    }

    private static void ClayAdded(int? __state, int ___AvailableVoxels, bool ___automated, BEBehaviorMPConsumer? ___mpc)
    {
        if (__state is not int before || wheelUse is not { } use) return;
        // AddClay decrements only for newly filled cells. CheckIfFinished can
        // reset the whole grid immediately afterwards, so settle here, once.
        var added = before - ___AvailableVoxels;
        if (added <= 0) return;
        var powered = ___automated && ___mpc is { TrueSpeed: >= .1f };
        Server(use.Player.Entity)?.ChargeWork(use.Player.Entity, ExertionKind.Crafting,
            added * ServerCoordinator.CraftImpulseSeconds * (powered ? .5 : 1), discrete: true);
    }
}
