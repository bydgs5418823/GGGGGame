using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.Transport;

public partial class CargoAuthority : Node3D, IPhysicsObjectService
{
    public const ulong CageId = 200, ChickenId = 201, TankId = 300, BallId = 400;
    public Func<IEnumerable<PlayerSnapshot>> Players { get; set; } = () => Array.Empty<PlayerSnapshot>();
    // Escape conditions and door prerequisites remain B decisions. Disabled until a scene supplies a policy.
    public Func<bool> EscapePolicy { get; set; } = () => false;
    public Func<IReadOnlyList<GelConnectionSnapshot>> GelConnections { get; set; } = () => Array.Empty<GelConnectionSnapshot>();
    public event Action<ulong, string>? EntityInvalidated;
    public bool ReturnRequiresOpenDoor { get; set; } = true; // explicit test seed, not an adopted rule
    public event Action<CommandResolution>? CommandResolved;
    public event Action<StateStamp>? SnapshotChanged;
    public event Action<GameplayEvent>? GameplayEventRaised;
    public uint RoundEpoch { get; init; } = 1;
    public StateStamp Stamp => new(RoundEpoch, tick, revision);
    public IReadOnlyDictionary<ulong, CargoBody> Bodies => bodies;
    public IEnumerable<RigidBody3D> TransportBodies => bodies.Values.Where(b => !b.Freeze);
    public Vector3 LastCombinedForce { get; private set; }
    public Vector3 LastCombinedTorque { get; private set; }
    private readonly Dictionary<ulong, CargoBody> bodies = new();
    private readonly Dictionary<ulong, GripParticipant> grips = new();
    private readonly Dictionary<ulong, double> ages = new(), overreach = new();
    private readonly Dictionary<(uint, ulong, ulong), CommandResolution> receipts = new();
    private bool publishing;
    private readonly List<(GameplayEventKind Kind, ulong Entity, ulong? Actor, GameplayEventPayload Payload)> events = new();
    public string? OrderId { get; set; }
    private readonly Dictionary<ulong, CargoStatus> orderStatus = new();
    private readonly HashSet<ulong> retired = new();
    private bool cageLeft;
    public void SetOrderStatus(ulong id, CargoStatus status, bool leaveCage = false)
    {
        orderStatus[id] = status;
        if (status is not (CargoStatus.Delivered or CargoStatus.Lost)) return;
        if (id == CageId) cageLeft = leaveCage;
        var entities = id == CageId ? (leaveCage ? new[] { ChickenId } : new[] { ChickenId, CageId }) : new[] { id };
        foreach (ulong entity in entities)
        {
            retired.Add(entity);
            foreach (var actor in grips.Values.Where(g => g.TargetEntityId == entity).Select(g => g.PlayerId).ToArray())
                Release(actor, "OrderOutcome");
            var body = bodies[entity];
            body.Freeze = true;
            body.CollisionLayer = body.CollisionMask = 0;
            body.Visible = status == CargoStatus.Delivered;
            EntityInvalidated?.Invoke(entity, "OrderOutcome");
        }
        revision++;
    }
    private uint revision, conditionRevision, doorRevision;
    private ulong tick, eventId;
    private double elapsed, lastTankHit = -10;
    private bool inCage = true, doorOpen, escaping;
    private FishTankState tankState;
    private CollisionShape3D cageDoor = null!;
    private MeshInstance3D cageDoorMesh = null!;
    public sealed record BodyCheckpoint(Transform3D Transform, Vector3 Velocity, Vector3 AngularVelocity,
        float Mass, bool Freeze, uint Layer, uint Mask);
    public sealed record Checkpoint(IReadOnlyDictionary<ulong, BodyCheckpoint> Bodies, bool InCage,
        bool DoorOpen, bool Escaping, uint DoorRevision, uint ConditionRevision, FishTankState TankState);
    public Checkpoint CaptureCheckpoint() => new(
        bodies.ToDictionary(p => p.Key, p => new BodyCheckpoint(p.Value.GlobalTransform, p.Value.LinearVelocity,
            p.Value.AngularVelocity, p.Value.Mass, p.Value.Freeze, p.Value.CollisionLayer, p.Value.CollisionMask)),
        inCage, doorOpen, escaping, doorRevision, conditionRevision, tankState);
    public void RestoreCheckpoint(Checkpoint state)
    {
        foreach (var pair in state.Bodies)
        {
            var body = bodies[pair.Key]; var saved = pair.Value;
            body.Freeze = saved.Freeze; body.Mass = saved.Mass;
            body.CollisionLayer = saved.Layer; body.CollisionMask = saved.Mask;
            body.GlobalTransform = saved.Transform; body.LinearVelocity = saved.Velocity;
            body.AngularVelocity = saved.AngularVelocity;
        }
        inCage = state.InCage; doorOpen = state.DoorOpen; escaping = state.Escaping;
        doorRevision = state.DoorRevision; conditionRevision = state.ConditionRevision; tankState = state.TankState;
        var basis = new Basis(Vector3.Up, doorOpen ? Mathf.Pi / 2 : 0);
        cageDoor.Transform = cageDoorMesh.Transform = new(basis, new Vector3(-.37f, 0, .285f) + basis * new Vector3(.37f, 0, 0));
        var tank = bodies[TankId];
        foreach (var mesh in tank.GetChildren().OfType<MeshInstance3D>())
            mesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = tankState == FishTankState.Intact ? Colors.LightSkyBlue : tankState == FishTankState.Cracked ? Colors.OrangeRed : Colors.DarkRed };
    }
    private static ulong CargoOf(ulong entity) => entity == ChickenId ? CageId : entity;
    private PoseState Pose(CargoBody body) => new(body.GlobalPosition, body.GlobalBasis.GetRotationQuaternion(), body.LinearVelocity, body.AngularVelocity, revision);
    private PlayerSnapshot? Player(ulong id) => Players().FirstOrDefault(p => p.PlayerId == id && p.LifeState == PlayerLifeState.Active);
    public override void _Ready()
    {
        var cage = Create(CageId, "Cage", new(-2, .5f, 0), 14);
        Part(cage, new(.8f, .03f, .6f), new(0, -.335f, 0), Colors.SlateGray);
        Part(cage, new(.8f, .03f, .6f), new(0, .335f, 0), Colors.SlateGray);
        Part(cage, new(.03f, .64f, .6f), new(-.385f, 0, 0), Colors.SlateGray);
        Part(cage, new(.03f, .64f, .6f), new(.385f, 0, 0), Colors.SlateGray);
        Part(cage, new(.74f, .64f, .03f), new(0, 0, -.285f), Colors.SlateGray);
        (cageDoor, cageDoorMesh) = Part(cage, new(.74f, .64f, .03f), new(0, 0, .285f), Colors.Orange);
        var chicken = Create(ChickenId, "Chicken", cage.Position, 2);
        chicken.PhysicsMaterialOverride = new PhysicsMaterial { Friction = .15f };
        Part(chicken, Vector3.One * .24f, Vector3.Zero, Colors.Yellow);
        chicken.Freeze = true; chicken.CollisionLayer = chicken.CollisionMask = 0;
        var tank = Create(TankId, "EmptyTank", new(0, .5f, 0), 12);
        Part(tank, new(.9f, .75f, .65f), Vector3.Zero, Colors.LightSkyBlue);
        var ball = Create(BallId, "SphericalCargo", new(2, .5f, 0), 20);
        ball.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = .325f } });
        ball.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = .325f, Height = .65f },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = Colors.DarkOrange } });
    }
    private CargoBody Create(ulong id, string name, Vector3 position, float mass)
    {
        var body = new CargoBody { Name = name, Position = position, Mass = mass, ContactMonitor = true, MaxContactsReported = 8 };
        AddChild(body); bodies.Add(id, body); return body;
    }
    private (CollisionShape3D, MeshInstance3D) Part(CargoBody body, Vector3 size, Vector3 position, Color color)
    {
        var shape = new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = position };
        var mesh = new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Position = position,
            MaterialOverride = new StandardMaterial3D { AlbedoColor = color } };
        body.AddChild(shape); body.AddChild(mesh); return (shape, mesh);
    }
    private void Queue(GameplayEventKind kind, ulong entity, ulong? actor, GameplayEventPayload payload) => events.Add((kind, entity, actor, payload));
    private void Publish()
    {
        var pending = events.ToArray(); events.Clear();
        revision++;
        publishing = true;
        try
        {
            SnapshotChanged?.Invoke(Stamp);
            foreach (var e in pending)
            {
                GameplayEventPayload payload = e.Payload is CargoConditionChangedPayload changed
                    ? changed with { Condition = ReadCargo(changed.CargoId)!.Condition! } : e.Payload;
                GameplayEventRaised?.Invoke(new(++eventId, Stamp, e.Kind, e.Entity, e.Actor, bodies[e.Entity].GlobalPosition, payload));
            }
        }
        finally { publishing = false; }
    }
    private void Command(CommandKey k, ulong cargoId, Func<ResultCode> action)
    {
        var id = (k.RoundEpoch, k.PlayerId, k.RequestId);
        if (k.RoundEpoch == RoundEpoch && receipts.TryGetValue(id, out var cached)) { CommandResolved?.Invoke(cached); return; }
        if (publishing) { Callable.From(() => Command(k, cargoId, action)).CallDeferred(); return; }
        ResultCode code = k.RoundEpoch != RoundEpoch ? ResultCode.InvalidRound : Player(k.PlayerId) == null ? ResultCode.InvalidActor : ResultCode.Accepted;
        if (code == ResultCode.Accepted && ReadCargo(cargoId) == null) code = ResultCode.TargetMissing;
        if (code == ResultCode.Accepted) code = action();
        var confirmed = code == ResultCode.Accepted ? new StateStamp(RoundEpoch, tick, revision + 1) : Stamp;
        var result = new CommandResolution(k, code, cargoId, confirmed, null);
        if (k.RoundEpoch == RoundEpoch) receipts[id] = result;
        if (code == ResultCode.Accepted) Publish();
        CommandResolved?.Invoke(result);
    }
    private ResultCode Target(ulong cargo, ulong? target, out ulong entity)
    {
        entity = target ?? cargo;
        if (!bodies.ContainsKey(entity) || CargoOf(entity) != cargo) return ResultCode.TargetMissing;
        if (retired.Contains(entity)) return ResultCode.InvalidState;
        if (entity == ChickenId && inCage) return ResultCode.InvalidState;
        if (cargo == TankId && tankState == FishTankState.Broken) return ResultCode.InvalidState;
        return ResultCode.Accepted;
    }
    private ResultCode Reach(ulong actor, CargoBody body, Vector3 point)
    {
        var from = Player(actor)!.Pose.PositionM;
        if (from.DistanceTo(point) > 2.2f) return ResultCode.OutOfReach;
        var query = PhysicsRayQueryParameters3D.Create(from, point);
        query.Exclude = new Godot.Collections.Array<Rid> { body.GetRid() };
        return GetWorld3D().DirectSpaceState.IntersectRay(query).Count > 0 ? ResultCode.Obstructed : ResultCode.Accepted;
    }
    public GripParticipant[] ReadParticipants(ulong cargo) => grips.Values.Where(g => g.CargoId == cargo).ToArray();
    public CargoSnapshot? ReadCargo(ulong id)
    {
        if (id != CageId && id != TankId && id != BallId) return null;
        CargoCondition? condition = id == CageId ? new ChickenCondition(ChickenId, inCage, Pose(bodies[ChickenId]), doorOpen, doorRevision, cageLeft) :
            id == TankId ? new FishTankCondition(tankState) : null;
        return new(id, id == CageId ? "chicken_cage" : id == TankId ? "fish_tank" : "bomb", OrderId, Stamp, Pose(bodies[id]),
            id == CageId ? 14 : bodies[id].Mass, ReadParticipants(id), GelConnections().Where(l => CargoOf(l.EntityAId) == id || CargoOf(l.EntityBId) == id).Select(l => l.ConnectionId).ToArray(), orderStatus.GetValueOrDefault(id) == CargoStatus.Lost || id == TankId && tankState == FishTankState.Broken ? 0 : 1,
            condition, id == CageId ? conditionRevision : (uint)tankState, id == TankId && tankState == FishTankState.Broken && !retired.Contains(id) ? CargoStatus.Destroyed : orderStatus.GetValueOrDefault(id));
    }
    public void RequestGrab(CommandKey k, ulong cargo, Vector3 localPoint, ulong? target = null) => Command(k, cargo, () =>
    {
        var code = Target(cargo, target, out var entity); if (code != ResultCode.Accepted) return code;
        var body = bodies[entity];
        if (!localPoint.IsFinite() || localPoint.Length() > .7f) return ResultCode.InvalidState;
        code = Reach(k.PlayerId, body, body.ToGlobal(localPoint)); if (code != ResultCode.Accepted) return code;
        if (grips.ContainsKey(k.PlayerId)) return ResultCode.HandsBusy;
        if (grips.Values.Count(g => g.TargetEntityId == entity) >= 2) return ResultCode.GripFull;
        grips.Add(k.PlayerId, new(k.PlayerId, cargo, entity, localPoint, body.ToGlobal(localPoint), body.GlobalBasis.GetRotationQuaternion(), "spring", k.InputTick));
        ages[k.PlayerId] = 0; overreach[k.PlayerId] = 0;
        Queue(GameplayEventKind.CargoGrabbed, entity, k.PlayerId, new CargoGripPayload(cargo, k.PlayerId, "Confirmed")); return ResultCode.Accepted;
    });
    private void Release(ulong actor, string reason)
    {
        if (!grips.Remove(actor, out var grip)) return;
        ages.Remove(actor); overreach.Remove(actor);
        Queue(GameplayEventKind.CargoReleased, grip.TargetEntityId, actor, new CargoGripPayload(grip.CargoId, actor, reason));
    }
    public void RequestRelease(CommandKey k, ulong cargo, ulong? target = null) => Command(k, cargo, () =>
    {
        if (!grips.TryGetValue(k.PlayerId, out var g) || g.CargoId != cargo || g.TargetEntityId != (target ?? cargo)) return ResultCode.InvalidState;
        Release(k.PlayerId, "Released"); return ResultCode.Accepted;
    });
    public void SubmitGripTarget(CommandKey k, ulong cargo, Vector3 position, Quaternion rotation, ulong? target = null)
    {
        if (k.RoundEpoch != RoundEpoch || Player(k.PlayerId) == null || !position.IsFinite() || !rotation.IsFinite() || rotation.LengthSquared() < .01f ||
            !grips.TryGetValue(k.PlayerId, out var g) || g.CargoId != cargo || g.TargetEntityId != (target ?? cargo) || k.InputTick <= g.LastInputTick) return;
        if (Player(k.PlayerId)!.Pose.PositionM.DistanceTo(position) > 2.2f) return;
        grips[k.PlayerId] = g with { TargetPositionM = position, TargetRotation = rotation.Normalized(), LastInputTick = k.InputTick }; ages[k.PlayerId] = 0;
    }
    public void RequestSetCageDoor(CommandKey k, ulong cargo, bool open, uint expected) => Command(k, cargo, () =>
    {
        if (cargo != CageId || retired.Contains(CageId)) return ResultCode.InvalidState;
        if (expected != doorRevision) return ResultCode.StateChanged;
        var cage = bodies[CageId]; var code = Reach(k.PlayerId, cage, cage.ToGlobal(new(0, 0, .3f)));
        if (code != ResultCode.Accepted) return code;
        if (open == doorOpen) return ResultCode.Accepted;
        for (int i = 1; i <= 12; i++)
        {
            var basis = new Basis(Vector3.Up, Mathf.Pi / 2 * (open ? i / 12f : 1 - i / 12f));
            var transform = new Transform3D(basis, new Vector3(-.37f, 0, .285f) + basis * new Vector3(.37f, 0, 0));
            var query = new PhysicsShapeQueryParameters3D { Shape = cageDoor.Shape, Transform = cage.GlobalTransform * transform,
                Exclude = new Godot.Collections.Array<Rid> { cage.GetRid(), bodies[ChickenId].GetRid() }, Margin = .002f };
            if (GetWorld3D().DirectSpaceState.IntersectShape(query).Count > 0) return ResultCode.Obstructed;
        }
        var end = new Basis(Vector3.Up, open ? Mathf.Pi / 2 : 0);
        cageDoor.Transform = cageDoorMesh.Transform = new(end, new Vector3(-.37f, 0, .285f) + end * new Vector3(.37f, 0, 0));
        doorOpen = open; doorRevision++; return ResultCode.Accepted;
    });
    public void RequestReturnChickenToCage(CommandKey k, ulong cargo, uint expected) => Command(k, cargo, () =>
    {
        if (cargo != CageId || retired.Contains(ChickenId) || inCage) return ResultCode.InvalidState;
        if (expected != conditionRevision) return ResultCode.StateChanged;
        if (ReturnRequiresOpenDoor && !doorOpen) return ResultCode.InvalidState;
        if (!grips.TryGetValue(k.PlayerId, out var g) || g.TargetEntityId != ChickenId) return ResultCode.NotAuthorized;
        var cage = bodies[CageId]; var chicken = bodies[ChickenId];
        if (cage.GlobalPosition.DistanceTo(chicken.GlobalPosition) > 1.2f) return ResultCode.OutOfReach;
        var code = Reach(k.PlayerId, cage, cage.ToGlobal(new(0, 0, .3f))); if (code != ResultCode.Accepted) return code;
        var space = new PhysicsShapeQueryParameters3D { Shape = new BoxShape3D { Size = Vector3.One * .24f },
            Transform = new Transform3D(cage.GlobalBasis, cage.GlobalPosition), Exclude = new Godot.Collections.Array<Rid> { cage.GetRid(), chicken.GetRid() } };
        if (GetWorld3D().DirectSpaceState.IntersectShape(space).Count > 0) return ResultCode.Obstructed;
        foreach (ulong actor in grips.Values.Where(p => p.TargetEntityId == ChickenId).Select(p => p.PlayerId).ToArray()) Release(actor, "ReturnedToCage");
        chicken.Freeze = true; chicken.CollisionLayer = chicken.CollisionMask = 0; chicken.LinearVelocity = chicken.AngularVelocity = Vector3.Zero;
        chicken.GlobalTransform = cage.GlobalTransform; cage.Mass = 14; inCage = true; escaping = false; conditionRevision++;
        Queue(GameplayEventKind.CargoConditionChanged, ChickenId, k.PlayerId, new CargoConditionChangedPayload(CageId, Chicken(), conditionRevision));
        return ResultCode.Accepted;
    });
    private ChickenCondition Chicken() => new(ChickenId, inCage, Pose(bodies[ChickenId]), doorOpen, doorRevision, cageLeft);
    public override void _PhysicsProcess(double delta)
    {
        tick++; elapsed += delta;
        foreach (var grip in grips.Values.ToArray())
        {
            ages[grip.PlayerId] += delta;
            var player = Player(grip.PlayerId);
            if (player == null || ages[grip.PlayerId] > .3) { Release(grip.PlayerId, player == null ? "Disconnected" : "InputExpired"); continue; }
            overreach[grip.PlayerId] = player.Pose.PositionM.DistanceTo(bodies[grip.TargetEntityId].ToGlobal(grip.LocalPointM)) > 2.8f ? overreach[grip.PlayerId] + delta : 0;
            if (overreach[grip.PlayerId] > .2) Release(grip.PlayerId, "OutOfReach");
        }
        LastCombinedForce = LastCombinedTorque = Vector3.Zero;
        foreach (var group in grips.Values.GroupBy(g => g.TargetEntityId))
        {
            var body = bodies[group.Key]; Vector3 total = Vector3.Zero, torque = Vector3.Zero;
            foreach (var grip in group)
            {
                var point = body.ToGlobal(grip.LocalPointM); var arm = point - body.GlobalPosition;
                var velocity = body.LinearVelocity + body.AngularVelocity.Cross(arm);
                var force = ((grip.TargetPositionM - point) * 300 - velocity * 45).LimitLength(650);
                total += force; torque += arm.Cross(force);
                var diff = (grip.TargetRotation * body.GlobalBasis.GetRotationQuaternion().Inverse()).Normalized();
                if (diff.W < 0) diff = new(-diff.X, -diff.Y, -diff.Z, -diff.W);
                torque += (new Vector3(diff.X, diff.Y, diff.Z) * 30 - body.AngularVelocity * 4).LimitLength(30);
            }
            body.ApplyCentralForce(total); body.ApplyTorque(torque); LastCombinedForce += total; LastCombinedTorque += torque;
        }
        var tank = bodies[TankId]; float impact = tank.TakeImpact();
        if (!retired.Contains(TankId) && tankState != FishTankState.Broken && impact >= 2 && elapsed - lastTankHit >= 1)
        {
            lastTankHit = elapsed; tankState++;
            if (tankState == FishTankState.Broken)
            {
                foreach (var actor in grips.Values.Where(g => g.CargoId == TankId).Select(g => g.PlayerId).ToArray()) Release(actor, "Broken");
                EntityInvalidated?.Invoke(TankId, "CargoBroken");
            }
            foreach (var mesh in tank.GetChildren().OfType<MeshInstance3D>()) mesh.MaterialOverride = new StandardMaterial3D { AlbedoColor = tankState == FishTankState.Broken ? Colors.DarkRed : Colors.OrangeRed };
            Queue(GameplayEventKind.CargoConditionChanged, TankId, null, new CargoConditionChangedPayload(TankId, new FishTankCondition(tankState), (uint)tankState));
        }
        var cage = bodies[CageId]; var chicken = bodies[ChickenId];
        if (!retired.Contains(ChickenId) && inCage && !escaping)
        {
            chicken.GlobalTransform = cage.GlobalTransform;
            if (doorOpen && EscapePolicy())
            { cage.Mass = 12; chicken.Freeze = false; chicken.CollisionLayer = chicken.CollisionMask = 1; chicken.LinearVelocity = cage.LinearVelocity + cage.GlobalBasis.Z * 2; escaping = true; }
        }
        if (inCage && escaping && cage.ToLocal(chicken.GlobalPosition).Z > .45f)
        { inCage = false; escaping = false; conditionRevision++; Queue(GameplayEventKind.CargoConditionChanged, ChickenId, null, new CargoConditionChangedPayload(CageId, Chicken(), conditionRevision)); }
        if (events.Count > 0) Publish();
    }
}
