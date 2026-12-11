using Godot;

namespace DeliveryGame.PlayerOperations;

public partial class CourierPose : Node3D
{
    public enum HandPose { Free, Carry, Aim }

    private Node3D leftArm = null!, rightArm = null!, leftLeg = null!, rightLeg = null!;
    public Node3D ToolSocket { get; private set; } = null!;
    private float stride, swing, carry, aim, airborneBlend, landing;
    private Vector2 lean;
    private HandPose? restingPose;

    public override void _Ready()
    {
        leftArm = GetNode<Node3D>("ShoulderLeft");
        rightArm = GetNode<Node3D>("ShoulderRight");
        leftLeg = GetNode<Node3D>("LegLeft");
        rightLeg = GetNode<Node3D>("LegRight");
        ToolSocket = GetNode<Node3D>("ShoulderRight/HandRight/ToolSocket");
    }

    public void ResetPose()
    {
        stride = swing = carry = aim = airborneBlend = landing = 0;
        lean = Vector2.Zero;
        restingPose = null;
        UpdatePose(0, 0, HandPose.Free);
    }

    public void UpdatePose(float speed, float delta, HandPose hands, Vector2 localMotion = default,
        bool airborne = false, float impactSpeed = 0)
    {
        bool standingStill = speed == 0 && !airborne && impactSpeed == 0 && localMotion == Vector2.Zero;
        if (standingStill && restingPose == hands) return;
        float groundSpeed = airborne ? 0 : speed;
        stride = Mathf.PosMod(stride + Mathf.Min(groundSpeed * 4.4f, 17f) * delta, Mathf.Tau);
        airborneBlend = Mathf.MoveToward(airborneBlend, airborne ? 1 : 0, 9f * delta);
        landing = Mathf.Max(Mathf.MoveToward(landing, 0, delta * 6f), Mathf.Clamp(impactSpeed / 4f, 0, 1));
        lean = lean.MoveToward(localMotion / 6f, 6f * delta);
        swing = Mathf.MoveToward(swing, Mathf.Clamp(groundSpeed / 4f, 0, 1), 6f * delta);
        carry = Mathf.MoveToward(carry, hands == HandPose.Carry ? 1 : 0, 8f * delta);
        aim = Mathf.MoveToward(aim, hands == HandPose.Aim ? 1 : 0, 8f * delta);
        bool settled = swing == 0 && airborneBlend == 0 && landing == 0 && lean == Vector2.Zero
            && carry == (hands == HandPose.Carry ? 1 : 0) && aim == (hands == HandPose.Aim ? 1 : 0);
        restingPose = standingStill && settled ? hands : null;
        float step = Mathf.Sin(stride) * swing * (1 - airborneBlend);
        Vector2 direction = lean.Normalized();
        float forwardStep = -direction.Y * step;
        float sideStep = direction.X * step;
        float tuck = airborneBlend * 0.68f + landing * 0.23f;
        float armSwing = forwardStep * 0.55f * (1f - carry - aim);
        float balance = airborneBlend * (1f - carry - aim);

        // Both gloves reach forward for cargo. The tool leads on the right.
        leftArm.Rotation = new(armSwing + 1.13f * carry + 0.64f * aim, -0.34f * carry - 0.65f * aim, -0.26f * balance);
        rightArm.Rotation = new(-armSwing + 1.13f * carry + 1.16f * aim, 0.34f * carry, 0.26f * balance);
        leftLeg.Rotation = new(-forwardStep * 0.52f + tuck, 0, sideStep * 0.30f);
        rightLeg.Rotation = new(forwardStep * 0.52f + tuck * 0.65f, 0, -sideStep * 0.30f);
        Scale = new(1f + landing * 0.018f, 1f - landing * 0.065f, 1f + landing * 0.018f);
        Rotation = new(lean.Y * 0.095f - landing * 0.05f, 0, -lean.X * 0.09f);
        Position = Vector3.Up * (Mathf.Abs(step) * 0.015f);
        ToolSocket.Visible = hands == HandPose.Aim;
    }
}
