using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.PlayerOperations;

public partial class PlayerBody : CharacterBody3D, ICameraContextService
{
    public Camera3D Camera { get; private set; } = null!;
    private Node3D Eye = null!;
    public CourierPose Model { get; private set; } = null!;
    private string? context;

    public override void _Ready()
    {
        Eye = GetNode<Node3D>("Eye");
        Camera = Eye.GetNode<Camera3D>("Camera");
        Model = GetNode<CourierPose>("Model");
    }
    [Export(PropertyHint.Range, "0.0005,0.01,0.0001")]
    public float MouseLookRadiansPerPixel { get; set; } = 0.0025f;

    public void Look(Vector2 screenDelta)
    {
        RotateY(-screenDelta.X * MouseLookRadiansPerPixel);
        Eye.Rotation = new(Mathf.Clamp(Eye.Rotation.X - screenDelta.Y * MouseLookRadiansPerPixel, -1.35f, 1.35f), 0, 0);
        if (Model.Visible) PositionFollowCamera();
    }
    public const float JumpSpeed = 4f;
    public const float CarryJumpSpeed = 2.8f;

    public void Move(Vector2 axis, double dt, CourierPose.HandPose hands = CourierPose.HandPose.Free,
        bool sprint = false, float jumpSpeed = 0)
    {
        float delta = (float)dt;
        bool grounded = IsOnFloor();
        float topSpeed = hands == CourierPose.HandPose.Carry ? 3f : sprint ? 6f : 4f;
        var wish = Basis * new Vector3(axis.X, 0, axis.Y).LimitLength() * topSpeed;
        var horizontal = new Vector2(Velocity.X, Velocity.Z);
        var desired = new Vector2(wish.X, wish.Z);
        float acceleration = desired.Dot(horizontal) <= 0 && horizontal.LengthSquared() > 0 ? 20f : 16f;
        // Keep horizontal momentum in flight. Steering remains possible at reduced acceleration.
        if (grounded || axis != Vector2.Zero)
            horizontal = horizontal.MoveToward(desired, (grounded ? acceleration : 5f) * delta);
        float vertical = grounded ? jumpSpeed : Velocity.Y - 9.8f * delta;
        Velocity = new(horizontal.X, vertical, horizontal.Y);
        MoveAndSlide();

        var real = GetRealVelocity();
        var local = GlobalBasis.Inverse() * new Vector3(real.X, 0, real.Z);
        Model.UpdatePose(local.Length(), delta, hands, new Vector2(local.X, local.Z),
            !IsOnFloor(), !grounded && IsOnFloor() ? Mathf.Max(0, -vertical) : 0);
    }
    public void ResetView()
    {
        context = null;
        Model.ResetPose();
        Model.Hide();
        Camera.Position = Vector3.Zero;
        Camera.Rotation = Vector3.Zero;
        Rotation = Vector3.Zero;
        Eye.Rotation = new(-0.18f, 0, 0);
    }
    public void EnterContext(string contextId, CameraContextKind kind, ulong focusId)
    {
        context = contextId;
        Model.Visible = kind == CameraContextKind.ThirdPerson;
        if (Model.Visible) PositionFollowCamera();
        else Camera.Position = Vector3.Zero;
    }
    private void PositionFollowCamera()
    {
        const float lift = 0.65f, followDistance = 2.35f, footClearance = 0.15f;
        float pitch = Eye.Rotation.X;
        float distance = followDistance;
        if (pitch > 0)
            distance = Mathf.Min(distance, (Eye.Position.Y + lift * Mathf.Cos(pitch) - footClearance) / Mathf.Sin(pitch));
        Camera.Position = new(0, lift, distance);
    }
    public void ExitContext(string contextId)
    {
        if (context != contextId) return;
        context = null;
        Model.Hide();
        Camera.Position = Vector3.Zero;
    }
    public CameraContextKind ReadActiveContext() => Model.Visible ? CameraContextKind.ThirdPerson : CameraContextKind.FirstPerson;
}
