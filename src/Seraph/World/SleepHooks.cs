using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace Seraph.World;

// The local client also runs bed admission. Both sides use the server's replicated admission decision.
internal sealed class SleepHooks : IDisposable
{
    private const string Id = "vsslssmod.sleep";
    private static int owners;

    internal SleepHooks()
    {
        if (owners++ != 0) return;
        var harmony = new Harmony(Id);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(ModSleeping), "FastTick"),
            prefix: new(typeof(SleepHooks), nameof(EndBoost)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BlockBed), nameof(BlockBed.OnBlockInteractStart)),
            transpiler: new(typeof(SleepHooks), nameof(ReplaceGate)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(EntityBehaviorTiredness), "SlowTick"),
            prefix: new(typeof(SleepHooks), nameof(KeepGroundSleep)));
    }

    // Cancel the native coast on both peers after the server broadcasts Off. Otherwise repeated
    // short sleeps can advance the calendar for seconds after the sleep vote ends.
    private static void EndBoost(ModSleeping __instance, ICoreAPI ___api)
    {
        if (__instance.AllSleeping || __instance.GameSpeedBoost <= 0) return;
        __instance.GameSpeedBoost = 0;
        ___api.World.Calendar.SetTimeSpeedModifier("sleeping", 0);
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
            yield return CodeInstruction.Call(typeof(SleepHooks), nameof(Admission)).MoveLabelsFrom(instruction);
        }
    }

    private static string Refusal(IPlayer player)
    {
        var status = (SleepAdmission)player.Entity.WatchedAttributes.GetInt(BedRestProperties.AdmissionAttribute);
        return status == SleepAdmission.Vanilla ? "not-tired-enough" : "vsslssmod:" + BedRestProperties.Reason(status);
    }

    private static float Admission(EntityBehaviorTiredness tired) =>
        (SleepAdmission)tired.entity.WatchedAttributes.GetInt(BedRestProperties.AdmissionAttribute) switch {
            SleepAdmission.Vanilla => tired.Tiredness, SleepAdmission.Ready => 12, _ => 0
        };

    // Vanilla clears IsSleeping every three seconds on unmounted players. K has its own exit paths.
    private static bool KeepGroundSleep(EntityBehaviorTiredness __instance) =>
        !__instance.IsSleeping || !__instance.entity.WatchedAttributes.GetBool(ClosedEyePose.SleepAttribute);

    public void Dispose()
    {
        if (--owners == 0) new Harmony(Id).UnpatchAll(Id);
    }
}
