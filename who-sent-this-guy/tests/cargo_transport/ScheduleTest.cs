using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DeliveryGame.Contracts;
using DeliveryGame.DeliveryFlow;
using Godot;

namespace DeliveryGame.IncidentTests;
public partial class ScheduleTest : Node3D
{
    private DeliveryAuthority world=null!;
    private readonly Dictionary<ulong,PlayerSnapshot> actors=new();
    private ulong seq;
    private CommandKey Key()=>new(1,1,++seq,seq);
    private async Task Frames(int n) { for(int i=0;i<n;i++) await ToSignal(GetTree(),SceneTree.SignalName.PhysicsFrame); }
    public override async void _Ready()
    {
        try
        {
            world=new DeliveryAuthority { Players=()=>actors.Values }; AddChild(world); await Frames(90);
            var car=world.Vehicle;
            var p=car.ToGlobal(new(-2,1.3f,-3.1f));
            actors[1]=new(1,car.Stamp,new(p,Quaternion.Identity,Vector3.Zero,Vector3.Zero,0),PlayerLifeState.Active,LocomotionMode.OnFoot,"standing",null,null,null,null,80);
            car.RequestSetDoor(Key(),100,"driver",true,0); car.RequestEnterSeat(Key(),100,"driver");
            world.RequestStartOrder(Key()); world.RequestSelectRoute(Key(),"S-B",0); world.RequestCommitRoute(Key(),"S-B",1);
            for(int i=0;i<900 && world.Incidents.ReadIncidents().Length==0;i++)
            { car.SubmitDriveInput(Key(),100,new(1,0,false)); await Frames(1); }
            var state=world.Incidents.ReadIncidents();
            if(state.Length!=1 || state[0].DefinitionId!="tornado" || state[0].Stage!=IncidentStage.Warn)
                throw new InvalidOperationException("risk-tag route did not start tornado warning");
            GD.Print($"E06_SCHEDULE_OK {state[0].DefinitionId} position={car.GlobalPosition}");
            GetTree().Quit();
        }
        catch(Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
