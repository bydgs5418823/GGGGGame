using System;
using DeliveryGame.Session;
using Godot;

namespace DeliveryGame.SessionTests;

public partial class SessionKeyTest : Node
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        GD.Print("PASS " + message);
    }
    public override void _Ready()
    {
        try
        {
            var keys = new SessionCommandKeys();
            var first = keys.Create(1, 1);
            var second = keys.Create(1, 2);
            var peer = keys.Create(2, 1);
            Check(first.RequestId == 1 && second.RequestId == 2 && peer.RequestId == 1, "unique per player across service calls");
            Check(keys.IsAuthenticated(first, 1) && !keys.IsAuthenticated(first, 2), "authenticated actor mismatch rejected");
            var reconnected = keys.Create(1, 3);
            Check(reconnected.RequestId == 3, "reconnected identity continues sequence");
            keys.AdvanceRound(2);
            Check(!keys.IsAuthenticated(first, 1) && keys.Create(1, 1).RequestId == 1, "round change rejects old key and restarts sequence");
            try { keys.AdvanceRound(1); throw new InvalidOperationException("epoch moved backwards"); }
            catch (ArgumentOutOfRangeException) { GD.Print("PASS epoch cannot move backwards"); }
            GD.Print("E08_KEYS_OK");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
