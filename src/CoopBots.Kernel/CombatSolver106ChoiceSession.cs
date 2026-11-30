using CombatSolver;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace CoopBots.Kernel;

/// <summary>
/// One planned card's ordered v1.0.6 choice menus, bound to the seat and card
/// that produced them. Cards are answered only while that card's PlayCardAction
/// is the action currently running, so a stale plan cannot consume an unrelated
/// menu. This is the local half of choice synchronisation; transporting the
/// plan to remote clients is still outstanding (the old KernelChoice path uses
/// BotChoicePlanSync for that).
/// </summary>
internal sealed class CombatSolver106ChoiceSession
{
    private readonly ulong ownerNetId;
    private readonly string cardId;
    private readonly IReadOnlyList<PlanCardChoice> plans;
    private int index;

    internal CombatSolver106ChoiceSession(Player seat, CardModel card, IReadOnlyList<PlanCardChoice> plans)
    {
        ownerNetId = seat.NetId;
        cardId = card.Id.Entry;
        this.plans = plans;
    }

    internal bool HasPending => index < plans.Count;

    internal IReadOnlyList<CardModel>? TrySelect(
        Player player,
        IReadOnlyList<CardModel> options,
        int min,
        int max,
        string? source,
        GameAction? runningAction)
    {
        if (!HasPending || player.NetId != ownerNetId) return null;
        if (runningAction is not PlayCardAction cardAction
            || cardAction.OwnerId != ownerNetId
            || !string.Equals(cardAction.CardModelId.Entry, cardId, StringComparison.Ordinal))
            return null;
        var plan = plans[index];
        if (!string.IsNullOrEmpty(plan.SourceId) && !string.IsNullOrEmpty(source)
            && !string.Equals(plan.SourceId, source, StringComparison.Ordinal))
            return null;
        var effectiveMinimum = Math.Min(min, options.Count);
        var selected = CombatSolver106ChoicePlan.Resolve(plan, options, effectiveMinimum, max);
        if (selected is null) return null;
        index++;
        return selected;
    }
}

internal static class CombatSolver106ChoiceInstall
{
    private static readonly object Gate = new();
    private static CombatSolver106ChoiceSession? current;

    internal static void Install(CombatSolver106ChoiceSession session)
    {
        lock (Gate) current = session;
    }

    internal static void Clear()
    {
        lock (Gate) current = null;
    }

    internal static IReadOnlyList<CardModel>? TrySelect(
        Player player, IReadOnlyList<CardModel> options, int min, int max, string? source)
    {
        CombatSolver106ChoiceSession? session;
        lock (Gate) session = current;
        if (session is null) return null;
        var action = RunManager.Instance?.ActionExecutor.CurrentlyRunningAction;
        var selected = session.TrySelect(player, options, min, max, source, action);
        if (!session.HasPending)
        {
            lock (Gate)
            {
                if (ReferenceEquals(current, session)) current = null;
            }
        }
        return selected;
    }
}
