using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.CargoTests;

public partial class CargoTest : Node3D
{
    private CargoAuthority service = null!;
    private readonly Dictionary<ulong, PlayerSnapshot> players = new();
    private readonly List<GameplayEvent> events = new();
    private CommandResolution? last;
    private ulong request;
    private CommandKey Key(ulong player = 1) => new(1, player, ++request, request);
    private ChickenCondition Chicken => (ChickenCondition)service.ReadCargo(200)!.Condition!;
    private void Actor(ulong id, Vector3 position) => players[id] = new(id, service.Stamp,
        new(position, Quaternion.Identity, Vector3.Zero, Vector3.Zero, 0), PlayerLifeState.Active,
        LocomotionMode.OnFoot, "standing", null, null, null, null, 80);
    private async Task Frames(int count) { for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); }
    private void Check(bool pass, string text) { if (!pass) throw new InvalidOperationException(text); GD.Print($"PASS {text}"); }
    private void Result(ResultCode code, string text) => Check(last?.Code == code, $"{text} expected={code} actual={last?.Code}");
    private void Grip(ulong player, Vector3 target, Vector3? point = null, ulong entity = 200)
    {
        service.SubmitGripTarget(Key(player), 200, target, Quaternion.Identity, entity);
    }
    public override async void _Ready()
    {
        try
        {
            var ground = new StaticBody3D(); ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new(30, .2f, 30) } });
            ground.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new(30, .2f, 30) } }); ground.Position = Vector3.Down * .1f; AddChild(ground);
            AddChild(new DirectionalLight3D { RotationDegrees = new(-60, -25, 0) });
            var camera = new Camera3D { Position = new(8, 8, 10), Current = true }; AddChild(camera); camera.LookAt(Vector3.Zero);
            service = new CargoAuthority { Players = () => players.Values }; AddChild(service);
            service.CommandResolved += r => { last = r; GD.Print($"COMMAND {r}"); };
            service.GameplayEventRaised += e => { events.Add(e); GD.Print($"EVENT kind={e.Kind} stamp={e.Stamp} entity={e.SourceEntityId}"); };
            await Frames(90);
            var cage = service.Bodies[200]; var chicken = service.Bodies[201]; var tank = service.Bodies[300]; var ball = service.Bodies[400];
            foreach (ulong actor in new ulong[] { 1, 2, 3 }) Actor(actor, cage.GlobalPosition + Vector3.Back);
            Check(Chicken.InCage && service.TransportBodies.Sum(b => b.Mass) == 46, "initial chicken merged into cage mass exactly once");
            Check(ball.GetChildren().OfType<CollisionShape3D>().Single().Shape is SphereShape3D s && s.Radius == .325f, "sphere collider diameter 0.65 m");
            service.RequestGrab(Key(3), 200, Vector3.Zero, 201); Result(ResultCode.InvalidState, "in-cage chicken cannot be grabbed independently");
            var firstGrab = Key();
            bool repeated = false;
            void ReplayDuringSnapshot(StateStamp _)
            {
                if (!repeated) { repeated = true; service.RequestGrab(firstGrab, 200, Vector3.Left * .2f); }
            }
            service.SnapshotChanged += ReplayDuringSnapshot;
            service.RequestGrab(firstGrab, 200, Vector3.Left * .2f);
            service.SnapshotChanged -= ReplayDuringSnapshot;
            Result(ResultCode.Accepted, "first cage grip");
            Check(repeated && service.ReadParticipants(200).Length == 1 && events.Count(e => e.Kind == GameplayEventKind.CargoGrabbed) == 1,
                "snapshot callback retransmission reuses receipt without duplicate grip or event");
            players[1] = players[1] with { LifeState = PlayerLifeState.Disconnected };
            service.RequestGrab(firstGrab, 200, Vector3.Left * .2f);
            Result(ResultCode.Accepted, "completed grip retransmission after disconnect returns original receipt");
            Actor(1, cage.GlobalPosition + Vector3.Back);
            service.RequestGrab(Key(2), 200, Vector3.Right * .2f); Result(ResultCode.Accepted, "second independent grip point");
            service.RequestGrab(Key(3), 200, Vector3.Zero); Result(ResultCode.GripFull, "third grip on same entity rejected");
            service.RequestGrab(Key(), 300, Vector3.Zero); Result(ResultCode.OutOfReach, "target reach is checked before hand occupancy");
            var start = cage.GlobalPosition;
            Grip(1, cage.ToGlobal(Vector3.Left * .2f) + Vector3.Back * .3f);
            Grip(2, cage.ToGlobal(Vector3.Right * .2f) + Vector3.Forward * .3f);
            await Frames(2);
            GD.Print($"OPPOSED force={service.LastCombinedForce} torque={service.LastCombinedTorque}");
            Check(Math.Abs(service.LastCombinedForce.Z) < 2 && Math.Abs(service.LastCombinedTorque.Y) > 10, "opposed grab points cancel translation and produce real torque");
            for (int i = 0; i < 90; i++)
            {
                var delta = new Vector3(0, .25f, Math.Min(.6f, i * .01f));
                Grip(1, start + Vector3.Left * .2f + delta); Grip(2, start + Vector3.Right * .2f + delta); await Frames(1);
            }
            GD.Print($"GRIP before={start} after={cage.GlobalPosition} force={service.LastCombinedForce} torque={service.LastCombinedTorque}");
            Check(cage.GlobalPosition.Z - start.Z > .3f, "two-player summed forces move real cage");
            service.RequestRelease(Key(), 200); Result(ResultCode.Accepted, "first player releases");
            Check(service.ReadParticipants(200).Single().PlayerId == 2, "release preserves teammate grip");
            service.RequestGrab(Key(), 200, Vector3.Zero); Result(ResultCode.Accepted, "released player can re-grab");
            players[1] = players[1] with { LifeState = PlayerLifeState.Disconnected };
            Grip(2, cage.GlobalPosition + Vector3.Right * .2f); await Frames(2);
            Check(service.ReadParticipants(200).Single().PlayerId == 2, "disconnect removes only own grip");
            service.RequestRelease(Key(2), 200); await Frames(30);
            Actor(1, cage.GlobalPosition + Vector3.Back); Actor(2, cage.GlobalPosition + Vector3.Back); Actor(3, cage.GlobalPosition + Vector3.Back);
            var door = Key(); service.RequestSetCageDoor(door, 200, true, Chicken.CageDoorRevision); Result(ResultCode.Accepted, "cage door physically opens");
            var stamp = service.Stamp; var doorRevision = Chicken.CageDoorRevision;
            service.RequestSetCageDoor(door, 200, true, 0); Check(service.Stamp == stamp && Chicken.CageDoorRevision == doorRevision, "door replay preserves confirmation");
            service.RequestSetCageDoor(Key(2), 200, false, 0); Result(ResultCode.StateChanged, "concurrent old door version rejected");
            service.EscapePolicy = () => true;
            for (int i = 0; i < 120 && Chicken.InCage; i++) await Frames(1);
            service.EscapePolicy = () => false;
            Check(!Chicken.InCage && chicken.GlobalPosition.DistanceTo(cage.GlobalPosition) > .45f, "configured escape physically leaves cage");
            Check(service.Bodies[200].Mass + chicken.Mass == 14 && service.ReadCargo(200)!.MassKg == 14, "separate chicken preserves physical and order-definition mass");
            // Three actual targets: two players hold the cage, a third holds its escaped chicken.
            foreach (ulong actor in new ulong[] { 1, 2, 3 }) Actor(actor, cage.GlobalPosition + Vector3.Back * .8f);
            service.RequestGrab(Key(), 200, Vector3.Zero); Result(ResultCode.Accepted, "cage holder one after escape");
            service.RequestGrab(Key(2), 200, Vector3.Zero); Result(ResultCode.Accepted, "cage holder two after escape");
            service.RequestGrab(Key(3), 200, Vector3.Zero, 201); Result(ResultCode.Accepted, "third player can grab escaped chicken");
            Check(service.ReadParticipants(200).Length == 3 && service.ReadParticipants(200).Count(g => g.TargetEntityId == 200) == 2, "participants aggregate by cargo and distinguish entity");
            var oldVersion = Chicken.CageDoorRevision;
            service.RequestSetCageDoor(Key(), 200, false, oldVersion); Result(ResultCode.Accepted, "close cage door after escape");
            service.RequestReturnChickenToCage(Key(3), 200, Chicken.InCage ? 0 : service.ReadCargo(200)!.ConditionRevision); Result(ResultCode.InvalidState, "configured closed-door return rejected");
            service.RequestSetCageDoor(Key(), 200, true, Chicken.CageDoorRevision); Result(ResultCode.Accepted, "reopen cage door");
            // Refresh continuous input while the chicken is still near its original cage.
            var returnKey = Key(3); uint condition = service.ReadCargo(200)!.ConditionRevision;
            service.RequestReturnChickenToCage(returnKey, 200, condition); Result(ResultCode.Accepted, "return chicken to original cargo");
            Check(Chicken.InCage && service.ReadParticipants(200).Length == 2 && service.ReadParticipants(200).All(g => g.TargetEntityId == 200), "return atomically clears chicken grips and preserves cage grips");
            Check(service.TransportBodies.Sum(b => b.Mass) == 46 && service.ReadCargo(200)!.CargoId == 200, "return merges mass and retains cargo identity");
            var returnStamp = service.Stamp; service.RequestReturnChickenToCage(returnKey, 200, condition);
            Check(service.Stamp == returnStamp && events.Where(e => e.Stamp == returnStamp).Any(e => e.Kind == GameplayEventKind.CargoConditionChanged) && events.Any(e => e.Stamp == returnStamp && e.Kind == GameplayEventKind.CargoReleased), "return replay and same-stamp release-condition events");
            await Frames(25); Check(service.ReadParticipants(200).Length == 0, "expired continuous input releases grips");
            Actor(1, tank.GlobalPosition + Vector3.Back);
            service.RequestGrab(Key(), 300, Vector3.Zero); Result(ResultCode.Accepted, "tank grab before damage");
            Actor(1, (tank.GlobalPosition + ball.GlobalPosition) / 2 + Vector3.Back * .4f);
            service.RequestGrab(Key(), 400, Vector3.Zero); Result(ResultCode.HandsBusy, "one player cannot grab a second entity");
            service.RequestRelease(Key(), 300);
            for (int impact = 0; impact < 2; impact++)
            {
                tank.GlobalPosition = new Vector3(0, 4, 0); tank.LinearVelocity = Vector3.Zero; tank.AngularVelocity = Vector3.Zero; tank.Sleeping = false;
                await Frames(120);
                GD.Print($"TANK impact={impact} state={service.ReadCargo(300)!.Condition} quality={service.ReadCargo(300)!.Quality01}");
                Check(((FishTankCondition)service.ReadCargo(300)!.Condition!).State == (impact == 0 ? FishTankState.Cracked : FishTankState.Broken), "separate physical impacts progress tank condition");
            }
            Check(service.ReadCargo(300)!.Quality01 == 0 && service.ReadCargo(300)!.Status == CargoStatus.Destroyed, "broken tank quality zero and destroyed");
            var ballStart = ball.GlobalPosition; ball.ApplyCentralImpulse(Vector3.Right * 12); await Frames(60);
            Check(ball.GlobalPosition.DistanceTo(ballStart) > .2f && ball.AngularVelocity.Length() > .1f, "sphere translates and rolls under real impulse");
            service.RequestGrab(new CommandKey(0, 1, ++request, request), 400, Vector3.Zero); Result(ResultCode.InvalidRound, "old round rejected");
            var vehicle = new VehicleAuthority { Position = new(6, 0, 0), Players = () => players.Values,
                CargoBodies = () => service.TransportBodies.Concat(service.TransportBodies) };
            AddChild(vehicle); await Frames(120);
            cage.GlobalPosition = vehicle.ToGlobal(new Vector3(0, 1.05f, 1)); cage.LinearVelocity = cage.AngularVelocity = Vector3.Zero;
            ball.GlobalPosition = vehicle.ToGlobal(new Vector3(0, 1.9f, 1)); ball.LinearVelocity = ball.AngularVelocity = Vector3.Zero;
            await Frames(120);
            var load = vehicle.ReadVehicle(100)!;
            GD.Print($"TRANSPORT load={load.LoadMassKg} system={load.TransportedSystemMassKg} chassis={load.VehicleRigidBodyMassKg}");
            Check(load.LoadMassKg == 34 && load.TransportedSystemMassKg == 1234 && load.VehicleRigidBodyMassKg == 1200,
                "stacked cage chicken and ball count once through actual support chain");
            GD.Print("E02_OK config=e02-seed-v1 simulated_players=1,2,3"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
