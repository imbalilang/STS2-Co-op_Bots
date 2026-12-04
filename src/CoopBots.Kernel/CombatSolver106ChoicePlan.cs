using CombatSolver;
using MegaCrit.Sts2.Core.Models;

namespace CoopBots.Kernel;

/// <summary>
/// Faithful port of upstream v1.0.6 NativeChoiceRuntime.SelectPlannedCard for
/// live card menus: a plan token names the card id/upgrade/occurrence and,
/// when present, the full choice-state key, and the matcher maps it onto the
/// menu the game actually presents. The same tokens travel through the host's
/// action-bound BotChoicePlanSync transaction and are resolved on every peer.
/// </summary>
internal static class CombatSolver106ChoicePlan
{
    internal static KernelChoice ToContract(PlanCardChoice plan, ulong chooser, string actionSource)
    {
        var source = string.IsNullOrEmpty(plan.SourceId) ? actionSource : plan.SourceId;
        return new(chooser, source, plan.Effect.ToString(), plan.SourcePile, plan.ContextId,
            plan.Cards.Count, plan.Cards.Count, plan.Cards.Select(token => new KernelChoiceCard(
                token.CardId, token.UpgradeLevel, token.StateKey, token.OptionOccurrence)).ToArray())
        { UsesHotChoiceKeys = true, MenuSource = source, Timing = plan.Timing.ToString() };
    }

    internal static IReadOnlyList<CardModel>? Resolve(
        IReadOnlyList<KernelChoiceCard> tokens,
        IReadOnlyList<CardModel> options,
        int effectiveMinimum,
        int maximum)
    {
        var selected = new List<CardModel>(tokens.Count);
        foreach (var token in tokens)
        {
            var card = Select(token, options, selected);
            if (card is null || selected.Contains(card)) return null;
            selected.Add(card);
        }
        if (selected.Count < effectiveMinimum || selected.Count > maximum) return null;
        return selected;
    }

    private static CardModel? Select(
        KernelChoiceCard token,
        IReadOnlyList<CardModel> options,
        List<CardModel> alreadySelected)
    {
        List<int>? matchingIndices = null;
        var firstMatchIndex = -1;
        for (var i = 0; i < options.Count; i++)
        {
            if (!string.Equals(options[i].Id.Entry, token.Id, StringComparison.Ordinal)
                || options[i].CurrentUpgradeLevel != token.Upgrade)
                continue;
            if (firstMatchIndex < 0)
                firstMatchIndex = i;
            else
            {
                matchingIndices ??= [firstMatchIndex];
                matchingIndices.Add(i);
            }
        }
        if (firstMatchIndex < 0) return null;

        var rawOccurrence = Math.Max(0, token.Occurrence);
        if (matchingIndices is null)
            return rawOccurrence == 0 ? options[firstMatchIndex] : null;

        if (!string.IsNullOrEmpty(token.StateKey))
        {
            if (rawOccurrence < matchingIndices.Count)
            {
                var rawCandidate = options[matchingIndices[rawOccurrence]];
                if (!alreadySelected.Contains(rawCandidate)
                    && string.Equals(CardChoiceSupport.ChoiceCardKey(rawCandidate),
                        token.StateKey, StringComparison.Ordinal))
                    return rawCandidate;
            }
            for (var m = 0; m < matchingIndices.Count; m++)
            {
                if (m == rawOccurrence) continue;
                var candidate = options[matchingIndices[m]];
                if (alreadySelected.Contains(candidate)) continue;
                if (string.Equals(CardChoiceSupport.ChoiceCardKey(candidate),
                    token.StateKey, StringComparison.Ordinal))
                    return candidate;
            }
        }
        return rawOccurrence < matchingIndices.Count
            ? options[matchingIndices[rawOccurrence]]
            : null;
    }
}
