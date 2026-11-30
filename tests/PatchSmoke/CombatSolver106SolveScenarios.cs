using System.Reflection;
using CombatSolver;
using CombatSolver.HotSearch;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

/// <summary>
/// Migration stage 3 probe: drive the vendored v1.0.6 search library end to end
/// for one seat of a real multiplayer CombatState. Builds the upstream root
/// snapshot, a minimal display-name table and the production search policy,
/// then runs HotSearchCoordinator.Solve and inspects the returned plan. This is
/// a per-seat solve; team semantics are still the adapter's job.
/// </summary>
internal static class CombatSolver106SolveScenarios
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception("CombatSolver106 solve: " + message); }

    internal static void Run()
    {
        TestEnvironment.Ensure();
        // The hot template builder formats one 0.114 affliction title; the
        // headless harness has no localization database. Display names are
        // built directly below, so empty formatted text is sufficient.
        var display = new Harmony("coopbots.test.combatsolver106-solve");
        display.Patch(
            AccessTools.Method(typeof(MegaCrit.Sts2.Core.Localization.LocString), nameof(MegaCrit.Sts2.Core.Localization.LocString.GetFormattedText)),
            prefix: new HarmonyMethod(typeof(CombatSolver106SolveScenarios), nameof(FormattedText)));
        try { CaptureAndSolve(); }
        finally { display.UnpatchAll(display.Id); }
    }

    private static bool FormattedText(ref string __result) { __result = ""; return false; }

    private static void CaptureAndSolve()
    {
        var logDirectory = Path.Combine(Path.GetTempPath(), "coopbots-combatsolver106-probe");
        Directory.CreateDirectory(logDirectory);
        typeof(Entry).GetProperty("Logger", BindingFlags.Public | BindingFlags.Static)!
            .SetValue(null, new CombatSolverLog(logDirectory));

        var ps = Enumerable.Range(0, 2).Select(i =>
            Player.CreateForNewRun<Deprived>(UnlockState.all, (ulong)(800 + i))).ToArray();
        var run = RunState.CreateForTest(ps, seed: "CS106-SOLVE");
        var c = new CombatState(null, run, run.Modifiers, run.BadgeModels, run.RunModels, null);
        c.RoundNumber = 1;
        for (var i = 0; i < 2; i++)
        {
            var p = ps[i];
            p.ResetCombatState();
            c.AddPlayer(p);
            p.MaxEnergy = 3;
            p.PlayerCombatState!.Phase = PlayerTurnPhase.Play;
            p.PlayerCombatState.GainEnergy(3);
            p.Creature.SetMaxHpInternal(80);
            p.Creature.SetCurrentHpInternal(i == 0 ? 70 : 55);
        }
        var enemy = c.CreateCreature(ModelDb.Monster<PhantasmalGardener>().ToMutable(), CombatSide.Enemy, "first");
        c.AddCreature(enemy);
        enemy.Monster!.SetUpForCombat();
        enemy.Monster.SetMoveImmediate((MoveState)enemy.Monster.MoveStateMachine!.States["FLAIL_MOVE"], true);
        enemy.SetMaxHpInternal(60);
        enemy.SetCurrentHpInternal(60);
        ps[0].PlayerCombatState!.Hand.AddInternal(c.CreateCard<StrikeIronclad>(ps[0]));
        ps[1].PlayerCombatState!.Hand.AddInternal(c.CreateCard<DefendSilent>(ps[1]));

        var root = CombatRootSnapshot.Capture(c, selectedPlayer: ps[0]);
        Check(ReferenceEquals(root.PlayerIdentity, ps[0]), "root snapshot must belong to the requested seat");
        Check(root.HotRoot.RootState.Player.CurrentHp == 70, "root hot state must carry the seat's HP");

        var names = EmptyDisplayNames();
        var damage = new BattleDamageSnapshot(0, 0, 0, Array.Empty<string>());
        var settings = SolverSettings.Capture();
        var policy = SolverController.CaptureSearchPolicy(settings, c, includeTurnSetup: false, theftPolicy: null, selectedPlayer: ps[0]) with
        {
            Profile = new SolverSearchProfile(8, 1200, 6, 4, 6, 5_000),
            FixedBudget = true,
            BudgetOverrideMilliseconds = 2_000,
            MaxDegreeOfParallelism = 1,
            AdaptiveEscalationEnabled = false,
            MaxCombatSolveSeconds = 2.0,
        };

        SolverResult result = HotSearchCoordinator.Solve(root, names, damage, policy, CancellationToken.None);
        Check(result is not null, "search must return a result");
        Check(result!.BestNode.Actions.Count > 0, "search must materialize at least one action");
        Check(result.BestNode.Actions.All(action => action.Turn >= root.StartTurnNumber),
            "plan actions must start at the captured turn");

        Console.WriteLine(
            $"PASS: v1.0.6 search solved seat {ps[0].NetId}: actions={result.BestNode.Actions.Count}, "
            + $"score={result.BestNode.Score:F0}, projected_hp_lost={result.ProjectedBattleHpLost}, "
            + $"potions={result.PotionCount}.");

        // The host is the production-shaped entry: it installs the logger,
        // captures the requested seat, builds the policy, and solves.
        var hostResult = CoopBots.Kernel.CombatSolver106Host.SolveSeat(
            c, ps[1], budgetMilliseconds: 1_000, beamWidth: 6, maxExpandedNodes: 600,
            displayNames: names);
        Check(hostResult.BestNode.Actions.Count > 0, "host per-seat solve must materialize actions");
        Console.WriteLine(
            $"PASS: host solved seat {ps[1].NetId}: actions={hostResult.BestNode.Actions.Count}, "
            + $"score={hostResult.BestNode.Score:F0}, projected_hp_lost={hostResult.ProjectedBattleHpLost}.");

        var first = CoopBots.Kernel.CombatSolver106Plan.ResolveFirstAction(c, ps[0], result);
        Check(first.Kind == PlanActionKind.EndTurn || first.Card is not null || first.PotionId.Length > 0,
            "resolved plan action must carry a live card, potion or end-turn");
        if (first.Kind == PlanActionKind.PlayCard)
            Check(ps[0].PlayerCombatState!.Hand.Cards.Contains(first.Card!),
                "resolved plan card must be in the live hand");
        var remoteFirst = CoopBots.Kernel.CombatSolver106Plan.ResolveFirstAction(c, ps[1], hostResult);
        if (remoteFirst.Kind == PlanActionKind.PlayCard)
            Check(ps[1].PlayerCombatState!.Hand.Cards.Contains(remoteFirst.Card!),
                "remote resolved plan card must be in the remote seat's hand");
        Console.WriteLine(
            $"PASS: resolved first actions local={first.Kind}:{first.Card?.Id.Entry ?? first.PotionId} "
            + $"remote={remoteFirst.Kind}:{remoteFirst.Card?.Id.Entry ?? remoteFirst.PotionId}.");

        var decision = CoopBots.Kernel.CombatSolver106Driver.Choose(
            c, new[] { ps[0], ps[1] }, budgetMilliseconds: 800, displayNames: names);
        Check(decision is { } chosen
            && ReferenceEquals(chosen.Player, ps[0])
            && chosen.Card?.Id.Entry == "STRIKE_IRONCLAD",
            "driver must prefer a concrete play from an eligible seat");
        var remoteDecision = CoopBots.Kernel.CombatSolver106Driver.Choose(
            c, new[] { ps[1] }, budgetMilliseconds: 800, displayNames: names);
        Check(remoteDecision is { } remoteChosen
            && ReferenceEquals(remoteChosen.Player, ps[1])
            && remoteChosen.Card?.Id.Entry == "DEFEND_SILENT",
            "driver must solve a remote-only seat");
        Console.WriteLine(
            $"PASS: driver chose {decision!.Value.Card!.Id.Entry} for {decision.Value.Player.NetId} "
            + $"and {remoteDecision!.Value.Card!.Id.Entry} for {remoteDecision.Value.Player.NetId}.");

        var choicePlayer = ConstructionParallelScenarios.Fixture();
        var optionA = ConstructionParallelScenarios.Card("STRIKE_IRONCLAD", choicePlayer);
        var optionB = ConstructionParallelScenarios.Card("STRIKE_IRONCLAD", choicePlayer);
        // Same id/upgrade but a different choice-state key (the key includes
        // BaseReplayCount), so the state-key test can prove preference.
        optionB.BaseReplayCount = 1;
        var options = new[] { optionA, optionB };
        var occurrenceChoice = new PlanCardChoice(PlanChoiceEffect.Exhaust, PileType.Hand,
            new[] { new PlanCardToken("STRIKE_IRONCLAD", optionB.CurrentUpgradeLevel, "", 0, 1, "Strike") });
        var occurrenceResolved = CoopBots.Kernel.CombatSolver106ChoicePlan.Resolve(
            occurrenceChoice, options, 1, 1);
        Check(occurrenceResolved is { Count: 1 } && ReferenceEquals(occurrenceResolved[0], optionB),
            "choice plan must select the planned occurrence");
        var stateChoice = new PlanCardChoice(PlanChoiceEffect.Exhaust, PileType.Hand,
            new[]
            {
                new PlanCardToken("STRIKE_IRONCLAD", optionB.CurrentUpgradeLevel,
                    CardChoiceSupport.ChoiceCardKey(optionB), 0, 0, "Strike"),
            });
        var stateResolved = CoopBots.Kernel.CombatSolver106ChoicePlan.Resolve(stateChoice, options, 1, 1);
        Check(stateResolved is { Count: 1 } && ReferenceEquals(stateResolved[0], optionB),
            "choice plan must prefer the planned state key");
        Check(CoopBots.Kernel.CombatSolver106ChoicePlan.Resolve(occurrenceChoice, options, 2, 2) is null,
            "choice plan must reject a bounds mismatch");
        Console.WriteLine("PASS: choice plan maps planned tokens onto the live menu options.");

        var asyncTask = CoopBots.Kernel.CombatSolver106Host.BeginSolveSeat(
            c, ps[1], budgetMilliseconds: 800, beamWidth: 6, maxExpandedNodes: 600,
            displayNames: names);
        Check(asyncTask.Wait(TimeSpan.FromSeconds(60)), "async solve must finish within 60s");
        Check(asyncTask.Status == TaskStatus.RanToCompletion
            && asyncTask.Result.BestNode.Actions.Count > 0,
            "async solve must materialize actions");
        Console.WriteLine(
            $"PASS: async solve finished seat {ps[1].NetId}: "
            + $"actions={asyncTask.Result.BestNode.Actions.Count}.");
    }

    private static SolverDisplayNames EmptyDisplayNames()
    {
        var dagger = new DingyDaggerDisplayNames("Dingy", "Fine", "Pristine");
        var ctor = typeof(SolverDisplayNames).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        return (SolverDisplayNames)ctor.Invoke(new object?[]
        {
            new Dictionary<(string Id, int Upgrade), string>(),
            new Dictionary<(string Id, int Upgrade), string>(),
            dagger,
            new Dictionary<string, string>(),
            new Dictionary<string, string>(),
            new Dictionary<string, string>(),
            new Dictionary<uint, string>(),
            new Dictionary<string, int>(),
            false,
            true,
        });
    }
}
