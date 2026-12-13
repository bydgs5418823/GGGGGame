using System;
using System.Collections.Generic;
using DeliveryGame.Contracts;

namespace DeliveryGame.Session;

// Room-owned identity allocator. The transport authenticates and supplies the player ID.
public sealed class SessionCommandKeys
{
    private readonly Dictionary<ulong, ulong> nextByPlayer = new();
    public uint RoundEpoch { get; private set; }
    public SessionCommandKeys(uint roundEpoch = 1)
    {
        if (roundEpoch == 0) throw new ArgumentOutOfRangeException(nameof(roundEpoch));
        RoundEpoch = roundEpoch;
    }
    public CommandKey Create(ulong playerId, ulong inputTick)
    {
        if (playerId == 0) throw new ArgumentOutOfRangeException(nameof(playerId));
        ulong id = checked(nextByPlayer.GetValueOrDefault(playerId) + 1);
        nextByPlayer[playerId] = id;
        return new CommandKey(RoundEpoch, playerId, id, inputTick);
    }
    public bool IsAuthenticated(CommandKey key, ulong authenticatedPlayerId)
        => key.RoundEpoch == RoundEpoch && authenticatedPlayerId != 0 && key.PlayerId == authenticatedPlayerId;
    public void AdvanceRound(uint nextRound)
    {
        if (nextRound <= RoundEpoch) throw new ArgumentOutOfRangeException(nameof(nextRound));
        RoundEpoch = nextRound;
        nextByPlayer.Clear();
    }
}
