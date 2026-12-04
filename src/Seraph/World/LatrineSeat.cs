using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace Seraph.World;

public sealed partial class BlockEntityLatrine : IMountableSeat, IMountable
{
    private EntityAgent? occupant;
    private readonly EntityControls seatControls = new();
    private readonly AnimationMetaData squat = DefecationPose.Create();
    public SeatConfig Config { get; set; } = null!;
    public string SeatId { get => $"vsslssmod-latrine-{Pos.X}-{Pos.InternalY}-{Pos.Z}"; set { } }
    public long PassengerEntityIdForInit { get; set; }
    public bool DoTeleportOnUnmount { get; set; } = true;
    public Entity Entity => null!;
    public Entity Passenger => occupant!;
    public IMountable MountSupplier => this;
    public bool CanControl => false;
    public EnumMountAngleMode AngleMode => EnumMountAngleMode.Unaffected;
    public AnimationMetaData SuggestedAnimation => squat;
    public bool SkipIdleAnimation => true;
    public float FpHandPitchFollow => 1;
    public Vec3f LocalEyePos => new(0, .9f, 0);
    public EntityPos SeatPosition => Position;
    public Matrixf RenderTransform => null!;
    public EntityControls Controls => seatControls;
    public IMountableSeat[] Seats => [this];
    public EntityPos Position => new EntityPos().SetPos(Pos).Add(.5, .125, .5);
    public double StepPitch => 0;
    public Entity Controller => occupant!;
    public Entity OnEntity => null!;
    public EntityControls ControllingControls => seatControls;
    public bool AnyMounted() => occupant is not null;
    public bool CanMount(EntityAgent entityAgent) => occupant is null || occupant == entityAgent;
    public bool CanUnmount(EntityAgent entityAgent) => true;

    public BlockEntityLatrine()
    {
        seatControls.OnAction = OnSeatAction;
    }

    private void OnSeatAction(EnumEntityAction action, bool on, ref EnumHandling handled)
    {
        // The client must send the native key transition and wait for mountedOn to sync.
        if (!on || Api?.Side != EnumAppSide.Server || occupant?.MountedOn != this) return;
        if (action != EnumEntityAction.ShiftKey && (action != EnumEntityAction.Sneak || seatControls.ShiftKey)) return;
        if (occupant.TryUnmount()) handled = EnumHandling.PreventDefault;
    }

    public void DidMount(EntityAgent entityAgent)
    {
        occupant = entityAgent;
        // Shift is held to enter. Seed the flag without dispatching a second key press.
        seatControls.Flags[(int)EnumEntityAction.ShiftKey] = true;
    }

    public void DidUnmount(EntityAgent entityAgent)
    {
        if (occupant != entityAgent) return;
        occupant = null;
        seatControls.StopAllMovement();
    }

    public void MountableToTreeAttributes(TreeAttribute tree)
    {
        tree.SetString("className", "vsslssmod-latrine");
        tree.SetInt("x", Pos.X); tree.SetInt("y", Pos.InternalY); tree.SetInt("z", Pos.Z);
    }

    public override void OnBlockRemoved()
    {
        if (occupant?.MountedOn == this) occupant.TryUnmount();
        base.OnBlockRemoved();
    }

    public override void OnBlockUnloaded()
    {
        if (occupant?.MountedOn == this) occupant.TryUnmount();
        base.OnBlockUnloaded();
    }
}
