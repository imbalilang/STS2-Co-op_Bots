using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Audio.Debug;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

/// <summary>
/// The console host the whole harness runs inside.
///
/// There is no Godot native host in this process, and the game models reach for
/// one on their way through saving, logging and combat state. Stubbing exactly
/// those four entry points — and nothing about cards, hooks or combat rules —
/// is what lets the real models run headlessly.
///
/// Extracted from CooperativeScenarios so the draft sweep can also run on its
/// own (--deck-sim-only). That path exists because the regression suite pins
/// several BuildValue calibrations: an experiment that moves one of them would
/// otherwise abort the suite before the sweep it was meant to measure ever ran.
/// </summary>
internal static class TestEnvironment
{
    private static bool _installed;

    internal static void Ensure()
    {
        if (_installed) return;
        _installed = true;

        TestMode.IsOn = true;
        // PIN THE DECISION POLICY TO THE SEGMENTED SEARCH. Since 0.38.0 the shipped default is
        // the roll-out tournament on an all-bot table, and nearly every planner fixture here
        // drives one bot in its own combat — which IS an all-bot table. Those fixtures guard the
        // segmented search (its deploy/replay/drift/sentinel behaviour), so they must keep
        // running it; the tournament has its own suite in KernelRolloutScenarios, and
        // ChoicePolicyScenarios asserts which one the default picks.
        CoopBots.KernelCombatPlanner.TournamentOverride = false;
        typeof(MegaCrit.Sts2.Core.Modding.ModManager).GetProperty("State")!.SetValue(null,
            MegaCrit.Sts2.Core.Modding.ModManagerState.Skipped);
        var harness = new Harmony("coopbots.test.console");
        harness.Patch(AccessTools.PropertyGetter(typeof(MegaCrit.Sts2.Core.Saves.SaveManager), "Instance"),
            prefix: new HarmonyMethod(typeof(TestEnvironment), nameof(NoSaveAccess)));
        harness.Patch(AccessTools.PropertyGetter(typeof(CombatManager), "IsInProgress"),
            prefix: new HarmonyMethod(typeof(TestEnvironment), nameof(CombatInProgress)));
        harness.Patch(AccessTools.Method(typeof(MegaCrit.Sts2.Core.Logging.ConsoleLogPrinter), "Print"),
            prefix: new HarmonyMethod(typeof(TestEnvironment), nameof(SuppressNativePrint)));
        harness.Patch(AccessTools.Method(typeof(MegaCrit.Sts2.Core.Logging.Logger), "GetIsRunningFromGodotEditor"),
            prefix: new HarmonyMethod(typeof(TestEnvironment), nameof(ConsoleHost)));
        // 0.114's CardPileCmd.DrawInternal plays a debug card-deal sound through
        // NDebugAudioManager. Its static constructor builds Godot StringNames,
        // which crashes (0xC0000005) in this host because there is no Godot
        // native runtime. Skip the constructor; Instance stays null and the
        // null-guarded Play call is a no-op.
        var debugAudioCctor = typeof(NDebugAudioManager).GetConstructor(
            BindingFlags.Static | BindingFlags.NonPublic, binder: null,
            Type.EmptyTypes, modifiers: null);
        if (debugAudioCctor is not null)
            harness.Patch(debugAudioCctor,
                prefix: new HarmonyMethod(typeof(TestEnvironment), nameof(SkipDebugAudioCctor)));
        // PeerVersionInfo.LocalDefault reads NGame.GetGameVersion(), which walks
        // into ReleaseInfoManager and Godot.OS; the first Godot StringName in this
        // host is a native access violation. The tests only need a stable,
        // symmetric peer description, not the shipped version string.
        harness.Patch(AccessTools.Method(typeof(PeerVersionInfo), nameof(PeerVersionInfo.LocalDefault)),
            prefix: new HarmonyMethod(typeof(TestEnvironment), nameof(LocalPeerVersion)));
        // Game 0.114's CardSelectCmd reads RunManager.CardSelectorStack instead
        // of the old static CardSelectCmd selector stack. Fixtures build their
        // own run state and never call RunManager.InitializeShared, so the stack
        // is null and FromHand throws. Bind a stack to the selecting player's
        // run the first time a selection runs; the installed static test
        // selector remains the answer for every empty per-player stack.
        foreach (var method in typeof(CardSelectCmd)
                     .GetMethods(BindingFlags.Public | BindingFlags.Static)
                     .Where(m => !m.IsGenericMethodDefinition
                         && m.GetParameters().Any(p => p.ParameterType == typeof(Player))))
            harness.Patch(method,
                prefix: new HarmonyMethod(typeof(TestEnvironment), nameof(EnsureSelectorStack)));
        MegaCrit.Sts2.Core.Modding.AssemblyInfo.Init();
        ModelDb.Init(typeof(AbstractModel).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(AbstractModel))
                && type.GetConstructor(Type.EmptyTypes) is not null)
            .ToArray());
        MegaCrit.Sts2.Core.Multiplayer.Serialization.ModelIdSerializationCache.Init();
        ModelDb.InitIds();
    }

    private static bool ConsoleHost(ref bool __result) { __result = false; return false; }
    private static bool SuppressNativePrint() => false;
    private static bool NoSaveAccess(ref MegaCrit.Sts2.Core.Saves.SaveManager? __result) { __result = null; return false; }
    private static bool CombatInProgress(ref bool __result) { __result = true; return false; }
    private static bool SkipDebugAudioCctor() => false;
    private static void EnsureSelectorStack(object[] __args)
    {
        var manager = RunManager.Instance;
        if (manager is null || manager.CardSelectorStack is not null) return;
        // Fixtures create their own run states and never call InitializeShared.
        // A single-slot universal collection lets GetSelector(map any player)
        // reach the installed static test selector instead of throwing on a
        // player that belongs to another fixture run.
        AccessTools.PropertySetter(typeof(RunManager), "CardSelectorStack")
            .Invoke(manager, [new CardSelectorStack(AnyPlayerCollection.Instance)]);
    }

    private sealed class AnyPlayerCollection : IPlayerCollection
    {
        internal static readonly AnyPlayerCollection Instance = new();
        private static readonly Player Placeholder =
            (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        public IReadOnlyList<Player> Players { get; } = new[] { Placeholder };
        public int GetPlayerSlotIndex(Player player) => 0;
        public Player GetPlayer(ulong id) => Placeholder;
    }
    private static bool LocalPeerVersion(ref PeerVersionInfo __result)
    {
        __result = default;
        __result.version = "coopbots-tests";
        __result.idDatabaseHash = ModelIdSerializationCache.Hash;
        return false;
    }
}
