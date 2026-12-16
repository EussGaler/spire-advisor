using System.Reflection;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Rooms;
using SpireAdvisor;
using SpireAdvisor.Advisor;
using SpireAdvisor.Decisions;
using SpireAdvisor.Game;
using SpireHost.Driver;
using SpireHost.Obs.Encoding;

var remap = typeof(Scanner).GetMethod("ApplyLocalSeat", BindingFlags.Static | BindingFlags.NonPublic);
if (remap == null)
{
    Console.Error.WriteLine("FAIL: Scanner does not map multiplayer decisions to the local seat");
    return 1;
}
foreach (int seat in new[] { 0, 2 })
{
    var decision = new Decision(DecisionKind.Map, null);
    decision.Add(Verb.Travel, 0);
    decision.Add(Verb.Proceed, 0);
    remap.Invoke(null, new object[] { decision, seat });
    decision.SealForTest();
    if (decision.ActingSeat != seat || decision.SeatMask != 1 << seat || decision.Actions.Exists(action => action.Seat != seat))
    {
        Console.Error.WriteLine($"FAIL: decision or action seat does not match local seat {seat}");
        return 1;
    }
}
Console.WriteLine("PASS: decisions and actions follow the local seat");

var localPlayer = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
var remotePlayer = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
var localTask = new TaskCompletionSource();
var remoteTask = new TaskCompletionSource();
var prompts = (List<SelectionPrompt>)typeof(SelectionCapture).GetField("_open", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
var localPrompt = new SelectionPrompt { Player = localPlayer, Task = localTask.Task };
var remotePrompt = new SelectionPrompt { Player = remotePlayer, Task = remoteTask.Task };
prompts.Add(localPrompt);
prompts.Add(remotePrompt);
if (!ReferenceEquals(SelectionCapture.Top(localPlayer), localPrompt) || !ReferenceEquals(SelectionCapture.Top(remotePlayer), remotePrompt))
{
    Console.Error.WriteLine("FAIL: selection prompts were attributed to the wrong player");
    return 1;
}
localTask.SetResult();
if (SelectionCapture.Top(localPlayer) != null || !ReferenceEquals(SelectionCapture.Top(remotePlayer), remotePrompt))
{
    Console.Error.WriteLine("FAIL: completed prompts were not filtered correctly");
    return 1;
}
SelectionCapture.Clear();
Console.WriteLine("PASS: selection prompts are restricted to their player");

var options = EncoderOptions.FromResetFlags(795, 1, 2);
if (!options.SeesPrivate(2) || options.SeesPrivate(0) || options.SeesPrivate(1))
{
    Console.Error.WriteLine("FAIL: private cards are visible outside the selected seat");
    return 1;
}
Console.WriteLine("PASS: seat view hides other players' private cards");

static void Set(object instance, string name, object? value) =>
    instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(instance, value);

static RunState MakeRun(int count)
{
    var run = (RunState)RuntimeHelpers.GetUninitializedObject(typeof(RunState));
    var players = new List<Player>();
    for (int i = 0; i < count; i++)
    {
        var p = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        Set(p, "<NetId>k__BackingField", (ulong)(100 + i));
        players.Add(p);
    }
    Set(run, "_players", players);
    return run;
}

var netIdField = typeof(LocalContext).GetField("<NetId>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)!;
var stateField = typeof(RunManager).GetField("<State>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
var oldState = stateField.GetValue(RunManager.Instance);
var oldNetId = netIdField.GetValue(null);
var configureView = typeof(FrameSource).GetMethod("ConfigureView", BindingFlags.Static | BindingFlags.NonPublic)!;
try
{
    int scenarios = 0;
    foreach (int count in new[] { 2, 3, 4 })
    {
        RunState run = MakeRun(count);
        Set(run, "<GameMode>k__BackingField", GameMode.Standard);
        stateField.SetValue(RunManager.Instance, run);
        for (int seat = 0; seat < count; seat++)
        {
            netIdField.SetValue(null, (ulong?)(100 + (ulong)seat));
            if (!ReferenceEquals(MultiplayerDisplay.LocalPlayer(run), run.Players[seat]))
                throw new Exception($"Wrong local player in {count}-player seat {seat}");
            var d = new Decision(DecisionKind.Map, null) { Episode = new RunContext(run, new EpisodeCounters()) };
            d.Add(Verb.Travel, 0);
            remap.Invoke(null, new object[] { d, seat });
            d.SealForTest();
            configureView.Invoke(null, new object[] { options, d });
            if (d.ActingSeat != seat || d.Actions[0].Seat != seat || d.SeatMask != 1 << seat)
                throw new Exception("A remote seat received the local decision");
            for (int s = 0; s < count; s++)
                if (options.SeesPrivate(s) != (s == seat)) throw new Exception("Another player's private cards were exposed");

            // Invoke the real action entry points with intentionally unusable UI/action objects.
            // A missing multiplayer gate would reach those objects and fail instead of returning.
            long applied = Assist.Applied;
            Assist.Apply(d, int.MaxValue);
            if (Assist.Applied != applied || Assist.Running) throw new Exception("Assist ran in multiplayer");
            var loop = (AdvisorLoop)RuntimeHelpers.GetUninitializedObject(typeof(AdvisorLoop));
            if (loop.AssistTop()) throw new Exception("F9 entry point accepted a multiplayer action");
            var mode = typeof(AdvisorLoop).GetMethod("CurrentRunGameModeEnum", BindingFlags.Instance | BindingFlags.NonPublic)!;
            if ((GameMode)mode.Invoke(loop, null)! != GameMode.Standard)
                throw new Exception("Multiplayer mode was dropped during Standard/Dread model selection");
            var inRun = typeof(AdvisorLoop).GetMethod("IsInRun", BindingFlags.Instance | BindingFlags.NonPublic)!;
            if (!(bool)inRun.Invoke(loop, null)!) throw new Exception("Native top-bar win rate is hidden in multiplayer");
            var auto = new AutoPlay(new Config { AutoplayEnabled = true, AutoplayAutoRestart = true });
            auto.Tick(null!, 1000);
            if (auto.Enabled || auto.IsRestarting) throw new Exception("F10 or auto-restart remained enabled in multiplayer");
            InputLog.Events.Clear();
            var enqueue = typeof(InputLog).GetMethod("PreEnqueue", BindingFlags.Static | BindingFlags.NonPublic)!;
            enqueue.Invoke(null, new object[] { new EndPlayerTurnAction(run.Players[(seat + 1) % count], 1) });
            if (InputLog.Events.Count != 0) throw new Exception("A teammate's end turn was recorded as the local action");
            enqueue.Invoke(null, new object[] { new EndPlayerTurnAction(run.Players[seat], 1) });
            if (InputLog.Events.Count != 1 || InputLog.Events[0].Verb != Verb.EndTurn)
                throw new Exception("The local player's action was not recorded");
            scenarios++;
        }
        netIdField.SetValue(null, (ulong?)999);
        if (MultiplayerDisplay.LocalPlayer(run) != null) throw new Exception("Unknown local ID fell back to another player");
        netIdField.SetValue(null, null);
        if (MultiplayerDisplay.LocalPlayer(run) != null) throw new Exception("Missing local ID selected another player");
    }
    Console.WriteLine($"PASS: all {scenarios} host/guest seat scenarios identify the local player and block F9/F10/auto-restart");
    Console.WriteLine("PASS: teammate inputs cannot be attributed to the local player");

    var treasureRoom = (TreasureRoom)RuntimeHelpers.GetUninitializedObject(typeof(TreasureRoom));
    foreach (int count in new[] { 2, 3, 4 })
    {
        var relics = Enumerable.Range(0, count)
            .Select(_ => (RelicModel)RuntimeHelpers.GetUninitializedObject(typeof(MiniatureTent))).ToArray();
        var tc = new TreasureContext();
        var d = new Decision(DecisionKind.Treasure, null);
        RoomDecisions.Treasure(treasureRoom, TreasurePhase.Chest, relics, false, tc, d, multiplayer: true);
        if (d.Actions.Count != 1 || d.Actions[0].Verb != Verb.OpenChest || tc.Relics.Count != 0)
            throw new Exception("Unopened multiplayer chest exposed relic choices");
        RoomDecisions.Treasure(treasureRoom, TreasurePhase.Relic, relics, false, tc, d, multiplayer: true);
        if (tc.Relics.Count != count || d.Actions.Count != count || d.Actions.Any(a => a.Verb != Verb.ChooseOption))
            throw new Exception("Multiplayer chest must offer all relic votes and no SKIP/PROCEED");
        for (int i = 0; i < count; i++)
            if (!ReferenceEquals(d.Actions[i].Source.Object, relics[i])) throw new Exception("Relic choice points at another relic");
        RoomDecisions.Treasure(treasureRoom, TreasurePhase.Relic, relics, true, tc, d, multiplayer: true);
        if (d.Actions.Count != 1 || d.Actions[0].Verb != Verb.Proceed || tc.Relics.Count != 0)
            throw new Exception("Resolved chest retained obsolete choices");
        RoomDecisions.Treasure(treasureRoom, TreasurePhase.Relic, Array.Empty<RelicModel>(), true, tc, d, multiplayer: true);
        if (d.Actions.Single().Verb != Verb.Proceed) throw new Exception("Empty chest cannot proceed");
        RoomDecisions.Treasure(treasureRoom, TreasurePhase.Relic, relics, false, tc, d);
        if (!d.Actions.Any(a => a.Verb == Verb.Skip)) throw new Exception("Solo chest lost its skip action");
    }
    Console.WriteLine("PASS: 2/3/4-player chest opening, all relic choices, resolution and empty chest; solo SKIP preserved");

    foreach (Exception fault in new Exception[] { new InvalidOperationException("shared event is changing page"),
                 new ArgumentOutOfRangeException("treasure vote index"), new NotSupportedException("unknown multiplayer option") })
    {
        if (MultiplayerDisplay.TryObserve(() => throw fault, out Exception? error) || !ReferenceEquals(error, fault))
            throw new Exception("A multiplayer observation fault escaped or was not reported");
        bool recovered = false;
        if (!MultiplayerDisplay.TryObserve(() => recovered = true, out error) || !recovered || error != null)
            throw new Exception("Observation could not recover after an unsupported multiplayer screen");
    }
    Console.WriteLine("PASS: shared-event/treasure/unknown-option exceptions are isolated and subsequent observations recover");
    RunState solo = MakeRun(1);
    stateField.SetValue(RunManager.Instance, solo);
    netIdField.SetValue(null, (ulong?)100);
    var soloDecision = new Decision(DecisionKind.Map, null) { Episode = new RunContext(solo, new EpisodeCounters()) };
    configureView.Invoke(null, new object[] { options, soloDecision });
    if (MultiplayerDisplay.Active || options.ViewMode != 0 || options.ViewSeat != -1 || !options.SeesPrivate(0))
        throw new Exception("Returning to solo failed to restore the original view");
    Console.WriteLine("PASS: multiplayer -> solo restores TEAM encoding and permits solo automation");
}
finally
{
    stateField.SetValue(RunManager.Instance, oldState);
    netIdField.SetValue(null, oldNetId);
    InputLog.Events.Clear();
}
return 0;
