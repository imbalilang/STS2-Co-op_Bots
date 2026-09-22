using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
// Aliased: a bare `using Godot;` makes Environment ambiguous with System.Environment.
using Node = Godot.Node;
using GodotObject = Godot.GodotObject;

namespace CoopBots;

/// <summary>
/// Takes the post-combat rewards on the reward SCREEN for a handed-over seat.
///
/// A synthetic bot never needs this: <c>RewardPatches</c> replaces <c>RewardsSet.Offer</c>
/// for it and selects every reward through the synchronizer, so no screen exists. A
/// handed-over seat is the local player, so the original <c>Offer</c> runs and creates
/// <c>NRewardsScreen</c> — and a screen full of reward buttons is a screen that waits
/// for clicks nobody is going to make. The card reward is already answered by
/// <see cref="BotCardSelector"/>; gold, potions and relics are buttons here.
///
/// Shape follows the game's own AutoSlay handler (RewardsScreenHandler), including its
/// potion rule: a potion reward is only clickable with an open potion slot, and
/// clicking one with full slots would open a discard prompt instead.
/// </summary>
internal static class BotRewardsScreenDriver
{
    private static NRewardsScreen? _screen;
    private static readonly HashSet<NRewardButton> Attempted = new();
    private static long _nextWarnAt;
    private static bool _beltFullReported;

    internal static bool TryDrive(RunManager manager, RunState state)
    {
        if (LocalContext.NetId is not { } me || !AutoPilot.IsAutopiloted(me)) return false;
        if (NOverlayStack.Instance?.Peek() is not NRewardsScreen screen) return false;
        try
        {
            if (!GodotObject.IsInstanceValid(screen)) return false;
            // Attempted is per screen instance: a new fight builds a new screen, and a
            // button from the previous one must not suppress this one's.
            if (!ReferenceEquals(_screen, screen))
            {
                _screen = screen;
                Attempted.Clear();
                _beltFullReported = false;
            }

            var hasPotionSlots = state.Players.FirstOrDefault(p => p.NetId == me)?.HasOpenPotionSlots ?? false;
            var button = NextRewardButton(screen, hasPotionSlots);
            if (button is null)
            {
                // SAY WHY THE REWARD IS STILL THERE. A potion button is deliberately left
                // alone when the belt has no free slot — correct behaviour, but until now
                // it was indistinguishable from a reward we failed to take, and the game
                // itself gives no feedback either. Live report 2026-09-22: "the bot did not
                // take the potion" in an all-bot game, with nothing in the log to read.
                if (!hasPotionSlots && !_beltFullReported
                    && Descendants<NRewardButton>(screen).Any(candidate =>
                        candidate.IsEnabled && !Attempted.Contains(candidate)
                        && candidate.Reward is PotionReward))
                {
                    _beltFullReported = true;
                    Log.Info("CoopBots rewards: leaving the potion reward — every potion slot is "
                        + "full for the handed-over seat.");
                }
                return false;
            }

            Attempted.Add(button);
            button.ForceClick();
            Log.Info($"CoopBots rewards: took {button.Reward?.GetType().Name ?? "a reward"} "
                + "for the handed-over seat");
            return true;
        }
        catch (Exception error)
        {
            if (Environment.TickCount64 >= _nextWarnAt)
            {
                _nextWarnAt = Environment.TickCount64 + 1000;
                Log.Warn($"CoopBots could not take a reward from the screen: {error.GetBaseException().Message}");
            }
        }
        return false;
    }

    /// <summary>
    /// Has this driver nothing left to take off the current reward screen?
    ///
    /// This exists because the reward screen's own continue button is enabled from the
    /// FIRST frame — the same trap the shop has. <see cref="BotRoomProceedDriver"/> used
    /// to read "enabled" as "the room is done" and pressed it while the reward set was
    /// still open. Measured live 2026-09-22 (godot.log:12851-12857): the press exited the
    /// room, `Skipping remaining rewards ... because we're exiting the room` dropped a
    /// potion and a card reward, and the act transition then ran without the act-start
    /// NPC event — `Creating NEventRoom` never appeared, so the 80 % heal was lost too.
    ///
    /// Deliberately built on <see cref="NextRewardButton"/>, the same predicate
    /// <see cref="TryDrive"/> clicks with, so the two can never disagree. If they did,
    /// one direction holds the room open forever and the other still leaves early.
    ///
    /// A screen this driver has not seen yet is NOT finished: `Attempted` still describes
    /// the previous screen, so the first pass has to happen before we can judge.
    /// </summary>
    internal static bool Finished(RunState state)
    {
        try
        {
            if (NOverlayStack.Instance?.Peek() is not NRewardsScreen screen
                || !GodotObject.IsInstanceValid(screen)) return true;
            if (!ReferenceEquals(_screen, screen)) return false;
            var hasPotionSlots = state.Players
                .FirstOrDefault(p => p.NetId == LocalContext.NetId)?.HasOpenPotionSlots ?? false;
            return NextRewardButton(screen, hasPotionSlots) is null;
        }
        catch
        {
            // Not finished: a room held open is recoverable (and says so in the log),
            // skipping the reward is not. Mirrors BotShopDriver.Finished.
            return false;
        }
    }

    /// <summary>The button <see cref="TryDrive"/> would click next, or null when there is
    /// nothing left to take. The potion rule is the game's own: a potion reward is only
    /// clickable with an open slot, so a full belt makes those buttons untakeable rather
    /// than pending — otherwise the room would never be finishable.</summary>
    private static NRewardButton? NextRewardButton(NRewardsScreen screen, bool hasPotionSlots)
        => Descendants<NRewardButton>(screen)
            .FirstOrDefault(candidate => candidate.IsEnabled && !Attempted.Contains(candidate)
                && (candidate.Reward is not PotionReward || hasPotionSlots));

    // Godot's own FindChildren needs a type name string; walking the tree keeps this
    // typed and independent of how the screen names its nodes.
    private static IEnumerable<T> Descendants<T>(Node node) where T : Node
    {
        foreach (var child in node.GetChildren())
        {
            if (child is T typed) yield return typed;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
