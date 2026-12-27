using CoopBots;
using CoopBots.Kernel;
using HarmonyLib;
using System.Reflection.Emit;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Runs;
using static TouchRuntimeFixtureSnippet;

internal static class BotCardRecoveryScenarios
{
    private const ulong Peer = 97;

    internal static void Run()
    {
        TestEnvironment.Ensure();
        MissingAck();
        PendingCardReplaced();
        PendingCardResumed();
        DeferredBindingChanged();
        NativeCardLeftHand();
        CancelledAtEnqueue();
        ManualEnd();
    }

    private static TeamCombatPlanner.Decision Offer(BoardState board)
    {
        var player = board.Recipient;
        var card = board.Combat.CreateCard<Survivor>(player);
        player.PlayerCombatState!.Hand.AddInternal(card);
        var choice = new KernelChoice(player.NetId, card.Id.Entry, "discard", PileType.Hand,
            "discard", 1, 1, [new(board.Strike.Id.Entry, 0, KernelSession.Capture(board.Combat).CardStateKey(board.Strike), 0)]);
        var decision = new TeamCombatPlanner.Decision(player, new(card, null, 1, Choices: [choice]), 1);
        Check(!BotChoicePlanSync.Prepare(decision, board.Combat), "a ready peer must require an ACK");
        return decision;
    }

    private static void Ack()
    {
        var installed = (BotChoicePlanMessage)AccessTools.Field(typeof(BotChoicePlanSync), "installed").GetValue(null)!;
        AccessTools.Method(typeof(BotChoicePlanSync), "Receive").Invoke(null,
            [new BotChoicePlanMessage { Ack = true, Sequence = installed.Sequence, Location = installed.Location }, Peer]);
    }

    private static void PendingCardReplaced()
    {
        // R2: System.InvalidOperationException: Bot card recovery: still waiting for ACK on a card no longer in hand
        var board = Board();
        using var scope = new Scope(board, Peer);
        var decision = Offer(board);
        var hand = decision.Player.PlayerCombatState!.Hand;
        // Keep the visible stats and the live revision unchanged.
        hand.RemoveInternal(decision.Move.Card, silent: true);
        hand.AddInternal(board.Combat.CreateCard<Survivor>(decision.Player), silent: true);
        Check(!BotChoicePlanSync.Resume(board.Combat, out var waiting) && waiting is null
            && !scope.CacheIntact && scope.Queues.IsEmpty, "still waiting for ACK on a card no longer in hand");
        Offer(board);
        Ack();
        Check(BotChoicePlanSync.Resume(board.Combat, out var card) && card is not null
            && !ReferenceEquals(card.Move.Card, decision.Move.Card) && hand.Cards.Contains(card.Move.Card)
            && BotChoicePlanSync.Prepare(card, board.Combat), "new ACK did not release the fresh physical card");
        Console.WriteLine("PASS: a same-name replacement in hand cancels the pending physical card and its script.");
    }

    private static void MissingAck()
    {
        // R2: System.InvalidOperationException: Bot card recovery: missing peer ACK retried the same card indefinitely
        var board = Board();
        using var scope = new Scope(board, Peer);
        Offer(board);
        var start = AccessTools.Field(typeof(BotChoicePlanSync), "preparedAt");
        start.SetValue(null, Environment.TickCount64 - 11_000);
        BotChoicePlanSync.Resume(board.Combat, out var decision);
        Check(decision is null && !BotChoicePlanSync.Resume(board.Combat, out _)
            && !scope.CacheIntact && scope.Queues.IsEmpty, "missing peer ACK retried the same card indefinitely");
        Console.WriteLine("PASS: a missing choice ACK drops the unsubmitted play without sending a speculative action.");
    }

