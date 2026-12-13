using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.Transport;

public partial class GelAuthority : Node3D, IGelService
{
    public Func<IEnumerable<PlayerSnapshot>> Players { get; set; } = () => Array.Empty<PlayerSnapshot>();
    public float RangeM { get; set; } = 8;
    public int BlockBudget { get; set; } = 24;
    public int LinkBudget { get; set; } = 48;
    public int LinksPerBlock { get; set; } = 3;
    public float RecoverSeconds { get; set; } = .2f;
    public event Action<GelCommandResult>? GelCommandResolved;
    public event Action<GelStateSnapshot>? GelStateChanged;
    public event Action<CommandResolution>? CommandResolved;
    public event Action<StateStamp>? SnapshotChanged;
    public event Action<GameplayEvent>? GameplayEventRaised;
    public StateStamp Stamp => new(epoch, tick, revision);
    public IReadOnlyDictionary<ulong, RigidBody3D> Blocks => blocks;
    public uint InitialEpoch { init => epoch = value; }
    public float WorldRadiusM { get; init; } = 50;
    private uint epoch = 1, revision;
    private ulong tick, nextId = 10000, eventId;
    private readonly Dictionary<ulong, GelGunSnapshot> guns = new();
    private readonly Dictionary<ulong, RigidBody3D> blocks = new();
    private readonly Dictionary<ulong, ulong> firedBy = new();
    private readonly Dictionary<ulong, GelConnectionSnapshot> links = new();
    private readonly Dictionary<ulong, (PhysicsBody3D Body, Func<Vector3, bool> Surface)> targets = new();
    private readonly HashSet<ulong> recovered = new();
    private readonly Dictionary<(uint, ulong, ulong), GelCommandResult> results = new();
    private readonly HashSet<(uint, ulong, ulong)> inFlight = new();
    private readonly Dictionary<(uint, ulong, ulong), CommandResolution> cancelResults = new();
    private readonly Dictionary<ulong, Pending> pending = new();
    private CargoAuthority? cargoService;
    private sealed class Pending { public GelRecoverRequest Request = null!; public double Elapsed; }
    private readonly List<(GameplayEventKind Kind, ulong? Source, ulong? Actor, Vector3 Position, GameplayEventPayload Payload)> events = new();
    private static (uint, ulong, ulong) Key(CommandKey k) => (k.RoundEpoch, k.PlayerId, k.RequestId);
    private PlayerSnapshot? Player(ulong id) => Players().FirstOrDefault(p => p.PlayerId == id && p.LifeState == PlayerLifeState.Active);
    private PoseState Pose(RigidBody3D b) => new(b.GlobalPosition, b.GlobalBasis.GetRotationQuaternion(), b.LinearVelocity, b.AngularVelocity, revision);
    public void RegisterGun(ulong player, ulong gun, Color color, int capacity = 4, int stored = 2)
    {
        if (capacity < 1 || stored < 0 || stored > capacity || guns.Values.Any(g => g.PlayerId == player) || guns.ContainsKey(gun)) throw new ArgumentException("Invalid or duplicate gun configuration");
        guns.Add(gun, new(gun, player, capacity, stored, 0, color, 0));
    }
    // Scene-owned whitelist: do not register characters, moving doors or arbitrary map bodies.
    public void RegisterTarget(ulong id, PhysicsBody3D body, Func<Vector3, bool>? surface = null)
    {
        if (id >= 10000 || targets.ContainsKey(id)) throw new ArgumentException("Target ID reserved or duplicated");
        targets.Add(id, (body, surface ?? (_ => true)));
    }
    public void BindCargo(CargoAuthority cargo)
    {
        if (cargoService != null) throw new InvalidOperationException("Cargo already bound");
        cargoService = cargo;
        foreach (var pair in cargo.Bodies)
        {
            ulong id = pair.Key; var body = pair.Value;
            RegisterTarget(id, body, world =>
            {
                if (cargo.ReadCargo(id == CargoAuthority.ChickenId ? CargoAuthority.CageId : id)?.Status != CargoStatus.Pending) return false;
                var local = body.ToLocal(world);
                // Conservative exclusion of the front cage door and its inward sweep.
                return id != CargoAuthority.CageId || (local.Z < .24f && !(local.X < -.3f && local.Z > -.1f));
            });
        }
        cargo.GelConnections = () => ReadGelState().Connections;
        cargo.EntityInvalidated += DetachTarget;
    }
    public override void _ExitTree()
    {
        if (cargoService != null && GodotObject.IsInstanceValid(cargoService))
        { cargoService.EntityInvalidated -= DetachTarget; cargoService.GelConnections = () => Array.Empty<GelConnectionSnapshot>(); }
    }
    private PhysicsBody3D? Entity(ulong id) => blocks.GetValueOrDefault(id) ?? (PhysicsBody3D?)targets.GetValueOrDefault(id).Body;
    private ulong EntityId(GodotObject body) => blocks.FirstOrDefault(p => p.Value == body).Key is var gel && gel != 0 ? gel : targets.FirstOrDefault(p => p.Value.Body == body).Key;
    private bool Valid(PhysicsBody3D? b) => b != null && GodotObject.IsInstanceValid(b) && b.IsInsideTree();
    private void Queue(GameplayEventKind kind, ulong? source, ulong? actor, Vector3 position, GameplayEventPayload payload) => events.Add((kind, source, actor, position, payload));
    private void Publish()
    {
        revision++; var snapshot = ReadGelState(); GelStateChanged?.Invoke(snapshot); SnapshotChanged?.Invoke(Stamp);
        var list = events.ToArray(); events.Clear();
        foreach (var e in list) GameplayEventRaised?.Invoke(new(++eventId, Stamp, e.Kind, e.Source, e.Actor, e.Position, e.Payload));
    }
    public GelStateSnapshot ReadGelState() => new(Stamp, guns.Values.ToArray(), blocks.Select(p => new GelBlockSnapshot(p.Key, firedBy[p.Key],
        guns[firedBy[p.Key]].Color, Pose(p.Value), links.Values.Where(l => l.EntityAId == p.Key || l.EntityBId == p.Key).Select(l => l.ConnectionId).ToArray())).ToArray(),
        links.Values.ToArray(), pending.Values.Select(p => new GelRecoveryProgress(p.Request.Key, p.Request.GunId, p.Request.TargetGelId,
            (float)Math.Min(1, p.Elapsed / Math.Max(.001f, RecoverSeconds)))).ToArray());
    private void Finish(CommandKey key, ResultCode code, ulong gunId, ulong? gel, int delta = 0)
    {
        var gun = guns.GetValueOrDefault(gunId);
        if (gun?.PlayerId != key.PlayerId) gun = null;
        var result = new GelCommandResult(new(key, code, gel, Stamp, null), gel, gun, delta);
        inFlight.Remove(Key(key)); results[Key(key)] = result; GelCommandResolved?.Invoke(result);
    }
    private bool Begin(CommandKey key, ulong gunId, uint expected)
    {
        if (key.RoundEpoch == epoch && results.TryGetValue(Key(key), out var cached))
        { GelCommandResolved?.Invoke(cached); return false; }
        var code = key.RoundEpoch != epoch ? ResultCode.InvalidRound : Player(key.PlayerId) == null ? ResultCode.InvalidActor : ResultCode.Accepted;
        if (code != ResultCode.Accepted)
        {
            if (key.RoundEpoch != epoch) GelCommandResolved?.Invoke(new(new(key, code, null, Stamp, null), null, null, 0));
            else Finish(key, code, gunId, null);
            return false;
        }
        if (inFlight.Contains(Key(key))) return false;
        if (pending.Values.Any(p => Key(p.Request.Key) == Key(key))) return false;
        if (cancelResults.ContainsKey(Key(key))) { CommandResolved?.Invoke(cancelResults[Key(key)]); return false; }
        if (!guns.TryGetValue(gunId, out var gun) || gun.PlayerId != key.PlayerId) { Finish(key, ResultCode.NotAuthorized, gunId, null); return false; }
        if (gun.GunRevision != expected) { Finish(key, ResultCode.StateChanged, gunId, null); return false; }
        inFlight.Add(Key(key)); return true;
    }
    private RigidBody3D Spawn(ulong id, Color color, PoseState pose)
    {
        var b = new RigidBody3D { Name = $"Gel{id}", Position = ToLocal(pose.PositionM), Mass = .5f, ContinuousCd = true };
        b.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One * .18f } });
        b.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * .18f }, MaterialOverride = new StandardMaterial3D { AlbedoColor = color } });
        AddChild(b); b.GlobalBasis = new Basis(pose.Rotation); b.LinearVelocity = pose.LinearVelocityMps; b.AngularVelocity = pose.AngularVelocityRadps;
        blocks.Add(id, b); return b;
    }
    private void AddLink(ulong gel, ulong target, Vector3 position)
    {
        var body = Entity(target)!; var id = nextId++;
        links.Add(id, new(id, gel, target, blocks[gel].ToLocal(position), body.ToLocal(position), true, 1));
        blocks[gel].AddCollisionExceptionWith(body);
        Queue(GameplayEventKind.GelAttached, gel, null, position, new GelAttachedPayload(gel, id, gel, target, position));
    }
    public void RequestFireGel(GelFireRequest r)
    {
        if (!Begin(r.Key, r.GunId, r.ExpectedGunRevision)) return;
        var gun = guns[r.GunId];
        void Reject(ResultCode c) => Finish(r.Key, c, r.GunId, null);
        if (gun.StoredUnits == 0) { Reject(ResultCode.GelGunEmpty); return; }
        if (!r.AimOriginWorldM.IsFinite() || !r.AimDirectionWorld.IsFinite() || r.AimDirectionWorld.LengthSquared() < .01f ||
            Player(r.Key.PlayerId)!.Pose.PositionM.DistanceTo(r.AimOriginWorldM) > 2.2f) { Reject(ResultCode.OutOfReach); return; }
        var actorPosition = Player(r.Key.PlayerId)!.Pose.PositionM;
        if (actorPosition.DistanceTo(r.AimOriginWorldM) > .01f && GetWorld3D().DirectSpaceState.IntersectRay(
            PhysicsRayQueryParameters3D.Create(actorPosition, r.AimOriginWorldM)).Count > 0) { Reject(ResultCode.Obstructed); return; }
        if (blocks.Count >= BlockBudget) { Reject(ResultCode.GelLimitReached); return; }
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(r.AimOriginWorldM, r.AimOriginWorldM + r.AimDirectionWorld.Normalized() * RangeM));
        var attach = new HashSet<ulong>(); Vector3 position;
        if (hit.Count != 0)
        {
            ulong target = EntityId(hit["collider"].AsGodotObject());
            if (target == 0 || (targets.TryGetValue(target, out var t) && !t.Surface(hit["position"].AsVector3()))) { Reject(ResultCode.InvalidState); return; }
            attach.Add(target); position = hit["position"].AsVector3() + hit["normal"].AsVector3() * .10f;
            var near = new PhysicsShapeQueryParameters3D { Shape = new BoxShape3D { Size = Vector3.One * .32f }, Transform = new(Basis.Identity, position) };
            foreach (var contact in GetWorld3D().DirectSpaceState.IntersectShape(near))
            {
                ulong other = EntityId(contact["collider"].AsGodotObject());
                if (other != 0 && (!targets.TryGetValue(other, out var surface) || surface.Surface(position))) attach.Add(other);
            }
            if (attach.Count > LinksPerBlock || links.Count + attach.Count > LinkBudget || attach.Any(id => blocks.ContainsKey(id) && links.Values.Count(l => l.EntityAId == id || l.EntityBId == id) >= LinksPerBlock))
            { Reject(ResultCode.GelLimitReached); return; }
        }
        else position = r.AimOriginWorldM + r.AimDirectionWorld.Normalized() * .3f;
        ulong gel = nextId++;
        var body = Spawn(gel, gun.Color, new(position, Quaternion.Identity, hit.Count == 0 ? r.AimDirectionWorld.Normalized() * 12 : Vector3.Zero, Vector3.Zero, revision));
        firedBy.Add(gel, gun.GunId);
        foreach (var target in attach) AddLink(gel, target, position);
        guns[r.GunId] = gun with { StoredUnits = gun.StoredUnits - 1, GunRevision = gun.GunRevision + 1 };
        Queue(GameplayEventKind.GelFired, gel, r.Key.PlayerId, position, new GelFiredPayload(r.GunId, gel, gun.Color, r.Key));
        Publish(); Finish(r.Key, ResultCode.Accepted, r.GunId, gel, -1);
    }
    private ResultCode Reach(ulong player, ulong gel)
    {
        var from = Player(player)!.Pose.PositionM;
        if (from.DistanceTo(blocks[gel].GlobalPosition) > RangeM) return ResultCode.OutOfReach;
        var ray = PhysicsRayQueryParameters3D.Create(from, blocks[gel].GlobalPosition);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        return hit.Count == 0 || hit["collider"].AsGodotObject() == blocks[gel] ? ResultCode.Accepted : ResultCode.Obstructed;
    }
    public void RequestRecoverGel(GelRecoverRequest r)
    {
        if (!Begin(r.Key, r.GunId, r.ExpectedGunRevision)) return;
        void Reject(ResultCode c) => Finish(r.Key, c, r.GunId, r.TargetGelId);
        if (recovered.Contains(r.TargetGelId)) { Reject(ResultCode.GelAlreadyRecovered); return; }
        if (!blocks.ContainsKey(r.TargetGelId)) { Reject(ResultCode.TargetMissing); return; }
        if (pending.ContainsKey(r.TargetGelId)) { Reject(ResultCode.GelBusy); return; }
        var code = Reach(r.Key.PlayerId, r.TargetGelId); if (code != ResultCode.Accepted) { Reject(code); return; }
        var gun = guns[r.GunId];
        if (gun.StoredUnits + gun.ReservedRecoverUnits >= gun.CapacityUnits) { Reject(ResultCode.GelGunFull); return; }
        guns[r.GunId] = gun with { ReservedRecoverUnits = gun.ReservedRecoverUnits + 1 };
        pending.Add(r.TargetGelId, new Pending { Request = r });
        Queue(GameplayEventKind.GelRecoveryStarted, r.TargetGelId, r.Key.PlayerId, blocks[r.TargetGelId].GlobalPosition,
            new GelRecoveryPayload(r.GunId, r.TargetGelId, r.Key, blocks[r.TargetGelId].GlobalPosition, null));
        Publish();
    }
    private void EndRecovery(ulong gel, ResultCode code)
    {
        var p = pending[gel]; var r = p.Request; var position = blocks[gel].GlobalPosition; pending.Remove(gel);
        var gun = guns[r.GunId];
        guns[r.GunId] = gun with { ReservedRecoverUnits = gun.ReservedRecoverUnits - 1, StoredUnits = gun.StoredUnits + (code == ResultCode.Accepted ? 1 : 0),
            GunRevision = gun.GunRevision + (code == ResultCode.Accepted ? 1u : 0) };
        if (code == ResultCode.Accepted)
        {
            RemoveLinks(gel, "Recovered"); var body = blocks[gel]; blocks.Remove(gel); firedBy.Remove(gel); recovered.Add(gel);
            body.CollisionLayer = body.CollisionMask = 0; RemoveChild(body); body.QueueFree();
            Queue(GameplayEventKind.GelRecovered, gel, r.Key.PlayerId, position, new GelRecoveredPayload(r.GunId, gel, r.Key));
        }
        else Queue(GameplayEventKind.GelRecoveryCanceled, gel, r.Key.PlayerId, position, new GelRecoveryPayload(r.GunId, gel, r.Key, position, code.ToString()));
        Publish(); Finish(r.Key, code, r.GunId, gel, code == ResultCode.Accepted ? 1 : 0);
    }
    public void RequestCancelGelRecovery(CommandKey key, ulong recoveryRequestId)
    {
        var code = key.RoundEpoch != epoch ? ResultCode.InvalidRound : Player(key.PlayerId) == null ? ResultCode.InvalidActor : ResultCode.Accepted;
        if (code == ResultCode.Accepted && cancelResults.TryGetValue(Key(key), out var cached)) { CommandResolved?.Invoke(cached); return; }
        if (code == ResultCode.Accepted && (results.ContainsKey(Key(key)) || pending.Values.Any(p => Key(p.Request.Key) == Key(key)))) code = ResultCode.InvalidState;
        if (code == ResultCode.Accepted)
        {
            var target = pending.FirstOrDefault(p => p.Value.Request.Key.PlayerId == key.PlayerId && p.Value.Request.Key.RequestId == recoveryRequestId);
            if (target.Value == null) code = ResultCode.InvalidState; else EndRecovery(target.Key, ResultCode.Cancelled);
        }
        var result = new CommandResolution(key, code, null, Stamp, null); cancelResults[Key(key)] = result; CommandResolved?.Invoke(result);
    }
    private void RemoveLinks(ulong entity, string reason)
    {
        foreach (var link in links.Values.Where(l => l.EntityAId == entity || l.EntityBId == entity).ToArray())
        {
            links.Remove(link.ConnectionId);
            if (Valid(Entity(link.EntityBId))) blocks[link.EntityAId].RemoveCollisionExceptionWith(Entity(link.EntityBId)!);
            Queue(GameplayEventKind.GelConnectionRemoved, link.EntityAId, null, blocks[link.EntityAId].GlobalPosition,
                new GelConnectionRemovedPayload(link.ConnectionId, link.EntityAId, link.EntityBId, reason));
        }
    }
    public void DetachTarget(ulong entity, string reason)
    {
        RemoveLinks(entity, reason); targets.Remove(entity); if (events.Count > 0) Publish();
    }
    public sealed record Checkpoint(GelStateSnapshot State);
    public Checkpoint CaptureCheckpoint() => new(ReadGelState() with { ActiveRecoveries = Array.Empty<GelRecoveryProgress>(),
        Guns = guns.Values.Select(g => g with { ReservedRecoverUnits = 0 }).ToArray() });
    public void RestoreCheckpoint(Checkpoint checkpoint, bool advanceEpoch = true)
    {
        foreach (ulong gel in pending.Keys.ToArray()) EndRecovery(gel, ResultCode.Cancelled);
        foreach (var block in blocks.Values) { RemoveChild(block); block.QueueFree(); }
        blocks.Clear(); links.Clear(); firedBy.Clear(); recovered.Clear(); guns.Clear();
        if (advanceEpoch) epoch++;
        tick = 0; revision = 0;
        foreach (var gun in checkpoint.State.Guns) guns.Add(gun.GunId, gun with { ReservedRecoverUnits = 0 });
        foreach (var block in checkpoint.State.Blocks) { Spawn(block.GelId, block.Color, block.Pose); firedBy.Add(block.GelId, block.FiredByGunId); nextId = Math.Max(nextId, block.GelId + 1); }
        foreach (var link in checkpoint.State.Connections)
            if (Valid(Entity(link.EntityAId)) && Valid(Entity(link.EntityBId)))
            { links.Add(link.ConnectionId, link); blocks[link.EntityAId].AddCollisionExceptionWith(Entity(link.EntityBId)!); nextId = Math.Max(nextId, link.ConnectionId + 1); }
        Publish();
    }
    public override void _PhysicsProcess(double delta)
    {
        tick++;
        foreach (var pair in pending.ToArray())
        {
            var p = pair.Value; var player = Player(p.Request.Key.PlayerId);
            if (player == null) { EndRecovery(pair.Key, ResultCode.Cancelled); continue; }
            var code = Reach(p.Request.Key.PlayerId, pair.Key);
            if (code != ResultCode.Accepted) { EndRecovery(pair.Key, code); continue; }
            p.Elapsed += delta; if (p.Elapsed >= RecoverSeconds) EndRecovery(pair.Key, ResultCode.Accepted);
        }
        foreach (var link in links.Values.ToArray())
        {
            var a = Entity(link.EntityAId); var b = Entity(link.EntityBId);
            if (!Valid(a) || !Valid(b)) { RemoveLinks(!Valid(a) ? link.EntityAId : link.EntityBId, "TargetInvalid"); continue; }
            var pointA = a!.ToGlobal(link.LocalPointAM); var pointB = b!.ToGlobal(link.LocalPointBM);
            var armA = pointA - a.GlobalPosition; var armB = pointB - b.GlobalPosition;
            Vector3 va = a is RigidBody3D ra ? ra.LinearVelocity + ra.AngularVelocity.Cross(armA) : Vector3.Zero;
            Vector3 vb = b is RigidBody3D rb ? rb.LinearVelocity + rb.AngularVelocity.Cross(armB) : Vector3.Zero;
            var force = ((pointB - pointA) * 800 - (va - vb) * 6).LimitLength(800);
            if (a is RigidBody3D aa) aa.ApplyForce(force, armA);
            if (b is RigidBody3D bb) bb.ApplyForce(-force, armB);
        }
        foreach (var pair in blocks)
        {
            if (!pair.Value.GlobalPosition.IsFinite() || ToLocal(pair.Value.GlobalPosition).Length() > WorldRadiusM)
            {
                if (pending.ContainsKey(pair.Key)) EndRecovery(pair.Key, ResultCode.Cancelled);
                RemoveLinks(pair.Key, "OutOfBounds"); pair.Value.GlobalPosition = GlobalPosition + Vector3.Up;
                pair.Value.LinearVelocity = pair.Value.AngularVelocity = Vector3.Zero;
            }
        }
        if (events.Count > 0) Publish();
    }
}
