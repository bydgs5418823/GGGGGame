using System;
using System.Collections.Generic;
using System.Linq;
using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.PlayerOperations.Tests;

public enum Scenario { Normal, FullGun, Contested, HeavyCargo }

public sealed class MockServices : IPhysicsObjectService, IGelService
{
    public const ulong Cage = 101, Chicken = 102, Player = 1;
    public uint Round { get; }
    private readonly Func<ulong, Node3D> entity;
    private readonly List<GripParticipant> grips = new();
    private readonly Dictionary<ulong, GelBlockSnapshot> blocks = new();
    private readonly Dictionary<ulong, GelConnectionSnapshot> attachments = new();
    private readonly Dictionary<CommandKey, GelCommandResult> answers = new();
    private ulong serial, nextBlock = 700;
    private uint revision = 1;
    private readonly float cageMass;
    private bool contested;
    private GelGunSnapshot gun;
    private StateStamp Stamp => new(Round, Engine.GetPhysicsFrames(), revision);
    public CommandKey NextKey() => new(Round, Player, ++serial, Engine.GetPhysicsFrames());
    public event Action<GelCommandResult>? GelCommandResolved;
    public event Action<GelStateSnapshot>? GelStateChanged;

    public MockServices(uint round, Scenario scenario, Func<ulong, Node3D> entity,
        int capacity = 3, int initialUnits = 2)
    {
        Round = round;
        cageMass = scenario == Scenario.HeavyCargo ? 60f : 10f;
        this.entity = entity;
        int units = scenario == Scenario.FullGun ? capacity : initialUnits;
        if (capacity < 1 || units < 0 || units > capacity) throw new ArgumentOutOfRangeException(nameof(initialUnits));
        gun = new(11, Player, capacity, units, 0, Colors.Turquoise, 1);
        contested = scenario == Scenario.Contested;
        RequestGrab(new(round, 2, 1, 0), Cage, Vector3.Zero, Cage);
        RequestGrab(new(round, 3, 1, 0), Cage, Vector3.Zero, Chicken);
        AddBlock(Cage, new(-0.42f, 0.1f, 0.60f), 12, Colors.Coral);
    }
    private PoseState Pose(Vector3 pos) => new(pos, Quaternion.Identity, Vector3.Zero, Vector3.Zero, revision);
    public GripParticipant[] ReadParticipants(ulong cargoId) => grips.Where(g => g.CargoId == cargoId).ToArray();
    public CargoSnapshot? ReadCargo(ulong cargoId) => cargoId == Cage ?
        new(Cage, "lab-cage", null, Stamp, Pose(entity(Cage).Position), cageMass, ReadParticipants(Cage),
            attachments.Values.Where(c => c.IsActive && c.EntityBId is Cage or Chicken).Select(c => c.ConnectionId).ToArray(),
            1, new ChickenCondition(Chicken, false, Pose(entity(Chicken).Position), true, 1),
            1, CargoStatus.Pending) : null;

    public void RequestGrab(CommandKey key, ulong cargoId, Vector3 localPointM, ulong? targetEntityId = null)
    {
        var id = targetEntityId ?? cargoId;
        bool ok = key.RoundEpoch == Round && cargoId == Cage && id is Cage or Chicken
            && grips.All(g => g.PlayerId != key.PlayerId) && grips.Count(g => g.TargetEntityId == id) < 2;
        if (ok) grips.Add(new(key.PlayerId, cargoId, id, localPointM, entity(id).ToGlobal(localPointM),
            Quaternion.Identity, null, key.InputTick));
        GD.Print($"Grab {key} cargo={cargoId} entity={id} local={localPointM} accepted={ok}");
    }
    public void RequestRelease(CommandKey key, ulong cargoId, ulong? targetEntityId = null)
    {
        if (key.RoundEpoch != Round) return;
        grips.RemoveAll(g => g.PlayerId == key.PlayerId && g.CargoId == cargoId && g.TargetEntityId == (targetEntityId ?? cargoId));
        GD.Print($"Release {key} cargo={cargoId} entity={targetEntityId ?? cargoId}");
    }
    public void SubmitGripTarget(CommandKey key, ulong cargoId, Vector3 positionWorldM, Quaternion rotationWorld, ulong? targetEntityId = null)
    {
        int i = grips.FindIndex(g => g.PlayerId == key.PlayerId && g.CargoId == cargoId && g.TargetEntityId == (targetEntityId ?? cargoId));
        if (i < 0 || key.RoundEpoch != Round) return;
        var g = grips[i];
        grips[i] = g with { TargetPositionM = positionWorldM, TargetRotation = rotationWorld, LastInputTick = key.InputTick };
        var node = entity(g.TargetEntityId);
        var position = positionWorldM - node.GlobalBasis * g.LocalPointM;
        if (node.GlobalPosition.IsEqualApprox(position)) return;
        node.GlobalPosition = position;
        if (attachments.Values.Any(link => link.EntityBId == g.TargetEntityId))
        {
            revision++;
            GelStateChanged?.Invoke(ReadGelState());
        }
    }
    public void RequestReturnChickenToCage(CommandKey key, ulong cargoId, uint expectedConditionRevision) =>
        throw new NotSupportedException("Requires P2 cage fixture");
    public void RequestSetCageDoor(CommandKey key, ulong cargoId, bool open, uint expectedCageDoorRevision) =>
        throw new NotSupportedException("Requires P2 cage fixture");

