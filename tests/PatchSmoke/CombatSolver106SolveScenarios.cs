using System.Reflection;
using System.Text.Json;
using CoopBots.Kernel;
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
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

/// <summary>
/// Migration stage 3 probe: drive the vendored v1.1.1 search library end to end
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
            $"PASS: v1.1.1 search solved seat {ps[0].NetId}: actions={result.BestNode.Actions.Count}, "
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

        var first = CombatSolver106Plan.ResolveFirstAction(c, ps[0], result.StartTurnNumber,
            result.BestNode.Actions) ?? throw new InvalidOperationException("Missing fixture opening for first seat.");
        Check(first.Kind == PlanActionKind.EndTurn || first.Card is not null || first.PotionId.Length > 0,
            "resolved plan action must carry a live card, potion or end-turn");
        if (first.Kind == PlanActionKind.PlayCard)
            Check(ps[0].PlayerCombatState!.Hand.Cards.Contains(first.Card!),
                "resolved plan card must be in the live hand");
        var remoteFirst = CombatSolver106Plan.ResolveFirstAction(c, ps[1], hostResult.StartTurnNumber,
            hostResult.BestNode.Actions) ?? throw new InvalidOperationException("Missing fixture opening for second seat.");
        var turn = result.StartTurnNumber;
        var end = new PlanAction(PlanActionKind.EndTurn, turn);
        // RED on the four-seat opening: "System.InvalidOperationException: 计划里没有当前回合的动作。"
        Check(CombatSolver106Plan.ResolveFirstAction(c, ps[0], turn, []) is null
            && CombatSolver106Plan.ResolveFirstAction(c, ps[0], turn, [end with { Turn = turn + 1 }]) is null
            && CombatSolver106Plan.ResolveFirstAction(c, ps[0], turn - 1, [end]) is null
            && CombatSolver106Plan.ResolveFirstAction(c, ps[0], turn, [end])?.Kind == PlanActionKind.EndTurn,
            "an exhausted or stale hot plan must yield to replanning and only an explicit current EndTurn may end a seat");
        Console.WriteLine("PASS: exhausted and stale seat plans request replanning without an implicit end turn.");
        if (remoteFirst.Kind == PlanActionKind.PlayCard)
            Check(ps[1].PlayerCombatState!.Hand.Cards.Contains(remoteFirst.Card!),
                "remote resolved plan card must be in the remote seat's hand");
        Console.WriteLine(
            $"PASS: resolved first actions local={first.Kind}:{first.Card?.Id.Entry ?? first.PotionId} "
            + $"remote={remoteFirst.Kind}:{remoteFirst.Card?.Id.Entry ?? remoteFirst.PotionId}.");

        var driver = new CombatSolver106Driver();
        IReadOnlyList<CombatSolver106Decision> Finish(Player[] seats, uint action = 1)
        {
            IReadOnlyList<CombatSolver106Decision>? moves = null;
            Check(SpinWait.SpinUntil(() => (moves = driver.Poll(c, seats, action, 0, null, 1000, names)) is not null,
                TimeSpan.FromSeconds(15)), "team search must finish");
            return moves!;
        }
        Check(driver.Poll(c, ps, 1, 0, null, 1000, names) is null && driver.IsSearching,
            "first poll must yield to the game before adopting a result");
        var proposals = Finish(ps);
        // RED (first-seat-only capture): "one team request must consider concrete plays from both seats".
        Check(proposals.Count == 2 && proposals.Any(move => move.Player == ps[0] && move.Card?.Id.Entry == "STRIKE_IRONCLAD")
            && proposals.Any(move => move.Player == ps[1] && move.Card?.Id.Entry == "DEFEND_SILENT"),
            "one team request must consider concrete plays from both seats");
        Check(driver.Poll(c, ps, 2, 0, null, 1000, names) is null, "changed board starts a new request");
        var remoteDecision = Finish([ps[1]], 3);
        Check(remoteDecision.Count == 1 && remoteDecision[0].Player == ps[1]
            && remoteDecision[0].Card?.Id.Entry == "DEFEND_SILENT", "a retired request cannot move a former seat");
        Console.WriteLine("PASS: production hot poll yields, orders multiple seats and retires obsolete requests.");

        var choicePlayer = ConstructionParallelScenarios.Fixture();
        var optionA = ConstructionParallelScenarios.Card("STRIKE_IRONCLAD", choicePlayer);
        var optionB = ConstructionParallelScenarios.Card("STRIKE_IRONCLAD", choicePlayer);
        // Same id/upgrade but a different choice-state key (the key includes
        // BaseReplayCount), so the state-key test can prove preference.
        optionB.BaseReplayCount = 1;
        var options = new[] { optionA, optionB };
        var occurrenceChoice = new PlanCardChoice(PlanChoiceEffect.Exhaust, PileType.Hand,
            new[] { new PlanCardToken("STRIKE_IRONCLAD", optionB.CurrentUpgradeLevel, "", 0, 1, "Strike") });
        IReadOnlyList<CardModel>? Select(PlanCardChoice choice, int min, int max)
        {
            var plan = CombatSolver106ChoicePlan.ToContract(choice, ps[1].NetId, "BURNING_PACT");
            var wire = JsonSerializer.Deserialize<KernelChoice>(JsonSerializer.Serialize(plan))!;
            return wire.ResolveMenu(ps[1].NetId, options, min, max, "BURNING_PACT");
        }
        var occurrenceResolved = Select(occurrenceChoice, 1, 1);
        Check(occurrenceResolved is { Count: 1 } && ReferenceEquals(occurrenceResolved[0], optionB),
            "choice plan must select the planned occurrence");
        var stateChoice = new PlanCardChoice(PlanChoiceEffect.Exhaust, PileType.Hand,
            new[]
            {
                new PlanCardToken("STRIKE_IRONCLAD", optionB.CurrentUpgradeLevel,
                    CardChoiceSupport.ChoiceCardKey(optionB), 0, 0, "Strike"),
            });
        var stateResolved = Select(stateChoice, 1, 1);
        Check(stateResolved is { Count: 1 } && ReferenceEquals(stateResolved[0], optionB),
            "choice plan must prefer the planned state key");
        Check(Select(occurrenceChoice, 2, 2) is null,
            "choice plan must reject a bounds mismatch");
        var duplicate = occurrenceChoice with { Cards = [occurrenceChoice.Cards[0], occurrenceChoice.Cards[0]] };
        // RED: CombatSolver106 solve: one physical card cannot fill two slots in a planned menu
        Check(Select(duplicate, 2, 2) is null,
            "one physical card cannot fill two slots in a planned menu");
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

        CheckMelodyRound(c, ps[0], ps[1]);
    }

    private static void CheckMelodyRound(CombatState combat, Player owner, Player ally)
    {
        var history = CombatManager.Instance.History;
        var entries = (System.Collections.IList)AccessTools.Field(history.GetType(), "_entries").GetValue(history)!;
        var originalCount = entries.Count;
        try
        {
            var shield = combat.CreateCard<HarmonicShield>(owner);
            owner.PlayerCombatState!.Hand.AddInternal(shield);
            var cadence = combat.CreateCard<SteadyCadence>(owner);
            owner.PlayerCombatState.Hand.AddInternal(cadence);
            for (int i = 0; i < 3; ++i)
                owner.PlayerCombatState.DrawPile.AddInternal(combat.CreateCard<DefendIronclad>(owner));
            ModelDb.Power<DexterityPower>().ToMutable().ApplyInternal(owner.Creature, 2, true);
            void Start(CardModel card) => history.CardPlayStarted(combat, new CardPlay {
                Card = card, Player = card.Owner, Target = null, ResultPile = PileType.Discard,
                Resources = new() { EnergySpent = 0, EnergyValue = 0, StarsSpent = 0, StarValue = 0 },
                IsAutoPlay = false, PlayIndex = 0, PlayCount = 1 });
            Start(combat.CreateCard<ChoKi>(owner));
            Start(combat.CreateCard<WahBlast>(ally));
            CheckCardPreviews(combat, owner, shield, cadence);
            var root = KernelSession.Capture(combat);
            decimal Shield(KernelSession branch)
            {
                var card = branch.Simulator.State.FindCard(shield)!;
                Check(CoopBots.Kernel.Vendor.CalculatedVarSpecRegistry.TryCalculate(
                    (MegaCrit.Sts2.Core.Localization.DynamicVars.CalculatedVar)card.Preview.DynamicVars["CalculatedBlockGains"],
                    branch.Simulator, card, null, out var block),
                    "Harmonic Shield must have a branch-local block gain count");
                return block;
            }
            var baseBlock = shield.DynamicVars.CalculationBase.BaseValue;
            var native = baseBlock + shield.DynamicVars["CalculationExtra"].BaseValue
                * MegaCrit.Sts2.Core.Commands.MelodyCmd.MelodyCount(owner);
            var next = root.Fork();
            ((CoopBots.Kernel.Vendor.SimulatedCombatState)next.Simulator.State.CombatState).BeginSideTurn(owner.Creature);
            // RED: CombatSolver106 solve: Harmonic Shield must forget prior-turn melodies in the advanced fork only
            Check(Shield(root) == native && native > baseBlock && Shield(next) == baseBlock,
                "Harmonic Shield must forget prior-turn melodies in the advanced fork only");
            // RED with one gain: CombatSolver106 solve: each Harmonic Shield gain must apply Dexterity separately:
            var block = root.Fork();
            Check(block.Play(shield, null, out var why)
                && block.Block(owner.Creature) == 3 * (shield.DynamicVars.Block.IntValue + 2),
                "each Harmonic Shield gain must apply Dexterity separately: " + why);
            // RED drawing zero: CombatSolver106 solve: Steady Cadence must draw before clearing only its owner's melodies:
            var draw = root.Fork();
            Check(draw.Play(cadence, null, out why)
                && draw.Hand(owner).Count == root.Hand(owner).Count - 1 + 2
                && Shield(draw) == baseBlock && Shield(root) == native
                && ((CoopBots.Kernel.Vendor.SimulatedCombatState)draw.Simulator.State.CombatState).MelodyCount(ally) == 1,
                "Steady Cadence must draw before clearing only its owner's melodies: " + why);
            // RED ignoring loss: CombatSolver106 solve: capture must replay melody loss in order and freeze the original history
            history.MelodiesLost(combat, owner);
            Start(combat.CreateCard<WahBlast>(owner));
            var afterLoss = KernelSession.Capture(combat);
            Check(Shield(afterLoss) == baseBlock + MegaCrit.Sts2.Core.Commands.MelodyCmd.MelodyCount(owner)
                && Shield(afterLoss) == baseBlock + 1 && Shield(root.Fork()) == native,
                "capture must replay melody loss in order and freeze the original history");
            // RED at fixed count 1: CombatSolver106 solve: Sculpting Strike+ must resolve one two-card menu for each pair of three cards
            var strike = combat.CreateCard<SculptingStrike>(owner);
            strike.UpgradeInternal();
            strike.FinalizeUpgradeInternal();
            owner.PlayerCombatState.Hand.AddInternal(strike);
            var choice = KernelSession.Capture(combat);
            var branches = choice.CardBranches(strike, choice.Enemies.Single()).ToArray();
            Check(branches.Length == 3 && branches.All(b => b.Boundary.Length == 0
                && b.Choices is [{ Minimum: 2, Maximum: 2, Cards.Count: 2 }]
                && b.State.Hand(owner).Count(card => b.State.Simulator.State.FindCard(card)!.Preview.Keywords
                    .Contains(CardKeyword.Ethereal)) == 2),
                "Sculpting Strike+ must resolve one two-card menu for each pair of three cards");
            Console.WriteLine("PASS: v0.115 party play resolves repeated block, melody loss, draw and Sculpting Strike+.");
            // RED without the participant filter: CombatSolver106 solve: Tainted must expire only for participants starting their turn
            ModelDb.Power<TaintedPower>().ToMutable().ApplyInternal(owner.Creature, 2, true);
            ModelDb.Power<TaintedPower>().ToMutable().ApplyInternal(ally.Creature, 1, true);
            var extraTurn = KernelSession.Capture(combat).Fork().Simulator;
            var state = (CoopBots.Kernel.Vendor.SimulatedCombatState)extraTurn.State.CombatState;
            CoopBots.Kernel.Vendor.TurnStartPowerSupport.TriggerBeforeSideTurnStart(extraTurn, state, [owner.Creature]);
            Check(state.GetAmount<TaintedPower>(owner.Creature) == 0
                && state.GetAmount<TaintedPower>(ally.Creature) == 1,
                "Tainted must expire only for participants starting their turn");
            Console.WriteLine("PASS: party projection matches native melody ownership and resets the next turn independently.");
        }
        finally { while (entries.Count > originalCount) entries.RemoveAt(entries.Count - 1); }
    }

    // RED: CombatSolver106 solve: v0.115 card preview mismatch: TWIN_SHOT, WAH_KI, TIMBER, HARMONIC_SHIELD, STEADY_CADENCE
    private static void CheckCardPreviews(CombatState combat, Player owner, CardModel shield, CardModel cadence)
    {
        var issues = new List<string>();
        foreach (var card in new CardModel[] { combat.CreateCard<TwinShot>(owner), combat.CreateCard<WahKi>(owner) })
        {
            var facts = CoopBots.GeniusCombatStrategy.Analyze(card, null, 3, 1);
            if (facts.Hits != card.DynamicVars.HitCount.IntValue
                || facts.TotalDamage != card.DynamicVars.Damage.IntValue * facts.Hits)
                issues.Add(card.Id.Entry);
        }
        var timber = combat.CreateCard<Timber>(owner);
        if (CoopBots.GeniusCombatStrategy.Analyze(timber, null, 3, 1).DamagePerEnemy != timber.DynamicVars.Damage.IntValue)
            issues.Add(timber.Id.Entry);
        if (CoopBots.GeniusCombatStrategy.Analyze(shield, null, 3, 1).Block != 3 * (double)shield.DynamicVars.Block.PreviewValue)
            issues.Add(shield.Id.Entry);
        if (CoopBots.GeniusCombatStrategy.Analyze(cadence, null, 3, 1).Draw != 2)
            issues.Add(cadence.Id.Entry);
        Check(issues.Count == 0, "v0.115 card preview mismatch: " + string.Join(", ", issues));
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
