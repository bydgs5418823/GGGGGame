using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.RecoveryTests;
public partial class DrivingRolloverTest : Node3D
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
            var road=new StaticBody3D();
            road.AddChild(new CollisionShape3D { Shape=new BoxShape3D { Size=new(40,.4f,40) }, Position=new(0,4,20) });
            road.AddChild(new CollisionShape3D { Shape=new BoxShape3D { Size=new(19f,.4f,50) }, Position=new(-10.5f,4,-25) });
            road.AddChild(new MeshInstance3D { Mesh=new BoxMesh { Size=new(40,.4f,40) }, Position=new(0,4,20) });
            road.AddChild(new MeshInstance3D { Mesh=new BoxMesh { Size=new(19f,.4f,50) }, Position=new(-10.5f,4,-25) });
            AddChild(road);
            var camera=new Camera3D { Position=new(19,14,12), Current=true }; AddChild(camera); camera.LookAt(new(0,3,0));
            AddChild(new DirectionalLight3D { RotationDegrees=new(-60,-30,0) });
            car=new VehicleAuthority { Position=new(0,4.3f,12), Players=()=>actors.Values }; AddChild(car); await Frames(90);
            if (car.GlobalBasis.Y.Dot(Vector3.Up)<.8f) throw new InvalidOperationException("vehicle overturned before driving");
            var p=car.ToGlobal(new(-2,1.3f,-3.1f)); actors[1]=new(1,car.Stamp,new(p,Quaternion.Identity,Vector3.Zero,Vector3.Zero,0),PlayerLifeState.Active,LocomotionMode.OnFoot,"standing",null,null,null,null,80);
            car.RequestSetDoor(Key(),100,"driver",true,0); car.RequestEnterSeat(Key(),100,"driver");
            var load=new RigidBody3D { Mass=200, Position=car.ToGlobal(new(.8f,2.7f,2)) };
            load.AddChild(new CollisionShape3D { Shape=new BoxShape3D { Size=Vector3.One*.5f } }); AddChild(load);
            load.AddChild(new MeshInstance3D { Mesh=new BoxMesh { Size=Vector3.One*.5f },
                MaterialOverride=new StandardMaterial3D { AlbedoColor=Colors.OrangeRed } });
            car.CargoBodies=()=>new[]{load};
            float lowest=1;
            var start=car.GlobalPosition;
            for(int i=0;i<1800;i++)
            {
                car.SubmitDriveInput(Key(),100,new(1,0,false)); await Frames(1);
                lowest=Math.Min(lowest,car.GlobalBasis.Y.Dot(Vector3.Up));
                if(lowest<.3f) break;
            }
            GD.Print($"DRIVING_ROLLOVER up={lowest} position={car.GlobalPosition} velocity={car.LinearVelocity}");
            if(lowest>=.3f || car.GlobalPosition.DistanceTo(start)<2 || car.GlobalPosition.Y < -1)
                throw new InvalidOperationException("driving with high offset load did not overturn on the test road");
            for(int i=0;i<900 && (car.LinearVelocity.Length()>.5f || car.AngularVelocity.Length()>.5f);i++) await Frames(1);
            GD.Print($"SETTLED up={car.GlobalBasis.Y.Dot(Vector3.Up)} position={car.GlobalPosition} speed={car.LinearVelocity.Length()}");
            if(car.GlobalBasis.Y.Dot(Vector3.Up)>=.3f || car.LinearVelocity.Length()>.5f || car.AngularVelocity.Length()>.5f)
                throw new InvalidOperationException("vehicle did not remain overturned and settle");
            GD.Print($"LOAD local={car.ToLocal(load.GlobalPosition)}");
            var localLoad=car.ToLocal(load.GlobalPosition);
            if(Math.Abs(localLoad.X)>1.4 || localLoad.Y<.7 || localLoad.Y>3.4 || localLoad.Z< -1.55 || localLoad.Z>4.25)
                throw new InvalidOperationException("load left the cargo bay");
            car.RecoveryGroup=()=>new[]{load};
            CommandResolution? recovery=null;
            car.CommandResolved += result=>recovery=result;
            car.RequestRoadsideRecovery(Key(),100);
            if(recovery?.Code!=ResultCode.Accepted || car.GlobalBasis.Y.Dot(Vector3.Up)<.99f ||
                car.ToLocal(load.GlobalPosition).DistanceTo(localLoad)>.01f)
                throw new InvalidOperationException($"loaded roadside recovery failed: {recovery}");
            var recovered=car.GlobalPosition;
            for(int i=0;i<240;i++) { car.SubmitDriveInput(Key(),100,new(1,0,false)); await Frames(1); }
            GD.Print($"RECOVERED start={recovered} end={car.GlobalPosition} up={car.GlobalBasis.Y.Dot(Vector3.Up)}");
            if(car.GlobalPosition.DistanceTo(recovered)<1 || car.GlobalBasis.Y.Dot(Vector3.Up)<.3f)
                throw new InvalidOperationException("recovered vehicle could not continue driving");
            GD.Print("E07_DRIVING_OK"); GetTree().Quit();
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
