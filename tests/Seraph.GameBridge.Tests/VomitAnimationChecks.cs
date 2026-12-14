using Seraph.World;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

internal static class VomitAnimationChecks
{
    internal static void Run(string gamePath)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
        var patch = JsonObject.FromJson(File.ReadAllText(Path.Combine(root, "assets/vsslssmod/patches/player-vomit.json"))).AsArray()!;
        var animation = patch[0]["value"].AsObject<Animation>()!;
        var meta = patch[1]["value"].AsObject<AnimationMetaData>()!;
        if (animation.Code != VomitPose.Code || meta.Code != VomitPose.Code || meta.Animation != animation.Code)
            throw new Exception("Vomit animation and player metadata disagree.");

        var shape = JsonObject.FromJson(File.ReadAllText(Path.Combine(gamePath,
            "assets/game/shapes/entity/humanoid/seraph-faceless.json"))).AsObject<Shape>()!;
        shape.Animations = [.. shape.Animations, animation];
        shape.InitForAnimations(null!, "seraph-vomit-test");
        animation.GenerateAllFrames(shape.Elements, shape.JointsById);

        static IEnumerable<ElementPose> Flatten(IEnumerable<ElementPose> poses) =>
            poses.SelectMany(p => new[] { p }.Concat(Flatten(p.ChildElementPoses)));
        if (animation.PrevNextKeyFrameByFrame.Length != 30) throw new Exception("Unexpected vomit duration.");
        foreach (var frame in animation.PrevNextKeyFrameByFrame)
        foreach (var endpoint in frame)
        {
            var poses = Flatten(endpoint.RootElementTransforms).ToDictionary(p => p.ForElement.Name!);
            foreach (var (name, angle, offset) in new[] { ("LowerTorso", -8, -1f / 16), ("UpperTorso", -24, 0f), ("Head", 18, 0f) })
            {
                var pose = poses[name];
                if (pose.degX != angle || pose.degY != 0 || pose.degZ != 0
                    || pose.translateX != 0 || pose.translateY != offset || pose.translateZ != 0)
                    throw new Exception($"Unexpected vomit pose for {name}.");
            }
        }
        Console.WriteLine("PASS native vomit animation on the player skeleton, three rotations and one translation over 30 frames");
    }
}
