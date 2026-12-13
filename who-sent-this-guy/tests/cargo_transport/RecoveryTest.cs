using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.Transport;
using Godot;

namespace DeliveryGame.RecoveryTests;
public partial class RecoveryTest : Node3D
{
    private VehicleAuthority car = null!;
    private readonly Dictionary<ulong, PlayerSnapshot> players = new();
    private CommandResolution? last;
    private ulong seq;
    private CommandKey Key() => new(1,1,++seq,seq);
    private async Task Frames(int count) { for (int i=0;i<count;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame); }
    private static void Check(bool condition,string label) { if(!condition) throw new InvalidOperationException(label); GD.Print("PASS "+label); }
    public override async void _Ready()
    {
        try
        {
            var ground=new StaticBody3D();
            ground.AddChild(new CollisionShape3D { Shape=new BoxShape3D { Size=new(80,.2f,80) }, Position=Vector3.Down*.1f });
            AddChild(ground);
            car=new VehicleAuthority { Players=()=>players.Values }; AddChild(car);
            car.CommandResolved+=r=>last=r;
            await Frames(90);
            var point=car.ToGlobal(new(-2,1.3f,-3.1f));
            players[1]=new(1,car.Stamp,new(point,Quaternion.Identity,Vector3.Zero,Vector3.Zero,0),PlayerLifeState.Active,LocomotionMode.OnFoot,"standing",null,null,null,null,80);
            car.RequestRoadsideRecovery(Key(),100);
            Check(last?.Code==ResultCode.InvalidState,"upright vehicle cannot recover");
            car.ApplyTorqueImpulse(Vector3.Back * 22000);
            for(int i=0;i<240 && car.GlobalBasis.Y.Dot(Vector3.Up)>.3f;i++) await Frames(1);
            Check(car.GlobalBasis.Y.Dot(Vector3.Up)<.3f,"physical impulse produces rollover");
            for(int i=0;i<600 && (car.LinearVelocity.Length()>.5 || car.AngularVelocity.Length()>.5);i++) await Frames(1);
            Check(car.GlobalBasis.Y.Dot(Vector3.Up)<.3f,"overturned car settled");
            car.RequestRoadsideRecovery(Key(),100);
            Check(last?.Code==ResultCode.Accepted && car.GlobalBasis.Y.Dot(Vector3.Up)>.99f,"single player rights empty car");
            await Frames(120);
            Check(car.GlobalBasis.Y.Dot(Vector3.Up)>.9f,"recovered car remains upright");
            GD.Print("E07_EMPTY_OK"); GetTree().Quit();
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
