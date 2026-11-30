using CombatSolver;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace CoopBots.Kernel;

internal readonly record struct CombatSolver106Decision(
    Player Player,
    CardModel? Card,
    Creature? Target,
    PotionModel? Potion,
    bool EndTurn,
    string Reason,
    CombatSolver106ChoiceSession? ChoiceSession);

/// <summary>
/// Route-B team layer, first cut: ask the v1.0.6 solver for each eligible seat's
/// next action and prefer any concrete play (card or potion) over ending a turn.
/// This is deliberately minimal — it orders seats, not their joint plans — and
/// the old planner still owns production decisions.
///
/// A card whose plan carries a menu is returned together with a
/// CombatSolver106ChoiceSession, which answers the menu in v1.0.6 state-key
/// format. The session is local: transporting it to remote clients is not wired
/// yet, so only the host's own seats can use menu-bearing cards.
/// </summary>
internal static class CombatSolver106Driver
{
    internal static CombatSolver106Decision? Choose(
        CombatState combat,
        IReadOnlyList<Player> seats,
        int budgetMilliseconds = 1_000,
        SolverDisplayNames? displayNames = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(combat);
        ArgumentNullException.ThrowIfNull(seats);
        Player? endTurnSeat = null;
        foreach (var seat in seats)
        {
            var hand = seat.PlayerCombatState?.Hand.Cards;
            if (hand is null) continue;
            SolverResult result;
            CombatSolver106ResolvedAction action;
            try
            {
                result = CombatSolver106Host.SolveSeat(
                    combat, seat, budgetMilliseconds, displayNames: displayNames,
                    cancellationToken: cancellationToken);
                action = CombatSolver106Plan.ResolveFirstAction(combat, seat, result);
            }
            catch (Exception error)
            {
                // A solver failure must never stop the tick: the caller falls
                // back to the existing planner. Report each distinct failure
                // once so a live run can say why the driver abstained.
                ReportFailureOnce(seat, error);
                continue;
            }
            ReportOnce($"CoopBots cs106 first action: seat={seat.NetId} kind={action.Kind} "
                + $"card={action.Card?.Id.Entry} choices={action.HasChoices} "
                + $"target={action.Target?.CombatId}");
            switch (action.Kind)
            {
                case PlanActionKind.PlayCard when action.Card is { } card:
                    if (!hand.Contains(card) || !card.CanPlayTargeting(action.Target))
                    {
                        ReportOnce($"CoopBots cs106 skip: seat={seat.NetId} card={card.Id.Entry} "
                            + $"inHand={hand.Contains(card)} canPlay={card.CanPlayTargeting(action.Target)}");
                        continue;
                    }
                    var session = action.PlanChoices is { Count: > 0 } planChoices
                        ? new CombatSolver106ChoiceSession(seat, card, planChoices)
                        : null;
                    return new(seat, card, action.Target, null, false, "cs106", session);
                case PlanActionKind.UsePotion:
                {
                    // Potion menus are not wired into the choice bridge yet.
                    if (action.HasChoices) continue;
                    var potion = seat.GetPotionAtSlotIndex(action.PotionSlot);
                    if (potion is null
                        || !string.Equals(potion.Id.Entry, action.PotionId, StringComparison.Ordinal))
                        continue;
                    // A targeted potion enqueued without its creature is canceled by
                    // the game and retried forever (live multiplayer: FIRE_POTION).
                    if (potion.TargetType is MegaCrit.Sts2.Core.Entities.Cards.TargetType.AnyEnemy
                            or MegaCrit.Sts2.Core.Entities.Cards.TargetType.AnyAlly
                        && action.Target is null)
                    {
                        ReportOnce($"CoopBots cs106 skip: seat={seat.NetId} potion={potion.Id.Entry} missing target");
                        continue;
                    }
                    return new(seat, null, action.Target, potion, false, "cs106-potion", null);
                }
                case PlanActionKind.EndTurn:
                    endTurnSeat ??= seat;
                    break;
            }
        }
        if (endTurnSeat is { } seatToEnd)
            return new(seatToEnd, null, null, null, true, "cs106-end", null);
        return null;
    }

    private static readonly HashSet<string> ReportedFailures = new(StringComparer.Ordinal);

    private static void ReportOnce(string message)
    {
        lock (ReportedFailures)
        {
            if (!ReportedFailures.Add(message)) return;
        }
        MegaCrit.Sts2.Core.Logging.Log.Info(message);
    }

    private static void ReportFailureOnce(Player seat, Exception error)
    {
        var message = $"CoopBots cs106 solve failed for seat {seat.NetId}: "
            + $"{error.GetBaseException().GetType().Name}: {error.GetBaseException().Message}";
        lock (ReportedFailures)
        {
            if (!ReportedFailures.Add(message)) return;
        }
        MegaCrit.Sts2.Core.Logging.Log.Warn(message);
    }
}
