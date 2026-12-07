using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.Economy;

public partial class EconomyAuthority : Node, IEconomyService
{
    public VehicleAuthority Vehicle { get; init; } = null!;
    public Func<IEnumerable<PlayerSnapshot>> Players { get; init; } = () => Array.Empty<PlayerSnapshot>();
    public Func<string, Vector3?> StationPosition { get; init; } = _ => null;
    public Func<string?> OrderId { get; init; } = () => null;
    public Func<bool> Allowed { get; init; } = () => true;
    public long PriceFenPerLiter { get; init; } = 500;
    public long WalletFen { get; private set; } = 50000;
    public long InitialWalletFen { init => WalletFen = value; }
    public event Action<CommandResolution>? CommandResolved;
    public event Action<StateStamp>? SnapshotChanged;
    public event Action<GameplayEvent>? GameplayEventRaised;
    private readonly List<TransactionReceipt> transactions = new();
    private readonly Dictionary<(uint, ulong, ulong), CommandResolution> receipts = new();
    private readonly HashSet<string> paidOrders = new();
    private Pending? pending;
    private ulong tick, transactionId, eventId;
    private uint revision;
    private bool publishing;
    public override void _Ready()
    {
        if (Vehicle == null || WalletFen < 0 || PriceFenPerLiter <= 0)
            throw new ArgumentException("Invalid economy configuration");
    }
    private sealed class Pending
    {
        public CommandKey Key;
        public string Station = "";
        public decimal Liters;
        public double Elapsed, Duration;
        public ulong Id;
    }
    private StateStamp Stamp => new(Vehicle.RoundEpoch, tick, revision);
    private PlayerSnapshot? Actor(ulong id) => Players().FirstOrDefault(p => p.PlayerId == id && p.LifeState == PlayerLifeState.Active);
    private Vector3? ActorPosition(ulong id)
    {
        var actor = Actor(id);
        if (actor == null) return null;
        return Vehicle.ReadVehicle(VehicleAuthority.Id)!.Seats.FirstOrDefault(s => s.OccupantPlayerId == id)?.SeatTransform.Origin ?? actor.Pose.PositionM;
    }
    private ResultCode Validate(CommandKey key, string station, ulong vehicle)
    {
        if (key.RoundEpoch != Vehicle.RoundEpoch) return ResultCode.InvalidRound;
        var actor = ActorPosition(key.PlayerId);
        if (!actor.HasValue) return ResultCode.InvalidActor;
        if (vehicle != VehicleAuthority.Id || !StationPosition(station).HasValue) return ResultCode.TargetMissing;
        var position = StationPosition(station)!.Value;
        if (actor.Value.DistanceTo(position) > 8 || Vehicle.GlobalPosition.DistanceTo(position) > 8) return ResultCode.OutOfReach;
        if (!Allowed()) return ResultCode.InvalidState;
        if (Vehicle.LinearVelocity.Length() >= .5f) return ResultCode.VehicleMoving;
        return ResultCode.Accepted;
    }
    public EconomySnapshot ReadEconomy() => new(WalletFen, revision, Stamp,
        pending == null ? Array.Empty<RefuelProgress>() : new[] { new RefuelProgress(pending.Id, pending.Key, pending.Station,
            VehicleAuthority.Id, (float)Math.Min(1, pending.Elapsed / pending.Duration), Stamp) }, transactions.ToArray());
    public RefuelQuote? ReadRefuelQuote(string stationId, ulong vehicleId)
    {
        if (vehicleId != VehicleAuthority.Id || !StationPosition(stationId).HasValue || PriceFenPerLiter <= 0) return null;
        return new(stationId, vehicleId, PriceFenPerLiter, Math.Max(0, Vehicle.FuelCapacityLiters - Vehicle.FuelLiters),
            (decimal)WalletFen / PriceFenPerLiter, revision);
    }
    private void Publish() { revision++; SnapshotChanged?.Invoke(Stamp); }
    private void Event(GameplayEventKind kind, ulong id, ulong actor, GameplayEventPayload payload)
        => GameplayEventRaised?.Invoke(new(++eventId, Stamp, kind, id, actor, Vehicle.GlobalPosition, payload));
    private void Finish(CommandKey key, ResultCode code, ulong? target = null)
    {
        var result = new CommandResolution(key, code, target, Stamp, code.ToString());
        receipts[(key.RoundEpoch, key.PlayerId, key.RequestId)] = result;
        CommandResolved?.Invoke(result);
    }
    public void RequestRefuel(CommandKey key, string stationId, ulong vehicleId, decimal requestedLiters, uint expectedEconomyRevision)
    {
        var identity = (key.RoundEpoch, key.PlayerId, key.RequestId);
        if (key.RoundEpoch == Vehicle.RoundEpoch && receipts.TryGetValue(identity, out var cached)) { CommandResolved?.Invoke(cached); return; }
        if (pending != null && pending.Key == key) return;
        if (publishing) { Callable.From(() => RequestRefuel(key, stationId, vehicleId, requestedLiters, expectedEconomyRevision)).CallDeferred(); return; }
        var code = Validate(key, stationId, vehicleId);
        if (code == ResultCode.Accepted && expectedEconomyRevision != revision) code = ResultCode.StateChanged;
        if (code == ResultCode.Accepted && pending != null) code = ResultCode.InvalidState;
        if (code == ResultCode.Accepted && requestedLiters <= 0) code = ResultCode.NoFuelToAdd;
        var quote = ReadRefuelQuote(stationId, vehicleId);
        if (code == ResultCode.Accepted && quote!.TankFreeLiters <= 0) code = ResultCode.FuelTankFull;
        if (code == ResultCode.Accepted && quote!.AffordableLiters < .01m) code = ResultCode.InsufficientFunds;
        if (code != ResultCode.Accepted) { Finish(key, code, vehicleId); return; }
        decimal amount = decimal.Floor(Math.Min(requestedLiters, Math.Min(quote!.TankFreeLiters, quote.AffordableLiters)) * 100) / 100;
        if (amount <= 0) { Finish(key, ResultCode.NoFuelToAdd, vehicleId); return; }
        pending = new Pending { Key = key, Station = stationId, Liters = amount, Duration = (double)(amount * .4m), Id = ++transactionId };
        publishing = true;
        try
        {
            Publish();
            Event(GameplayEventKind.FuelRefuelStarted, pending.Id, key.PlayerId, new RefuelLifecyclePayload(pending.Id, vehicleId, stationId, null));
        }
        finally { publishing = false; }
    }
    public override void _PhysicsProcess(double delta)
    {
        tick++;
        if (pending == null) return;
        var p = pending;
        var code = Validate(p.Key, p.Station, VehicleAuthority.Id);
        if (code != ResultCode.Accepted) { Cancel(p, code.ToString()); return; }
        p.Elapsed += delta;
        if (p.Elapsed < p.Duration) return;
        decimal amount = Math.Min(p.Liters, decimal.Floor((Vehicle.FuelCapacityLiters - Vehicle.FuelLiters) * 100) / 100);
        long cost = decimal.ToInt64(decimal.Round(amount * PriceFenPerLiter, 0, MidpointRounding.AwayFromZero));
        if (amount <= 0 || cost > WalletFen) { Cancel(p, "StateChanged"); return; }
        long before = WalletFen; decimal fuelBefore = Vehicle.FuelLiters;
        WalletFen -= cost; Vehicle.FuelLiters += amount; pending = null; revision++;
        var receipt = new TransactionReceipt(p.Id, p.Key, OrderId(), p.Station, VehicleAuthority.Id, amount, cost,
            before, WalletFen, fuelBefore, Vehicle.FuelLiters, Stamp);
        transactions.Add(receipt);
        var result = new CommandResolution(p.Key, ResultCode.Accepted, VehicleAuthority.Id, Stamp, null);
        receipts[(p.Key.RoundEpoch, p.Key.PlayerId, p.Key.RequestId)] = result;
        publishing = true;
        try
        {
            SnapshotChanged?.Invoke(Stamp);
            Event(GameplayEventKind.TransactionCommitted, p.Id, p.Key.PlayerId, new TransactionCommittedPayload(receipt));
            CommandResolved?.Invoke(result);
        }
        finally { publishing = false; }
    }
    private void Cancel(Pending p, string reason)
    {
        pending = null; revision++;
        var result = new CommandResolution(p.Key, ResultCode.Cancelled, VehicleAuthority.Id, Stamp, reason);
        receipts[(p.Key.RoundEpoch, p.Key.PlayerId, p.Key.RequestId)] = result;
        publishing = true;
        try
        {
            SnapshotChanged?.Invoke(Stamp);
            Event(GameplayEventKind.FuelRefuelCanceled, p.Id, p.Key.PlayerId, new RefuelLifecyclePayload(p.Id, VehicleAuthority.Id, p.Station, reason));
            CommandResolved?.Invoke(result);
        }
        finally { publishing = false; }
    }
    public void CreditSettlement(Settlement settlement)
    {
        if (!paidOrders.Add(settlement.OrderId)) return;
        WalletFen = checked(WalletFen + settlement.NetPayFen);
        Publish();
    }
    public void Interrupt() { if (pending != null) Cancel(pending, "Interrupted"); }
}
