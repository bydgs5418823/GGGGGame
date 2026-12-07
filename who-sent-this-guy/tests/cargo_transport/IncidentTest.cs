using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.DeliveryFlow;
using Godot;

namespace DeliveryGame.IncidentTests;
public partial class IncidentTest : Node3D
{
    private DeliveryAuthority world = null!;
    private readonly List<GameplayEvent> events = new();
    private async Task Frames(int n) { for (int i=0;i<n;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame); }
    private static void Check(bool pass,string label) { if (!pass) throw new InvalidOperationException(label); GD.Print("PASS "+label); }
    public override async void _Ready()
    {
        try
        {
            var camera=new Camera3D { Position=new(13,9,15), Current=true }; AddChild(camera); camera.LookAt(Vector3.Zero);
            AddChild(new DirectionalLight3D { RotationDegrees=new(-60,-30,0) });
            world = new DeliveryAuthority(); AddChild(world); await Frames(90);
            var incidents=world.Incidents; var car=world.Vehicle;
            incidents.WarnSeconds=.2f; incidents.ActiveSeconds=1; incidents.RecoverySeconds=.3f; incidents.CooldownSeconds=0;
            incidents.GameplayEventRaised+=events.Add;
            float mass=car.Mass;
            Check(incidents.Start("ufo",car.GlobalPosition), "UFO warning starts");
            await Frames(20);
            Check(incidents.ReadIncidents()[0].Stage==IncidentStage.Active, "UFO enters active stage");
            float baseline=car.GlobalPosition.Y;
            await Frames(40);
            Check(car.Mass==mass && car.GlobalPosition.Y>baseline+.01f, $"UFO raises vehicle without altering mass y={car.GlobalPosition.Y}");
            await Frames(60);
            Check(incidents.ReadIncidents()[0].Stage==IncidentStage.Resolved && incidents.GetChildCount()==0,"UFO ends and removes cow");
            car.GlobalPosition=Vector3.Up*.3f; car.LinearVelocity=car.AngularVelocity=Vector3.Zero; await Frames(60);
            Check(incidents.Start("tornado",car.GlobalPosition), "tornado warning starts");
            await Frames(20); float x=car.GlobalPosition.X; await Frames(40);
            Check(car.GlobalPosition.X>x+.05f,$"wind moves vehicle x={car.GlobalPosition.X-x}");
            incidents.Cancel();
            Check(incidents.ReadIncidents()[0].Stage==IncidentStage.Resolved && incidents.GetChildCount()==0,"cancel clears event");
            Check(events.Any(e=>e.Kind==GameplayEventKind.IncidentWarned) &&
                events.Any(e=>e.Kind==GameplayEventKind.IncidentStageChanged) &&
                events.Count(e=>e.Kind==GameplayEventKind.IncidentResolved)==2,"event lifecycle emitted");
            Check(incidents.Start("cow_rider",car.GlobalPosition),"rider starts");
            await Frames(25);
            Check(incidents.ReadIncidents()[0].State is CowRiderState,"rider snapshot available");
            incidents.Cancel();
            GD.Print("E06_PHYSICS_OK"); GetTree().Quit();
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