    private static void NativeCardLeftHand()
    {
        // R2: System.InvalidOperationException: Bot card recovery: the script survived a native play that silently returned
        // R2: System.InvalidOperationException: Bot card recovery: a matching title incorrectly authorized the old instance
        // R2: System.InvalidOperationException: Bot card recovery: recovery ended the wrong turn or failed to wait for the human
        var b = Board();
        using var scope = new Scope(b);
        var manager = RunManager.Instance;
        var sync = new ActionQueueSynchronizer((RunState)b.Combat.RunState, scope.Queues,
            manager.RunLocationTargetedBuffer, manager.NetService);
        try
        {
            // The bot is second. The first eligible seat must never pay for this rejection.
            var player = b.Recipient;
            var hand = player.PlayerCombatState!.Hand;
            var move = new BotBrain.CombatMove(b.Strike, b.Enemy, 1);
            NetCombatCardDb.Instance.IdCardForTesting(b.Strike);
            Check(BotRuntime.TryBindCard(b.Combat, scope.Queues, player, move, out var action),
                "a generated hand card with a real network ID must be playable");
            BotRuntime.EnqueueBoundCard(sync, action!);
            Check(ReferenceEquals(scope.Queues.GetReadyAction(), action), "the native queue did not receive the physical card");
            hand.RemoveInternal(b.Strike);
            action!.Execute().GetAwaiter().GetResult();
            Check(scope.Queues.IsEmpty && action.Exception is null && action.PlayerChoiceContext is null,
                "expected v0.115 to finish a card no longer in hand without playing it");
            BotRuntime.ObserveSubmittedCard(b.Combat, scope.Queues);
            Check(!scope.CacheIntact && player.PlayerCombatState.Energy == 3,
                "the script survived a native play that silently returned");
            hand.AddInternal(b.Combat.CreateCard<StrikeIronclad>(player));
            Check(!BotRuntime.TryBindCard(b.Combat, scope.Queues, player, move, out _)
                && !BotRuntime.RepeatedlyRejected(player), "a matching title incorrectly authorized the old instance");
            hand.AddInternal(b.Strike);
            Check(!BotRuntime.TryBindCard(b.Combat, scope.Queues, player, move with { Card = b.Bash }, out _)
                && BotRuntime.RepeatedlyRejected(player) && !BotRuntime.RepeatedlyRejected(b.Owner)
                && scope.Queues.IsEmpty, "a missing network ID did not retire just the failing seat after three rejections");
            Check(!BotRuntime.TryEndRejectedTurn(sync, [b.Owner, player], false) && scope.Queues.IsEmpty
                && BotRuntime.TryEndRejectedTurn(sync, [b.Owner, player], true)
                && scope.Queues.GetReadyAction() is EndPlayerTurnAction end && end.OwnerId == player.NetId,
                "recovery ended the wrong turn or failed to wait for the human");
            Console.WriteLine("PASS: native silent no-play, stale copy and missing network ID recover only the affected seat.");
        }
        finally
        {
            sync.Dispose();
            NetCombatCardDb.Instance.ClearCardsForTesting();
            BotRuntime.ResumeAfterPause();
        }
    }

    private static void CancelledAtEnqueue()
    {
        // R2: System.InvalidOperationException: Bot card recovery: canceled card blocked the empty queue forever
        // R2: System.InvalidOperationException: Bot card recovery: a successful native play failed to reset the refusal count
        var b = Board();
        using var scope = new Scope(b);
        var manager = RunManager.Instance;
        var sync = new ActionQueueSynchronizer((RunState)b.Combat.RunState, scope.Queues,
            manager.RunLocationTargetedBuffer, manager.NetService);
        var patch = new Harmony("coopbots.test.bot-card-cancel");
        try
        {
            // Only skip scheduling Godot's deferred completion callback.
            // Native cancellation, the empty task and the queues are real.
            patch.Patch(AccessTools.Method(typeof(GameAction), nameof(GameAction.Cancel)),
                transpiler: new HarmonyMethod(typeof(BotCardRecoveryScenarios), nameof(SkipDeferredCallback)));
            NetCombatCardDb.Instance.IdCardForTesting(b.Strike);
            var action = new PlayCardAction(b.Strike, b.Enemy);
            scope.Queues.StartCancellingAllPlayerDrivenCombatActions();
            BotRuntime.EnqueueBoundCard(sync, action);
            scope.Queues.StopCancellingAllPlayerDrivenCombatActions();
            Check(action.State == GameActionState.Canceled && !scope.Queues.IsEmpty && scope.Queues.GetReadyAction() is null,
                "the v0.115 cancel-at-enqueue fixture did not strand the empty signal");
            Check(!BotRuntime.WaitingForActions(manager, b.Combat) && scope.Queues.IsEmpty && !scope.CacheIntact,
                "canceled card blocked the empty queue forever");
            var retry = new PlayCardAction(b.Strike, b.Enemy);
            BotRuntime.EnqueueBoundCard(sync, retry);
            retry.Execute().GetAwaiter().GetResult();
            Check(retry.Exception is null && retry.PlayerChoiceContext is not null && b.Recipient.PlayerCombatState!.Energy == 2,
                "the next live card did not execute after the canceled play: " + retry.Exception);
            BotRuntime.ObserveSubmittedCard(b.Combat, scope.Queues);
            BotRuntime.RejectCombatAction(b.Combat, b.Recipient, "first test refusal");
            BotRuntime.RejectCombatAction(b.Combat, b.Recipient, "second test refusal");
            Check(!BotRuntime.RepeatedlyRejected(b.Recipient), "a successful native play failed to reset the refusal count");
            Console.WriteLine("PASS: a canceled enqueue releases the empty queue and the next native card pays and plays.");
        }
        finally
        {
            patch.UnpatchAll(patch.Id);
            sync.Dispose();
            NetCombatCardDb.Instance.ClearCardsForTesting();
            BotRuntime.ResumeAfterPause();
        }
    }

