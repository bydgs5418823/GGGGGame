using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.RecoveryTests;
public partial class RampStuckTest : Node3D
{
    private VehicleAuthority car=null!;
    private readonly Dictionary<ulong,PlayerSnapshot> actors=new();
    private ulong request;
    private CommandKey Key()=>new(1,1,++request,request);
    private async Task Frames(int n) { for(int i=0;i<n;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame); }
    public override async void _Ready()
    {
        try
        {
            var ground=new StaticBody3D();
            ground.AddChild(new CollisionShape3D { Shape=new BoxShape3D { Size=new(500,.2f,500) }, Position=Vector3.Down*.1f }); AddChild(ground);
            var wedge=new StaticBody3D();
            wedge.AddChild(new CollisionShape3D { Shape=new ConvexPolygonShape3D { Points=new[] {
                new Vector3(.6f,0,-10),new Vector3(1.8f,0,-10),new Vector3(.6f,0,-60),
                new Vector3(1.8f,0,-60),new Vector3(.6f,3,-60),new Vector3(1.8f,3,-60) } } });
            AddChild(wedge);
            car=new VehicleAuthority { Position=new(0,.1f,12), Players=()=>actors.Values }; AddChild(car); await Frames(90);
            if (car.GlobalBasis.Y.Dot(Vector3.Up)<.8f) throw new InvalidOperationException("vehicle overturned before driving");
            var p=car.ToGlobal(new(-2,1.3f,-3.1f)); actors[1]=new(1,car.Stamp,new(p,Quaternion.Identity,Vector3.Zero,Vector3.Zero,0),PlayerLifeState.Active,LocomotionMode.OnFoot,"standing",null,null,null,null,80);
            car.RequestSetDoor(Key(),100,"driver",true,0); car.RequestEnterSeat(Key(),100,"driver");
            var load=new RigidBody3D { Mass=200, Position=car.ToGlobal(new(.8f,2.7f,2)) };
            load.AddChild(new CollisionShape3D { Shape=new BoxShape3D { Size=Vector3.One*.5f } }); AddChild(load);
            car.CargoBodies=()=>new[]{load};
            car.RecoveryGroup=()=>new[]{load};
            for(int i=0;i<360;i++) { car.SubmitDriveInput(Key(),100,new(1,0,true)); await Frames(1); }
            if(car.ReadVehicle(100)!.RecoveryAvailable) throw new InvalidOperationException("handbrake incorrectly reported as stuck");
            float lowest=1;
            var start=car.GlobalPosition;
            for(int i=0;i<1800;i++)
            {
                car.SubmitDriveInput(Key(),100,new(1,0,false)); await Frames(1);
                lowest=Math.Min(lowest,car.GlobalBasis.Y.Dot(Vector3.Up));
                if(lowest<.3f) break;
            }
            foreach (var wheel in car.GetChildren().OfType<VehicleWheel3D>()) GD.Print($"WHEEL position={wheel.Position} contact={wheel.IsInContact()} skid={wheel.GetSkidinfo()} rpm={wheel.GetRpm()}");
            GD.Print($"DRIVING_ROLLOVER up={lowest} position={car.GlobalPosition} velocity={car.LinearVelocity}");
            var stuck=car.ReadVehicle(100)!;
            if(stuck.Pose.PositionM.DistanceTo(start)<2 || stuck.SpeedMps>.15f || !stuck.RecoveryAvailable || stuck.RecoveryReasonKey!="Stuck")
                throw new InvalidOperationException("original slope did not trigger stuck recovery");
            var relative=car.ToLocal(load.GlobalPosition);
            CommandResolution? result=null; car.CommandResolved+=r=>result=r;
            car.RequestRoadsideRecovery(Key(),100);
            if(result?.Code!=ResultCode.Accepted || car.ToLocal(load.GlobalPosition).DistanceTo(relative)>.01f)
                throw new InvalidOperationException($"stuck recovery failed: {result}");
            var recovered=car.GlobalPosition;
            for(int i=0;i<240;i++) { car.SubmitDriveInput(Key(),100,new(1,0,false)); await Frames(1); }
            GD.Print($"STUCK_RECOVERED start={recovered} end={car.GlobalPosition} up={car.GlobalBasis.Y.Dot(Vector3.Up)}");
            if(car.GlobalPosition.DistanceTo(recovered)<1) throw new InvalidOperationException("vehicle could not continue driving");
            GD.Print("E07_STUCK_OK"); GetTree().Quit();
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
