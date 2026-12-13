using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.DeliveryFlow;
using DeliveryGame.Economy;
using Godot;

namespace DeliveryGame.EconomyTests;

public partial class EconomyTest : Node3D
{
    private readonly Dictionary<ulong, PlayerSnapshot> actors = new();
    private DeliveryAuthority world = null!;
    private CommandResolution? result;
    private ulong request;
    private CommandKey Key(ulong actor = 1) => new(world.ReadOrder().Stamp.RoundEpoch, actor, ++request, request);
    private void Actor(ulong id, Vector3 position, PlayerLifeState life = PlayerLifeState.Active)
        => actors[id] = new(id, world.ReadOrder().Stamp, new(position, Quaternion.Identity, Vector3.Zero, Vector3.Zero, 0),
            life, LocomotionMode.OnFoot, "standing", null, null, null, null, 80);
    private async Task Frames(int count) { for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); }
    private static void Check(bool pass, string message) { if (!pass) throw new InvalidOperationException(message); GD.Print("PASS " + message); }
    private void Code(ResultCode code) => Check(result?.Code == code, $"expected={code} result={result}");
    public override async void _Ready()
    {
        try
        {
            world = new DeliveryAuthority { Players = () => actors.Values };
            AddChild(world);
            world.Economy.CommandResolved += r => result = r;
            await Frames(90);
            Actor(1, new(-2, 1.3f, -3.1f)); Actor(2, new(1, 1, 0));
            var eco = world.Economy;
            var car = world.Vehicle;
            Check(car.ReadVehicle(100)!.FuelLiters == 35 && eco.ReadEconomy().WalletFen == 50000, "initial fuel=35 L wallet=50000 fen");
            await Frames(60);
            Check(car.FuelLiters == 35, "engine off consumes zero");
            car.RequestSetDoor(Key(), 100, "driver", true, 0);
            car.RequestEnterSeat(Key(), 100, "driver");
            decimal before = car.FuelLiters;
            for (int i = 0; i < 60; i++) { car.SubmitDriveInput(Key(), 100, default); await Frames(1); }
            Check(car.FuelLiters < before && before - car.FuelLiters < .01m, $"idle fuel used={before-car.FuelLiters}");
            before = car.FuelLiters;
            for (int i = 0; i < 180; i++) { car.SubmitDriveInput(Key(), 100, new(1, 0, false)); await Frames(1); }
            Check(before - car.FuelLiters > .02m && car.GlobalPosition.Z < -1, $"driving fuel used={before-car.FuelLiters}");
            for (int i = 0; i < 180; i++) { car.SubmitDriveInput(Key(), 100, new(0, 0, true)); await Frames(1); }
            car.GlobalPosition = Vector3.Up * .1f; car.LinearVelocity = Vector3.Zero; car.AngularVelocity = Vector3.Zero;
            await Frames(60);
            Check(!car.ReadVehicle(100)!.EngineRunning, "expired driver input stops engine");
            var quote = eco.ReadRefuelQuote("S", 100)!;
            var key = Key(2); eco.RequestRefuel(key, "S", 100, 5, quote.EconomyRevision);
            Check(eco.ReadEconomy().ActiveRefuels.Count == 1, "refuel pending");
            eco.RequestRefuel(key, "S", 100, 5, quote.EconomyRevision);
            eco.RequestRefuel(Key(1), "S", 100, 5, quote.EconomyRevision); Code(ResultCode.StateChanged);
            await Frames(130); Code(ResultCode.Accepted);
            var state = eco.ReadEconomy(); var receipt = state.Transactions.Single();
            Check(receipt.AddedLiters == 5 && receipt.CostFen == 2500 && receipt.WalletBeforeFen == 50000 &&
                receipt.WalletAfterFen == 47500 && receipt.FuelAfterLiters - receipt.FuelBeforeLiters == 5,
                $"atomic receipt {receipt}");
            eco.RequestRefuel(key, "S", 100, 5, quote.EconomyRevision); Code(ResultCode.Accepted);
            Check(eco.ReadEconomy().Transactions.Count == 1 && eco.ReadEconomy().WalletFen == 47500, "replay credited once");
            eco.RequestRefuel(Key(2), "S", 100, 5, quote.EconomyRevision); Code(ResultCode.StateChanged);
            quote = eco.ReadRefuelQuote("S", 100)!;
            key = Key(2); eco.RequestRefuel(key, "S", 100, 5, quote.EconomyRevision);
            Actor(2, new(1, 1, 0), PlayerLifeState.Disconnected); await Frames(2); Code(ResultCode.Cancelled);
            Check(eco.ReadEconomy().WalletFen == 47500 && eco.ReadEconomy().Transactions.Count == 1, "disconnect cancels without payment");
            Actor(2, new(1, 1, 0));
            car.FuelLiters = 59m;
            quote = eco.ReadRefuelQuote("S", 100)!;
            eco.RequestRefuel(Key(2), "S", 100, 5, quote.EconomyRevision); await Frames(30); Code(ResultCode.Accepted);
            Check(car.FuelLiters == 60 && eco.ReadEconomy().Transactions.Last().AddedLiters == 1, "partial filling stops at tank capacity");
            eco.RequestRefuel(Key(2), "S", 100, 1, eco.ReadEconomy().EconomyRevision); Code(ResultCode.FuelTankFull);
            car.FuelLiters = 10;
            var limited = new EconomyAuthority { Vehicle = car, Players = () => actors.Values, InitialWalletFen = 250,
                StationPosition = id => id == "S" ? Vector3.Zero : null };
            AddChild(limited); limited.CommandResolved += r => result = r;
            limited.RequestRefuel(Key(2), "S", 100, 5, 0); await Frames(20); Code(ResultCode.Accepted);
            Check(limited.ReadEconomy().WalletFen == 0 && limited.ReadEconomy().Transactions.Single().AddedLiters == .5m,
                "insufficient wallet permits affordable partial fill");
            limited.RequestRefuel(Key(2), "S", 100, 1, limited.ReadEconomy().EconomyRevision); Code(ResultCode.InsufficientFunds);
            RemoveChild(limited); limited.QueueFree();
            var settlement = new Settlement("receipt", "order", 1, Array.Empty<CargoSettlementLine>(), 1000, 0, 0, 1000);
            long wallet = eco.WalletFen;
            eco.CreditSettlement(settlement); eco.CreditSettlement(settlement);
            Check(eco.WalletFen == wallet + 1000, "settlement credits once");
            var old = Key(); world.RequestReset(Key());
            Check(world.Vehicle.FuelLiters == 35 && world.Economy.ReadEconomy().WalletFen == 50000, "retry restores starting fuel and wallet");
            world.Economy.CommandResolved += r => result = r;
            world.Economy.RequestRefuel(old, "S", 100, 1, 0); Code(ResultCode.InvalidRound);
            GD.Print("E05_OK fuel-wallet-refuel"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
