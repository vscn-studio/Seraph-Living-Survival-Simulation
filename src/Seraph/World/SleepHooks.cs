using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Seraph.World;

// The local client also runs bed admission. Both sides use the server's replicated threshold.
internal sealed class SleepHooks : IDisposable
{
    private const string Id = "vsslssmod.sleep";
    private static int owners;

    internal SleepHooks()
    {
        if (owners++ != 0) return;
        var harmony = new Harmony(Id);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockBed), nameof(BlockBed.OnBlockInteractStart)),
            transpiler: new(typeof(SleepHooks), nameof(ReplaceGate)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityBehaviorTiredness), "SlowTick"),
            prefix: new(typeof(SleepHooks), nameof(KeepGroundSleep)));
    }

    private static IEnumerable<CodeInstruction> ReplaceGate(IEnumerable<CodeInstruction> instructions)
    {
        // Change just the tiredness read. Keep claims, occupancy, storms, mounting and other mods intact.
        var getter = AccessTools.PropertyGetter(typeof(EntityBehaviorTiredness), nameof(EntityBehaviorTiredness.Tiredness));
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldstr && instruction.operand is "not-tired-enough")
            {
                yield return new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(instruction);
                yield return CodeInstruction.Call(typeof(SleepHooks), nameof(Refusal));
                continue;
            }
            if (!instruction.Calls(getter)) { yield return instruction; continue; }
            yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
            yield return CodeInstruction.Call(typeof(SleepHooks), nameof(Admission));
        }
    }

    private static string Refusal(IPlayer player) =>
        player.Entity.WatchedAttributes.GetInt(BedRestProperties.RequiredSurface) == 0
            ? "not-tired-enough" : "vsslssmod:sleep-refused";

    private static float Admission(EntityBehaviorTiredness tired, BlockBed bed)
    {
        var minimum = tired.entity.WatchedAttributes.GetInt(BedRestProperties.RequiredSurface);
        return minimum == 0 ? tired.Tiredness : 100 * BedRestProperties.Quality(bed) >= minimum ? 12 : 0;
    }

    // Vanilla clears IsSleeping every three seconds on unmounted players. K has its own exit paths.
    private static bool KeepGroundSleep(EntityBehaviorTiredness __instance) =>
        !__instance.IsSleeping || !__instance.entity.WatchedAttributes.GetBool(ClosedEyePose.SleepAttribute);

    public void Dispose()
    {
        if (--owners == 0) new Harmony(Id).UnpatchAll(Id);
    }
}
