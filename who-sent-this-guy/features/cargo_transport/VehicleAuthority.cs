using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.Transport;

// Local authority implementation. The session adapter supplies confirmed player snapshots.
public partial class VehicleAuthority : VehicleBody3D, IVehicleService
{
    public const ulong Id = 100;
    public const float EmptyMassKg = 1200;
    public Func<IEnumerable<PlayerSnapshot>> Players { get; set; } = () => Array.Empty<PlayerSnapshot>();
    public Func<IEnumerable<RigidBody3D>> CargoBodies { get; set; } = () => Array.Empty<RigidBody3D>();
    public Func<bool> RecoveryBlocked { get; set; } = () => false;
    public Func<IReadOnlyList<RigidBody3D>?> RecoveryGroup { get; set; } = () => Array.Empty<RigidBody3D>();
    public Action? BeforeRecovery { get; set; }
    public event Action<CommandResolution>? CommandResolved;
    public event Action<StateStamp>? SnapshotChanged;
    public event Action<string, StateStamp>? VehicleChanged;
    public uint RoundEpoch { get; init; } = 1;
    public decimal FuelLiters { get; set; } = 35m;
    public decimal FuelCapacityLiters { get; init; } = 60m;
    public decimal DrivingLitersPerSecond { get; init; } = .02m;
    public decimal IdleLitersPerSecond { get; init; } = .003m;
    public StateStamp Stamp => new(RoundEpoch, tick, revision);
    private ulong tick, inputTick;
    private uint revision;
    private double inputAge = 1, hornCooldown;
    private double stuckSeconds;
    private bool RecoveryAvailable => (GlobalBasis.Y.Dot(Vector3.Up) < .3f || stuckSeconds >= 5) &&
        LinearVelocity.Length() <= .5f && AngularVelocity.Length() <= .5f;
    private bool cruise, latch = true;
    private float cruiseSpeed;
    private DriveInput input;
    private readonly Dictionary<(uint, ulong, ulong), CommandResolution> receipts = new();
    private readonly Dictionary<string, ulong?> seats = new() { ["driver"] = null, ["passenger"] = null };
    private readonly Dictionary<string, Door> doors = new();
    private CollisionShape3D ramp = null!;
    private MeshInstance3D rampMesh = null!;
    public sealed record DoorCheckpoint(bool Open, uint Revision);
    public sealed record Checkpoint(Transform3D Transform, Vector3 Velocity, Vector3 AngularVelocity, decimal Fuel,
        bool Latch, IReadOnlyDictionary<string, DoorCheckpoint> Doors, IReadOnlyDictionary<string, ulong?> Seats);
    public Checkpoint CaptureCheckpoint() => new(GlobalTransform, LinearVelocity, AngularVelocity, FuelLiters, latch,
        doors.ToDictionary(d => d.Key, d => new DoorCheckpoint(d.Value.Open, d.Value.Revision)),
        new Dictionary<string, ulong?>(seats));
    public void RestoreCheckpoint(Checkpoint state)
    {
        GlobalTransform = state.Transform; LinearVelocity = state.Velocity; AngularVelocity = state.AngularVelocity;
        FuelLiters = state.Fuel; latch = state.Latch;
        foreach (var entry in state.Seats) seats[entry.Key] = entry.Value;
        foreach (var entry in state.Doors)
        {
            var door = doors[entry.Key];
            var basis = new Basis(Vector3.Up, entry.Value.Open ? door.Angle : 0);
            door.Shape.Transform = door.Mesh.Transform = new Transform3D(basis, door.Hinge + basis * door.Offset);
            door.Open = entry.Value.Open; door.Revision = entry.Value.Revision;
        }
        ramp.Disabled = !(doors["rear_left"].Open && doors["rear_right"].Open);
        rampMesh.Visible = !ramp.Disabled;
    }
    private sealed class Door
    {
        public bool Open;
        public uint Revision;
        public Vector3 Hinge, Offset, Size;
        public float Angle;
        public CollisionShape3D Shape = null!;
        public MeshInstance3D Mesh = null!;
    }