    public GelStateSnapshot ReadGelState() => new(Stamp, new[] { gun }, blocks.Values.Select(block =>
        {
            var link = attachments[block.GelId];
            return block with { Pose = Pose(entity(link.EntityBId).ToGlobal(link.LocalPointBM)) };
        }).ToArray(), attachments.Values.ToArray(), Array.Empty<GelRecoveryProgress>());
    private ulong AddBlock(ulong target, Vector3 localPoint, ulong source, Color color)
    {
        var id = ++nextBlock;
        attachments.Add(id, new(id, id, target, Vector3.Zero, localPoint, true, 1));
        blocks.Add(id, new(id, source, color, Pose(entity(target).ToGlobal(localPoint)), new[] { id }));
        return id;
    }
    private bool Replay(CommandKey key)
    {
        if (!answers.TryGetValue(key, out var result)) return false;
        GelCommandResolved?.Invoke(result);
        return true;
    }
    private ResultCode Validate(CommandKey key, ulong gunId, uint expected) =>
        key.RoundEpoch != Round ? ResultCode.InvalidRound :
        key.PlayerId != Player || gunId != gun.GunId ? ResultCode.InvalidActor :
        expected != gun.GunRevision ? ResultCode.StateChanged : ResultCode.Accepted;
    private void Answer(CommandKey key, ResultCode code, ulong? id, int delta)
    {
        if (delta != 0) gun = gun with { StoredUnits = gun.StoredUnits + delta, GunRevision = gun.GunRevision + 1 };
        revision++;
        var result = new GelCommandResult(new(key, code, id, Stamp, code.ToString()), id, gun, delta);
        answers[key] = result;
        GD.Print($"Confirmed {key} code={code} gel={id} gun={gun.GunId} rev={gun.GunRevision} stock={gun.StoredUnits}/{gun.CapacityUnits} delta={delta}");
        GelStateChanged?.Invoke(ReadGelState());
        GelCommandResolved?.Invoke(result);
    }
    public void RequestFireGel(GelFireRequest request)
    {
        GD.Print(request);
        if (Replay(request.Key)) return;
        var code = Validate(request.Key, request.GunId, request.ExpectedGunRevision);
        if (code == ResultCode.Accepted && gun.StoredUnits == 0) code = ResultCode.GelGunEmpty;
        if (code == ResultCode.Accepted && (request.TargetEntityId is not (Cage or Chicken) || request.HitLocalPointM == null))
            code = ResultCode.TargetMissing;
        ulong? id = null;
        if (code == ResultCode.Accepted)
        {
            var target = request.TargetEntityId!.Value;
            var offset = entity(target).GlobalBasis.Inverse() * (request.AimDirectionWorld * 0.13f);
            id = AddBlock(target, request.HitLocalPointM!.Value - offset, gun.GunId, gun.Color);
        }
        Answer(request.Key, code, id, id.HasValue ? -1 : 0);
    }
    public void RequestRecoverGel(GelRecoverRequest request)
    {
        GD.Print(request);
        if (Replay(request.Key)) return;
        var code = Validate(request.Key, request.GunId, request.ExpectedGunRevision);
        if (code == ResultCode.Accepted)
        {
            // In the contested fixture the peer wins this foreign block before our request is resolved.
            bool foreign = blocks.TryGetValue(request.TargetGelId, out var block) && block.FiredByGunId != request.GunId;
            if (contested && foreign) { blocks.Remove(request.TargetGelId); contested = false; }
            if (!blocks.ContainsKey(request.TargetGelId)) code = ResultCode.GelAlreadyRecovered;
            else if (gun.StoredUnits + gun.ReservedRecoverUnits >= gun.CapacityUnits) code = ResultCode.GelGunFull;
            else blocks.Remove(request.TargetGelId);
        }
        if (!blocks.ContainsKey(request.TargetGelId)) attachments.Remove(request.TargetGelId);
        Answer(request.Key, code, request.TargetGelId, code == ResultCode.Accepted ? 1 : 0);
    }
    public void RequestCancelGelRecovery(CommandKey key, ulong recoveryRequestId)
    {
        if (!Replay(key)) Answer(key, ResultCode.Cancelled, null, 0);
    }
}
