using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.GelTests;

public partial class GelTest : Node3D
{
    private GelAuthority service = null!;
    private readonly Dictionary<ulong, PlayerSnapshot> players = new();
    private readonly List<GameplayEvent> events = new();
    private GelCommandResult? last;
    private CommandResolution? cancel;
    private ulong request;
    private CommandKey Key(ulong player = 1) => new(service.Stamp.RoundEpoch, player, ++request, request);
    private GelGunSnapshot Gun(ulong id) => service.ReadGelState().Guns.Single(g => g.GunId == id);
    private async Task Frames(int count) { for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); }
    private void Check(bool pass, string text) { if (!pass) throw new InvalidOperationException(text); GD.Print($"PASS {text}"); }
    private void Actor(ulong id, Vector3 position) => players[id] = new(id, service.Stamp, new(position, Quaternion.Identity, Vector3.Zero, Vector3.Zero, 0),
        PlayerLifeState.Active, LocomotionMode.OnFoot, "standing", null, null, null, null, 80);
    private void Budget(string label)
    {
        var state = service.ReadGelState(); int units = state.Guns.Sum(g => g.StoredUnits) + state.Blocks.Count;
        Check(units == 6 && state.Guns.All(g => g.StoredUnits >= 0 && g.StoredUnits + g.ReservedRecoverUnits <= g.CapacityUnits), $"inventory conservation {label} units={units}");
    }
    private ulong Fire(ulong player = 1, ulong gun = 11, Vector3? origin = null, Vector3? direction = null)
    {
        var from = origin ?? new Vector3(0, 1, 2); Actor(player, from);
        var request = new GelFireRequest(Key(player), gun, from, direction ?? Vector3.Forward, 99999, Vector3.One * 100, Gun(gun).GunRevision);
        bool repeated = false;
        void Replay(GelStateSnapshot _) { if (!repeated) { repeated = true; service.RequestFireGel(request); } }
        service.GelStateChanged += Replay;
        service.RequestFireGel(request);
        service.GelStateChanged -= Replay;
        Check(last?.Resolution.Code == ResultCode.Accepted && last.UnitsDelta == -1, "fire confirms real ray hit despite forged hints");
        return last!.GelId!.Value;
    }
    private GelRecoverRequest Recover(ulong gel, ulong player = 2, ulong gun = 22)
    {
        Actor(player, service.Blocks[gel].GlobalPosition + Vector3.Back);
        var r = new GelRecoverRequest(Key(player), gun, gel, Gun(gun).GunRevision); service.RequestRecoverGel(r); return r;
    }
    public override async void _Ready()
    {
        try
        {
            var ground = new StaticBody3D(); ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new(30, .2f, 30) } });
            ground.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new(30, .2f, 30) } }); ground.Position = Vector3.Down * .1f; AddChild(ground);
            var target = new RigidBody3D { Name = "CargoFixture", Freeze = true, Position = new(0, 1, 0), Mass = 12 };
            target.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One } });
            target.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One } }); AddChild(target);
            AddChild(new DirectionalLight3D { RotationDegrees = new(-60, -30, 0) });
            var camera = new Camera3D { Position = new(6, 5, 8), Current = true }; AddChild(camera); camera.LookAt(new Vector3(0, 1, 0));
            service = new GelAuthority { Players = () => players.Values }; AddChild(service);
            service.RegisterTarget(300, target); service.RegisterGun(1, 11, Colors.DeepPink); service.RegisterGun(2, 22, Colors.Cyan);
            service.RegisterGun(3, 33, Colors.Yellow, 2, 2);
            service.GelCommandResolved += r => { last = r; GD.Print($"GEL {r}"); };
            service.CommandResolved += r => cancel = r;
            service.GameplayEventRaised += e => events.Add(e);
            Actor(1, new(0, 1, 2)); Actor(2, new(0, 1, 2)); Actor(3, new(0, 1, 2));
            await Frames(2);
            var checkpoint = service.CaptureCheckpoint(); Budget("initial");
            ulong first = Fire(); var firstSnapshot = service.ReadGelState();
            Check(firstSnapshot.Blocks.Single().Color == Gun(11).Color && firstSnapshot.Connections.Count == 1, "block color identity and attachment");
            service.Blocks[first].ApplyCentralImpulse(Vector3.Right * .1f); await Frames(60);
            Check(service.Blocks[first].GlobalPosition.DistanceTo(new Vector3(0, 1, .6f)) < .15f, "spring restores real block after impulse");
            Actor(3, new(0, 1, 2)); service.RequestRecoverGel(new(Key(3), 33, first, Gun(33).GunRevision));
            Check(last?.Resolution.Code == ResultCode.GelGunFull && service.Blocks.ContainsKey(first), "full gun rejects without removing block");
            var recover = Recover(first); var afterReserve = service.ReadGelState();
            Check(Gun(22).ReservedRecoverUnits == 1 && afterReserve.ActiveRecoveries.Count == 1, "recovery locks target and reserves capacity");
            var reserveStamp = service.Stamp; service.RequestRecoverGel(recover);
            Check(service.Stamp == reserveStamp && Gun(22).ReservedRecoverUnits == 1, "pending replay does not reserve twice");
            service.RequestRecoverGel(new(Key(), 11, first, Gun(11).GunRevision)); Check(last?.Resolution.Code == ResultCode.GelBusy, "simultaneous second player sees busy");
            await Frames(20);
            Check(last?.Resolution.Code == ResultCode.Accepted && last.UnitsDelta == 1 && Gun(22).StoredUnits == 3 && Gun(22).ReservedRecoverUnits == 0 && service.ReadGelState().Connections.Count == 0, "atomic cross-player recovery clears links and credits once");
            var receipt = last; var confirmed = service.Stamp; service.RequestRecoverGel(recover);
            Check(last == receipt && service.Stamp == confirmed, "completed replay reuses original receipt");
            players[2] = players[2] with { LifeState = PlayerLifeState.Disconnected };
            service.RequestRecoverGel(recover);
            Check(last == receipt && service.Stamp == confirmed, "completed recovery replay after disconnect preserves receipt");
            Actor(2, new(0, 1, 2));
            service.RequestRecoverGel(new(Key(), 11, first, Gun(11).GunRevision)); Check(last?.Resolution.Code == ResultCode.GelAlreadyRecovered, "later loser sees already recovered"); Budget("race");
            ulong second = Fire(); var cancelRequest = Recover(second);
            service.RequestCancelGelRecovery(Key(2), cancelRequest.Key.RequestId);
            Check(cancel?.Code == ResultCode.Accepted && last?.Resolution.Code == ResultCode.Cancelled && Gun(22).ReservedRecoverUnits == 0 && service.Blocks.ContainsKey(second), "cancel releases lock and reservation only");
            var disconnect = Recover(second); players[2] = players[2] with { LifeState = PlayerLifeState.Disconnected }; await Frames(2);
            Check(last?.Resolution.Code == ResultCode.Cancelled && Gun(22).ReservedRecoverUnits == 0 && service.Blocks.ContainsKey(second), "receiver disconnect releases uncommitted reservation");
            Actor(2, service.Blocks[second].GlobalPosition + Vector3.Back); var again = Recover(second); await Frames(20); Budget("disconnect and recover");
            ulong cyan = Fire(2, 22); Check(service.ReadGelState().Blocks.Single().Color == Colors.Cyan, "re-fired block adopts receiving gun color");
            // Attach a second independent block to the existing one, retaining both identities and colors.
            ulong pink = Fire(3, 33, service.Blocks[cyan].GlobalPosition + Vector3.Back, Vector3.Forward);
            var linked = service.ReadGelState();
            Check(linked.Blocks.Count == 2 && linked.Blocks.Select(b => b.Color).Distinct().Count() == 2 && linked.Connections.Any(l => l.EntityBId == cyan), "gel-to-gel links preserve independent colored blocks");
            Recover(pink, 1, 11); await Frames(20);
            Check(service.Blocks.ContainsKey(cyan) && !service.Blocks.ContainsKey(pink) && service.ReadGelState().Connections.All(l => l.EntityAId != pink && l.EntityBId != pink), "recovering one block removes only its incident links"); Budget("partial dismantle");
            var preserve = service.ReadGelState().Blocks.Single(); service.DetachTarget(300, "CargoBroken");
            Check(service.Blocks.ContainsKey(cyan) && service.ReadGelState().Connections.All(l => l.EntityBId != 300), "broken or delivered target detaches but retains recoverable identity");
            service.Blocks[cyan].GlobalPosition = new(0, -80, 0); await Frames(2);
            Check(service.Blocks[cyan].GlobalPosition.Length() < 5 && service.ReadGelState().Blocks.Single().GelId == preserve.GelId, "out-of-bounds block returns with same identity"); Budget("out-of-bounds");
            var oldEpoch = service.Stamp.RoundEpoch; service.RestoreCheckpoint(checkpoint);
            Check(service.Stamp.RoundEpoch == oldEpoch + 1 && service.ReadGelState().Blocks.Count == 0 && Gun(11).StoredUnits == 2 && Gun(22).StoredUnits == 2, "checkpoint restores inventory under new epoch"); Budget("retry");
            service.RequestFireGel(new(new CommandKey(oldEpoch, 1, ++request, request), 11, new(0, 1, 2), Vector3.Forward, null, null, 0));
            Check(last?.Resolution.Code == ResultCode.InvalidRound, "retry rejects old epoch");
            // Empty-gun, stale version, ownership and finite-budget rejection are non-mutating.
            service.RegisterTarget(300, target);
            Fire(); Fire(1, 11, new Vector3(2, 1, 2), Vector3.Up);
            service.RequestFireGel(new(Key(), 11, new(0, 1, 2), Vector3.Forward, null, null, Gun(11).GunRevision)); Check(last?.Resolution.Code == ResultCode.GelGunEmpty, "empty gun rejected");
            service.RequestFireGel(new(Key(2), 22, new(0, 1, 2), Vector3.Forward, null, null, 99)); Check(last?.Resolution.Code == ResultCode.StateChanged, "stale gun version rejected");
            service.RequestFireGel(new(Key(2), 33, new(0, 1, 2), Vector3.Forward, null, null, Gun(33).GunRevision)); Check(last?.Resolution.Code == ResultCode.NotAuthorized, "wrong gun owner rejected");
            service.BlockBudget = service.Blocks.Count;
            service.RequestFireGel(new(Key(2), 22, new(0, 1, 2), Vector3.Forward, null, null, Gun(22).GunRevision)); Check(last?.Resolution.Code == ResultCode.GelLimitReached, "finite world budget rejected without debit"); Budget("rejections");
            service.BlockBudget = 24; service.LinkBudget = 0;
            Actor(2, new(0, 1, 2));
            service.RequestFireGel(new(Key(2), 22, new(0, 1, 2), Vector3.Forward, null, null, Gun(22).GunRevision));
            Check(last?.Resolution.Code == ResultCode.GelLimitReached, "connection budget rejects atomically"); service.LinkBudget = 48;
            service.RestoreCheckpoint(checkpoint);
            ulong simultaneous = Fire(); Recover(simultaneous);
            Fire(2, 22, new Vector3(2, 1, 2), Vector3.Up);
            await Frames(20);
            Check(Gun(22).StoredUnits == 2 && Gun(22).ReservedRecoverUnits == 0, "fire during reserved recovery preserves final inventory"); Budget("fire-recover concurrency");
            service.RestoreCheckpoint(checkpoint);
            ulong checkpointGel = Fire(); var nonempty = service.CaptureCheckpoint(); Recover(checkpointGel);
            service.RestoreCheckpoint(nonempty);
            Check(service.ReadGelState().Blocks.Single().GelId == checkpointGel && service.ReadGelState().Connections.Count == 1 && Gun(22).ReservedRecoverUnits == 0 && Gun(11).StoredUnits == 1,
                "nonempty checkpoint restores block links and stock and cancels pending recovery"); Budget("nonempty retry");
            service.RestoreCheckpoint(checkpoint);
            var deck = new StaticBody3D { Position = new(0, .2f, 0) };
            deck.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new(4, .4f, 4) } });
            deck.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new(4, .4f, 4) } }); AddChild(deck); service.RegisterTarget(100, deck);
            target.GlobalPosition = new Vector3(0, .9f, 0); target.Freeze = false; target.PhysicsMaterialOverride = new PhysicsMaterial { Friction = .01f };
            await Frames(60);
            var testPoint = target.GlobalPosition + new Vector3(0, -.37f, 2);
            ulong bridge = Fire(1, 11, testPoint);
            Check(service.ReadGelState().Connections.Count == 2, "one gel physically bridges cargo and allowed deck");
            var fixedStart = target.GlobalPosition; target.ApplyCentralImpulse(Vector3.Right * 6); await Frames(60);
            float fixedMove = Math.Abs(target.GlobalPosition.X - fixedStart.X);
            Actor(2, service.Blocks[bridge].GlobalPosition + Vector3.Back); Recover(bridge); await Frames(20);
            var freeStart = target.GlobalPosition; target.LinearVelocity = target.AngularVelocity = Vector3.Zero; target.ApplyCentralImpulse(Vector3.Right * 6); await Frames(60);
            float freeMove = Math.Abs(target.GlobalPosition.X - freeStart.X);
            GD.Print($"PHYSICS fixed_displacement={fixedMove} free_displacement={freeMove}");
            Check(fixedMove < freeMove, "elastic fixing restrains real cargo more than free cargo"); Budget("cargo fixation");
            Check(events.Select(e => (e.Stamp.RoundEpoch, e.EventId)).Distinct().Count() == events.Count, "event identities are unique per epoch");
            var cargo = new CargoAuthority { Position = new(8, 0, 0), Players = () => players.Values }; AddChild(cargo);
            var glue = new GelAuthority { Players = () => players.Values }; AddChild(glue); glue.RegisterGun(1, 101, Colors.Green); glue.BindCargo(cargo);
            GelCommandResult? attached = null; glue.GelCommandResolved += r => attached = r;
            await Frames(60);
            var tank = cargo.Bodies[300]; var aim = tank.GlobalPosition + Vector3.Back * 2; Actor(1, aim);
            glue.RequestFireGel(new(new CommandKey(1, 1, 999, 999), 101, aim, Vector3.Forward, null, null, 0));
            Check(attached?.Resolution.Code == ResultCode.Accepted && cargo.ReadCargo(300)!.GelConnectionIds.Count > 0, "E02 cargo snapshot exposes actual gel connection IDs");
            for (int i = 0; i < 2; i++)
            { tank.GlobalPosition = new(8, 4, 0); tank.LinearVelocity = tank.AngularVelocity = Vector3.Zero; tank.Sleeping = false; await Frames(120); }
            Check(cargo.ReadCargo(300)!.Status == CargoStatus.Destroyed && cargo.ReadCargo(300)!.GelConnectionIds.Count == 0 && glue.ReadGelState().Blocks.Count == 1 && glue.ReadGelState().Connections.Count == 0,
                "actual E02 tank break clears gel links while retaining recoverable block");
            GD.Print("E03_OK config=e03-seed-v1 simulated_players=1,2,3"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
