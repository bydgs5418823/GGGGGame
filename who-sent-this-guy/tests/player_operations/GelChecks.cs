using System;
using System.Linq;
using Godot;
using DeliveryGame.Contracts;

namespace DeliveryGame.PlayerOperations.Tests;

public partial class PlayerLab
{
    private Vector3 cageStart, playerStart;
    private int lastDelta;
    private void RecordDelta(GelCommandResult result) => lastDelta = result.UnitsDelta;

    private void CheckPersonD()
    {
        var greybox = GD.Load<PackedScene>("res://greybox/scale_validation.tscn").Instantiate();
        try
        {
            var person = greybox.GetNode<Node3D>("PersonD");
            var reference = person.GetNode<CollisionShape3D>("Collision");
            var collider = player.GetNode<CollisionShape3D>("Collider");
            var original = (CapsuleShape3D)reference.Shape;
            var current = (CapsuleShape3D)collider.Shape;
            Check(Mathf.IsEqualApprox(current.Height, original.Height) && Mathf.IsEqualApprox(current.Radius, original.Radius)
                && collider.Position.IsEqualApprox(reference.Position)
                && player.GetNode<Node3D>("Eye").Position.IsEqualApprox(person.GetNode<Node3D>("EyePoint").Position),
                $"PersonD standing capsule {current.Height:F2} x {2 * current.Radius:F2} m and eye {player.GetNode<Node3D>("Eye").Position.Y:F2} m");
        }
        finally { greybox.Free(); }
    }

    private void VerifyGel(int tick)
    {
        try
        {
            switch (tick)
            {
                case 8:
                    CheckPersonD();
                    // Start a fresh fixture with a result listener independent of the player's HUD.
                    var fixture = new MockServices(++epoch, Scenario.Normal, id => targets[id]);
                    fixture.GelCommandResolved += RecordDelta;
                    BindServices(fixture, fixture, fixture.NextKey, MockServices.Player);
                    cageStart = targets[Cage].GlobalPosition;
                    playerStart = player.GlobalPosition;
                    Act(Key.Q);
                    Point(cageStart + Vector3.Right * 0.32f);
                    Act(Key.F);
                    Check(lastDelta == -1 && tools.Gun?.StoredUnits == 1 && targets.ContainsKey(702)
                        && tools.Held(Cage) == null && cargo.ReadParticipants(Cage).Length == 2, "fire creates a block and spends one unit only");
                    keys.Add(Key.A);
                    break;
                case 32:
                    keys.Clear();
                    Check(player.GlobalPosition.DistanceTo(playerStart) > 0.6f
                        && targets[Cage].GlobalPosition.IsEqualApprox(cageStart)
                        && inventory.Text.Contains("1/3"), "player walks away while cage stays and confirmed stock reads 1/3");
                    Act(Key.E);
                    Act(Key.Q);
                    Point(targets[Chicken].GlobalPosition);
                    Act(Key.E);
                    Check(tools.Held(Cage)?.TargetEntityId == Chicken
                        && cargo.ReadParticipants(Cage).Count(p => p.TargetEntityId == Chicken) == 2, "loose hen has its own grab target");
                    Act(Key.E);
                    Act(Key.Q);
                    Check(targets.ContainsKey(702) && cargo.ReadParticipants(Cage).Length == 2,
                        "grab, local release and tool switch preserve the gel and both peers");
                    Point(targets[Chicken].GlobalPosition);
                    Act(Key.F);
                    Check(targets.ContainsKey(702) && targets.ContainsKey(703) && tools.Gun?.StoredUnits == 0,
                        "second shot leaves both independent blocks");
                    Act(Key.F);
                    Check(lastDelta == 0 && tools.Feedback == "GelGunEmpty" && tools.State.Blocks.Count == 3, "empty gun refuses fire");
                    break;
                case 36:
                    Check(inventory.Text.Contains("0/3") && result.Text.Contains("GelGunEmpty"), "HUD shows confirmed empty rejection");
                    Point(targets[702].GlobalPosition);
                    Act(Key.R);
                    Check(lastDelta == 1 && tools.Gun?.StoredUnits == 1 && !targets.ContainsKey(702)
                        && targets.ContainsKey(701) && targets.ContainsKey(703)
                        && tools.State.Connections.All(c => c.EntityAId != 702 && c.EntityBId != 702)
                        && tools.State.Connections.Count == 2, "targeted recovery removes only its block and link");
                    Reset(Scenario.FullGun);
                    Act(Key.Q);
                    break;
                case 42:
                    Point(targets[701].GlobalPosition);
                    Act(Key.R);
                    Check(tools.Feedback == "GelGunFull" && tools.State.Connections.Count == 1 && targets.ContainsKey(701),
                        "full gun preserves foreign block and connection");
                    Point(targets[Cage].GlobalPosition + Vector3.Right * 0.4f);
                    Act(Key.F);
                    Point(targets[701].GlobalPosition);
                    Act(Key.R);
                    Check(tools.Feedback == "Recovered" && tools.Gun?.StoredUnits == 3 && targets.ContainsKey(702),
                        "foreign block refunds the recovering gun");
                    break;
                case 46:
                    Point(targets[702].GlobalPosition);
                    Act(Key.R);
                    Check(tools.Feedback == "GelGunFull" && tools.Gun?.StoredUnits == 3
                        && tools.State.Blocks.Single().GelId == 702 && tools.State.Connections.Single().EntityAId == 702,
                        "full gun also preserves own block and connection");
                    Reset(Scenario.Contested);
                    Act(Key.Q);
                    break;
                case 52:
                    Point(targets[701].GlobalPosition);
                    Act(Key.R);
                    Check(tools.Feedback == "GelAlreadyRecovered" && tools.Gun?.StoredUnits == 2
                        && tools.State.Blocks.Count == 0 && tools.State.Connections.Count == 0, "scripted rival wins with no local refund");
                    VerifyMockReplay();
                    VerifyInjectedServices();
                    break;
                case 54:
                    Check(inventory.Text.Contains("4/7") && result.Text.Contains("已回收") && result.Text.Contains("连接 0"),
                        "substitute HUD renders latest absolute stock, links and feedback together");
                    GD.Print("GEL P1 PASS");
                    GetTree().Quit();
                    break;
            }
        }
        catch (Exception e) { GD.PushError("GEL P1 FAIL " + e); GetTree().Quit(1); }
    }

