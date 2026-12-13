using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using DeliveryGame.Economy;
using DeliveryGame.Incidents;
using DeliveryGame.Session;
using Godot;

namespace DeliveryGame.DeliveryFlow;

// Local graybox level. The host supplies confirmed actor snapshots and gun assignments.
public partial class DeliveryAuthority : Node3D, IOrderService, IRouteService
{
    public Func<IEnumerable<PlayerSnapshot>> Players { get; set; } = () => Array.Empty<PlayerSnapshot>();
    public IReadOnlyDictionary<ulong, long> Fees { private get; init; } = new Dictionary<ulong, long>
    { [CargoAuthority.CageId] = 4000, [CargoAuthority.TankId] = 3500, [CargoAuthority.BallId] = 2500 };
    public int DeadlineSeconds { get; init; } = 720;
    public long PackagingFeeFen { get; init; } = 500;
    public int LateStepSeconds { get; init; } = 30;
    public long LateStepFen { get; init; } = 2000;
    public decimal PenaltyCap { get; init; } = .8m;
    public bool ScheduleIncidents { get; init; } = true;
    public int IncidentLimit { get; init; } = 2;
    public VehicleAuthority Vehicle { get; private set; } = null!;
    public CargoAuthority Cargo { get; private set; } = null!;
    public GelAuthority Gel { get; private set; } = null!;
    public EconomyAuthority Economy { get; private set; } = null!;
    public IncidentAuthority Incidents { get; private set; } = null!;
    public SessionCommandKeys CommandKeys { get; } = new();
    private long levelWallet = 50000;
    private decimal levelFuel = 35m;
    public Action<GelAuthority>? ConfigureGuns { get; init; }
    public Action<IReadOnlyList<PlayerSnapshot>>? RestorePlayers { get; init; }
    public event Action<CommandResolution>? CommandResolved;
    public event Action<StateStamp>? SnapshotChanged;
    public event Action<GameplayEvent>? GameplayEventRaised;
    private readonly DeliveryYard yard = new();
    private readonly List<string> path = new();
    private readonly Dictionary<ulong, CargoSettlementLine> lines = new();
    private readonly HashSet<ulong> stolen = new();
    private readonly Dictionary<ulong, int> stable = new();
    private readonly Dictionary<(uint, ulong, ulong), CommandResolution> receipts = new();
    private readonly List<(GameplayEventKind Kind, ulong? Target, GameplayEventPayload Data)> events = new();
    private string node = "S";
    private string? order, selected;
    private RouteEdge? driving;
    private string? scheduledEdge;
    private int incidentCount;
    private uint epoch = 1, version, routeVersion, choiceVersion;
    private ulong tick, eventId;
    private ulong? started, stopped;
    private OrderPhase phase = OrderPhase.Loading;
    private Settlement? settlement;
    private ChickenDeliveryChoice? choice;
    private bool dismissed, overdue, changing;
    private long packaging;
    private long level = 1;
    private sealed record PreparationCheckpoint(VehicleAuthority.Checkpoint Vehicle, CargoAuthority.Checkpoint Cargo,
        GelAuthority.Checkpoint Gel, long Wallet, PlayerSnapshot[] Players);
    private PreparationCheckpoint? preparation;
    private readonly string session = Guid.NewGuid().ToString("N");
    private StateStamp Stamp => new(epoch, tick, version);
    private float Elapsed => started.HasValue ? (float)((double)((stopped ?? tick) - started.Value) / Engine.PhysicsTicksPerSecond) : 0;
    private bool Active => phase is OrderPhase.InTransit or OrderPhase.Unloading;
    private bool Near(Vector3 p, Vector3 center, float radius) => p.DistanceSquaredTo(ToGlobal(center)) <= radius * radius;
    private bool Parked => Vehicle.LinearVelocity.Length() < .5f && Near(Vehicle.GlobalPosition, yard.At(node), 5);
    private bool Driver(ulong id) => Vehicle.ReadVehicle(VehicleAuthority.Id)!.Seats.Any(s => s.SeatId == "driver" && s.OccupantPlayerId == id);
    private PlayerSnapshot? Actor(ulong id) => Players().FirstOrDefault(p => p.PlayerId == id && p.LifeState == PlayerLifeState.Active);

