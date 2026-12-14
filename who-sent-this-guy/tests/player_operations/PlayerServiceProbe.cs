using System;
using System.Collections.Generic;
using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.PlayerOperations.Tests;

// A separately driven transport. Requests never automatically acknowledge themselves.
internal sealed class PlayerServiceProbe : IGelService, IPhysicsObjectService
{
    private readonly IPhysicsObjectService physics;
    private GelStateSnapshot state;
    public List<string> Trace { get; } = new();
    public GelFireRequest? Shot { get; private set; }
    public GelRecoverRequest? Recovery { get; private set; }
    public event Action<GelCommandResult>? GelCommandResolved;
    public event Action<GelStateSnapshot>? GelStateChanged;

    public PlayerServiceProbe(uint round, IPhysicsObjectService physics)
    {
        this.physics = physics;
        state = new(new(round, 0, 1), Array.Empty<GelGunSnapshot>(), Array.Empty<GelBlockSnapshot>(),
            Array.Empty<GelConnectionSnapshot>(), Array.Empty<GelRecoveryProgress>());
    }
    public void Publish(GelStateSnapshot next) { state = next; GelStateChanged?.Invoke(next); }
    public void Deliver(GelCommandResult result) => GelCommandResolved?.Invoke(result);
    public GelStateSnapshot ReadGelState() => state;
    public void RequestFireGel(GelFireRequest request) { Trace.Add("Fire"); Shot = request; }
    public void RequestRecoverGel(GelRecoverRequest request) { Trace.Add("Recover"); Recovery = request; }
    public void RequestCancelGelRecovery(CommandKey key, ulong recoveryRequestId) => Trace.Add("Cancel");
    public GripParticipant[] ReadParticipants(ulong cargoId) => physics.ReadParticipants(cargoId);
    public CargoSnapshot? ReadCargo(ulong cargoId) => physics.ReadCargo(cargoId);
    public void RequestGrab(CommandKey key, ulong cargoId, Vector3 point, ulong? targetEntityId = null)
    {
        Trace.Add("Grab");
        physics.RequestGrab(key, cargoId, point, targetEntityId);
    }
    public void RequestRelease(CommandKey key, ulong cargoId, ulong? targetEntityId = null)
    {
        Trace.Add("Release");
        physics.RequestRelease(key, cargoId, targetEntityId);
    }
    public void SubmitGripTarget(CommandKey key, ulong cargoId, Vector3 position, Quaternion rotation, ulong? targetEntityId = null)
    {
        Trace.Add("MoveGrip");
        physics.SubmitGripTarget(key, cargoId, position, rotation, targetEntityId);
    }
    public void RequestReturnChickenToCage(CommandKey key, ulong cargoId, uint expectedConditionRevision) => throw new NotSupportedException();
    public void RequestSetCageDoor(CommandKey key, ulong cargoId, bool open, uint expectedCageDoorRevision) => throw new NotSupportedException();
}