    private void VerifyMockReplay()
    {
        var service = new MockServices(epoch, Scenario.Normal, id => targets[id], capacity: 5, initialUnits: 1);
        GelCommandResult? answer = null;
        service.GelCommandResolved += r => answer = r;
        var gun = service.ReadGelState().Guns.Single();
        var fire = new GelFireRequest(service.NextKey(), gun.GunId, player.Camera.GlobalPosition, Direction,
            Cage, Vector3.Zero, gun.GunRevision);
        service.RequestFireGel(fire);
        var first = answer!;
        service.RequestFireGel(fire);
        Check(answer == first && first.UnitsDelta == -1 && service.ReadGelState().Blocks.Count == 2
            && first.Gun?.StoredUnits == 0, "same fire key returns original result without spawning twice");
        var recover = new GelRecoverRequest(service.NextKey(), gun.GunId, first.GelId!.Value, first.Gun!.GunRevision);
        service.RequestRecoverGel(recover);
        var refund = answer!;
        service.RequestRecoverGel(recover);
        Check(answer == refund && refund.UnitsDelta == 1 && service.ReadGelState().Guns.Single().StoredUnits == 1
            && service.ReadGelState().Connections.Single().EntityAId == 701, "same recovery key gives exactly one refund");
    }

    private void VerifyInjectedServices()
    {
        const ulong actor = 9;
        var probe = new PlayerServiceProbe(epoch, cargo);
        ulong serial = 100;
        BindServices(probe, probe, () => new(epoch, actor, ++serial, 0), actor);
        Act(Key.Q);
        Act(Key.F);
        Check(tools.Gun == null && probe.Trace.Count == 0, "wait for first local gun snapshot");
        var gun = new GelGunSnapshot(91, actor, 7, 4, 0, Colors.Green, 10);
        var isolated = new GelBlockSnapshot(77, 91, Colors.Green,
            new(new Vector3(-1, 1, 0), Quaternion.Identity, Vector3.Zero, Vector3.Zero, 1), Array.Empty<ulong>());
        var initial = probe.ReadGelState() with { Guns = new[] { gun }, Blocks = new[] { isolated } };
        probe.Publish(initial);
        Check(targets[77].GlobalPosition.IsEqualApprox(isolated.Pose.PositionM), "snapshot renders unattached block with arbitrary ID");
        hitId = 77;
        hitLocal = new(0, 0, 0.12f);
        Act(Key.F);
        var fire = probe.Shot!;
        Check(fire.GunId == 91 && fire.ExpectedGunRevision == 10 && fire.Key.PlayerId == actor
            && fire.TargetEntityId == 77 && fire.HitLocalPointM == hitLocal && fire.AimDirectionWorld.IsNormalized(),
            "actual hit ID and local point forwarded even on gel");
        Act(Key.E);
        Act(Key.Q);
        Point(targets[Cage].GlobalPosition + Vector3.Right * 0.32f);
        Act(Key.E);
        var held = tools.Held(Cage)!;
        tools.MoveGrip(held, targets[Cage].ToGlobal(held.LocalPointM), Quaternion.Identity);
        var firedGun = gun with { StoredUnits = 3, GunRevision = 11 };
        var fired = initial with {
            Stamp = new(epoch, 10, 2), Guns = new[] { firedGun },
            Blocks = new[] { isolated with { ConnectionIds = new ulong[] { 7001, 7002 } } },
            Connections = new GelConnectionSnapshot[] {
                new(7001, Cage, 77, Vector3.Zero, Vector3.Zero, true, 1),
                new(7002, 77, 999, Vector3.Zero, Vector3.Zero, true, 1) }
        };
        var fireResult = new GelCommandResult(new(fire.Key, ResultCode.Accepted, 77, fired.Stamp, null), 77, firedGun, -1);
        probe.Deliver(fireResult);
        Check(tools.Gun?.StoredUnits == 4 && tools.Feedback == "Firing...", "early result waits for matching world snapshot");
        probe.Publish(fired);
        Check(tools.Feedback == "Fired" && tools.Gun?.StoredUnits == 3 && tools.State.Connections.Count == 2
            && tools.Held(Cage) == held, "late shot confirmation keeps normal grip and both reported links");

        // A remote recovery while the player is holding cargo cannot release the grip.
        var removed = fired with { Stamp = new(epoch, 11, 3), Blocks = Array.Empty<GelBlockSnapshot>(),
            Connections = Array.Empty<GelConnectionSnapshot>() };
        probe.Publish(removed);
        Check(!targets.ContainsKey(77) && tools.Held(Cage) == held, "remote disappearance has no release side effect");
        Act(Key.E);
        Act(Key.Q);
        var respawn = removed with { Stamp = new(epoch, 12, 4), Blocks = new[] { isolated } };
        probe.Publish(respawn);
        hitId = 77;
        Act(Key.R);
        var refused = probe.Recovery!;
        probe.Deliver(new(new(refused.Key, ResultCode.OutOfReach, 77, respawn.Stamp, null), 77, firedGun, 0));
        Check(tools.Feedback == "OutOfReach" && tools.Gun?.StoredUnits == 3 && targets.ContainsKey(77),
            "substitute rejection surfaces its reason and preserves the block");
        Act(Key.R);
        var recover = probe.Recovery!;
        Check(recover.TargetGelId == 77 && recover.GunId == 91 && recover.ExpectedGunRevision == 11,
            "recover uses selected gel and confirmed revision");
        var recoveredGun = firedGun with { StoredUnits = 4, GunRevision = 12 };
        var recovered = removed with { Stamp = new(epoch, 13, 5), Guns = new[] { recoveredGun } };
        var recoveredResult = new GelCommandResult(new(recover.Key, ResultCode.Accepted, 77, recovered.Stamp, null), 77, recoveredGun, 1);
        probe.Publish(recovered);
        probe.Deliver(recoveredResult);
        probe.Deliver(recoveredResult);
        probe.Deliver(fireResult);
        probe.Publish(fired);
        probe.Publish(initial with { Stamp = new(epoch - 1, 100, 100) });
        Check(tools.Gun?.StoredUnits == 4 && tools.State.Stamp == recovered.Stamp && !targets.ContainsKey(77)
            && tools.Feedback == "Recovered", "duplicate and older confirmations cannot roll back stock, world or feedback");
        string calls = string.Join(", ", probe.Trace);
        Check(calls == "Fire, Grab, MoveGrip, Release, Recover, Recover", "injected request trace: " + calls);
    }
}
