using Godot;

namespace DeliveryGame.Transport;

public partial class CargoBody : RigidBody3D
{
    public float PendingImpactSpeed { get; private set; }
    private Vector3 incoming;
    public override void _IntegrateForces(PhysicsDirectBodyState3D state)
    {
        for (int i = 0; i < state.GetContactCount(); i++)
        {
            Vector3 normal = state.Transform.Basis * state.GetContactLocalNormal(i);
            float speed = Mathf.Abs((incoming - state.GetContactColliderVelocityAtPosition(i)).Dot(normal));
            PendingImpactSpeed = Mathf.Max(PendingImpactSpeed, speed);
        }
        incoming = state.LinearVelocity;
    }
    public float TakeImpact() { float value = PendingImpactSpeed; PendingImpactSpeed = 0; return value; }
}
