using System;
using System.Linq;
using DeliveryGame.Contracts;
using Godot;

namespace DeliveryGame.PlayerOperations;

public sealed class PlayerOperations : IDisposable
{
    private readonly IGelService gel;
    private readonly IPhysicsObjectService cargo;
    private readonly Func<CommandKey> nextKey;
    private readonly ulong player;
    private readonly uint round;
    private CommandKey? pending;
    private GelCommandResult? confirmation;
    public GelStateSnapshot State { get; private set; }
    public event Action<GelStateSnapshot>? SnapshotApplied;
    public GelGunSnapshot? Gun { get; private set; }
    public bool Armed { get; private set; }
    public string Feedback { get; private set; } = "Ready";

    public PlayerOperations(IPhysicsObjectService cargo, IGelService gel,
        Func<CommandKey> nextKey, ulong player, uint? roundEpoch = null)
    {
        this.cargo = cargo;
        this.gel = gel;
        this.nextKey = nextKey;
        this.player = player;
        State = gel.ReadGelState();
        round = roundEpoch ?? State.Stamp.RoundEpoch;
        if (State.Stamp.RoundEpoch != round)
            State = new(new(round, 0, 0), Array.Empty<GelGunSnapshot>(), Array.Empty<GelBlockSnapshot>(),
                Array.Empty<GelConnectionSnapshot>(), Array.Empty<GelRecoveryProgress>());
        Gun = State.Guns.FirstOrDefault(g => g.PlayerId == player);
        gel.GelStateChanged += StateChanged;
        gel.GelCommandResolved += Resolved;
    }
    public GripParticipant? Held(ulong cargoId) =>
        cargo.ReadParticipants(cargoId).FirstOrDefault(p => p.PlayerId == player);

    public void ToggleGun(ulong cargoId)
    {
        if (Held(cargoId) == null) Armed = !Armed;
        else Feedback = "Release cargo first";
    }
    public void GrabOrRelease(ulong cargoId, ulong? target, Vector3 localPoint)
    {
        var held = Held(cargoId);
        if (held != null) Release(held);
        else if (!Armed && target.HasValue) cargo.RequestGrab(nextKey(), cargoId, localPoint, target);
    }
    public void Release(GripParticipant grip) =>
        cargo.RequestRelease(nextKey(), grip.CargoId, grip.TargetEntityId);
    public void MoveGrip(GripParticipant grip, Vector3 position, Quaternion orientation) =>
        cargo.SubmitGripTarget(nextKey(), grip.CargoId, position, orientation, grip.TargetEntityId);

    public void Fire(Vector3 origin, Vector3 direction, ulong? target, Vector3? point)
    {
        if (!Armed || Gun is not { } gun) return;
        var key = BeginIntent("Firing...");
        gel.RequestFireGel(new(key, gun.GunId, origin, direction.Normalized(), target, point, gun.GunRevision));
    }

    public void Recover(ulong target)
    {
        if (!Armed || Gun is not { } gun) return;
        var key = BeginIntent("Recovering...");
        gel.RequestRecoverGel(new(key, gun.GunId, target, gun.GunRevision));
    }

    private CommandKey BeginIntent(string message)
    {
        var key = nextKey();
        pending = key;
        confirmation = null;
        Feedback = message;
        return key;
    }

    private void StateChanged(GelStateSnapshot state)
    {
        if (state.Stamp.RoundEpoch != round || state.Stamp.Revision < State.Stamp.Revision) return;
        if (state.Stamp.Revision == State.Stamp.Revision && state.Stamp.StateTick < State.Stamp.StateTick) return;
        var gun = state.Guns.FirstOrDefault(g => g.PlayerId == player);
        if (gun != null && Gun?.GunId == gun.GunId && gun.GunRevision < Gun.GunRevision) return;
        State = state;
        Gun = gun;
        FinishConfirmedIntent();
        SnapshotApplied?.Invoke(state);
    }

    private void Resolved(GelCommandResult result)
    {
        if (result.Resolution.Key != pending || result.Resolution.Stamp.RoundEpoch != round) return;
        if (result.Gun != null && (result.Gun.PlayerId != player || result.Gun.GunId != Gun?.GunId)) return;
        confirmation = result;
        FinishConfirmedIntent();
    }

    private void FinishConfirmedIntent()
    {
        if (confirmation is not { } result || result.Resolution.Stamp.Revision > State.Stamp.Revision) return;
        Feedback = result.Resolution.Code == ResultCode.Accepted
            ? (result.UnitsDelta < 0 ? "Fired" : "Recovered")
            : result.Resolution.Code.ToString();
        pending = null;
        confirmation = null;
    }

    public void Dispose()
    {
        gel.GelStateChanged -= StateChanged;
        gel.GelCommandResolved -= Resolved;
    }
}
