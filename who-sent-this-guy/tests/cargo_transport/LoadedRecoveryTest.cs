using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.DeliveryFlow;
using Godot;

namespace DeliveryGame.RecoveryTests;
public partial class LoadedRecoveryTest : Node3D
{
    private readonly Dictionary<ulong,PlayerSnapshot> players=new();
    private DeliveryAuthority world=null!;
    private ulong sequence;
    private CommandResolution? last;
    private CommandKey Key(ulong id=1) => new(1,id,++sequence,sequence);
    private void Actor(ulong id,Vector3 pos) => players[id]=new(id,world.ReadOrder().Stamp,new(pos,Quaternion.Identity,Vector3.Zero,Vector3.Zero,0),PlayerLifeState.Active,LocomotionMode.OnFoot,"standing",null,null,null,null,80);
    private async Task Frames(int n) { for(int i=0;i<n;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame); }
    private static void Check(bool ok,string label) { if(!ok) throw new InvalidOperationException(label); GD.Print("PASS "+label); }
    public override async void _Ready()
    {
        try
        {
            world=new DeliveryAuthority { Players=()=>players.Values,ScheduleIncidents=false, ConfigureGuns=g=>g.RegisterGun(2,22,Colors.Cyan) };
            AddChild(world); await Frames(90);
            var car=world.Vehicle; var tank=world.Cargo.Bodies[300];
            tank.GlobalPosition=car.ToGlobal(new(0,1.2f,2)); tank.LinearVelocity=Vector3.Zero;
            await Frames(90);
            Actor(2,tank.GlobalPosition+Vector3.Back+Vector3.Down*.35f);
            world.Gel.RequestFireGel(new(Key(2),22,players[2].Pose.PositionM,Vector3.Forward,300,null,0));
            foreach (var link in world.Gel.ReadGelState().Connections) GD.Print($"LINK {link}");
            Check(world.Gel.ReadGelState().Connections.Any(l=>l.EntityBId==300)
                && world.Gel.ReadGelState().Connections.Any(l=>l.EntityBId==100),"actual gel bridges loaded tank and vehicle floor");
            car.ApplyTorqueImpulse(Vector3.Back*22000);
            for(int i=0;i<240 && car.GlobalBasis.Y.Dot(Vector3.Up)>.3f;i++) await Frames(1);
            Check(car.GlobalBasis.Y.Dot(Vector3.Up)<.3f,"loaded car physically rolled");
            for(int i=0;i<600 && (car.LinearVelocity.Length()>.5 || car.AngularVelocity.Length()>.5);i++) await Frames(1);
            Check(car.GlobalBasis.Y.Dot(Vector3.Up)<.3f,"rolled car settled");
            Actor(1,car.GlobalPosition+Vector3.Up);
            car.CommandResolved+=r=>last=r;
            var relative=car.GlobalTransform.AffineInverse()*tank.GlobalTransform;
            var gelCount=world.Gel.ReadGelState().Connections.Count;
            car.RequestRoadsideRecovery(Key(),100);
            Check(last?.Code==ResultCode.Accepted,$"loaded recovery result {last}");
            Check(car.GlobalBasis.Y.Dot(Vector3.Up)>.99f && (car.ToLocal(tank.GlobalPosition)-relative.Origin).Length()<.01f,"tank moves with recovered car");
            Check(world.Gel.ReadGelState().Connections.Count==gelCount,"gel connections preserved");
            GD.Print("E07_LOADED_OK"); GetTree().Quit();
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
