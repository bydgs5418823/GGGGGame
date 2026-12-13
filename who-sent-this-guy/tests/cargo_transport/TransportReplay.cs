using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.TransportTests;

public partial class TransportReplay : Node3D
{
    private const ulong Truck = VehicleAuthority.Id, Tank = CargoAuthority.TankId;
    private readonly Dictionary<ulong, PlayerSnapshot> actors = new();
    private readonly Dictionary<CommandKey, GelCommandResult> gelResults = new();
    private readonly VehicleAuthority vehicle = new();
    private readonly CargoAuthority cargo = new() { Position = new(0, 0, 7.6f) };
    private readonly GelAuthority gel = new();
    private IVehicleService Vehicle => vehicle;
    private IPhysicsObjectService Cargo => cargo;
    private IGelService Gel => gel;
    private VehicleSnapshot TruckState => Vehicle.ReadVehicle(Truck)!;
    private CargoSnapshot TankState => Cargo.ReadCargo(Tank)!;
    private GelGunSnapshot Gun(ulong id) => Gel.ReadGelState().Guns.Single(g => g.GunId == id);
    private Camera3D camera = null!;
    private ulong sequence;
    private CommandKey Key(ulong player = 1) => new(1, player, ++sequence, sequence);

    private void Actor(ulong id, Vector3 position) => actors[id] = new(id, vehicle.Stamp,
        new(position, Quaternion.Identity, Vector3.Zero, Vector3.Zero, 0), PlayerLifeState.Active,
        LocomotionMode.OnFoot, "standing", null, null, null, null, 80);

    private async Task Frames(int count)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    private static void Require(bool pass, string evidence)
    {
        if (!pass) throw new InvalidOperationException(evidence);
        GD.Print($"P1_PASS {evidence}");
    }

    private static void Accepted(CommandResolution result)
    {
        Require(result.Code == ResultCode.Accepted, $"request={result.Key} result={result.Code} entity={result.TargetId}");
    }