    public override void _Ready()
    {
        if (DeadlineSeconds < 0 || PackagingFeeFen < 0 || Fees.Count == 0 || Fees.Values.Any(f => f < 0)
            || LateStepSeconds <= 0 || LateStepFen < 0 || PenaltyCap is < 0 or > 1)
            throw new ArgumentException("Invalid E04 order configuration");
        yard.Build(this);
        Spawn();
        if (Fees.Keys.Any(id => Cargo.ReadCargo(id) == null)) throw new ArgumentException("Unknown manifest cargo");
    }
    private void Spawn()
    {
        Vehicle = new() { Players = Players, RoundEpoch = epoch, FuelLiters = levelFuel };
        Cargo = new() { Position = new(0, 0, 6.8f), Players = Players, RoundEpoch = epoch };
        Gel = new() { Players = Players, InitialEpoch = epoch, WorldRadiusM = 160 };
        AddChild(Vehicle); AddChild(Cargo); AddChild(Gel);
        Economy = new()
        {
            Vehicle = Vehicle, Players = Players, InitialWalletFen = levelWallet,
            OrderId = () => order,
            StationPosition = id => id is "S" or "E" ? ToGlobal(yard.At(id)) : null,
            Allowed = () => driving == null && node is "S" or "E"
        };
        AddChild(Economy);
        Incidents = new IncidentAuthority { Vehicle = Vehicle, Cargo = Cargo, Gel = Gel, SetStolen = SetStolen };
        AddChild(Incidents);
        Vehicle.RecoveryGroup = GetRecoveryGroup;
        Vehicle.BeforeRecovery = () => Incidents.Cancel("VehicleRecovery");
        Vehicle.CargoBodies = () => Cargo.TransportBodies;
        Gel.BindCargo(Cargo);
        Gel.RegisterTarget(VehicleAuthority.Id, Vehicle, point =>
        {
            var p = Vehicle.ToLocal(point);
            return Math.Abs(p.X) < 1.3f && p.Z is > -1.5f and < 4.2f && Math.Abs(p.Y - .7f) < .05f;
        });
        ConfigureGuns?.Invoke(Gel);
    }
    private IReadOnlyList<RigidBody3D>? GetRecoveryGroup()
    {
        var entities = Cargo.TransportBodies.Where(b =>
        {
            var local = Vehicle.ToLocal(b.GlobalPosition);
            return Math.Abs(local.X) < 1.4f && local.Y > .7f && local.Y < 3.38f && local.Z > -1.55f && local.Z < 4.25f;
        }).ToDictionary(body => Cargo.Bodies.First(p => p.Value == body).Key, body => body);
        if (entities.Keys.Any(id => Cargo.ReadCargo(id == CargoAuthority.ChickenId ? CargoAuthority.CageId : id)!
            .Participants.Any(p => p.TargetEntityId == id))) return null;
        var links = Gel.ReadGelState().Connections.Where(l => l.IsActive).ToArray();
        var memberIds = entities.Keys.Append(VehicleAuthority.Id).ToHashSet();
        bool changed;
        do
        {
            changed = false;
            foreach (var link in links)
            {
                if (!memberIds.Contains(link.EntityAId) && !memberIds.Contains(link.EntityBId)) continue;
                var other = memberIds.Contains(link.EntityAId) ? link.EntityBId : link.EntityAId;
                if (memberIds.Contains(other)) continue;
                if (!Gel.Blocks.TryGetValue(other, out var block)) return null;
                memberIds.Add(other); entities.Add(other, block); changed = true;
            }
        } while (changed);
        return entities.Values.ToArray();
    }
    public OrderSnapshot ReadOrder() => new(order, Stamp, phase, Fees.Keys.ToArray(), DeadlineSeconds, started, Elapsed,
        Math.Max(0, Elapsed - DeadlineSeconds), Ids(CargoStatus.Delivered), Ids(CargoStatus.Lost), Fees.Count, choice, settlement);
    private ulong[] Ids(CargoStatus status) => lines.Values.Where(l => l.Status == status).Select(l => l.CargoId).ToArray();
    public RouteGraphSnapshot ReadRouteGraph() => new(DeliveryYard.GraphId, 1, yard.Nodes, yard.Edges, node, selected, path.ToArray(), routeVersion, Stamp);

