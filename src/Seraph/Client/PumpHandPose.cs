using System.Numerics;
using System.Runtime.InteropServices;
using HarmonyLib;
using Seraph.World;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace Seraph.Client;

internal sealed class PumpHandPose : IDisposable
{
    private const string PatchId = "vsslssmod.pump-hands";
    private readonly Harmony harmony = new(PatchId);
    private sealed record Grip(BlockEntityHandPump Pump, BlockEntityAnimationUtil Animation);
    private static readonly Dictionary<long, Grip> Grips = new();

    internal PumpHandPose() => harmony.Patch(AccessTools.Method(typeof(EntityPlayerShapeRenderer), "loadModelMatrixForPlayer"),
        postfix: new HarmonyMethod(typeof(PumpHandPose), nameof(Apply)));

    public void Dispose()
    {
        harmony.UnpatchAll(PatchId);
        Grips.Clear();
    }

    internal static void Bind(long id, BlockEntityHandPump pump, BlockEntityAnimationUtil animation)
    {
        Grips[id] = new(pump, animation);
    }

    internal static void Unbind(long id, BlockEntityHandPump pump)
    {
        if (Grips.TryGetValue(id, out var grip) && grip.Pump == pump) Grips.Remove(id);
    }

    private static Matrix4x4 Matrix(float[] values) => MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(values.AsSpan()));

    private static void Apply(EntityPlayerShapeRenderer __instance, Entity entity, bool isSelf)
    {
        if (!Grips.TryGetValue(entity.EntityId, out var grip) || entity.Api is not ICoreClientAPI api) return;
        if (!entity.Alive || api.World.BlockAccessor.GetBlockEntity(grip.Pump.Pos) != grip.Pump)
        {
            Grips.Remove(entity.EntityId);
            return;
        }
        var animator = entity.AnimManager.Animator;
        if (animator is null || animator.ActiveAnimationCount == 0 ||
            grip.Animation.animator.GetPosebyName("木握柄") is not { AnimModelMatrix: { } woodMatrix } wood ||
            !Matrix4x4.Invert(Matrix(__instance.ModelMat), out var worldToPlayer)) return;
        var pos = grip.Pump.Pos;
        var camera = api.World.Player.Entity.CameraPos;
        var origin = isSelf ? entity.Pos.XYZ : camera;
        var blockOffset = new Vector3((float)(pos.X - origin.X), (float)(pos.InternalY - origin.Y), (float)(pos.Z - origin.Z));
        var center = new Vector3(.5f, 0, .5f);
        var transform = Matrix(woodMatrix) * Matrix4x4.CreateTranslation(-center)
            * Matrix4x4.CreateRotationY(-grip.Pump.Direction * MathF.PI / 2)
            * Matrix4x4.CreateTranslation(center + blockOffset) * worldToPlayer;
        var size = wood.ForElement;
        if (size.From is null || size.To is null) return;
        var extent = new Vector3((float)(size.To[0] - size.From[0]), (float)(size.To[1] - size.From[1]),
            (float)(size.To[2] - size.From[2])) / 16;
        AimArm(animator, "UpperArmR", "LowerArmR", "RightHand", Vector3.Transform(extent * new Vector3(.5f, .5f, .73f), transform));
        AimArm(animator, "UpperArmL", "LowerArmL", "LeftHand", Vector3.Transform(extent * new Vector3(.5f, .5f, .30f), transform));
    }

    private static Vector3 Pivot(ElementPose pose)
    {
        var e = pose.ForElement;
        var p = new Vector3((float)(e.RotationOrigin![0] - e.From![0]), (float)(e.RotationOrigin[1] - e.From[1]),
            (float)(e.RotationOrigin[2] - e.From[2])) / 16;
        return Vector3.Transform(p, Matrix(pose.AnimModelMatrix));
    }

    internal static void AimArm(IAnimator animator, string upperName, string lowerName, string handName, Vector3 target)
    {
        var upper = animator.GetPosebyName(upperName);
        var lower = animator.GetPosebyName(lowerName);
        var hand = animator.GetAttachmentPointPose(handName);
        if (upper?.ForElement.RotationOrigin is null || lower?.ForElement.RotationOrigin is null || hand?.AnimModelMatrix is null) return;
        var shoulder = Pivot(upper);
        var elbow = Pivot(lower);
        var wrist = Matrix(hand.AnimModelMatrix).Translation;
        var a = Vector3.Distance(shoulder, elbow);
        var b = Vector3.Distance(elbow, wrist);
        var distance = Vector3.Distance(shoulder, target);
        if (Math.Min(a, Math.Min(b, distance)) < .001f) return;
        var axis = (target - shoulder) / distance;
        var reach = Math.Clamp(distance, Math.Abs(a - b) + .0001f, a + b);
        var along = (a * a - b * b + reach * reach) / (2 * reach);
        var bend = elbow - shoulder;
        bend -= Vector3.Dot(bend, axis) * axis;
        if (bend.LengthSquared() < .000001f)
            bend = Vector3.Cross(axis, Math.Abs(axis.Y) > .9f ? Vector3.UnitX : Vector3.UnitY);
        var hinge = shoulder + axis * along + Vector3.Normalize(bend) * MathF.Sqrt(Math.Max(0, a * a - along * along));
        var end = shoulder + axis * reach;
        var upperRotation = Align(elbow - shoulder, hinge - shoulder, shoulder, shoulder);
        var lowerRotation = Align(wrist - elbow, end - hinge, elbow, hinge);
        WriteArm(upper, lower, upperRotation, lowerRotation, animator.Matrices, -1);
    }

    private static Matrix4x4 Align(Vector3 from, Vector3 to, Vector3 oldPivot, Vector3 newPivot)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var axis = Vector3.Cross(from, to);
        var dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (axis.LengthSquared() < .000001f) axis = Vector3.Cross(from, Math.Abs(from.Y) > .9f ? Vector3.UnitX : Vector3.UnitY);
        return Matrix4x4.CreateTranslation(-oldPivot) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot))
            * Matrix4x4.CreateTranslation(newPivot);
    }

    private static void WriteArm(ElementPose pose, ElementPose lower, Matrix4x4 delta, Matrix4x4 forearm, float[] matrices, int parentJoint)
    {
        if (pose == lower) delta = forearm;
        var joint = pose.ForElement.JointId;
        if (joint > 0 && joint != parentJoint && (joint + 1) * 16 <= matrices.Length && pose.ForElement.inverseModelTransform is { } bind)
        {
            var skin = Matrix(bind) * Matrix(pose.AnimModelMatrix) * delta;
            MemoryMarshal.Write(MemoryMarshal.AsBytes(matrices.AsSpan(joint * 16, 16)), in skin);
        }
        foreach (var child in pose.ChildElementPoses) WriteArm(child, lower, delta, forearm, matrices, joint);
    }
}
