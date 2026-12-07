using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.DeliveryFlow;
using Godot;

namespace DeliveryGame.IncidentTests;
public partial class RiderProtectionTest : Node3D
{
    private readonly Dictionary<ulong,PlayerSnapshot> actors=new();
    private DeliveryAuthority world=null!;
    private ulong seq;
    private CommandKey Key(ulong id=1)=>new(1,id,++seq,seq);
    private void Actor(ulong id,Vector3 p)=>actors[id]=new(id,world.ReadOrder().Stamp,new(p,Quaternion.Identity,Vector3.Zero,Vector3.Zero,0),PlayerLifeState.Active,LocomotionMode.OnFoot,"standing",null,null,null,null,80);
    private async Task Frames(int n) { for(int i=0;i<n;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame); }
    public override async void _Ready()
    {
        try
        {
            world=new DeliveryAuthority { Players=()=>actors.Values, ScheduleIncidents=false, ConfigureGuns=g=>g.RegisterGun(2,22,Colors.Cyan) };
            AddChild(world); await Frames(90);
            var car=world.Vehicle; var cargo=world.Cargo; var ball=cargo.Bodies[400];
            ball.GlobalPosition=car.ToGlobal(new(0,1.2f,3.3f)); await Frames(90);
            Actor(2,ball.GlobalPosition+Vector3.Back);
            world.Gel.RequestFireGel(new(Key(2),22,actors[2].Pose.PositionM,Vector3.Forward,400,null,0));
            if(cargo.ReadCargo(400)!.GelConnectionIds.Count==0) throw new InvalidOperationException("gel setup failed");
            Actor(1,car.ToGlobal(new(-2,1.3f,-3.1f)));
            car.RequestSetDoor(Key(),100,"driver",true,0); car.RequestEnterSeat(Key(),100,"driver");
            world.RequestStartOrder(Key());
            world.Incidents.WarnSeconds=.1f; world.Incidents.RecoverySeconds=.2f;
            if(!world.Incidents.Start("cow_rider",car.GlobalPosition)) throw new InvalidOperationException("start failed");
            await Frames(1250);
            var incident=world.Incidents.ReadIncidents().Single();
            if(incident.Stage!=IncidentStage.Resolved || cargo.ReadCargo(400)!.Status!=CargoStatus.Pending ||
                ((CowRiderState)incident.State!).TargetCargoId!=null || cargo.ReadCargo(400)!.GelConnectionIds.Count==0)
                throw new InvalidOperationException("gel-protected cargo stolen or destroyed");
            GD.Print("E06_GEL_PROTECTION_OK"); GetTree().Quit();
        }
        catch(Exception e){GD.PushError(e.ToString()); GetTree().Quit(1);}
    }
}
