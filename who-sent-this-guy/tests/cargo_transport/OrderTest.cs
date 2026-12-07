using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.DeliveryFlow;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.OrderTests;

public partial class OrderTest : Node3D
{
    private readonly Dictionary<ulong, PlayerSnapshot> actors = new();
    private readonly List<GameplayEvent> events = new();
    private DeliveryAuthority world = null!;
    private CommandResolution? last;
    private OrderSnapshot Order => world.ReadOrder();
    private RouteGraphSnapshot Route => world.ReadRouteGraph();
    private ulong sequence;
    private CommandKey Key(ulong id = 1) => new(Order.Stamp.RoundEpoch, id, ++sequence, sequence);
    private Vector3 At(string id) => Route.Nodes.Single(n => n.NodeId == id).PositionM;
    private Vector3 Pad => At("T") + new Vector3(8, 0, 0);
    private void Actor(ulong id, Vector3 p) => actors[id] = new(id, Order.Stamp, new(p, Quaternion.Identity, Vector3.Zero, Vector3.Zero, 0),
        PlayerLifeState.Active, LocomotionMode.OnFoot, "standing", null, null, null, null, 80);
    private async Task Frames(int n)
    { for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); }
    private static void Check(bool pass, string label)
    { if (!pass) throw new InvalidOperationException(label); GD.Print("PASS " + label); }
    private void Result(ResultCode code) => Check(last?.Code == code, $"expected={code} receipt={last}");
    private static void Place(RigidBody3D body, Vector3 position)
    {
        body.GlobalTransform = new(Basis.Identity, position);
        body.LinearVelocity = body.AngularVelocity = Vector3.Zero;
        body.Sleeping = false;
    }
    private async Task HandleTank(bool loading)
    {
        var car = world.Vehicle;
        var cargo = world.Cargo;
        var tank = cargo.Bodies[300];
        ulong helper = 2;
        Actor(helper, car.ToGlobal(new(0, 1.5f, 5.2f)));
        uint Rev(string door) => car.ReadVehicle(100)!.Doors.Single(d => d.DoorId == door).Revision;
        car.RequestSetRearLatch(Key(helper), 100, false, Rev("rear_left"));
        foreach (var door in new[] { "rear_left", "rear_right" }) car.RequestSetDoor(Key(helper), 100, door, true, Rev(door));
        var target = tank.GlobalPosition;
        Actor(helper, target + Vector3.Up * .8f);
        cargo.RequestGrab(Key(helper), 300, Vector3.Zero);
        Check(cargo.ReadParticipants(300).Length == 1, "gripped physical tank");
        async Task Carry(Vector3 end, int count)
        {
            Vector3 from = target;
            for (int i = 1; i <= count; i++)
            {
                target = from.Lerp(end, (float)i / count);
                Actor(helper, target + Vector3.Up * .3f);
                cargo.SubmitGripTarget(Key(helper), 300, target, car.GlobalBasis.GetRotationQuaternion());
                await Frames(1);
            }
        }
        await Carry(new(target.X, car.GlobalPosition.Y + 1.8f, target.Z), 75);
        if (loading)
        {
            await Carry(car.ToGlobal(new(0, 1.8f, 2)), 180);
            await Carry(car.ToGlobal(new(0, 1.45f, 2)), 60);
        }
        else
        {
            await Carry(car.ToGlobal(new(0, 1.8f, 7)), 180);
            float side = Mathf.Sign(car.ToLocal(Pad).X);
            await Carry(car.ToGlobal(new(side * 7, 1.8f, 7)), 150);
            await Carry(Pad + Vector3.Up * 1.8f, 240);
            await Carry(Pad + Vector3.Up * .7f, 75);
        }
        cargo.RequestRelease(Key(helper), 300);
        await Frames(90);
        if (loading)
        {
            Check(car.ReadVehicle(100)!.LoadMassKg == 12, "tank loaded before signing");
            Actor(helper, car.ToGlobal(new(0, 1.5f, 5.2f)));
            foreach (var door in new[] { "rear_left", "rear_right" }) car.RequestSetDoor(Key(helper), 100, door, false, Rev(door));
            car.RequestSetRearLatch(Key(helper), 100, true, Rev("rear_left"));
        }
        else Check(Order.DeliveredIds.Contains(300UL), "carried tank unloaded at receiver and credited");
    }
    private async Task Start(bool loadTank = false)
    {
        await Frames(90);
        Check(Order.ElapsedSeconds == 0 && Order.CargoIds.Count == 3, "three manifest items, loading untimed");
        if (loadTank) await HandleTank(true);
        Actor(1, world.Vehicle.ToGlobal(new(-2, 1.3f, -3.1f))); Actor(2, Pad);
        world.RequestStartOrder(Key(2)); Result(ResultCode.NotAuthorized);
        world.Vehicle.RequestSetDoor(Key(), 100, "driver", true, 0);
        world.Vehicle.RequestEnterSeat(Key(), 100, "driver");
        var key = Key(); world.RequestStartOrder(key); Result(ResultCode.Accepted);
        var first = Order.StartedAtTick; world.RequestStartOrder(key);
        Check(first != null && Order.StartedAtTick == first, "signing replay preserves start");
        world.RequestSelectRoute(Key(), "D-T", Route.RouteRevision); Result(ResultCode.RouteUnavailable);
        world.Vehicle.LinearVelocity = Vector3.Forward;
        world.RequestSelectRoute(Key(), "S-A", Route.RouteRevision); Result(ResultCode.VehicleMoving);
        world.Vehicle.LinearVelocity = Vector3.Zero;
        world.RequestEndOrder(Key(), Order.OrderId!); Result(ResultCode.InvalidState);
    }
    private async Task Drive(string next, bool useWheels = false)
    {
        string edge = Route.CurrentNodeId + "-" + next; uint rev = Route.RouteRevision;
        world.RequestSelectRoute(Key(2), edge, rev); Result(ResultCode.NotAuthorized);
        world.RequestSelectRoute(Key(), edge, rev); Result(ResultCode.Accepted);
        world.RequestCommitRoute(Key(), edge, rev); Result(ResultCode.StateChanged);
        world.RequestCommitRoute(Key(), edge, Route.RouteRevision); Result(ResultCode.Accepted);
        world.RequestSelectRoute(Key(), edge, Route.RouteRevision); Result(ResultCode.RouteUnavailable);
        if (useWheels)
        {
            for (int i = 0; i < 1500 && Route.CurrentNodeId != next; i++)
            {
                float remaining = world.Vehicle.GlobalPosition.DistanceTo(At(next));
                float speed = world.Vehicle.LinearVelocity.Length();
                var target = world.Vehicle.ToLocal(At(next));
                float steering = Mathf.Clamp(-Mathf.Atan2(target.X, -target.Z) * 2.5f, -1, 1);
                float throttle = speed > (remaining < 12 ? 2 : 6) ? -.25f : 1;
                world.Vehicle.SubmitDriveInput(Key(), 100, new(throttle, steering, false)); await Frames(1);
            }
            Check(Route.CurrentNodeId == next, $"wheel-driven {edge} position={world.Vehicle.GlobalPosition}");
        }
        else Place(world.Vehicle, At(next) + Vector3.Up * .1f);
        await Frames(80);
        Check(Route.CurrentNodeId == next, "locked edge arrived " + edge);
    }
    private async Task Escape()
    {
        var cage = world.Cargo.Bodies[200]; Actor(2, cage.GlobalPosition + Vector3.Back);
        world.Cargo.RequestSetCageDoor(Key(2), 200, true, 0);
        world.Cargo.EscapePolicy = () => true;
        await Frames(100);
        Check(!((ChickenCondition)world.Cargo.ReadCargo(200)!.Condition!).InCage, "actual chicken escaped original cage");
    }
    private async Task ChickenChoice()
    {
        await Escape();
        Place(world.Cargo.Bodies[200], Pad + Vector3.Up * .4f); await Frames(85);
        Check(!Order.DeliveredIds.Contains(200UL) && Order.ChickenDeliveryChoice == null, "empty cage alone pending");
        Place(world.Cargo.Bodies[200], world.Vehicle.ToGlobal(new(0, 1.25f, 1)));
        Place(world.Cargo.Bodies[201], Pad + Vector3.Up * .2f); await Frames(85);
        var choice = Order.ChickenDeliveryChoice!;
        Actor(2, Pad + Vector3.Up);
        world.RequestResolveChickenDeliveryChoice(Key(2), Order.OrderId!, 200, false, choice.Revision); Result(ResultCode.Accepted);
        await Frames(40); Check(Order.ChickenDeliveryChoice == null && Order.DeliveredIds.Count == 0, "cancel stays pending");
        Place(world.Cargo.Bodies[201], At("T") + new Vector3(2, .4f, 4)); await Frames(20);
        Place(world.Cargo.Bodies[201], Pad + Vector3.Up * .2f); await Frames(85);
        var revision = Order.ChickenDeliveryChoice!.Revision;
        Check(revision > choice.Revision, $"renewed choice cargo=200 old={choice.Revision} new={revision}");
        Actor(1, Pad + Vector3.Up);
        world.RequestResolveChickenDeliveryChoice(Key(1), Order.OrderId!, 200, true, choice.Revision); Result(ResultCode.StateChanged);
        var k = Key(2); world.RequestResolveChickenDeliveryChoice(k, Order.OrderId!, 200, true, revision); Result(ResultCode.Accepted);
        var receipt = last; world.RequestResolveChickenDeliveryChoice(k, Order.OrderId!, 200, true, revision);
        Check(receipt == last, "same choice receipt");
        world.RequestResolveChickenDeliveryChoice(Key(1), Order.OrderId!, 200, true, revision); Result(ResultCode.StateChanged);
        var state = world.Cargo.ReadCargo(200)!;
        Check(state.Status == CargoStatus.Delivered && ((ChickenCondition)state.Condition!).CageLeftInLevel &&
            world.Vehicle.ReadVehicle(100)!.LoadMassKg == 12, "chicken delivered, original physical cage still aboard (12 kg)");
        world.RequestEndOrder(Key(), Order.OrderId!); Result(ResultCode.Accepted);
        var pay = Order.Settlement!;
        Check(pay.PackagingFeeFen == 500 && Order.DeliveredIds.Count == 1 && Order.LostIds.Count == 2 &&
            events.Count(e => e.Kind == GameplayEventKind.CargoDelivered && e.Stamp.RoundEpoch == Order.Stamp.RoundEpoch) == 1,
            $"one chicken receipt, fee={pay.PackagingFeeFen} net={pay.NetPayFen}");
    }
    private async Task Complete()
    {
        foreach (var (id, x, y) in new[] { (200UL, -1.4f, .36f), (300UL, 0f, .38f), (400UL, 1.4f, .33f) })
            if (!Order.DeliveredIds.Contains(id)) Place(world.Cargo.Bodies[id], Pad + new Vector3(x, y, 0));
        await Frames(85);
        Check(Order.Phase == OrderPhase.Settled && Order.DeliveredIds.Count == 3 && Order.Settlement!.GrossFeeFen == 10000 &&
            Order.Settlement.PackagingFeeFen == 0, "full return locks all three lines; gross=10000 fee=0");
        var snapshot = Order; await Frames(40);
        Check(Order.ElapsedSeconds == snapshot.ElapsedSeconds && Order.Settlement == snapshot.Settlement, "clock and settlement frozen");
    }
    private async Task GelDelivery()
    {
        var tank = world.Cargo.Bodies[300];
        Place(tank, Pad + Vector3.Up * .42f); await Frames(8);
        var muzzle = Pad + new Vector3(0, .14f, 1.6f);
        Actor(2, muzzle);
        world.Cargo.RequestGrab(Key(2), 300, Vector3.Zero);
        Check(world.Cargo.ReadParticipants(300).Length == 1, "grabbed tank on pad");
        for (int i = 0; i < 45; i++)
        {
            world.Cargo.SubmitGripTarget(Key(2), 300, Pad + Vector3.Up * .40f, Quaternion.Identity); await Frames(1);
        }
        Check(!Order.DeliveredIds.Contains(300UL), "held cargo blocked");
        world.Cargo.RequestRelease(Key(2), 300); await Frames(8);
        // This test fixture allows gel on the receiving pad to exercise an external support.
        world.Gel.RegisterTarget(500, world.GetNode<StaticBody3D>("ReceivingPad"));
        world.Gel.RequestFireGel(new(Key(2), 22, muzzle, Vector3.Forward, 300, null, 0));
        var gel = world.Gel.ReadGelState();
        Check(gel.Connections.Any(c => c.EntityBId == 500) && gel.Connections.Any(c => c.EntityBId == 300), "real gel bridges tank and pad");
        await Frames(80);
        Check(!Order.DeliveredIds.Contains(300UL), "externally linked cargo blocked");
        world.Gel.DetachTarget(500, "FixtureReleased"); await Frames(100);
        Check(Order.DeliveredIds.Contains(300UL) && world.Gel.ReadGelState().Connections.Count == 0 &&
            world.Gel.ReadGelState().Blocks.Count == 1, "delivered tank leaves recoverable gel");
        var block = world.Gel.ReadGelState().Blocks.Single();
        Actor(2, block.Pose.PositionM + Vector3.Up);
        world.Gel.RequestRecoverGel(new(Key(2), 22, block.GelId, world.Gel.ReadGelState().Guns.Single().GunRevision));
        await Frames(30);
        Check(world.Gel.ReadGelState().Guns.Single().StoredUnits == 2 && world.Gel.Blocks.Count == 0, "post-delivery gel recovered");
        world.RequestEndOrder(Key(), Order.OrderId!); Result(ResultCode.Accepted);
    }
    public override async void _Ready()
    {
        try
        {
            var camera = new Camera3D { Position = new(72, 115, 23), Current = true }; AddChild(camera); camera.LookAt(new(0, 0, -55));
            AddChild(new DirectionalLight3D { RotationDegrees = new(-55, -25, 0) });
            world = new() { Players = () => actors.Values, DeadlineSeconds = 1, ScheduleIncidents = false, ConfigureGuns = g => g.RegisterGun(2, 22, Colors.Cyan) };
            AddChild(world); world.CommandResolved += r => last = r;
            world.GameplayEventRaised += e =>
            {
                events.Add(e);
                GD.Print($"EVENT {e}");
                if (e.Payload is OrderSettledPayload settled)
                    foreach (var line in settled.Settlement.CargoLines) GD.Print($"PAY {settled.OrderId} {line}");
            };
            Check(Route.Nodes.Count == 8 && Route.Edges.Count == 12, "eight nodes, twelve edges");
            foreach (var path in new[] { "ADT", "AET", "BDT", "BFT", "CET", "CFT" })
            {
                await Start(path == "BDT");
                if (path == "BDT") { Check(world.SetStolen(400, true) && world.SetStolen(400, false), "retrieved same stolen id"); }
                if (path == "BFT") Check(world.SetStolen(400, true), "unrecovered theft marked");
                foreach (char node in path) await Drive(node.ToString(), true);
                Check(Order.OvertimeSeconds > 0 && Order.Phase == OrderPhase.Unloading, "deadline passed, unloading still active");
                if (path is "ADT" or "CFT") await ChickenChoice();
                else if (path == "CET") await GelDelivery();
                else if (path == "BFT")
                {
                    Check(Order.LostIds.Contains(400UL), "unrecovered theft lost on arrival");
                    world.RequestEndOrder(Key(), Order.OrderId!); Result(ResultCode.Accepted);
                    Check(Order.Settlement!.NetPayFen == 0, "all lost, zero pay");
                }
                else
                {
                    if (path == "BDT")
                    {
                        Check(world.Vehicle.ReadVehicle(100)!.LoadMassKg == 12, "loaded tank reached T by wheels");
                        await HandleTank(false);
                    }
                    await Complete();
                }
                var oldKey = Key(); var oldCage = world.Cargo.Bodies[200];
                if (path == "ADT")
                {
                    world.RequestReset(Key()); Result(ResultCode.Accepted);
                    Check(((ChickenCondition)world.Cargo.ReadCargo(200)!.Condition!).InCage && !oldCage.IsInsideTree(), "retry restores preparation cage");
                }
                else Check(world.EnterNextLevel() && !oldCage.IsInsideTree(), "next level cleans previous bodies");
                world.RequestStartOrder(oldKey); Result(ResultCode.InvalidRound);
            }
            await Start(); await Drive("A"); await Drive("E");
            world.RequestConfirmCargoLost(Key(), 200); Result(ResultCode.InvalidState);
            Check(world.SetStolen(200, true), "stolen chicken recoverable before confirmation");
            world.RequestConfirmCargoLost(Key(), 200); Result(ResultCode.Accepted);
            world.RequestEndOrder(Key(), Order.OrderId!); Result(ResultCode.Accepted);
            Check(Order.LostIds.Count == 3 && Order.Settlement!.PackagingFeeFen == 0 && Order.Settlement.NetPayFen == 0,
                "service stop closes remaining items; lost chicken incurs no packaging fee");
            foreach (var (late, penalty) in new[] { (0, 0), (1, 2000), (30, 2000), (31, 4000), (65, 6000), (999, 8000) })
            {
                var pay = DeliveryAuthority.Calculate("formula", 720 + late, 720, new[] { new CargoSettlementLine(400, 10000, 1, CargoStatus.Delivered, 10000) }, 0);
                Check(pay.OvertimePenaltyFen == penalty && pay.NetPayFen == 10000 - penalty, $"late={late} penalty={penalty}");
            }
            var floor = DeliveryAuthority.Calculate("round", 720, 720, new[] { new CargoSettlementLine(400, 1, .5f, CargoStatus.Delivered, 1) }, 0);
            Check(floor.NetPayFen == 1 && DeliveryAuthority.Calculate("floor", 720, 720, floor.CargoLines.ToArray(), 500).NetPayFen == 0, "round final half fen and floor net pay");
            GD.Print("E04_OK branches=6 nodes=8"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