    private void Publish()
    {
        version++;
        var stamp = Stamp;
        var notifications = events.ToArray(); events.Clear();
        SnapshotChanged?.Invoke(stamp);
        foreach (var e in notifications)
            GameplayEventRaised?.Invoke(new(++eventId, stamp, e.Kind, e.Target, null, null, e.Data));
    }
    private void Command(CommandKey key, Func<ResultCode> apply, ulong? target = null)
    {
        var id = (key.RoundEpoch, key.PlayerId, key.RequestId);
        if (key.RoundEpoch == epoch && receipts.TryGetValue(id, out var prior)) { CommandResolved?.Invoke(prior); return; }
        if (changing)
        {
            Callable.From(() => Command(key, apply, target)).CallDeferred();
            return;
        }
        changing = true;
        CommandResolution result;
        try
        {
            var code = key.RoundEpoch != epoch ? ResultCode.InvalidRound : Actor(key.PlayerId) == null ? ResultCode.InvalidActor : apply();
            if (code == ResultCode.Accepted) Publish();
            result = new(key, code, target, Stamp, code == ResultCode.Accepted ? null : code.ToString());
            if (key.RoundEpoch == epoch) receipts[id] = result;
        }
        finally { changing = false; }
        CommandResolved?.Invoke(result);
    }
    public void RequestStartOrder(CommandKey key) => Command(key, () =>
    {
        if (phase != OrderPhase.Loading) return ResultCode.InvalidState;
        if (!Driver(key.PlayerId)) return ResultCode.NotAuthorized;
        if (!Parked) return ResultCode.OutOfReach;
        var seat = Vehicle.ReadVehicle(VehicleAuthority.Id)!.Seats.Single(s => s.SeatId == "driver");
        if (!Near(seat.SeatTransform.Origin, new(-3, 1, -3), 3)) return ResultCode.OutOfReach;
        preparation = new(Vehicle.CaptureCheckpoint(), Cargo.CaptureCheckpoint(), Gel.CaptureCheckpoint(),
            Economy.WalletFen, Players().ToArray());
        order = $"{session}-{level}-{epoch}"; Cargo.OrderId = order;
        phase = OrderPhase.InTransit; started = tick;
        events.Add((GameplayEventKind.OrderStarted, null, new OrderStartedPayload(order, tick)));
        return ResultCode.Accepted;
    });
    public void RequestSelectRoute(CommandKey k, string edgeId, uint expectedRouteRevision) => Route(k, edgeId, expectedRouteRevision, false);
    public void RequestCommitRoute(CommandKey k, string edgeId, uint expectedRouteRevision) => Route(k, edgeId, expectedRouteRevision, true);
    private void Route(CommandKey k, string edgeId, uint expected, bool commit) => Command(k, () =>
    {
        if (!Driver(k.PlayerId)) return ResultCode.NotAuthorized;
        if (expected != routeVersion) return ResultCode.StateChanged;
        var edge = yard.Edges.FirstOrDefault(e => e.FromNodeId == node && e.EdgeId == edgeId);
        if (phase != OrderPhase.InTransit || driving != null || edge == null) return ResultCode.RouteUnavailable;
        if (!Near(Vehicle.GlobalPosition, yard.At(node), 5)) return ResultCode.OutOfReach;
        if (!Parked) return ResultCode.VehicleMoving;
        if (commit && selected != edgeId) return ResultCode.StateChanged;
        selected = edgeId; routeVersion++;
        if (commit)
        {
            path.Add(edgeId); driving = edge; scheduledEdge = null;
            events.Add((GameplayEventKind.RouteCommitted, null, new RouteCommittedPayload(DeliveryYard.GraphId, node, edgeId, routeVersion)));
        }
        return ResultCode.Accepted;
    });
    public override void _PhysicsProcess(double delta)
    {
        tick++;
        if (!Active) return;
        changing = true;
        try
        {
            bool dirty = false;
            if (!overdue && Elapsed > DeadlineSeconds)
            {
                overdue = true; dirty = true;
                events.Add((GameplayEventKind.OrderBecameOvertime, null, new OrderBecameOvertimePayload(order!, Elapsed - DeadlineSeconds)));
            }
            if (ScheduleIncidents && driving != null && incidentCount < IncidentLimit &&
                scheduledEdge != driving.EdgeId && driving.RiskTags.Count > 0)
            {
                var from = ToGlobal(yard.At(driving.FromNodeId));
                var to = ToGlobal(yard.At(driving.ToNodeId));
                var direction = to - from;
                float progress = (Vehicle.GlobalPosition - from).Dot(direction) / direction.LengthSquared();
                if (progress >= .35f && progress < .8f &&
                    Incidents.Start(driving.RiskTags[0], Vehicle.GlobalPosition + direction.Normalized() * 12))
                {
                    scheduledEdge = driving.EdgeId;
                    incidentCount++;
                }
            }
            if (driving != null && Near(Vehicle.GlobalPosition, yard.At(driving.ToNodeId), 4))
            {
                node = driving.ToNodeId; driving = null; selected = null; routeVersion++; dirty = true;
                if (node == "T") phase = OrderPhase.Unloading;
                if (node is "E" or "T") Incidents.Cancel("ServiceArea");
                foreach (var id in stolen.ToArray()) FinishCargo(id, false);
            }
            if (phase == OrderPhase.Unloading) dirty |= CheckReceiver();
            if (dirty) Publish();
        }
        finally { changing = false; }
    }

