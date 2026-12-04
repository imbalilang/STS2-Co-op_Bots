using System.Reflection;
using CombatSolver;
using CombatSolver.HotSearch;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Players;

namespace CoopBots.Kernel;

/// <summary>
/// Migration bridge to the vendored CombatSolver v1.0.6 library.
///
/// Capture roots and settings on the main thread. Only detached search inputs
/// cross to the worker. Results are resolved against the live seat on adoption.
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
        return Capture(combat, seat, beamWidth, maxExpandedNodes, displayNames, battleDamage)
            .Solve(budgetMilliseconds, cancellationToken);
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
        var inputs = Capture(combat, seat, beamWidth, maxExpandedNodes, displayNames, battleDamage);
        return Task.Run(() => inputs.Solve(budgetMilliseconds, cancellationToken), cancellationToken);
    }

    internal sealed record SeatInputs(CombatRootSnapshot Root, SolverDisplayNames Names,
        BattleDamageSnapshot Damage, SearchPolicySnapshot Policy)
    {
        internal SolverResult Solve(int milliseconds, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var policy = Policy with { BudgetOverrideMilliseconds = Math.Max(1, milliseconds),
                MaxCombatSolveSeconds = Math.Max(1, milliseconds / 1000.0) };
            return HotSearchCoordinator.Solve(Root, Names, Damage, policy, cancellation);
        }
    }

    internal static SeatInputs Capture(
        CombatState combat,
        Player seat,
        int beamWidth = 8,
        int maxExpandedNodes = 1200,
        SolverDisplayNames? displayNames = null,
        BattleDamageSnapshot? battleDamage = null)
    {
        EnsureLogger();
        var root = CombatRootSnapshot.Capture(combat, selectedPlayer: seat);
        var names = displayNames ?? SolverDisplayNames.Capture(combat, seat);
        var damage = battleDamage ?? CaptureDamage(seat);
        var settings = SolverSettings.Capture();
        var policy = SolverController.CaptureSearchPolicy(
            settings, combat, includeTurnSetup: false, theftPolicy: null, selectedPlayer: seat) with
        {
            Profile = new SolverSearchProfile(
                beamWidth, maxExpandedNodes, 6, 4, 6, 1000),
            FixedBudget = true,
            MaxDegreeOfParallelism = 1,
            AdaptiveEscalationEnabled = false,
        };
        return new(root, names, damage, policy);
    }

    private static BattleDamageSnapshot CaptureDamage(Player seat)
    {
        var history = CombatManager.Instance.History.Entries;
        var lost = history.OfType<DamageReceivedEntry>().Where(entry => ReferenceEquals(entry.Receiver, seat.Creature))
            .Sum(entry => Math.Max(0, entry.Result.UnblockedDamage));
        var used = history.OfType<PotionUsedEntry>().Where(entry => ReferenceEquals(entry.Actor, seat.Creature))
            .Select(entry => entry.Potion.Id.Entry).ToArray();
        return new(lost, 0, used.Length, used);
    }
}
