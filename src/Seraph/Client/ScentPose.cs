using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace Seraph.Client;

// Use the existing head controller when present. Stock quadrupeds without
// one can lend their Head/Neck offsets for a single sniff.
internal sealed class ScentPose(EntityAgent animal, IAnimationManager manager, int direction) : IHeadController
{
    public float YawOffset { get; set; }
    public float PitchOffset { get; set; }
    private float elapsed, headDelta, neckDelta;

    internal static void Listen(Entity entity)
    {
        if (entity is not EntityAgent animal || animal is EntityPlayer) return;
        void Changed()
        {
            var direction = animal.WatchedAttributes.GetInt("vsslssmodSniff");
            if (direction is not (1 or -1 or 2) || animal.AnimManager is not { HeadController: null, Animator: { } animator } manager
                || animator.GetPosebyName("Head") == null) return;
            manager.HeadController = new ScentPose(animal, manager, direction);
        }
        entity.WatchedAttributes.RegisterModifiedListener("vsslssmodSniff", Changed);
        Changed();
    }

    public void OnFrame(float dt)
    {
        elapsed += dt;
        var head = manager.Animator.GetPosebyName("Head");
        var neck = manager.Animator.GetPosebyName("Neck");
        var chewing = direction == 2;
        var finished = !animal.Alive || elapsed >= (chewing ? 3 : 1) || head == null
            || animal.WatchedAttributes.GetInt("vsslssmodSniff") != direction;
        var amount = finished ? 0 : chewing
            ? MathF.Min(1, elapsed * 5) * (19 + 5 * MathF.Sin(elapsed * 15))
            : MathF.Sin(elapsed * MathF.PI) * (direction > 0 ? 35 : -21);
        if (head != null) head.degOffZ += amount * .55f - headDelta;
        if (neck != null) neck.degOffZ += amount * .45f - neckDelta;
        headDelta = amount * .55f;
        neckDelta = amount * .45f;
        if (finished && manager.HeadController == this) manager.HeadController = null;
    }
}
