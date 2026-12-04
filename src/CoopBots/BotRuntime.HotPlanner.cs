using CoopBots.Kernel;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;

namespace CoopBots;

public static partial class BotRuntime
{
    private static readonly CombatSolver106Driver HotPlanner = new();
    private static (uint Action, int Round)? partyRoot;
    private static bool UseHotSolver => Environment.GetEnvironmentVariable("COOPBOTS_CS106_DRIVER") != "0";

    private static void ResetHotPlanner()
    {
        HotPlanner.Cancel();
        partyRoot = null;
    }

    private static KernelCombatPlanner.Status PollCombat(CombatState combat, IReadOnlyList<Player> eligible,
        uint action, bool humansFinished, BotDifficulty difficulty, out TeamCombatPlanner.Decision? joint,
        out KernelCombatPlanner.PotionPlan? potion, out Player? end)
    {
        joint = null;
        potion = null;
        end = null;
        var focus = BotCooperation.FocusTarget;
        var root = (action, combat.RoundNumber);
        if (UseHotSolver && partyRoot != root && !KernelPlanner.IsSearching && !KernelPlanner.HasPendingStep)
        {
            KernelPlanner.DiscardConfirmation();
            if (humansFinished && KernelCombatPlanner.Perf != KernelCombatPlanner.TournamentPerf.Low
                && !RequiresPartyModel(combat, eligible, focus))
            {
                // Pro previously gave each seat a full second, serially on the game thread.
                // The whole team now shares the same Pro allowance and Flash scales from it.
                var budget = KernelCombatPlanner.HotRequestBudget(difficulty);
                var proposals = HotPlanner.Poll(combat, eligible, action, KernelInputObserver.Revision, focus, budget);
                if (proposals is null) return KernelCombatPlanner.Status.Pending;
                var chosen = SelectHotOpening(combat, eligible, proposals, focus);
                if (chosen is not null)
                {
                    if (chosen.Card is { } card)
                        joint = new(chosen.Player, new(card, chosen.Target, 0, "cs106", Choices: chosen.Choices), 1);
                    else if (chosen.Potion is { } bottle)
                        potion = new(bottle, chosen.Target, "cs106", chosen.Choices);
                    else end = chosen.Player;
                    return KernelCombatPlanner.Status.Ready;
                }
            }
            partyRoot = root;
            Log.Info($"CoopBots planner: party search round={combat.RoundNumber} action={action}");
        }
        HotPlanner.Cancel();
        return KernelPlanner.Poll(combat, eligible, action, focus, humansFinished, difficulty, out joint);
    }

    // The upstream hot state holds one player. Shared-target effects and
    // explicit focus use the existing party simulation and its own choice contracts.
    internal static bool RequiresPartyModel(CombatState combat, IReadOnlyList<Player> eligible, uint? focus)
    {
        if (focus.HasValue) return true;
        if (combat.Players.Count <= 1) return false;
        return eligible.Any(player => player.PlayerCombatState!.Hand.Cards.Any(card =>
                (card.MultiplayerConstraint == CardMultiplayerConstraint.MultiplayerOnly
                    || card.TargetType is TargetType.AnyAlly or TargetType.AllAllies or TargetType.AnyPlayer)
                && card.CanPlay())
            || player.CanUseOrRemovePotions && player.Potions.Any(bottle =>
                bottle.TargetType is TargetType.AnyAlly or TargetType.AnyPlayer
                && !bottle.IsQueued && bottle.PassesCustomUsabilityCheck));
    }

    internal static CombatSolver106Decision? SelectHotOpening(CombatState combat, IReadOnlyList<Player> eligible,
        IReadOnlyList<CombatSolver106Decision> moves, uint? focus)
    {
        var cards = moves.Where(move => move.Card is not null).ToArray();
        if (moves.Any(move => move.Potion is not null) && cards.Length > 0
            && BotPotionPlanner.Choose(eligible, combat.Players, false) is { } rescue
            && (rescue.Preemptive || rescue.SavedLives > 0)
            && moves.FirstOrDefault(move => move.Potion == rescue.Potion && move.Target == rescue.Target) is { } urgent)
            return urgent;
        if (cards.Length > 1)
        {
            var openings = cards.Select(move => (move.Card!, move.Target)).ToHashSet();
            var team = TeamCombatPlanner.OrderHotOpenings(eligible, combat.Players, focus, openings);
            if (team is not null)
                return cards.First(move => move.Card == team.Move.Card && move.Target == team.Move.Target);
        }
        return cards.FirstOrDefault() ?? moves.FirstOrDefault(move => move.Potion is not null)
            ?? moves.FirstOrDefault(move => move.EndTurn);
    }
}
