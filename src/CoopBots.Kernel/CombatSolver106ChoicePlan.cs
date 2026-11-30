using CombatSolver;
using MegaCrit.Sts2.Core.Models;

namespace CoopBots.Kernel;

/// <summary>
/// Faithful port of upstream v1.0.6 NativeChoiceRuntime.SelectPlannedCard for
/// live card menus: a plan token names the card id/upgrade/occurrence and,
/// when present, the full choice-state key, and the matcher maps it onto the
/// menu the game actually presents. This is a pure resolver; installing it on
/// the bot's selection surface is a later stage.
/// </summary>
internal static class CombatSolver106ChoicePlan
{
    internal static IReadOnlyList<CardModel>? Resolve(
        PlanCardChoice plan,
        IReadOnlyList<CardModel> options,
        int effectiveMinimum,
        int maximum)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        var selected = new List<CardModel>(plan.Cards.Count);
        foreach (var token in plan.Cards)
        {
            var card = Select(token, options, selected);
            if (card is null) return null;
            selected.Add(card);
        }
        if (selected.Count < effectiveMinimum || selected.Count > maximum) return null;
        return selected;
    }

    private static CardModel? Select(
        PlanCardToken token,
        IReadOnlyList<CardModel> options,
        List<CardModel> alreadySelected)
    {
        List<int>? matchingIndices = null;
        var firstMatchIndex = -1;
        for (var i = 0; i < options.Count; i++)
        {
            if (!string.Equals(options[i].Id.Entry, token.CardId, StringComparison.Ordinal)
                || options[i].CurrentUpgradeLevel != token.UpgradeLevel)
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

        var rawOccurrence = Math.Max(0, token.OptionOccurrence);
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
