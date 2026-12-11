using System;
using System.Linq;
using Godot;

namespace DeliveryGame.PlayerOperations.Tests;

public partial class PlayerLab
{
    private float takeoffY, peakY, normalHeight;
    private bool sawLandingCompression, bufferedNearFloor, rebounded, hitCeiling;
    private StaticBody3D ceiling = null!;

    private void VerifyMovement(int tick)
    {
        try
        {
            peakY = Mathf.Max(peakY, player.Position.Y);
            sawLandingCompression |= player.IsOnFloor() && player.Model.Scale.Y < 0.98f;
            float speed = new Vector2(player.Velocity.X, player.Velocity.Z).Length();
            if (tick > 300 && tick < 395)
            {
                if (!bufferedNearFloor && !player.IsOnFloor() && player.Velocity.Y < -2 && player.Position.Y < 0.14f)
                {
                    Act(Key.Space);
                    bufferedNearFloor = true;
                }
                rebounded |= bufferedNearFloor && player.Velocity.Y > 3;
            }
            hitCeiling |= player.IsOnCeiling();
            switch (tick)
            {
                case 8:
                    Act(Key.V);
                    keys.Add(Key.D);
                    break;
                case 9: Check(speed > 0 && speed < 1, "gradual start"); break;
                case 28:
                    Check(Mathf.IsEqualApprox(speed, 4), "walking speed");
                    keys.Add(Key.S);
                    keys.Add(Key.Shift);
                    break;
                case 60:
                    Check(Mathf.IsEqualApprox(speed, 6) && player.Velocity.X > 3 && player.Velocity.Z > 3,
                        "diagonal sprint capped at 6 m/s");
                    StartJumpMeasurement();
                    break;
                case 65:
                    Check(!player.IsOnFloor() && player.Velocity.Y > 0, "running jump takes off");
                    keys.Clear();
                    break;
                case 80:
                    Check(speed > 5.9f, "airborne momentum");
                    Act(Key.Space);
                    break;
                case 82: Check(player.Velocity.Y < 1, "second airborne press cannot restart jump"); break;
                case 128:
                    normalHeight = peakY - takeoffY;
                    Check(player.IsOnFloor() && normalHeight > 0.72f && normalHeight < 0.92f && sawLandingCompression,
                        $"normal jump and landing ({normalHeight:F2} m)");
                    break;
                case 140:
                    Check(speed < 0.001f, "ground braking");
                    Reset(Scenario.Normal);
                    break;
                case 150:
                    GrabTestCage();
                    Act(Key.V);
                    StartJumpMeasurement();
                    break;
                case 195:
                    float lightHeight = peakY - takeoffY;
                    Check(player.IsOnFloor() && lightHeight > 0.3f && lightHeight < normalHeight - 0.2f
                        && tools.Held(Cage)?.TargetEntityId == Cage, $"low jump keeps light cargo ({lightHeight:F2} m)");
                    keys.Add(Key.D);
                    keys.Add(Key.Shift);
                    break;
                case 220:
                    Check(Mathf.IsEqualApprox(speed, 3), "carrying speed cap");
                    Reset(Scenario.HeavyCargo);
                    break;
                case 230:
                    GrabTestCage();
                    StartJumpMeasurement();
                    break;
                case 235:
                    var peers = cargo.ReadParticipants(Cage);
                    Check(!player.IsOnFloor() && tools.Held(Cage) == null
                        && peers.Any(p => p.PlayerId == 2 && p.TargetEntityId == Cage)
                        && peers.Any(p => p.PlayerId == 3 && p.TargetEntityId == Chicken), "heavy jump releases local grip only");
                    break;
                case 292:
                    Check(player.IsOnFloor() && Mathf.Abs(peakY - takeoffY - normalHeight) < 0.06f,
                        "heavy cargo released before full jump");
                    break;
                case 300: Act(Key.Space); break;
                case 410:
                    Check(rebounded && player.IsOnFloor(), "pre-landing press triggers one buffered jump");
                    ceiling = new StaticBody3D { Position = player.Position + Vector3.Up * 1.5f };
                    ceiling.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new(2, 0.1f, 2) } });
                    AddChild(ceiling);
                    break;
                case 420: StartJumpMeasurement(); break;
                case 470:
                    Check(hitCeiling && peakY - takeoffY < 0.28f && player.IsOnFloor(), "low ceiling blocks ascent");
                    ceiling.QueueFree();
                    GD.Print("MOVEMENT PASS");
                    GetTree().Quit();
                    break;
            }
        }
        catch (Exception e) { GD.PushError("MOVEMENT FAIL " + e.Message); GetTree().Quit(1); }
    }

    private void StartJumpMeasurement()
    {
        takeoffY = peakY = player.Position.Y;
        sawLandingCompression = false;
        Act(Key.Space);
    }

    private void GrabTestCage()
    {
        Point(targets[Cage].Position + Vector3.Right * 0.38f);
        Act(Key.E);
        Check(tools.Held(Cage)?.TargetEntityId == Cage, "cargo grabbed before jump");
    }
}
