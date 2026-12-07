using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.VehicleTests;

public partial class VehicleTest : Node3D
{
    [Export] public PackedScene? TransportReplay { get; set; }
    private VehicleAuthority car = null!;
    private readonly Dictionary<ulong, PlayerSnapshot> players = new();
    private ulong request;
    private CommandResolution? last;
    private CommandKey Key(ulong player = 1) => new(1, player, ++request, request);
    private VehicleSnapshot State => car.ReadVehicle(VehicleAuthority.Id)!;
    private DoorSnapshot Door(string id) => State.Doors.Single(d => d.DoorId == id);
    private void Actor(ulong id, Vector3 local, PlayerLifeState life = PlayerLifeState.Active)
        => players[id] = new(id, car.Stamp, new(car.ToGlobal(local), Quaternion.Identity, Vector3.Zero, Vector3.Zero, 0),
            life, LocomotionMode.OnFoot, "standing", null, null, null, null, 80);
    private async Task Frames(int count)
    { for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); }
    private void Check(bool pass, string label)
    { if (!pass) throw new InvalidOperationException(label); GD.Print($"PASS {label}"); }
    private void Result(ResultCode code, string label) => Check(last?.Code == code, $"{label}: expected={code} actual={last?.Code}");
    public override async void _Ready()
    {
        try
        {
            var ground = new StaticBody3D();
            ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new(100, .2f, 200) } });
            ground.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new(100, .2f, 200) } });
            ground.Position = new(0, -.1f, 0); AddChild(ground);
            AddChild(new DirectionalLight3D { RotationDegrees = new(-60, -30, 0) });
            var camera = new Camera3D { Position = new(13, 10, 14), Current = true }; AddChild(camera); camera.LookAt(Vector3.Zero);
            car = new VehicleAuthority { Players = () => players.Values };
            AddChild(car);
            car.CommandResolved += r => { last = r; GD.Print($"COMMAND {r}"); };
            await Frames(120);
            Actor(1, new(-2, 1.3f, -3.1f)); Actor(2, new(-2, 1.3f, -3.1f));
            var floor = car.GetNode<CollisionShape3D>("Floor");
            Check(((BoxShape3D)floor.Shape).Size == new Vector3(3, .3f, 8.8f), "3 x 8.8 vehicle footprint");
            Check(car.GetChildren().OfType<VehicleWheel3D>().Count() == 4, "four real raycast wheels");
            Check(car.GetNode<CollisionShape3D>("Roof").Position.Y - .06f - (floor.Position.Y + .15f) > 2.679f, "2.68 m cabin clearance");
            car.RequestSetDoor(Key(), 100, "driver", true, Door("driver").Revision); Result(ResultCode.Accepted, "driver door opens with collider");
            car.RequestEnterSeat(Key(), 100, "driver"); Result(ResultCode.Accepted, "driver enters");
            car.RequestEnterSeat(Key(2), 100, "driver"); Result(ResultCode.SeatOccupied, "seat contention");
            car.RequestToggleCruise(Key(2), 100); Result(ResultCode.NotAuthorized, "non-driver cruise denied");
            var horn = Key(); car.RequestHorn(horn, 100); Result(ResultCode.Accepted, "horn cooldown starts");
            var hornStamp = State.Stamp; car.RequestHorn(horn, 100); Check(State.Stamp == hornStamp, "horn retransmission does not mutate state");
            players[1] = players[1] with { LifeState = PlayerLifeState.Disconnected };
            car.RequestHorn(horn, 100); Result(ResultCode.Accepted, "completed horn retransmission after disconnect returns original result");
            Actor(1, new(-2, 1.3f, -3.1f));
            car.RequestHorn(Key(), 100); Result(ResultCode.Cooldown, "new horn request during cooldown rejected");
            var start = car.GlobalPosition;
            for (int i = 0; i < 180; i++) { car.SubmitDriveInput(Key(), 100, new(1, 0, false)); await Frames(1); }
            GD.Print($"DRIVE start={start} end={car.GlobalPosition} velocity={car.LinearVelocity}");
            Check(start.Z - car.GlobalPosition.Z > 1, "wheel traction drives -Z");
            car.RequestExitSeat(Key()); Result(ResultCode.VehicleMoving, "moving exit rejected");
            car.RequestToggleCruise(Key(), 100); Result(ResultCode.Accepted, "cruise activated");
            var target = State.CruiseTargetMps;
            for (int i = 0; i < 60; i++) { car.SubmitDriveInput(Key(), 100, new(1, .1f, false)); await Frames(1); }
            Check(State.CruiseEnabled && State.CruiseTargetMps == target, "W preserves cruise target while steering");
            GD.Print($"CRUISE target={target} actual={-car.GlobalBasis.Z.Dot(car.LinearVelocity)}");
            Check(Math.Abs(-car.GlobalBasis.Z.Dot(car.LinearVelocity) - target) < .5f, "cruise actual speed remains within 0.5 m/s seed tolerance");
            car.SubmitDriveInput(Key(), 100, new(-1, 0, false)); Check(!State.CruiseEnabled, "brake cancels cruise in same input");
            for (int i = 0; i < 120; i++) { car.SubmitDriveInput(Key(), 100, new(0, 0, true)); await Frames(1); }
            car.SubmitDriveInput(Key(), 100, default); car.RequestToggleCruise(Key(), 100);
            car.SubmitDriveInput(Key(), 100, new(0, 0, true)); Check(!State.CruiseEnabled, "handbrake cancels cruise in same input");
            for (int i = 0; i < 120; i++) { car.SubmitDriveInput(Key(), 100, new(0, 0, true)); await Frames(1); }
            car.RequestExitSeat(Key()); Result(ResultCode.Accepted, "capsule-clear grounded exit confirmed");
            Check(car.LastConfirmedExit.HasValue, "exit publishes confirmed world position");
            Actor(1, new(0, 1.5f, 5.2f));
            car.RequestSetDoor(Key(), 100, "rear_left", true, Door("rear_left").Revision); Result(ResultCode.InvalidState, "latched door cannot open");
            var latchRevision = Door("rear_left").Revision;
            car.RequestSetRearLatch(Key(), 100, false, latchRevision); Result(ResultCode.Accepted, "rear latch independent release");
            car.RequestSetRearLatch(Key(), 100, true, latchRevision); Result(ResultCode.StateChanged, "old latch version rejected");
            car.RequestSetDoor(Key(), 100, "rear_left", true, Door("rear_left").Revision); Result(ResultCode.Accepted, "rear left physically opens");
            car.RequestSetDoor(Key(), 100, "rear_right", true, Door("rear_right").Revision); Result(ResultCode.Accepted, "rear right physically opens");
            Check(!car.GetNode<CollisionShape3D>("Ramp").Disabled, "ramp deploys after both rear doors open");
            car.RequestSetRearLatch(Key(), 100, true, Door("rear_left").Revision); Result(ResultCode.InvalidState, "open door cannot latch");
            car.RequestSetDoor(Key(), 100, "rear_left", false, Door("rear_left").Revision); Result(ResultCode.Accepted, "rear left closes");
            car.RequestSetDoor(Key(), 100, "rear_right", false, Door("rear_right").Revision); Result(ResultCode.Accepted, "rear right closes");
            car.RequestSetRearLatch(Key(), 100, true, Door("rear_left").Revision); Result(ResultCode.Accepted, "closed rear doors latch");
            Actor(1, new(0, 1.5f, -.8f));
            car.RequestSetDoor(Key(), 100, "partition", true, Door("partition").Revision); Result(ResultCode.Accepted, "partition door opens");
            var blocker = new StaticBody3D { Position = car.ToGlobal(new Vector3(0, 1.65f, -1.625f)) };
            blocker.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new(.4f, .8f, .4f) } }); AddChild(blocker);
            await Frames(2);
            car.RequestSetDoor(Key(), 100, "partition", false, Door("partition").Revision); Result(ResultCode.Obstructed, "blocked door sweep rejected");
            RemoveChild(blocker); blocker.QueueFree();
            var cargo = new RigidBody3D { Mass = 150, Position = car.ToGlobal(new Vector3(.8f, 1.2f, 1)) };
            cargo.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One * .5f } }); AddChild(cargo);
            car.CargoBodies = () => new[] { cargo, cargo };
            await Frames(60);
            var right = State; GD.Print($"LOAD mass={right.LoadMassKg} occupants={right.OccupantMassKg} COM={right.EffectiveCenterOfMassLocalM} roll={right.RollDeg}");
            Check(right.LoadMassKg == 150 && right.EffectiveCenterOfMassLocalM.X > 0, "physical cargo support counted once with right bias");
            cargo.GlobalPosition = car.ToGlobal(new Vector3(-.8f, 1.3f, 1)); cargo.LinearVelocity = Vector3.Zero;
            await Frames(60); Check(State.EffectiveCenterOfMassLocalM.X < 0, "left-biased load shifts center left");
            GD.Print($"LOAD left_COM={State.EffectiveCenterOfMassLocalM} left_roll={State.RollDeg} right_roll={right.RollDeg}");
            Check(Math.Abs(State.RollDeg - right.RollDeg) > .01f, "physical roll differs with left and right load");
            cargo.GlobalPosition = car.ToGlobal(new Vector3(-.8f, 2.5f, 1));
            Check(State.EffectiveCenterOfMassLocalM.Y > right.EffectiveCenterOfMassLocalM.Y, "high load raises diagnostic center");
            Actor(1, new(-2, 1.3f, -3.1f)); car.RequestEnterSeat(Key(), 100, "driver"); Result(ResultCode.Accepted, "driver reseats");
            car.SubmitDriveInput(Key(), 100, default); car.RequestToggleCruise(Key(), 100);
            await Frames(20);
            Check(!State.CruiseEnabled && car.EngineForce == 0 && car.Brake > 0, "expired input cancels cruise and brakes");
            car.SubmitDriveInput(Key(), 100, default); car.RequestToggleCruise(Key(), 100);
            players[1] = players[1] with { LifeState = PlayerLifeState.Disconnected };
            await Frames(2); Check(!State.CruiseEnabled && State.Seats.All(s => s.OccupantPlayerId != 1) && car.Brake > 0 && car.EngineForce == 0,
                "driver disconnect clears seat and cruise and brakes safely");
            GD.Print("E01_OK config=e01-seed-v1 simulated_players=1,2");
            if (TransportReplay == null) GetTree().Quit();
            else if (GetTree().ChangeSceneToPacked(TransportReplay) != Error.Ok)
                throw new InvalidOperationException("Cannot start the P1 transport replay");
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