    private static IEnumerable<CodeInstruction> SkipDeferredCallback(IEnumerable<CodeInstruction> instructions)
    {
        var cancel = AccessTools.Method(typeof(GameAction), "CancelAction");
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(cancel)) continue;
            yield return new CodeInstruction(OpCodes.Ret);
            yield break;
        }
        throw new InvalidOperationException("Missing GameAction.CancelAction");
    }

    private static void ManualEnd()
    {
        // R2: System.InvalidOperationException: Bot card recovery: a human was still playing
        // R2: System.InvalidOperationException: Bot card recovery: manual recovery must end only the synthetic bot and resume
        var b = Board();
        using var scope = new Scope(b);
        var manager = RunManager.Instance;
        var sync = new ActionQueueSynchronizer((RunState)b.Combat.RunState, scope.Queues,
            manager.RunLocationTargetedBuffer, manager.NetService);
        var property = AccessTools.Property(typeof(RunManager), nameof(RunManager.ActionQueueSynchronizer));
        var saved = property.GetValue(manager);
        var paused = BotCooperation.Gate.Paused;
        try
        {
            property.SetValue(manager, sync);
            sync.SetCombatState(ActionSynchronizerCombatState.PlayPhase);
            if (!paused) BotCooperation.Gate.TogglePause();
            AutoPilot.Set(b.Owner.NetId, false);
            BotRuntime.EndBotTurns();
            Check(scope.Queues.IsEmpty && BotCooperation.Gate.Paused, "a human was still playing");
            AutoPilot.Set(b.Owner.NetId, true);
            scope.Queues.PauseAllPlayerQueues();
            BotRuntime.EndBotTurns();
            Check(scope.Queues.IsEmpty && BotCooperation.Gate.Paused, "manual recovery ignored a paused action queue");
            scope.Queues.UnpauseAllPlayerQueues();
            uint next = scope.Queues.NextActionId;
            BotRuntime.EndBotTurns();
            Check(scope.Queues.GetReadyAction() is EndPlayerTurnAction end && end.OwnerId == b.Recipient.NetId
                && scope.Queues.NextActionId == next + 1 && !BotCooperation.Gate.Paused && !scope.CacheIntact,
                "manual recovery must end only the synthetic bot and resume");
            Console.WriteLine("PASS: host recovery waits for humans and an idle queue and never ends a delegated human's turn.");
        }
        finally
        {
            if (paused != BotCooperation.Gate.Paused) BotCooperation.Gate.TogglePause();
            property.SetValue(manager, saved);
            sync.Dispose();
        }
    }

    private static void DeferredBindingChanged()
    {
        // R2: System.InvalidOperationException: Bot card recovery: deferred play kept the combat ID of a different card or its future menu
        var b = Board();
        using var scope = new Scope(b);
        var db = NetCombatCardDb.Instance;
        try
        {
            db.IdCardForTesting(b.Strike);
            var move = new BotBrain.CombatMove(b.Strike, b.Enemy, 1);
            var prepared = new PlayCardAction(b.Strike, b.Enemy);
            var future = new KernelTurnStartChoiceContract(1, 2,
                new Dictionary<ulong, int> { [b.Recipient.NetId] = b.Recipient.PlayerCombatState!.TurnNumber + 1 }, true, []);
            Check(BotTurnStartChoiceSync.Prepare(b.Combat, prepared, future), "single-player prepare failed");
            db.ClearCardsForTesting();
            db.IdCardForTesting(b.Bash);
            db.IdCardForTesting(b.Strike);
            Check(!BotRuntime.TryBindCard(b.Combat, scope.Queues, b.Recipient, move, out _, prepared)
                && scope.Queues.IsEmpty && !scope.CacheIntact
                && AccessTools.Field(typeof(BotTurnStartChoiceSync), "installed").GetValue(null) is null,
                "deferred play kept the combat ID of a different card or its future menu");
            Check(BotRuntime.TryBindCard(b.Combat, scope.Queues, b.Recipient, move, out var fresh)
                && ReferenceEquals(fresh!.NetCombatCard.ToCardModel(), b.Strike), "fresh binding lost the real Strike");
            Console.WriteLine("PASS: a deferred bot play cannot execute a reassigned network card ID.");
        }
        finally
        {
            BotTurnStartChoiceSync.Cancel();
            db.ClearCardsForTesting();
            BotRuntime.ResumeAfterPause();
        }
    }

    private static void PendingCardResumed()
    {
        // R2, v0.41.2: System.InvalidOperationException: Bot card recovery: Resume left the bot waiting on its old card
        var board = Board();
        using var scope = new Scope(board, Peer);
        Offer(board);
        BotRuntime.ResumeAfterPause();
        Check(!BotChoicePlanSync.Resume(board.Combat, out _) && !scope.CacheIntact && scope.Queues.IsEmpty,
            "Resume left the bot waiting on its old card");
        Console.WriteLine("PASS: Resume retires a pending bot card and forces a fresh decision.");
    }

    private static void Check(bool value, string error)
    {
        if (!value) throw new InvalidOperationException("Bot card recovery: " + error);
    }
}
