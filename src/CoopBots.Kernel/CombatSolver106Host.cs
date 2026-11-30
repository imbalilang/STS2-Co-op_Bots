using System.Reflection;
using CombatSolver;
using CombatSolver.HotSearch;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;

namespace CoopBots.Kernel;

/// <summary>
/// Migration bridge to the vendored CombatSolver v1.0.6 library.
///
/// This is the per-seat solve entry: capture one seat's root, build the
/// production policy for that seat, and run upstream's search. It does not yet
/// replace the 0.41 KernelSession decision path; the planner switch and the
/// team-coordination layer are separate migration stages (route B).
///
/// The upstream library expects Entry.Logger to exist before policy capture
/// (the diagnostic sink binds to its journal). Its [ModInitializer] is stripped
/// at import, so the logger is installed here instead of running the standalone
/// mod's initializer.
/// </summary>
internal static class CombatSolver106Host
{
    private static readonly object LoggerGate = new();
    private static bool loggerReady;

    private static void EnsureLogger()
    {
        if (loggerReady) return;
        lock (LoggerGate)
        {
            if (loggerReady) return;
            var directory = Path.Combine(Path.GetTempPath(), "CoopBots", "CombatSolver106");
            Directory.CreateDirectory(directory);
            var field = typeof(Entry).GetField(
                "<Logger>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(typeof(Entry).FullName, "<Logger>k__BackingField");
            field.SetValue(null, new CombatSolverLog(directory));
            loggerReady = true;
        }
    }

    /// <summary>
    /// Solve one seat from a live, main-thread combat state.
    /// <paramref name="displayNames"/> is injectable so headless tests can skip
    /// the localization-backed capture; production passes null and the library
    /// captures names from the game.
    /// </summary>
    internal static SolverResult SolveSeat(
        CombatState combat,
        Player seat,
        int budgetMilliseconds = 2_000,
        int beamWidth = 8,
        int maxExpandedNodes = 1_200,
        SolverDisplayNames? displayNames = null,
        BattleDamageSnapshot? battleDamage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(combat);
        ArgumentNullException.ThrowIfNull(seat);
        EnsureLogger();
        var (root, names, damage, policy) = BuildSolveInputs(
            combat, seat, budgetMilliseconds, beamWidth, maxExpandedNodes, displayNames, battleDamage);
        return HotSearchCoordinator.Solve(root, names, damage, policy, cancellationToken);
    }

    /// <summary>
    /// Capture and policy construction happen on the calling (main) thread; the
    /// search itself runs on the thread pool against the detached root, which is
    /// what a live driver must poll instead of blocking the game tick.
    /// </summary>
    internal static Task<SolverResult> BeginSolveSeat(
        CombatState combat,
        Player seat,
        int budgetMilliseconds = 2_000,
        int beamWidth = 8,
        int maxExpandedNodes = 1_200,
        SolverDisplayNames? displayNames = null,
        BattleDamageSnapshot? battleDamage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(combat);
        ArgumentNullException.ThrowIfNull(seat);
        EnsureLogger();
        var (root, names, damage, policy) = BuildSolveInputs(
            combat, seat, budgetMilliseconds, beamWidth, maxExpandedNodes, displayNames, battleDamage);
        return Task.Run(
            () => HotSearchCoordinator.Solve(root, names, damage, policy, cancellationToken),
            cancellationToken);
    }

    private static (CombatRootSnapshot Root, SolverDisplayNames Names,
        BattleDamageSnapshot Damage, SearchPolicySnapshot Policy) BuildSolveInputs(
        CombatState combat,
        Player seat,
        int budgetMilliseconds,
        int beamWidth,
        int maxExpandedNodes,
        SolverDisplayNames? displayNames,
        BattleDamageSnapshot? battleDamage)
    {
        var root = CombatRootSnapshot.Capture(combat, selectedPlayer: seat);
        var names = displayNames ?? SolverDisplayNames.Capture(combat, seat);
        // Upstream's BattleDamageTracker tracks one local player for one fight.
        // A per-seat solve starts from the captured root, so carried damage is
        // zero unless the caller supplies its own seat-scoped accounting.
        var damage = battleDamage ?? new BattleDamageSnapshot(0, 0, 0, Array.Empty<string>());
        var settings = SolverSettings.Capture();
        var policy = SolverController.CaptureSearchPolicy(
            settings, combat, includeTurnSetup: false, theftPolicy: null, selectedPlayer: seat) with
        {
            Profile = new SolverSearchProfile(
                beamWidth, maxExpandedNodes, 6, 4, 6, Math.Max(500, budgetMilliseconds)),
            FixedBudget = true,
            BudgetOverrideMilliseconds = Math.Max(250, budgetMilliseconds),
            MaxDegreeOfParallelism = 1,
            AdaptiveEscalationEnabled = false,
            MaxCombatSolveSeconds = Math.Max(1.0, budgetMilliseconds / 1000.0),
        };
        return (root, names, damage, policy);
    }
}
