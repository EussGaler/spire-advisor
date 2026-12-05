using System;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisor.Game;

/// <summary>Multiplayer is display-only, including when automation was enabled in a preceding solo run.</summary>
public static class MultiplayerDisplay
{
    public static bool IsMultiplayer(RunState? run) => run != null && run.Players.Count > 1;

    public static bool Active => IsMultiplayer(RunManager.Instance?.DebugOnlyGetState());

    public static bool TryObserve(Action observe, out Exception? error)
    {
        try
        {
            observe();
            error = null;
            return true;
        }
        catch (Exception e)
        {
            error = e;
            return false;
        }
    }

    public static Player? LocalPlayer(RunState? run)
    {
        if (run == null) return null;
        ulong? netId = LocalContext.NetId;
        if (!netId.HasValue) return run.Players.Count == 1 ? run.Players[0] : null;
        foreach (Player player in run.Players)
        {
            if (player.NetId == netId.Value) return player;
        }
        return null;
    }
}
