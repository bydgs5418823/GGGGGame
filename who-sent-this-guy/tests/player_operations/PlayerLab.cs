using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.PlayerOperations.Tests;

public partial class PlayerLab : Node3D
{
    private const ulong Cage = MockServices.Cage, Chicken = MockServices.Chicken;
    private readonly Dictionary<ulong, StaticBody3D> targets = new();
    private Label mode = null!, grips = null!, inventory = null!, result = null!;
    private PlayerViewSettings viewSettings = null!;
    private Label hints = null!;
    private string controlsHint = "";
    private Vector2? lastPointer;
    private bool Looking => Input.MouseMode == Input.MouseModeEnum.ConfinedHidden;
    private readonly HashSet<Key> keys = new();
    private PlayerBody player = null!;
    private Node3D viewGun = null!;
    private CourierPose cageHandler = null!, henHandler = null!;
    private PlayerOperations tools = null!;
    private IPhysicsObjectService cargo = null!;
    private Node3D eye = null!;
    private uint epoch;
    private Scenario scenario;
    private ulong? hitId;
    private Vector3 hitLocal;
    private PhysicsRayQueryParameters3D aimRay = null!;
    private bool verify, verifyMovement, verifyGel;
    private float jumpBuffer;
    private bool releaseSent;
    private int frame;

    public override void _Ready()
    {
        player = GetNode<PlayerBody>("Player");
        eye = player.GetNode<Node3D>("Eye");
        aimRay = new() { Exclude = new() { player.GetRid() } };
        viewGun = player.Camera.GetNode<Node3D>("Gun");
        var heldGun = (Node3D)viewGun.Duplicate();
        heldGun.Transform = Transform3D.Identity;
        player.Model.ToolSocket.AddChild(heldGun);
        cageHandler = GetNode<CourierPose>("CageHandler/Courier");
        henHandler = GetNode<CourierPose>("HenHandler/Courier");
        BindTarget(Cage, GetNode<StaticBody3D>("Cage"));
        BindTarget(Chicken, GetNode<StaticBody3D>("Chicken"));
        var ui = new CanvasLayer();
        AddChild(ui);
        var hud = GD.Load<PackedScene>("res://tests/player_operations/DispatchHud.tscn").Instantiate<Control>();
        ui.AddChild(hud);
        hints = hud.GetNode<Label>("Keys/Hints");
        controlsHint = hints.Text;
        mode = hud.GetNode<Label>("Station/Mode");
        grips = hud.GetNode<Label>("Team/Grips");
        inventory = hud.GetNode<Label>("Tool/Inventory");
        result = hud.GetNode<Label>("Tool/Result");
        verify = OS.GetCmdlineUserArgs().Contains("--verify");
        verifyMovement = OS.GetCmdlineUserArgs().Contains("--verify-movement");
        verifyGel = OS.GetCmdlineUserArgs().Contains("--verify-gel");
        verify |= verifyMovement || verifyGel;
        viewSettings = hud.GetNode<PlayerViewSettings>("ViewSettings");
        viewSettings.Initialize(player, GetNode<DirectionalLight3D>("Sun"), () => SetMouseLook(true));
        if (!verify) SetMouseLook(GetWindow().HasFocus());
        Reset(Scenario.Normal);
    }
    private void BindTarget(ulong id, StaticBody3D node)
    {
        targets.Add(id, node);
        node.SetMeta("entity", (long)id);
    }
    private void Reset(Scenario next)
    {
        scenario = next;
        ClearMovementInput();
        player.Position = new(0, 0.02f, 2.8f);
        player.Velocity = Vector3.Zero;
        player.ResetView();
        targets[Cage].Position = new(0, 0.48f, -0.6f);
        targets[Chicken].Position = new(1.05f, 0.28f, 0);
        var mock = new MockServices(++epoch, next, id => targets[id]);
        BindServices(mock, mock, mock.NextKey, MockServices.Player);
        GD.Print($"Start {next}, round {epoch}");
    }

