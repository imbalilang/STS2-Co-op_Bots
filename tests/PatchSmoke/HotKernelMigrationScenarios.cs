using CoopBots.Kernel.Vendor106.HotKernel;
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
/// Migration stage 2 (route B) probe: capture each seat of a real multiplayer
/// CombatState into the v1.0.6 HotKernel state and drive one action. This is
/// evidence that the single-player hot state can be fed per-seat, not a claim
/// that CoopBots' team semantics are represented.
/// </summary>
internal static class HotKernelMigrationScenarios
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception("HotKernel migration: " + message); }

    internal static void Run()
    {
        TestEnvironment.Ensure();
        // The hot template builder reads canonical powers, and 0.114's
        // GalvanicPower formats an affliction title; the headless harness has no
        // localization database, so hand it empty text like the other suites do.
        var display = new Harmony("coopbots.test.hotkernel-migration");
        display.Patch(
            AccessTools.Method(typeof(MegaCrit.Sts2.Core.Localization.LocString), nameof(MegaCrit.Sts2.Core.Localization.LocString.GetFormattedText)),
            prefix: new HarmonyMethod(typeof(HotKernelMigrationScenarios), nameof(FormattedText)));
        try { CaptureAndStep(); }
        finally { display.UnpatchAll(display.Id); }
    }

    private static bool FormattedText(ref string __result) { __result = ""; return false; }

    private static void CaptureAndStep()
    {
        var ps = Enumerable.Range(0, 2).Select(i =>
            Player.CreateForNewRun<Deprived>(UnlockState.all, (ulong)(700 + i))).ToArray();
        var run = RunState.CreateForTest(ps, seed: "HOTKERNEL-106");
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
        enemy.SetMaxHpInternal(140);
        enemy.SetCurrentHpInternal(120);
        ps[0].PlayerCombatState!.Hand.AddInternal(c.CreateCard<StrikeIronclad>(ps[0]));
        ps[1].PlayerCombatState!.Hand.AddInternal(c.CreateCard<DefendSilent>(ps[1]));

        var local = HotRootBuilder.BuildFromLive(c, ps[0]);
        Check(local.RootState.Player.CurrentHp == 70 && local.RootState.Player.MaxHp == 80,
            "local seat capture must carry that seat's HP");
        Check(local.RootState.Energy == 3, "local seat capture must carry energy");

        // The second seat is the one LocalContext.GetMe would never choose; the
        // per-seat import patch must still capture it exactly.
        var remote = HotRootBuilder.BuildFromLive(c, ps[1]);
        Check(remote.RootState.Player.CurrentHp == 55,
            "remote seat capture must carry the remote seat's HP, not the local player's");
        Check(remote.RootState.RosterCount == 1 && remote.RootState.EnemyCount == 1,
            "both seats must see the same enemy roster");

        Span<HotAction> actions = stackalloc HotAction[64];
        var remoteActions = HotCombatEngine.EnumerateLegalActions(
            remote.RootState, remote.RootCold, remote.Rules, actions);
        Check(remoteActions >= 1, "remote seat must enumerate legal actions");

        var state = local.RootState;
        var cold = local.RootCold;
        var count = HotCombatEngine.EnumerateLegalActions(state, cold, local.Rules, actions);
        HotAction? attack = null;
        for (var i = 0; i < count; i++)
            if (actions[i].Kind == HotActionKind.PlayCard && actions[i].TargetEnemySlot >= 0)
                attack = actions[i];
        var play = attack ?? throw new Exception("HotKernel migration: local seat must offer a targeted attack");
        var enemySlot = play.TargetEnemySlot;
        var before = state.Enemies[enemySlot].Vital.CurrentHp;
        var result = HotCombatEngine.Step(ref state, ref cold, local.Rules, new HotExecScratch(), play);
        Check(result.Executed && !result.NeedsChoice, "the captured attack must execute without a choice");
        var after = state.Enemies[enemySlot].Vital.CurrentHp;
        Check(after < before, "the captured attack must reduce enemy HP");

        Console.WriteLine(
            $"PASS: v1.0.6 HotKernel captures both seats (local 70, remote 55), enumerates {count} local actions and executes Strike for {before - after} damage.");
    }
}
