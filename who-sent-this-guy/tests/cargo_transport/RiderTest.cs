using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.DeliveryFlow;
using Godot;

namespace DeliveryGame.IncidentTests;
public partial class RiderTest : Node3D
{
    private async Task Frames(int n) { for(int i=0;i<n;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame); }
    private static void Check(bool ok,string label) { if(!ok) throw new InvalidOperationException(label); GD.Print("PASS "+label); }
    public override async void _Ready()
    {
        try
        {
            var camera=new Camera3D { Position=new(13,9,15), Current=true }; AddChild(camera); camera.LookAt(Vector3.Zero);
            AddChild(new DirectionalLight3D { RotationDegrees=new(-60,-30,0) });
            var actors=new Dictionary<ulong,PlayerSnapshot>();
            var world=new DeliveryAuthority { ScheduleIncidents=false, Players=()=>actors.Values }; AddChild(world); await Frames(90);
            var car=world.Vehicle; var cargo=world.Cargo; var incidents=world.Incidents;
            var pos=car.ToGlobal(new(-2,1.3f,-3.1f));
            actors[1]=new(1,car.Stamp,new(pos,Quaternion.Identity,Vector3.Zero,Vector3.Zero,0),PlayerLifeState.Active,LocomotionMode.OnFoot,"standing",null,null,null,null,80);
            car.RequestSetDoor(new(1,1,1,1),100,"driver",true,0);
            car.RequestEnterSeat(new(1,1,2,2),100,"driver");
            world.RequestStartOrder(new(1,1,3,3));
            var ball=cargo.Bodies[400];
            ball.GlobalPosition=car.ToGlobal(new(0,1.3f,3.3f));
            ball.LinearVelocity=Vector3.Zero;
            await Frames(90);
            incidents.WarnSeconds=.1f; incidents.ActiveSeconds=18; incidents.RecoverySeconds=.2f;
            Check(incidents.Start("cow_rider",car.GlobalPosition),"rider started");
            bool attempted=false, opened=false;
            for(int i=0;i<2100;i++)
            {
                await Frames(1);
                var state=(CowRiderState)incidents.ReadIncidents()[0].State!;
                attempted |= state.AttemptStage=="TryingLatch";
                opened |= car.ReadVehicle(100)!.Doors.Where(d=>d.DoorId.StartsWith("rear")).All(d=>d.Open);
                if(incidents.ReadIncidents()[0].Stage==IncidentStage.Resolved) break;
            }
            GD.Print($"RIDER attempted={attempted} opened={opened} state={incidents.ReadIncidents()[0]} ball={ball.GlobalPosition}");
            Check(attempted,"rider physically approaches latch");
            Check(opened,"rider opens latch and doors after delay");
            Check(cargo.ReadCargo(400)!.Status==CargoStatus.StolenRecoverable,"rider actually drags loose cargo out and confirms theft");
            GD.Print("RIDER_TEST_OK"); GetTree().Quit();
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
