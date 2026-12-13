using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.Incidents;

// E06 local physical event authority. Positions and timing are test-seed configuration.
public partial class IncidentAuthority : Node3D, IIncidentService
{
    public VehicleAuthority Vehicle { get; init; } = null!;
    public CargoAuthority Cargo { get; init; } = null!;
    public GelAuthority Gel { get; init; } = null!;
    public Func<ulong, bool, bool> SetStolen { get; init; } = (_, _) => false;
    public event Action<GameplayEvent>? GameplayEventRaised;
    public event Action<IncidentSnapshot>? IncidentChanged;
    public float WarnSeconds { get; set; } = -1;
    public float ActiveSeconds { get; set; } = -1;
    public float RecoverySeconds { get; set; } = -1;
    public Vector3 WindDirection { get; set; } = Vector3.Right;
    public Vector3 Center { get; private set; }
    public float Radius { get; set; } = 15;
    public float WindAcceleration { get; set; } = 3;
    public float UfoLiftFraction { get; set; } = .35f;
    public float CooldownSeconds { get; set; } = 45;
    private IncidentStage stage = IncidentStage.Resolved;
    private string type = "", reason = "";
    private ulong tick, startTick, incidentId, eventId;
    private uint revision;
    private double age, cooldown, hornDelay, approach;
    private ulong? target;
    private RigidBody3D? cow;
    private string riderStage = "";
    private StateStamp Stamp => new(Vehicle.RoundEpoch, tick, revision);
    private float Duration => stage switch
    {
        IncidentStage.Warn => WarnSeconds >= 0 ? WarnSeconds : type == "tornado" ? 8 : 6,
        IncidentStage.Active => ActiveSeconds >= 0 ? ActiveSeconds : type == "ufo" ? 10 : type == "tornado" ? 12 : 18,
        IncidentStage.Recovery => RecoverySeconds >= 0 ? RecoverySeconds : type == "ufo" ? 3 : 4,
        _ => 0
    };
    public override void _Ready() { Vehicle.VehicleChanged += OnVehicleChanged; }
    public override void _ExitTree() { Vehicle.VehicleChanged -= OnVehicleChanged; }
    private void OnVehicleChanged(string kind, StateStamp stamp)
    {
        if (kind == "HornPlayed" && stage == IncidentStage.Active && type == "cow_rider")
            hornDelay = 2;
    }
    public bool Start(string definition, Vector3 center, bool force = false)
    {
        if (stage != IncidentStage.Resolved || (!force && cooldown > 0) || definition is not ("ufo" or "tornado" or "cow_rider")) return false;
        type = definition; Center = center; reason = ""; target = null; approach = hornDelay = 0;
        riderStage = "Approach"; incidentId++; stage = IncidentStage.Warn; age = 0; startTick = tick;
        var cowSpawn = definition == "cow_rider" ? Vehicle.ToGlobal(new Vector3(2.5f, 1, 7)) : center + Vector3.Right * 6 + Vector3.Up;
        cow = new RigidBody3D { Mass = 100, Position = ToLocal(cowSpawn) };
        cow.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(1.5f, 1, 2) } });
        cow.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.5f, 1, 2) } });
        AddChild(cow);
        Publish(GameplayEventKind.IncidentWarned);
        return true;
    }
    private IncidentState State()
    {
        float strength = stage == IncidentStage.Active ? 1 : stage == IncidentStage.Recovery ? (float)Math.Max(0, 1 - age / Duration) : 0;
        return type switch
        {
            "ufo" => new UfoState(Center, strength, InRange(Vehicle.GlobalPosition) && strength > 0 ? new[] { VehicleAuthority.Id } : Array.Empty<ulong>()),
            "tornado" => new TornadoState(WindDirection.Normalized(), strength),
            _ => new CowRiderState(900, VehicleAuthority.Id, "rear_left", riderStage, (float)Math.Min(1, approach / 6), target)
        };
    }
    private bool InRange(Vector3 p) => p.DistanceTo(Center) <= Radius;
    public IncidentSnapshot[] ReadIncidents()
    {
        if (incidentId == 0) return Array.Empty<IncidentSnapshot>();
        var ids = stage != IncidentStage.Resolved && InRange(Vehicle.GlobalPosition) ? new[] { VehicleAuthority.Id } : Array.Empty<ulong>();
        return new[] { new IncidentSnapshot(incidentId, type, Stamp, stage, startTick, Duration,
            new Aabb(Center - Vector3.One * Radius, Vector3.One * Radius * 2), ids, stage == IncidentStage.Resolved ? reason : null, State()) };
    }
    private void Publish(GameplayEventKind kind)
    {
        revision++;
        var snapshot = ReadIncidents()[0];
        IncidentChanged?.Invoke(snapshot);
        GameplayEventRaised?.Invoke(new(++eventId, Stamp, kind, incidentId, null, Center,
            new IncidentLifecyclePayload(incidentId, type, stage, startTick, Duration, snapshot.ResolvedReason)));
    }
    private void SetStage(IncidentStage value)
    {
        stage = value; age = 0; startTick = tick;
        if (value == IncidentStage.Resolved)
        {
            cooldown = CooldownSeconds;
            if (cow != null) { RemoveChild(cow); cow.QueueFree(); cow = null; }
            riderStage = "Departed";
        }
        Publish(value == IncidentStage.Resolved ? GameplayEventKind.IncidentResolved : GameplayEventKind.IncidentStageChanged);
    }
    public void Cancel(string why = "Cancelled")
    {
        if (stage == IncidentStage.Resolved) return;
        reason = why; SetStage(IncidentStage.Resolved);
    }
    public override void _PhysicsProcess(double delta)
    {
        tick++; cooldown = Math.Max(0, cooldown - delta);
        if (stage == IncidentStage.Resolved) return;
        age += delta;
        if (stage is IncidentStage.Active or IncidentStage.Recovery)
        {
            float strength = stage == IncidentStage.Active ? 1 : (float)Math.Max(0, 1 - age / Duration);
            if (type == "ufo")
            {
                if (InRange(Vehicle.GlobalPosition)) Vehicle.ApplyCentralForce(Vector3.Up * Vehicle.Mass * 9.8f * UfoLiftFraction * strength);
                if (cow != null) cow.ApplyCentralForce(Vector3.Up * cow.Mass * 13 * strength);
            }
            else if (type == "tornado")
            {
                if (InRange(Vehicle.GlobalPosition)) Vehicle.ApplyCentralForce(WindDirection.Normalized() * Vehicle.Mass * WindAcceleration * strength);
                if (cow != null) cow.ApplyCentralForce((WindDirection.Normalized() * 3 + Vector3.Up * 12) * cow.Mass * strength);
            }
            else if (stage == IncidentStage.Active) Rider(delta);
        }
        if (age < Duration) return;
        if (stage == IncidentStage.Warn) SetStage(IncidentStage.Active);
        else if (stage == IncidentStage.Active) SetStage(IncidentStage.Recovery);
        else { if (reason.Length == 0) reason = "Completed"; SetStage(IncidentStage.Resolved); }
    }
    private void Rider(double delta)
    {
        if (cow == null) return;
        hornDelay = Math.Max(0, hornDelay - delta);
        var rear = Vehicle.ToGlobal(new Vector3(0, 1, 5.5f));
        var offset = rear - cow.GlobalPosition;
        if (hornDelay > 0) return;
        cow.ApplyCentralForce((offset * 400 - cow.LinearVelocity * 160).LimitLength(2000));
        if (offset.Length() > 3) { riderStage = "Approach"; return; }
        var doors = Vehicle.ReadVehicle(VehicleAuthority.Id)!.Doors;
        bool open = doors.Where(d => d.DoorId.StartsWith("rear")).All(d => d.Open);
        if (target.HasValue)
        {
            var cargo = Cargo.ReadCargo(target.Value);
            if (!open || cargo == null || cargo.Participants.Count > 0 || cargo.GelConnectionIds.Count > 0)
            {
                target = null; approach = 0; riderStage = "Interrupted";
                return;
            }
            var body = Cargo.Bodies[target.Value];
            riderStage = "Dragging";
            Vector3 destination = Vehicle.ToGlobal(new Vector3(0, 1, 7));
            body.ApplyCentralForce(((destination - body.GlobalPosition) * 300 - body.LinearVelocity * 50).LimitLength(650));
            if (Vehicle.ToLocal(body.GlobalPosition).Z > 5.3f && SetStolen(target.Value, true))
            {
                riderStage = "Escaping";
                reason = "CargoTaken";
                GameplayEventRaised?.Invoke(new(++eventId, Stamp, GameplayEventKind.CargoStolen,
                    target.Value, null, body.GlobalPosition,
                    new CargoStolenPayload(new IncidentLifecyclePayload(incidentId, type, stage, startTick, Duration, null),
                        target.Value, "RecoverBeforeNextNode")));
                SetStage(IncidentStage.Recovery);
            }
            return;
        }
        if (!open)
        {
            riderStage = "TryingLatch";
            approach += delta;
            if (approach >= 6)
            {
                if (Vehicle.TryIncidentOpenRear()) approach = 0;
                else riderStage = "DoorObstructed";
            }
            return;
        }
        riderStage = "TakingCargo";
        approach += delta;
        var candidate = Cargo.TransportBodies.Where(b =>
            {
                var p = Vehicle.ToLocal(b.GlobalPosition);
                var pair = Cargo.Bodies.First(x => x.Value == b);
                var state = Cargo.ReadCargo(pair.Key);
                return p.Z > 1 && p.Z < 4.5f && state != null && state.Status == CargoStatus.Pending &&
                    state.Participants.Count == 0 && state.GelConnectionIds.Count == 0;
            }).OrderByDescending(b => Vehicle.ToLocal(b.GlobalPosition).Z).FirstOrDefault();
        if (candidate == null) { approach = 0; riderStage = "NoLooseCargo"; return; }
        if (approach < 6) return;
        var id = Cargo.Bodies.First(x => x.Value == candidate).Key;
        target = id; riderStage = "Dragging";
    }
}