    public override async void _Ready()
    {
        try
        {
            vehicle.Players = cargo.Players = gel.Players = () => actors.Values;
            AddChild(vehicle);
            AddChild(cargo);
            AddChild(gel);
            vehicle.CargoBodies = () => cargo.TransportBodies;
            gel.BindCargo(cargo);
            gel.RegisterGun(1, 11, Colors.DeepPink);
            gel.RegisterGun(2, 22, Colors.Cyan);
            vehicle.CommandResolved += Accepted;
            cargo.CommandResolved += Accepted;
            Gel.GelCommandResolved += r => gelResults[r.Resolution.Key] = r;
            camera = new Camera3D { Current = true };
            AddChild(camera);
            View(new(6, 4, 12), new(0, 1, 4));
            await Frames(90);
            await LoadTank();
            await RaceRecovery();
            await DriveWithCargo();
            GD.Print("E09_P1_OK config=p1-transport-v1 players=1,2 truck=100 cargo=300 guns=11,22");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void View(Vector3 position, Vector3 focus)
    {
        camera.GlobalPosition = position;
        camera.LookAt(focus);
    }

    private uint Revision(string door) => TruckState.Doors.Single(d => d.DoorId == door).Revision;
    private void SetDoor(string door, bool open) => Vehicle.RequestSetDoor(Key(), Truck, door, open, Revision(door));

    private async Task LoadTank()
    {
        Vector3 start = TankState.Pose.PositionM;
        Require(vehicle.ToLocal(start).Z > 6.5f && TruckState.LoadMassKg == 0, $"yard tank={start} load=0kg");
        Actor(1, vehicle.ToGlobal(new(0, 1.5f, 5.2f)));
        Vehicle.RequestSetRearLatch(Key(), Truck, false, Revision("rear_left"));
        SetDoor("rear_left", true);
        SetDoor("rear_right", true);
        Actor(1, start + Vector3.Up);
        Cargo.RequestGrab(Key(), Tank, Vector3.Zero);
        // Only the simulated hand targets move. The tank crosses the ramp under grip forces and gravity.
        Vector3 raised = vehicle.ToGlobal(new(0, 1.85f, 7.6f));
        Vector3 inside = vehicle.ToGlobal(new(0, 1.85f, 2.6f));
        await Carry(start, raised, 75);
        await Carry(raised, inside, 180);
        await Carry(inside, inside, 45);
        Cargo.RequestRelease(Key(), Tank);
        await Frames(60);
        Vector3 local = vehicle.ToLocal(TankState.Pose.PositionM);
        Require(local.Z < 4 && local.Z > 0 && TankState.Participants.Count == 0 && TankState.Quality01 > 0 && TruckState.LoadMassKg == 12,
            $"tank loaded and released local={local} quality={TankState.Quality01} load={TruckState.LoadMassKg}kg");
    }

    private async Task Carry(Vector3 start, Vector3 end, int frames)
    {
        for (int i = 1; i <= frames; i++)
        {
            Vector3 target = start.Lerp(end, (float)i / frames);
            Actor(1, target + new Vector3(0, .25f, .6f));
            Cargo.SubmitGripTarget(Key(), Tank, target, Quaternion.Identity);
            await Frames(1);
        }
    }

    private async Task RaceRecovery()
    {
        var tank = TankState.Pose.PositionM;
        var muzzle = tank + vehicle.GlobalBasis.Z * 1.2f;
        View(tank + new Vector3(.5f, 1, 2.7f), tank);
        Actor(1, muzzle);
        Actor(2, muzzle + vehicle.GlobalBasis.X * .2f);
        var fire = Key();
        Gel.RequestFireGel(new(fire, 11, muzzle, (tank - muzzle).Normalized(), Tank, null, Gun(11).GunRevision));
        var fired = gelResults[fire];
        Require(fired.Resolution.Code == ResultCode.Accepted && fired.UnitsDelta == -1 && Gun(11).StoredUnits == 1
            && TankState.GelConnectionIds.Count > 0, $"fire={fire} gel={fired.GelId} links={TankState.GelConnectionIds.Count} stock=1,2");
        ulong block = fired.GelId!.Value;
        await Frames(30);
        var winner = new GelRecoverRequest(Key(2), 22, block, Gun(22).GunRevision);
        var loser = new GelRecoverRequest(Key(1), 11, block, Gun(11).GunRevision);
        Gel.RequestRecoverGel(winner);
        Gel.RequestRecoverGel(loser);
        Require(Gun(22).ReservedRecoverUnits == 1 && gelResults[loser.Key].Resolution.Code == ResultCode.GelBusy,
            $"winner={winner.Key} gun=22 reserved=1 loser={loser.Key} gun=11 result=GelBusy");
        await Frames(30);
        var state = Gel.ReadGelState();
        Require(gelResults[winner.Key].Resolution.Code == ResultCode.Accepted && gelResults[winner.Key].UnitsDelta == 1
            && Gun(22).StoredUnits == 3 && Gun(11).StoredUnits == 1 && Gun(22).ReservedRecoverUnits == 0
            && state.ActiveRecoveries.Count == 0 && state.Blocks.Count == 0 && state.Connections.Count == 0
            && TankState.GelConnectionIds.Count == 0, $"gel={block} recovered once stock=1,3 reserved=0 links=0 blocks=0");
        var receipt = gelResults[winner.Key];
        Gel.RequestRecoverGel(winner);
        Require(gelResults[winner.Key] == receipt && Gel.ReadGelState().Stamp == state.Stamp,
            $"retransmission reused receipt at stamp={state.Stamp}");
    }

    private async Task DriveWithCargo()
    {
        Actor(1, vehicle.ToGlobal(new(0, 1.5f, 5.2f)));
        SetDoor("rear_left", false);
        SetDoor("rear_right", false);
        Vehicle.RequestSetRearLatch(Key(), Truck, true, Revision("rear_left"));
        Actor(1, vehicle.ToGlobal(new(-2, 1.3f, -3.1f)));
        SetDoor("driver", true);
        Vehicle.RequestEnterSeat(Key(), Truck, "driver");
        View(new(10, 7, 8), Vector3.Zero);
        var start = vehicle.GlobalPosition;
        var cargoStart = TankState.Pose.PositionM;
        for (int i = 0; i < 180; i++)
        {
            Vehicle.SubmitDriveInput(Key(), Truck, new(1, 0, false));
            await Frames(1);
        }
        float truckMeters = start.Z - vehicle.GlobalPosition.Z;
        float tankMeters = cargoStart.Z - TankState.Pose.PositionM.Z;
        Require(truckMeters > 2 && tankMeters > 2 && TruckState.LoadMassKg == 12,
            $"forward truck={truckMeters:F3}m tank={tankMeters:F3}m load={TruckState.LoadMassKg}kg");
    }
}