    // Incident authority calls this only after confirming theft or retrieval of this instance.
    public bool SetStolen(ulong id, bool taken)
    {
        if (!Active || changing || !Fees.ContainsKey(id) || lines.ContainsKey(id)) return false;
        if (Cargo.ReadCargo(id)!.Status == CargoStatus.Destroyed) return false;
        if (!(taken ? stolen.Add(id) : stolen.Remove(id))) return false;
        stable.Remove(id);
        if (id == CargoAuthority.CageId)
        {
            choice = null; dismissed = false; stable.Remove(CargoAuthority.ChickenId);
        }
        Cargo.SetOrderStatus(id, taken ? CargoStatus.StolenRecoverable : CargoStatus.Pending);
        Publish(); return true;
    }
    public void RequestConfirmCargoLost(CommandKey k, ulong id) => Command(k, () =>
    {
        if (!Active) return ResultCode.OrderClosed;
        if (!Fees.ContainsKey(id)) return ResultCode.TargetMissing;
        if (lines.ContainsKey(id) || !(stolen.Contains(id) || Cargo.ReadCargo(id)!.Status == CargoStatus.Destroyed)) return ResultCode.InvalidState;
        FinishCargo(id, false); return ResultCode.Accepted;
    }, id);
    public void RequestEndOrder(CommandKey k, string orderId) => Command(k, () =>
    {
        if (!Active) return ResultCode.OrderClosed;
        if (orderId != order) return ResultCode.TargetMissing;
        if (!Driver(k.PlayerId)) return ResultCode.NotAuthorized;
        if (driving != null || node is not ("E" or "T") || !Parked) return ResultCode.InvalidState;
        foreach (ulong id in Fees.Keys.Where(id => !lines.ContainsKey(id)).ToArray()) FinishCargo(id, false);
        return ResultCode.Accepted;
    });