    private void BindServices(IPhysicsObjectService physics, IGelService gel, Func<CommandKey> nextKey, ulong playerId)
    {
        tools?.Dispose();
        cargo = physics;
        tools = new(physics, gel, nextKey, playerId, epoch);
        tools.SnapshotApplied += RenderBlocks;
        RenderBlocks(tools.State);
    }
    private void RenderBlocks(GelStateSnapshot state)
    {
        foreach (var id in targets.Keys.Where(id => id != Cage && id != Chicken && state.Blocks.All(b => b.GelId != id)).ToArray())
        {
            var old = targets[id];
            RemoveChild(old);
            old.QueueFree();
            targets.Remove(id);
        }
        foreach (var block in state.Blocks)
        {
            if (!targets.TryGetValue(block.GelId, out var node))
            {
                node = new StaticBody3D();
                var size = Vector3.One * 0.24f;
                node.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
                node.AddChild(new MeshInstance3D { Name = "BlockMesh", Mesh = new BoxMesh { Size = size },
                    MaterialOverride = new StandardMaterial3D() });
                AddChild(node);
                BindTarget(block.GelId, node);
            }
            var mesh = node.GetNode<MeshInstance3D>("BlockMesh");
            ((StandardMaterial3D)mesh.MaterialOverride).AlbedoColor = block.Color;
            node.GlobalTransform = new Transform3D(new Basis(block.Pose.Rotation), block.Pose.PositionM);
        }
    }
    private Vector3 Direction => -player.Camera.GlobalBasis.Z;
    private void Aim()
    {
        var origin = player.Camera.GlobalPosition;
        aimRay.From = origin;
        const float reach = 5f;
        aimRay.To = origin + Direction * (reach + origin.DistanceTo(eye.GlobalPosition));
        using var hit = GetWorld3D().DirectSpaceState.IntersectRay(aimRay);
        hitId = null;
        if (hit.Count == 0 || hit["collider"].AsGodotObject() is not Node3D node || !node.HasMeta("entity")) return;
        var point = hit["position"].AsVector3();
        if (point.DistanceSquaredTo(eye.GlobalPosition) > reach * reach) return;
        hitId = node.GetMeta("entity").AsUInt64();
        hitLocal = node.ToLocal(point);
    }
    private void Act(Key key)
    {
        switch (key)
        {
            case Key.Key1: Reset(Scenario.Normal); break;
            case Key.Key2: Reset(Scenario.FullGun); break;
            case Key.Key3: Reset(Scenario.Contested); break;
            case Key.Key4: Reset(Scenario.HeavyCargo); break;
            case Key.Space: jumpBuffer = 0.1f; releaseSent = false; break;
            case Key.V:
                if (player.ReadActiveContext() == CameraContextKind.FirstPerson)
                    player.EnterContext("seat-preview", CameraContextKind.ThirdPerson, 0);
                else player.ExitContext("seat-preview");
                break;
            case Key.E: tools.GrabOrRelease(Cage, hitId is Cage or Chicken ? hitId : null, hitLocal); break;
            case Key.Q: tools.ToggleGun(Cage); break;
            case Key.F: tools.Fire(player.Camera.GlobalPosition, Direction, hitId, hitId.HasValue ? hitLocal : null); break;
            case Key.R when hitId.HasValue && tools.State.Blocks.Any(b => b.GelId == hitId): tools.Recover(hitId.Value); break;
        }
    }
    private void SetMouseLook(bool active)
    {
        Input.MouseMode = active ? Input.MouseModeEnum.ConfinedHidden : Input.MouseModeEnum.Visible;
        lastPointer = null;
        viewSettings.Visible = !active;
        hints.Text = active ? controlsHint : "单击场景或按 Esc 返回游戏";
        if (!active) ClearMovementInput();
    }

    public override void _Input(InputEvent input)
    {
        if (verify || !Looking || input is not InputEventMouseMotion motion)
            return;

        // Streamed desktops can deliver absolute pointer coordinates as raw captured motion.
        // Use the difference between viewport positions for both physical and virtual mice.
        var viewport = GetViewport();
        var position = motion.Position;
        if (lastPointer is Vector2 previous)
            player.Look(viewport.GetScreenTransform().BasisXform(position - previous));
        lastPointer = position;
        var bounds = viewport.GetVisibleRect();
        if (!bounds.Grow(-2).HasPoint(position))
        {
            lastPointer = null;
            viewport.WarpMouse(bounds.GetCenter());
        }
        GetViewport().SetInputAsHandled();
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if (verify) return;
        if (input is InputEventKey { Echo: false } key)
        {
            if (key.Pressed && key.Keycode == Key.Escape)
            {
                SetMouseLook(!Looking);
                return;
            }
            if (key.Pressed && Looking) { if (keys.Add(key.Keycode)) Act(key.Keycode); }
            else keys.Remove(key.Keycode);
        }
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
        {
            if (!Looking) SetMouseLook(true);
            else Act(Key.F);
        }
    }
    public override void _Notification(int what)
    {
        if (what == NotificationWMWindowFocusOut && !verify && IsNodeReady()) SetMouseLook(false);
    }
    private void ClearMovementInput()
    {
        keys.Clear();
        jumpBuffer = 0;
        releaseSent = false;
    }

