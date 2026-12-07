using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.DeliveryFlow;
using Godot;

namespace DeliveryGame.CheckpointTests;
public partial class CheckpointTest : Node3D
{
    private readonly Dictionary<ulong,PlayerSnapshot> players=new();
    private DeliveryAuthority world=null!;
    private ulong sequence;
    private CommandResolution? last;
    private CommandKey Key(ulong id=1) => world.CommandKeys.Create(id,++sequence);
    private void Actor(ulong id,Vector3 pos) => players[id]=new(id,world.ReadOrder().Stamp,new(pos,Quaternion.Identity,Vector3.Zero,Vector3.Zero,0),PlayerLifeState.Active,LocomotionMode.OnFoot,"standing",null,null,null,null,80);
    private async Task Frames(int n) { for(int i=0;i<n;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame); }
    private static void Check(bool ok,string label) { if(!ok) throw new InvalidOperationException(label); GD.Print("PASS "+label); }
    public override async void _Ready()
    {
        try
        {
            world=new DeliveryAuthority { Players=()=>players.Values,ScheduleIncidents=false,
                ConfigureGuns=g=>g.RegisterGun(2,22,Colors.Cyan),
                RestorePlayers=p=> { players.Clear(); foreach(var actor in p) players[actor.PlayerId]=actor; } };
            AddChild(world); world.CommandResolved+=r=>last=r; await Frames(90);
            var ball=world.Cargo.Bodies[400]; var before=ball.GlobalPosition;
            Actor(2,before+Vector3.Back*1.5f);
            world.Gel.RequestFireGel(new(Key(2),22,players[2].Pose.PositionM,Vector3.Forward,400,null,0));
            var gel=world.Gel.ReadGelState();
            Check(gel.Blocks.Count==1 && gel.Connections.Count>0 && gel.Guns.Single().StoredUnits==1,"prepared real gel and stock");
            Actor(1,world.Vehicle.ToGlobal(new(-2,1.3f,-3.1f)));
            world.Vehicle.RequestSetDoor(Key(),100,"driver",true,0);
            world.Vehicle.RequestEnterSeat(Key(),100,"driver");
            world.RequestStartOrder(Key()); Check(last?.Code==ResultCode.Accepted,"start saves preparation");
            var savedBall=world.Cargo.Bodies[400].GlobalTransform;
            var savedBlock=world.Gel.ReadGelState().Blocks.Single().GelId;
            world.Cargo.Bodies[400].GlobalPosition+=Vector3.Right*10;
            players[2]=players[2] with { LifeState=PlayerLifeState.Disconnected };
            var old=Key(); world.RequestReset(Key());
            Check(last?.Code==ResultCode.Accepted,"reset accepted");
            Check(world.Cargo.Bodies[400].GlobalTransform==savedBall,"cargo transform restored");
            var after=world.Gel.ReadGelState();
            Check(after.Blocks.Single().GelId==savedBlock && after.Connections.Count==gel.Connections.Count && after.Guns.Single().StoredUnits==1,"gel block links and inventory restored");
            Check(players[2].LifeState==PlayerLifeState.Active,"player snapshot restored through host callback");
            world.RequestStartOrder(old); Check(last?.Code==ResultCode.InvalidRound,"old round rejected");
            GD.Print("E07_CHECKPOINT_OK"); GetTree().Quit();
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