    private bool GroundedInReceiver(ulong entity)
    {
        var body = Cargo.Bodies[entity];
        Vector3 local = ToLocal(body.GlobalPosition) - yard.Receiver;
        if (Math.Abs(local.X) > 3 || Math.Abs(local.Z) > 4 || local.Y < 0 || local.Y > 2 ||
            body.LinearVelocity.Length() >= .1f || body.AngularVelocity.Length() >= .2f) return false;
        ulong cargo = entity == CargoAuthority.ChickenId ? CargoAuthority.CageId : entity;
        if (Cargo.ReadParticipants(cargo).Any(g => g.TargetEntityId == entity) || ExternalLink(entity)) return false;
        var ray = PhysicsRayQueryParameters3D.Create(body.GlobalPosition, body.GlobalPosition + Vector3.Down * .85f);
        ray.Exclude = new Godot.Collections.Array<Rid> { body.GetRid() };
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        return hit.Count > 0 && hit["collider"].AsGodotObject() == yard.Pad;
    }
    private bool ExternalLink(ulong entity)
    {
        var gel = Gel.ReadGelState();
        var blocks = gel.Blocks.Select(b => b.GelId).ToHashSet();
        var visited = new HashSet<ulong> { entity };
        var queue = new Queue<ulong>(); queue.Enqueue(entity);
        while (queue.TryDequeue(out ulong current))
            foreach (var link in gel.Connections.Where(l => l.IsActive && (l.EntityAId == current || l.EntityBId == current)))
            {
                ulong next = link.EntityAId == current ? link.EntityBId : link.EntityAId;
                if (!visited.Add(next)) continue;
                if (!blocks.Contains(next)) return true;
                queue.Enqueue(next);
            }
        return false;
    }
    private bool ReadyNow(ulong id) => stable.GetValueOrDefault(id) >= Math.Ceiling(.5 * Engine.PhysicsTicksPerSecond) && GroundedInReceiver(id);
    private bool CheckReceiver()
    {
        bool dirty = false;
        foreach (ulong id in Fees.Keys.Where(i => !lines.ContainsKey(i) && !stolen.Contains(i)).ToArray())
        {
            if (Cargo.ReadCargo(id)!.Status == CargoStatus.Destroyed) continue;
            void Sample(ulong entity) => stable[entity] = GroundedInReceiver(entity) ? Math.Min(Engine.PhysicsTicksPerSecond, stable.GetValueOrDefault(entity) + 1) : 0;
            Sample(id);
            if (id != CargoAuthority.CageId)
            {
                if (ReadyNow(id)) { FinishCargo(id, true); dirty = true; }
                continue;
            }
            var chicken = (ChickenCondition)Cargo.ReadCargo(id)!.Condition!;
            if (!chicken.InCage) Sample(chicken.ChickenEntityId);
            bool cageReady = ReadyNow(id);
            bool chickenReady = chicken.InCage ? cageReady : ReadyNow(chicken.ChickenEntityId);
            if (chickenReady && cageReady) { FinishCargo(id, true); dirty = true; }
            else if (!chickenReady)
            {
                dirty |= choice != null; choice = null; dismissed = false;
            }
            else if (choice == null && !dismissed)
            {
                choice = new(id, PackagingFeeFen, ++choiceVersion); dirty = true;
            }
        }
        return dirty;
    }
    public void RequestResolveChickenDeliveryChoice(CommandKey k, string orderId, ulong id, bool deliverWithoutCage, uint expectedChoiceRevision) => Command(k, () =>
    {
        if (!Active) return ResultCode.OrderClosed;
        if (orderId != order || id != CargoAuthority.CageId || !Fees.ContainsKey(id)) return ResultCode.TargetMissing;
        if (choice?.Revision != expectedChoiceRevision || !ReadyNow(CargoAuthority.ChickenId) || ReadyNow(id)) return ResultCode.StateChanged;
        var seat = Vehicle.ReadVehicle(VehicleAuthority.Id)!.Seats.FirstOrDefault(s => s.OccupantPlayerId == k.PlayerId);
        if (!Near(seat?.SeatTransform.Origin ?? Actor(k.PlayerId)!.Pose.PositionM, yard.Receiver, 5)) return ResultCode.OutOfReach;
        choice = null; dismissed = true;
        if (deliverWithoutCage) FinishCargo(id, true, true);
        return ResultCode.Accepted;
    }, id);
    private void FinishCargo(ulong id, bool delivered, bool leaveCage = false)
    {
        float quality = delivered ? Cargo.ReadCargo(id)!.Quality01 : 0;
        var status = delivered ? CargoStatus.Delivered : CargoStatus.Lost;
        lines.Add(id, new(id, Fees[id], quality, status, Round(Fees[id] * (decimal)quality)));
        if (leaveCage) packaging = PackagingFeeFen;
        if (id == CargoAuthority.CageId) choice = null;
        stolen.Remove(id);
        Cargo.SetOrderStatus(id, status, leaveCage);
        events.Add((delivered ? GameplayEventKind.CargoDelivered : GameplayEventKind.CargoLost, id, new CargoOutcomePayload(order!, id, quality, null)));
        if (lines.Count != Fees.Count) return;
        stopped = tick; phase = OrderPhase.Settled;
        settlement = Calculate(order!, Elapsed, DeadlineSeconds, lines.Values.ToArray(), packaging, LateStepSeconds, LateStepFen, PenaltyCap);
        Economy.CreditSettlement(settlement);
        events.Add((GameplayEventKind.OrderSettled, null, new OrderSettledPayload(order!, settlement)));
    }
    private static long Round(decimal value) => decimal.ToInt64(decimal.Round(value, 0, MidpointRounding.AwayFromZero));
    internal static Settlement Calculate(string order, float elapsed, int deadline, CargoSettlementLine[] items, long fee,
        int stepSeconds = 30, long stepFen = 2000, decimal cap = .8m)
    {
        decimal gross = items.Sum(l => l.BaseFeeFen * (decimal)l.FinalQuality01);
        decimal late = Math.Max(0, (decimal)elapsed - deadline);
        decimal penalty = Math.Min(cap * gross, stepFen * decimal.Ceiling(late / stepSeconds));
        return new(order + "-pay", order, elapsed, Array.AsReadOnly(items), Round(gross), Round(penalty), fee, Round(Math.Max(0, gross - penalty - fee)));
    }
    public void RequestReset(CommandKey k) => Command(k, () => { Restart(); return ResultCode.Accepted; });
    public bool EnterNextLevel()
    {
        if (changing || phase != OrderPhase.Settled) return false;
        levelWallet = Economy.WalletFen; levelFuel = Vehicle.FuelLiters;
        level++; preparation = null; Restart(); Publish(); return true;
    }
    private void Restart()
    {
        var checkpoint = preparation;
        if (checkpoint != null) { levelWallet = checkpoint.Wallet; levelFuel = checkpoint.Vehicle.Fuel; }
        // Rebuild this local level's fixed pre-loading configuration, including the original cargo and guns.
        Economy.Interrupt();
        Incidents.Cancel("RoundReset");
        foreach (Node child in new Node[] { Incidents, Economy, Gel, Cargo, Vehicle }) { RemoveChild(child); child.QueueFree(); }
        epoch++; tick = 0; version = routeVersion = choiceVersion = 0;
        CommandKeys.AdvanceRound(epoch);
        started = stopped = null; order = selected = null; driving = null; node = "S";
        dismissed = overdue = false; packaging = 0; choice = null; settlement = null; phase = OrderPhase.Loading;
        incidentCount = 0; scheduledEdge = null;
        path.Clear(); lines.Clear(); receipts.Clear(); stolen.Clear(); stable.Clear(); events.Clear();
        Spawn();
        if (checkpoint != null)
        {
            Vehicle.RestoreCheckpoint(checkpoint.Vehicle);
            Cargo.RestoreCheckpoint(checkpoint.Cargo);
            Gel.RestoreCheckpoint(checkpoint.Gel, false);
            RestorePlayers?.Invoke(checkpoint.Players);
        }
    }
}