    public override void _Ready()
    {
        Mass = EmptyMassKg;
        CenterOfMassMode = CenterOfMassModeEnum.Custom;
        CenterOfMass = new Vector3(0, .65f, 0);
        Box("Floor", new(3, .3f, 8.8f), new(0, .55f, 0));
        Box("Roof", new(3, .12f, 8.8f), new(0, 3.44f, 0));
        Box("RightWall", new(.15f, 2.68f, 8.8f), new(1.425f, 2.04f, 0));
        Box("LeftCargoWall", new(.15f, 2.68f, 5.8f), new(-1.425f, 2.04f, 1.35f));
        Box("Front", new(3, 2.68f, .15f), new(0, 2.04f, -4.325f));
        Box("DriverFrontFrame", new(.15f, 2.68f, .85f), new(-1.425f, 2.04f, -3.975f));
        Box("DriverRearFrame", new(.15f, 2.68f, 1.05f), new(-1.425f, 2.04f, -2.025f));
        Box("DriverTopFrame", new(.15f, .78f, 1), new(-1.425f, 2.99f, -3.05f));
        Box("PartitionLeft", new(.8f, 2.68f, .15f), new(-.95f, 2.04f, -1.625f));
        Box("PartitionRight", new(.8f, 2.68f, .15f), new(.95f, 2.04f, -1.625f));
        Box("PartitionTop", new(1.1f, .78f, .15f), new(0, 2.99f, -1.625f));
        Box("RearLeftFrame", new(.45f, 2.68f, .15f), new(-1.125f, 2.04f, 4.325f));
        Box("RearRightFrame", new(.45f, 2.68f, .15f), new(1.125f, 2.04f, 4.325f));
        Box("RearTopFrame", new(1.8f, .68f, .15f), new(0, 3.04f, 4.325f));
        AddDoor("driver", new(-1.425f, .7f, -3.55f), new(0, .95f, .5f), new(.15f, 1.9f, 1), -Mathf.Pi / 2);
        AddDoor("partition", new(-.55f, .7f, -1.625f), new(.55f, .95f, 0), new(1.1f, 1.9f, .12f), -Mathf.Pi / 2);
        AddDoor("rear_left", new(-.9f, .7f, 4.325f), new(.45f, 1, 0), new(.9f, 2, .12f), -Mathf.Pi / 2);
        AddDoor("rear_right", new(.9f, .7f, 4.325f), new(-.45f, 1, 0), new(.9f, 2, .12f), Mathf.Pi / 2);
        // Ramp spans 2.10 m horizontally from the rear opening to the ground.
        float angle = Mathf.Atan2(.7f, 2.1f);
        (ramp, rampMesh) = Box("Ramp", new(1.8f, .08f, Mathf.Sqrt(2.1f * 2.1f + .7f * .7f)), new(0, .31f, 5.45f), new Basis(Vector3.Right, angle));
        ramp.Disabled = true; rampMesh.Visible = false;
        foreach (float x in new[] { -1.2f, 1.2f })
        foreach (float z in new[] { -2.9f, 2.9f })
        {
            var wheel = new VehicleWheel3D { Position = new(x, .69f, z), WheelRadius = .45f,
                WheelRestLength = .35f, SuspensionTravel = .2f, SuspensionStiffness = 35,
                SuspensionMaxForce = 8000, DampingCompression = .8f, DampingRelaxation = 1,
                UseAsSteering = z < 0, UseAsTraction = z > 0, WheelRollInfluence = .15f };
            wheel.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .45f, BottomRadius = .45f, Height = .3f },
                Rotation = new Vector3(0, 0, Mathf.Pi / 2), MaterialOverride = new StandardMaterial3D { AlbedoColor = Colors.DimGray } });
            AddChild(wheel);
        }
    }
    private (CollisionShape3D, MeshInstance3D) Box(string name, Vector3 size, Vector3 position, Basis? basis = null)
    {
        var t = new Transform3D(basis ?? Basis.Identity, position);
        var shape = new CollisionShape3D { Name = name, Shape = new BoxShape3D { Size = size }, Transform = t };
        var mesh = new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Transform = t,
            MaterialOverride = new StandardMaterial3D { AlbedoColor = name == "Roof" ? new Color(.3f, .5f, .6f, .25f) : Colors.SteelBlue,
                Transparency = name == "Roof" ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled } };
        AddChild(shape); AddChild(mesh); return (shape, mesh);
    }
    private void AddDoor(string name, Vector3 hinge, Vector3 offset, Vector3 size, float angle)
    {
        var (shape, mesh) = Box(name, size, hinge + offset);
        doors.Add(name, new Door { Hinge = hinge, Offset = offset, Size = size, Angle = angle, Shape = shape, Mesh = mesh });
    }
    private Vector3 SeatPosition(string seat) => new(seat == "driver" ? -.65f : .65f, 1.15f, -3.1f);
    private PlayerSnapshot? Player(ulong id) => Players().FirstOrDefault(p => p.PlayerId == id && p.LifeState == PlayerLifeState.Active);
    private Vector3 ActorPosition(ulong id) => seats.FirstOrDefault(p => p.Value == id) is var seat && seat.Key != null
        ? ToGlobal(SeatPosition(seat.Key)) : Player(id)!.Pose.PositionM;
    private bool Reach(ulong actor, Vector3 point)
    {
        if (ActorPosition(actor).DistanceTo(point) > 2.2f) return false;
        var ray = PhysicsRayQueryParameters3D.Create(ActorPosition(actor), point);
        ray.Exclude = new Godot.Collections.Array<Rid> { GetRid() };
        return GetWorld3D().DirectSpaceState.IntersectRay(ray).Count == 0;
    }
    private void Command(CommandKey key, ulong vehicleId, Func<ResultCode> action, string kind)
    {
        var id = (key.RoundEpoch, key.PlayerId, key.RequestId);
        if (key.RoundEpoch == RoundEpoch && receipts.TryGetValue(id, out var old)) { CommandResolved?.Invoke(old); return; }
        ResultCode code = key.RoundEpoch != RoundEpoch ? ResultCode.InvalidRound : Player(key.PlayerId) == null ? ResultCode.InvalidActor :
            vehicleId != Id ? ResultCode.TargetMissing : ResultCode.Accepted;
        if (code == ResultCode.Accepted) code = action();
        if (code == ResultCode.Accepted) revision++;
        var result = new CommandResolution(key, code, vehicleId, Stamp, kind);
        if (key.RoundEpoch == RoundEpoch) receipts[id] = result;
        if (code == ResultCode.Accepted) { SnapshotChanged?.Invoke(Stamp); VehicleChanged?.Invoke(kind, Stamp); }
        CommandResolved?.Invoke(result);
    }
    public void RequestEnterSeat(CommandKey key, ulong vehicleId, string seatId) => Command(key, vehicleId, () =>
    {
        if (!seats.ContainsKey(seatId)) return ResultCode.TargetMissing;
        if (seats.Values.Contains(key.PlayerId)) return ResultCode.InvalidState;
        if (seats[seatId].HasValue) return ResultCode.SeatOccupied;
        if (LinearVelocity.Length() > .5f) return ResultCode.VehicleMoving;
        if (!doors["driver"].Open || !Reach(key.PlayerId, ToGlobal(new(-1.5f, 1.2f, -3.1f)))) return ResultCode.OutOfReach;
        seats[seatId] = key.PlayerId;
        if (seatId == "driver") { input = default; inputTick = 0; inputAge = 0; }
        return ResultCode.Accepted;
    }, "SeatEntered");
    private Vector3? SafeExit()
    {
        foreach (var local in new[] { new Vector3(-2.2f, .1f, -3.1f), new Vector3(-2.2f, .1f, -2) })
        {
            var candidate = ToGlobal(local);
            var ray = PhysicsRayQueryParameters3D.Create(candidate + Vector3.Up * 2, candidate + Vector3.Down * 2);
            ray.Exclude = new Godot.Collections.Array<Rid> { GetRid() };
            var ground = GetWorld3D().DirectSpaceState.IntersectRay(ray);
            if (ground.Count == 0 || ground["normal"].AsVector3().Dot(Vector3.Up) < .7f) continue;
            var foot = ground["position"].AsVector3() + Vector3.Up * .02f;
            var query = new PhysicsShapeQueryParameters3D { Shape = new CapsuleShape3D { Radius = .4f, Height = 1.2f },
                Transform = new Transform3D(Basis.Identity, foot + Vector3.Up * .6f), Margin = .01f };
            if (GetWorld3D().DirectSpaceState.IntersectShape(query).Count == 0) return foot;
        }
        return null;
    }
    public Vector3? LastConfirmedExit { get; private set; }
    public void RequestExitSeat(CommandKey key) => Command(key, Id, () =>
    {
        var seat = seats.FirstOrDefault(p => p.Value == key.PlayerId);
        if (seat.Key == null) return ResultCode.NotAuthorized;
        if (LinearVelocity.Length() > .5f) return ResultCode.VehicleMoving;
        if (!doors["driver"].Open) return ResultCode.InvalidState;
        var point = SafeExit(); if (!point.HasValue) return ResultCode.NoSafeExit;
        LastConfirmedExit = point; seats[seat.Key] = null;
        if (seat.Key == "driver") StopDriver();
        return ResultCode.Accepted;
    }, "SeatExited");
    private void StopDriver(bool publish = false)
    {
        bool changed = cruise;
        cruise = false; cruiseSpeed = 0; input = default; EngineForce = 0; Brake = 50;
        if (publish && changed) { revision++; SnapshotChanged?.Invoke(Stamp); VehicleChanged?.Invoke("InputExpired", Stamp); }
    }
    public void SubmitDriveInput(CommandKey key, ulong vehicleId, DriveInput value)
    {
        if (key.RoundEpoch != RoundEpoch || vehicleId != Id || seats["driver"] != key.PlayerId || Player(key.PlayerId) == null ||
            key.InputTick <= inputTick || !float.IsFinite(value.ForwardAxis) || !float.IsFinite(value.SteeringAxis)) return;
        inputTick = key.InputTick; inputAge = 0;
        input = new(Mathf.Clamp(value.ForwardAxis, -1, 1), Mathf.Clamp(value.SteeringAxis, -1, 1), value.HandbrakeHeld);
        if (cruise && (input.ForwardAxis < 0 || input.HandbrakeHeld))
        { cruise = false; cruiseSpeed = 0; revision++; SnapshotChanged?.Invoke(Stamp); VehicleChanged?.Invoke("CruiseCancelled", Stamp); }
    }
    public void RequestToggleCruise(CommandKey key, ulong vehicleId) => Command(key, vehicleId, () =>
    {
        if (seats["driver"] != key.PlayerId) return ResultCode.NotAuthorized;
        if (input.HandbrakeHeld || input.ForwardAxis < 0) return ResultCode.InvalidState;
        cruise = !cruise; cruiseSpeed = cruise ? Math.Max(.5f, -GlobalBasis.Z.Dot(LinearVelocity)) : 0;
        return ResultCode.Accepted;
    }, "CruiseChanged");
    public void RequestHorn(CommandKey key, ulong vehicleId) => Command(key, vehicleId, () =>
    {
        if (seats["driver"] != key.PlayerId) return ResultCode.NotAuthorized;
        if (hornCooldown > 0) return ResultCode.Cooldown;
        hornCooldown = 1; return ResultCode.Accepted;
    }, "HornPlayed");
    public void RequestSetRearLatch(CommandKey key, ulong vehicleId, bool latched, uint expected) => Command(key, vehicleId, () =>
    {
        if (!Reach(key.PlayerId, ToGlobal(new(0, 1.5f, 4.4f)))) return ResultCode.OutOfReach;
        if (doors["rear_left"].Revision != expected) return ResultCode.StateChanged;
        if (latched && (doors["rear_left"].Open || doors["rear_right"].Open)) return ResultCode.InvalidState;
        if (latch != latched) { latch = latched; doors["rear_left"].Revision++; doors["rear_right"].Revision++; }
        return ResultCode.Accepted;
    }, "RearLatchChanged");
    public void RequestSetDoor(CommandKey key, ulong vehicleId, string doorId, bool open, uint expected) => Command(key, vehicleId, () =>
    {
        if (!doors.TryGetValue(doorId, out var door)) return ResultCode.TargetMissing;
        if (ActorPosition(key.PlayerId).DistanceTo(ToGlobal(door.Hinge + door.Offset)) > 2.2f) return ResultCode.OutOfReach;
        if (!Reach(key.PlayerId, ToGlobal(door.Hinge + door.Offset))) return ResultCode.Obstructed;
        if (door.Revision != expected) return ResultCode.StateChanged;
        if (door.Open == open) return ResultCode.Accepted;
        if (doorId.StartsWith("rear") && latch) return ResultCode.InvalidState;
        if (LinearVelocity.Length() > .5f) return ResultCode.VehicleMoving;
        return MoveDoor(door, open);
    }, "DoorChanged");
    private ResultCode MoveDoor(Door door, bool open)
    {
        for (int i = 1; i <= 12; i++)
        {
            float angle = door.Angle * (open ? i / 12f : 1 - i / 12f);
            var basis = new Basis(Vector3.Up, angle);
            var transform = new Transform3D(basis, door.Hinge + basis * door.Offset);
            var query = new PhysicsShapeQueryParameters3D { Shape = door.Shape.Shape, Transform = GlobalTransform * transform,
                Exclude = new Godot.Collections.Array<Rid> { GetRid() }, Margin = .005f };
            if (GetWorld3D().DirectSpaceState.IntersectShape(query).Count > 0) return ResultCode.Obstructed;
        }
        var end = new Basis(Vector3.Up, open ? door.Angle : 0);
        door.Shape.Transform = door.Mesh.Transform = new Transform3D(end, door.Hinge + end * door.Offset);
        door.Open = open; door.Revision++;
        ramp.Disabled = !(doors["rear_left"].Open && doors["rear_right"].Open);
        rampMesh.Visible = !ramp.Disabled;
        return ResultCode.Accepted;
    }
    public bool TryIncidentOpenRear()
    {
        if (LinearVelocity.Length() > 1) return false;
        if (latch)
        {
            latch = false;
            doors["rear_left"].Revision++;
            doors["rear_right"].Revision++;
            revision++; SnapshotChanged?.Invoke(Stamp); VehicleChanged?.Invoke("RearLatchChanged", Stamp);
        }
        bool changed = false;
        foreach (string name in new[] { "rear_left", "rear_right" })
        {
            var door = doors[name];
            if (!door.Open && MoveDoor(door, true) == ResultCode.Accepted) changed = true;
        }
        if (changed) { revision++; SnapshotChanged?.Invoke(Stamp); VehicleChanged?.Invoke("DoorChanged", Stamp); }
        return doors["rear_left"].Open && doors["rear_right"].Open;
    }
    public void RequestRoadsideRecovery(CommandKey key, ulong vehicleId) => Command(key, vehicleId, () =>
    {
        if (ActorPosition(key.PlayerId).DistanceTo(GlobalPosition) > 7) return ResultCode.OutOfReach;
        if (LinearVelocity.Length() > .5f || AngularVelocity.Length() > .5f) return ResultCode.VehicleMoving;
        if (!RecoveryAvailable) return ResultCode.InvalidState;
        if (RecoveryBlocked() || Players().Any(p => p.SupportedVehicleId == Id && !seats.Values.Contains(p.PlayerId)))
            return ResultCode.InvalidState;
        var group = RecoveryGroup();
        if (group == null) return ResultCode.InvalidState;
        var excluded = new Godot.Collections.Array<Rid> { GetRid() };
        foreach (var body in group) excluded.Add(body.GetRid());
        var forward = new Vector3(-GlobalBasis.Z.X, 0, -GlobalBasis.Z.Z);
        if (forward.LengthSquared() < .01f) forward = Vector3.Forward;
        var orientation = Basis.LookingAt(forward.Normalized(), Vector3.Up);
        foreach (var offset in new[] { Vector3.Zero, Vector3.Right * 6, Vector3.Left * 6, Vector3.Back * 8 })
        {
            Vector3 point = GlobalPosition + offset;
            var ground = PhysicsRayQueryParameters3D.Create(point + Vector3.Up * 5, point + Vector3.Down * 8);
            ground.Exclude = new Godot.Collections.Array<Rid> { GetRid() };
            var hit = GetWorld3D().DirectSpaceState.IntersectRay(ground);
            if (hit.Count == 0 || hit["normal"].AsVector3().Dot(Vector3.Up) < .9f) continue;
            var origin = hit["position"].AsVector3() + Vector3.Up * .1f;
            var space = new PhysicsShapeQueryParameters3D { Shape = new BoxShape3D { Size = new(3, 3.5f, 8.8f) },
                Transform = new Transform3D(orientation, origin + Vector3.Up * 1.8f),
                Exclude = excluded, Margin = .02f };
            if (GetWorld3D().DirectSpaceState.IntersectShape(space).Count > 0) continue;
            var targetTransform = new Transform3D(orientation, origin);
            var delta = targetTransform * GlobalTransform.AffineInverse();
            bool clear = true;
            foreach (var body in group)
            foreach (var shape in body.GetChildren().OfType<CollisionShape3D>().Where(s => !s.Disabled))
            {
                var query = new PhysicsShapeQueryParameters3D { Shape = shape.Shape,
                    Transform = delta * shape.GlobalTransform, Exclude = excluded, Margin = .005f };
                if (GetWorld3D().DirectSpaceState.IntersectShape(query).Count > 0) clear = false;
            }
            if (!clear) continue;
            BeforeRecovery?.Invoke();
            StopDriver();
            stuckSeconds = 0;
            foreach (var body in group)
            {
                body.GlobalTransform = delta * body.GlobalTransform;
                body.LinearVelocity = body.AngularVelocity = Vector3.Zero;
            }
            GlobalTransform = targetTransform;
            LinearVelocity = AngularVelocity = Vector3.Zero;
            return ResultCode.Accepted;
        }
        return ResultCode.NoSafeExit;
    }, "RoadsideRecovery");

    private (float Load, float Occupants, Vector3 Center) LoadState()
    {
        float load = 0, occupants = 0, total = EmptyMassKg;
        var moment = new Vector3(0, .65f, 0) * total;
        foreach (var player in Players().Where(p => p.LifeState == PlayerLifeState.Active).DistinctBy(p => p.PlayerId))
        {
            var seat = seats.FirstOrDefault(p => p.Value == player.PlayerId);
            if (seat.Key == null && player.SupportedVehicleId != Id) continue;
            float mass = Math.Max(0, player.BodyMassKg); occupants += mass; total += mass;
            moment += mass * (seat.Key != null ? SeatPosition(seat.Key) : ToLocal(player.Pose.PositionM));
        }
        var cargoBodies = CargoBodies().Where(GodotObject.IsInstanceValid).DistinctBy(b => b.GetInstanceId()).ToArray();
        foreach (var cargo in cargoBodies)
        {
            var local = ToLocal(cargo.GlobalPosition);
            if (Math.Abs(local.X) > 1.35f || local.Z < -1.55f || local.Z > 4.25f || local.Y < .7f || local.Y > 3.38f) continue;
            if (!SupportedByVehicle(cargo, cargoBodies)) continue;
            load += cargo.Mass; total += cargo.Mass; moment += local * cargo.Mass;
        }
        return (load, occupants, moment / total);
    }
    private bool SupportedByVehicle(RigidBody3D cargo, RigidBody3D[] candidates)
    {
        var visited = new Godot.Collections.Array<Rid>();
        for (int depth = 0; depth <= candidates.Length; depth++)
        {
            visited.Add(cargo.GetRid());
            var ray = PhysicsRayQueryParameters3D.Create(cargo.GlobalPosition, cargo.GlobalPosition + Vector3.Down * 3);
            ray.Exclude = visited;
            var support = GetWorld3D().DirectSpaceState.IntersectRay(ray);
            if (support.Count == 0) return false;
            var collider = support["collider"].AsGodotObject();
            if (collider == this) return true;
            if (collider is not RigidBody3D lower || !candidates.Contains(lower) || visited.Contains(lower.GetRid())) return false;
            cargo = lower;
        }
        return false;
    }
    public override void _PhysicsProcess(double delta)
    {
        tick++; inputAge += delta; hornCooldown = Math.Max(0, hornCooldown - delta);
        bool tryingToDrive = seats["driver"].HasValue && inputAge <= .3 && input.ForwardAxis > .2f &&
            !input.HandbrakeHeld && FuelLiters > 0;
        stuckSeconds = tryingToDrive && LinearVelocity.Length() < .15f ? stuckSeconds + delta : 0;
        foreach (var seat in seats.Where(p => p.Value.HasValue && Player(p.Value.Value) == null).Select(p => p.Key).ToArray())
        { seats[seat] = null; if (seat == "driver") StopDriver(); revision++; SnapshotChanged?.Invoke(Stamp); VehicleChanged?.Invoke("OccupantDisconnected", Stamp); }
        // Dynamic cargo already exerts contact forces; do not add its mass to the chassis a second time.
        var occupants = Players().Where(p => seats.Values.Contains(p.PlayerId) && p.LifeState == PlayerLifeState.Active).DistinctBy(p => p.PlayerId).ToArray();
        Mass = EmptyMassKg + occupants.Sum(p => Math.Max(0, p.BodyMassKg));
        CenterOfMass = (new Vector3(0, .65f, 0) * EmptyMassKg + occupants.Aggregate(Vector3.Zero,
            (sum, p) => sum + SeatPosition(seats.First(s => s.Value == p.PlayerId).Key) * p.BodyMassKg)) / Mass;
        if (!seats["driver"].HasValue || inputAge > .3) { StopDriver(true); return; }
        if (FuelLiters <= 0) { FuelLiters = 0; StopDriver(true); return; }
        FuelLiters = Math.Max(0, FuelLiters - (decimal)delta *
            (LinearVelocity.Length() > .5f ? DrivingLitersPerSecond : IdleLitersPerSecond));
        if (FuelLiters <= 0) { StopDriver(true); return; }
        Brake = input.HandbrakeHeld || input.ForwardAxis < 0 ? 50 : 0;
        Steering = input.SteeringAxis * .45f;
        // VehicleBody3D points +Z by default; negative engine force drives the specified -Z front.
        EngineForce = Brake > 0 ? 0 : cruise ? -Mathf.Clamp((cruiseSpeed + GlobalBasis.Z.Dot(LinearVelocity)) * 100, 0, 800) : -Math.Max(0, input.ForwardAxis) * 800;
    }
    public VehicleSnapshot? ReadVehicle(ulong vehicleId)
    {
        if (vehicleId != Id) return null;
        var load = LoadState();
        return new(Id, Stamp, new(GlobalPosition, GlobalBasis.GetRotationQuaternion(), LinearVelocity, AngularVelocity, revision),
            LinearVelocity.Length(), Mathf.RadToDeg(Mathf.Atan2(GlobalBasis.X.Y, GlobalBasis.Y.Y)), load.Load, load.Occupants,
            EmptyMassKg + load.Load + load.Occupants, Mass, load.Center, seats["driver"].HasValue && inputAge <= .3 && FuelLiters > 0, Math.Abs(EngineForce) / 800, 0,
            seats.Select(s => new SeatSnapshot(s.Key, s.Value, GlobalTransform * new Transform3D(Basis.Identity, SeatPosition(s.Key)),
                new[] { ToGlobal(new Vector3(-2.2f, .1f, -3.1f)), ToGlobal(new Vector3(-2.2f, .1f, -2)) })).ToArray(),
            doors.Select(d => new DoorSnapshot(d.Key, d.Value.Open, d.Key.StartsWith("rear") ? latch ? DoorLatchState.Latched : DoorLatchState.Unlatched : null, d.Value.Revision)).ToArray(),
            cruise, cruiseSpeed, (float)hornCooldown, FuelLiters, FuelCapacityLiters, GlobalBasis.Y.Dot(Vector3.Up) < .3f,
            false, RecoveryAvailable, RecoveryAvailable ? (GlobalBasis.Y.Dot(Vector3.Up) < .3f ? "RolledOver" : "Stuck") : null);
    }
}
