using CoopBots;

// THE CONTINUE BUTTON LIES IN TWO ROOMS.
//
// BotRoomProceedDriver reads `button.IsEnabled` as "the room is done", which is true for
// every room except the two whose proceed button is enabled from the FIRST frame. Both
// must hold the continue until their own driver has settled.
//
// The reward-screen half is the one that regressed. Measured live 2026-09-22
// (godot.log:12851-12857, all-bot act 1 → act 2):
//
//   CoopBots room: pressed the continue for the handed-over seat (Boss)
//   [RewardsSetSynchronizer] Skipping remaining rewards ... because we're exiting the room
//   Reward set Id: 6 ... Rewards: GoldReward,PotionReward,CardReward   ← potion + card dropped
//   Run location changed to act 1 coord (null) room                    ← no event room
//
// `Creating NEventRoom` never appeared anywhere in that run, so the act-start NPC event and
// its 80 % heal were lost with the rewards. The policy is pinned here as a pure predicate
// because the wiring around it is UI-bound (an NProceedButton in a live Godot scene) and can
// only be read off a live log; the policy itself is the part that regressed.
internal static class RoomProceedScenarios
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("RoomProceed: " + message);
    }

    internal static void Run()
    {
        Check(!BotRoomProceedDriver.MustWaitForDriver(shopPending: false, rewardsPending: false),
            "an ordinary finished room must be allowed to proceed");

        Check(BotRoomProceedDriver.MustWaitForDriver(shopPending: true, rewardsPending: false),
            "the shop must hold the continue until BotShopDriver has settled every seat it shops for");

        // CHECKED (R2): spelling the predicate `shopPending || rewardsPending` as `shopPending`
        // alone turns this red with, verbatim:
        //
        //   System.InvalidOperationException: RoomProceed: the reward screen must hold the
        //   continue until every reward is taken — pressing it early drops the reward set AND
        //   the act-start event
        //      at RoomProceedScenarios.Check(...) RoomProceedScenarios.cs:line 25
        //      at RoomProceedScenarios.Run()     RoomProceedScenarios.cs:line 39
        Check(BotRoomProceedDriver.MustWaitForDriver(shopPending: false, rewardsPending: true),
            "the reward screen must hold the continue until every reward is taken — pressing it "
            + "early drops the reward set AND the act-start event");

        Check(BotRoomProceedDriver.MustWaitForDriver(shopPending: true, rewardsPending: true),
            "both drivers pending must still hold the continue");

        Console.WriteLine("PASS: room-continue policy holds for both rooms whose button is enabled "
            + "before the room is finished (shop, terminal reward screen).");
    }
}