    private float ConsumeJump(float delta, ref GripParticipant? grip)
    {
        if (jumpBuffer <= 0) return 0;
        jumpBuffer -= delta;
        if (!player.IsOnFloor()) return 0;
        if (grip != null)
        {
            // The lab assigns the loose hen its own light mass. The snapshot describes the cage.
            float? mass = grip.TargetEntityId == Chicken ? 2f : cargo.ReadCargo(grip.CargoId)?.MassKg;
            if (mass == null) return 0;
            if (mass > 35f)
            {
                if (!releaseSent) tools.Release(grip);
                releaseSent = true;
                grip = tools.Held(grip.CargoId);
                if (grip != null) return 0;
            }
        }
        jumpBuffer = 0;
        return grip == null ? PlayerBody.JumpSpeed : PlayerBody.CarryJumpSpeed;
    }

    private int Down(Key k) => keys.Contains(k) ? 1 : 0;
    public override void _PhysicsProcess(double delta)
    {
        var localGrip = tools.Held(Cage);
        float jumpSpeed = ConsumeJump((float)delta, ref localGrip);
        var localPose = localGrip != null ? CourierPose.HandPose.Carry
            : tools.Armed ? CourierPose.HandPose.Aim : CourierPose.HandPose.Free;
        player.Move(new(Down(Key.D) - Down(Key.A), Down(Key.S) - Down(Key.W)), delta, localPose,
            keys.Contains(Key.Shift), jumpSpeed);
        if (localGrip is { } held)
            tools.MoveGrip(held, player.Camera.GlobalPosition + Direction * 1.6f, Quaternion.Identity);
        Aim();
        float dt = (float)delta;
        viewGun.Visible = tools.Armed && player.ReadActiveContext() == CameraContextKind.FirstPerson;
        var participants = cargo.ReadParticipants(Cage);
        cageHandler.UpdatePose(0, dt, participants.Any(p => p.PlayerId == 2 && p.TargetEntityId == Cage)
            ? CourierPose.HandPose.Carry : CourierPose.HandPose.Free);
        henHandler.UpdatePose(0, dt, participants.Any(p => p.PlayerId == 3 && p.TargetEntityId == Chicken)
            ? CourierPose.HandPose.Carry : CourierPose.HandPose.Free);
        string Crew(ulong id) => string.Join(" + ", participants.Where(p => p.TargetEntityId == id).Select(p => "P" + p.PlayerId));
        grips.Text = $"笼体 101    {Crew(Cage)}\n离笼鸡 102    {Crew(Chicken)}";
        string view = player.ReadActiveContext() == CameraContextKind.FirstPerson ? "第一人称" : "第三人称";
        string fixture = scenario switch { Scenario.FullGun => "满枪", Scenario.Contested => "抢收", Scenario.HeavyCargo => "重货", _ => "普通" };
        mode.Text = $"{fixture}模拟   /   {view}";
        string heldLabel = localGrip != null ? "抓持" : tools.Armed ? "凝胶枪" : "空手";
        var gun = tools.Gun;
        string stock = gun == null ? "等待枪状态" : $"{gun.StoredUnits}/{gun.CapacityUnits}";
        inventory.Text = $"{heldLabel}  ·  凝胶 {stock}";
        inventory.Modulate = gun?.Color ?? Colors.White;
        string feedback = tools.Feedback switch
        {
            "Ready" => "就绪", "Fired" => "已发射", "Recovered" => "已回收",
            "Release cargo first" => "请先松手", _ => tools.Feedback
        };
        result.Text = $"{feedback}    ·    目标 {hitId?.ToString() ?? "—"}    ·    连接 {tools.State.Connections.Count(c => c.IsActive)}";
        if (verifyGel) VerifyGel(++frame);
        else if (verifyMovement) VerifyMovement(++frame);
        else if (verify) Verify(++frame);
    }
    private void Point(Vector3 target) { player.Camera.LookAt(target); Aim(); }
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        GD.Print("PASS " + name);
    }
    private void Verify(int tick)
    {
        try
        {
            switch (tick)
            {
                case 10: keys.Add(Key.W); break;
                case 25:
                    keys.Remove(Key.W);
                    Check(player.Position.Z < 2.3f, "walk");
                    Act(Key.V); Check(player.ReadActiveContext() == CameraContextKind.ThirdPerson, "third person"); break;
                case 50: Act(Key.V); Check(player.ReadActiveContext() == CameraContextKind.FirstPerson, "first person"); break;
                case 70:
                    Point(targets[Cage].Position + Vector3.Right * 0.38f);
                    Act(Key.E);
                    Check(tools.Held(Cage)?.TargetEntityId == Cage && cargo.ReadParticipants(Cage).Count(p => p.TargetEntityId == Cage) == 2
                        && cargo.ReadParticipants(Cage).Single(p => p.TargetEntityId == Chicken).PlayerId == 3, "101=P2,P1 102=P3"); break;
                case 82:
                    Act(Key.V);
                    var leftGlove = player.Model.GetNode<Node3D>("ShoulderLeft/HandLeft");
                    var rightGlove = player.Model.GetNode<Node3D>("ShoulderRight/HandRight");
                    Check(player.Model.ToLocal(leftGlove.GlobalPosition).Z < -0.12f
                        && player.Model.ToLocal(rightGlove.GlobalPosition).Z < -0.12f
                        && !player.Model.ToolSocket.IsVisibleInTree() && inventory.Text.StartsWith("抓持"), "confirmed two-hand carry pose");
                    break;
                case 113: Act(Key.V); break;
                case 120: Act(Key.E); Check(tools.Held(Cage) == null && cargo.ReadParticipants(Cage).Length == 2, "release local only"); Act(Key.Q); break;
                case 135:
                    Point(targets[Cage].Position + Vector3.Right * 0.3f); Act(Key.F);
                    Check(tools.Feedback == "Fired" && tools.Gun?.StoredUnits == 1 && targets.ContainsKey(702), "fire"); break;
                case 148:
                    Check(viewGun.IsVisibleInTree() && !player.Model.ToolSocket.IsVisibleInTree(), "first-person tool only");
                    Act(Key.V);
                    break;
                case 162:
                    Check(!viewGun.IsVisibleInTree() && player.Model.ToolSocket.GetChild<Node3D>(0).IsVisibleInTree(),
                        "third-person equipped tool on glove");
                    break;
                case 184: Act(Key.V); break;
                case 195:
                    Point(targets[702].Position); Act(Key.R);
                    Check(tools.Feedback == "Recovered" && tools.Gun?.StoredUnits == 2 && !targets.ContainsKey(702), "recover"); break;
                case 255: Act(Key.Key2); Act(Key.Q); break;
                case 265:
                    Point(targets[701].Position); Act(Key.R);
                    Check(tools.Feedback == "GelGunFull" && tools.Gun?.StoredUnits == 3 && targets.ContainsKey(701), "full"); break;
                case 325: Act(Key.Key3); Act(Key.Q); break;
                case 335:
                    Point(targets[701].Position); Act(Key.R);
                    Check(tools.Feedback == "GelAlreadyRecovered" && tools.Gun?.StoredUnits == 2 && !targets.ContainsKey(701), "contested"); break;
                case 372: Act(Key.Key1); break;
                case 375:
                    Check(!viewGun.IsVisibleInTree() && !player.Model.ToolSocket.Visible
                        && player.Model.GetNode<Node3D>("ShoulderRight").Rotation.IsZeroApprox(), "reset clears tool and pose");
                    break;
                case 395: GD.Print("P1 PASS"); GetTree().Quit(); break;
            }
        }
        catch (Exception e) { GD.PushError("P1 FAIL " + e.Message); GetTree().Quit(1); }
    }
    public override void _ExitTree()
    {
        aimRay?.Dispose();
        tools?.Dispose();
        if (!verify) Input.MouseMode = Input.MouseModeEnum.Visible;
    }
}
