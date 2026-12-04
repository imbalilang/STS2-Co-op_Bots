using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.TestSupport;
// Two different ICardSelector types exist: the screen-side one (in CardSelection,
// which this file also needs for NCardRewardSelectionScreen) and the automation one
// the card reward reads. Alias the automation one so the name is never ambiguous.
using ICardSelector = MegaCrit.Sts2.Core.TestSupport.ICardSelector;

namespace CoopBots;

/// <summary>
/// Native test-selector integration for driven seats. Permanent grid choices
/// await construction workers. Local card rewards normally retain the native
/// screen and its async completion (BotLocalRewardChoicePatch); the synchronous
/// reward method remains for native test callers that have no screen.
/// </summary>
internal sealed class BotCardSelector : ICardSelector
{
    internal static readonly BotCardSelector Instance = new();

    public async Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
    {
        // `options` is an IEnumerable, not a list, and the caller may hand back a
        // lazy filter over a live pile: materialise once so the brain and the answer
        // see the same cards.
        var cards = options.ToList();
        var player = cards.FirstOrDefault()?.Owner;
        if (player is null || cards.Count == 0)
            return Array.Empty<CardModel>();

        // minSelect == 0 is how a declinable screen says so; the brain treats an
        // empty answer as a real option only then.
        var maySkip = minSelect == 0;
        if (MegaCrit.Sts2.Core.Combat.CombatManager.Instance.IsInProgress)
            return BotChoicePlanSync.Select(player, cards, minSelect, maxSelect)
                ?? BotBrain.SelectCards(player, cards, minSelect, maxSelect, "CardSelector", maySkip).ToList();
        return await Building.ConstructionDecision.RunAsync(player,
            () => BotBrain.SelectCards(player, cards, minSelect, maxSelect, "CardSelector", maySkip).ToList(),
            () => { if (!AutoPilot.Drives(player.NetId)) throw new OperationCanceledException(); return Building.ConstructionDecision.Cards(cards); });
    }

    public CardRewardSelection GetSelectedCardReward(
        IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> alternatives)
    {
        var player = options.FirstOrDefault()?.Card.Owner;
        if (player is null || options.Count == 0)
            return default;

        var cards = options.Select(option => option.Card).ToList();
        // -1 is the brain's skip. The game reads "no card and no alternative" as
        // "the player skipped", so a skip is a null card rather than an out-of-range
        // index — a negative index reaches the reward's own list indexer unguarded
        // and throws (see RewardPatches, which is where that bit the live log 17
        // times per run). With Pael's Wing the skip becomes the SACRIFICE
        // alternative; that is the only case the alternative is returned.
        var decision = BotBrain.ChooseCardRewardDecision(player, cards, alternatives.Select(candidate => candidate.OptionId).ToList());
        if (decision.AlternativeId is { } alternativeId
            && alternatives.FirstOrDefault(candidate => string.Equals(
                candidate.OptionId, alternativeId, StringComparison.OrdinalIgnoreCase)) is { } alternative)
            return new CardRewardSelection { alternative = alternative };
        if (decision.Index < 0 || decision.Index >= cards.Count)
            return default;
        return new CardRewardSelection { card = cards[decision.Index] };
    }
}

// v0.114 asks for the selector of a specific seat. Native effects which
// push their own selector retain priority, including on mixed tables.
[HarmonyPatch(typeof(CardSelectorStack), nameof(CardSelectorStack.GetSelector))]
internal static class BotSeatSelectorPatch
{
    // The public GetSelector also returns a process-wide test fallback. A
    // stacked gameplay selector (e.g. Vakuu) owns only its seat's native menu.
    private static readonly Func<CardSelectorStack, Player, Stack<ICardSelector>> SeatStack =
        AccessTools.Method(typeof(CardSelectorStack), "GetSelectorStackForPlayer")
            .CreateDelegate<Func<CardSelectorStack, Player, Stack<ICardSelector>>>();

    internal static bool HasNativeSelection(Player player) =>
        MegaCrit.Sts2.Core.Runs.RunManager.Instance?.CardSelectorStack is { } stack
        && SeatStack(stack, player).Count != 0;

    internal static void Postfix(Player player, ref ICardSelector? __result)
    {
        if (__result is null && AutoPilot.Drives(player.NetId)) __result = BotCardSelector.Instance;
    }
}

// Keep the native reward screen and its completion source. The local selector
// interface is synchronous; using the screen's existing asynchronous wait keeps
// animation, manual selection and native choice synchronization intact.
[HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen.OptionSelected))]
internal static class BotLocalRewardChoicePatch
{
    private static readonly System.Reflection.FieldInfo Completion = AccessTools.Field(
        typeof(NCardRewardSelectionScreen), "_completionSource");
    private static readonly System.Reflection.FieldInfo ExtraOptions = AccessTools.Field(
        typeof(NCardRewardSelectionScreen), "_extraOptions");
    private static void Postfix(NCardRewardSelectionScreen __instance, Task<int?> __result)
    {
        if (LocalContext.NetId is not { } me || !AutoPilot.Drives(me)
            || BotRewardDriver.ActiveReward(me) is not { } reward) return;
        _ = Complete(__instance, __result, reward);
    }
    private static async Task Complete(NCardRewardSelectionScreen screen, Task<int?> native,
        MegaCrit.Sts2.Core.Rewards.CardReward reward)
    {
        using var cancellation = new CancellationTokenSource();
        async Task StopWhenAnswered()
        {
            try { await native; }
            catch { /* Native screen owns its own completion failure. */ }
            try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
        }
        _ = StopWhenAnswered();
        try
        {
            var choice = await BotBrain.ChooseCardRewardAsync(reward.Player, reward.Cards.ToArray(), cancellation.Token);
            if (native.IsCompleted || !Godot.GodotObject.IsInstanceValid(screen)
                || !AutoPilot.Drives(reward.Player.NetId)
                || !ReferenceEquals(BotRewardDriver.ActiveReward(reward.Player.NetId), reward)) return;
            // The screen's completion index counts the alternatives AFTER the cards
            // (`_options.Count + altIndex`). With Pael's Wing a skipped reward becomes
            // the SACRIFICE alternative rather than a plain skip.
            var index = choice;
            if (index < 0
                && ExtraOptions.GetValue(screen) is IReadOnlyList<MegaCrit.Sts2.Core.Entities.CardRewardAlternatives.CardRewardAlternative> extras)
            {
                var decision = BotBrain.ApplySkipPolicy(reward.Player, index,
                    extras.Select(candidate => candidate.OptionId).ToList());
                if (decision.AlternativeId is { } alternativeId
                    && extras.ToList().FindIndex(candidate => string.Equals(
                        candidate.OptionId, alternativeId, StringComparison.OrdinalIgnoreCase)) is var sacrifice
                    && sacrifice >= 0)
                    index = reward.Cards.Count() + sacrifice;
            }
            ((TaskCompletionSource<int?>)Completion.GetValue(screen)!).TrySetResult(index < 0 ? null : index);
        }
        catch (OperationCanceledException) { /* Native screen remains available to its human owner. */ }
        catch (Exception error) { Log.Error($"CoopBots local reward computation failed: {error}"); }
    }
}
