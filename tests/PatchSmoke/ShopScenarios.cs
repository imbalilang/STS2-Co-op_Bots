using System.Reflection;
using System.Runtime.CompilerServices;
using CoopBots;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

internal static class ShopScenarios
{
    internal static void Run()
    {
        void Check(bool value, string message) { if (!value) throw new InvalidOperationException("Shop regression: " + message); }
        var bot = Player.CreateForNewRun<Deprived>(UnlockState.all, BotRegistry.CreateId(BotDifficulty.Pro, 1, 1));
        var human = Player.CreateForNewRun<Deprived>(UnlockState.all, 1);
        var state = RunState.CreateForTest(new[] { human, bot }, seed: "SHOP");
        var combat = new CombatState(runState: state);
        var room = new MerchantRoom(); state.PushRoom(room);
        var inventory = new MerchantInventory(bot); ShopFixtures.Add(inventory);
        bot.Gold = 200; human.Gold = 123;
        bot.Creature.SetCurrentHpInternal(50);
        var assembly = typeof(BotBrain).Assembly;
        var planner = assembly.GetType("CoopBots.BotShopPlanner")!;
        var driver = assembly.GetType("CoopBots.BotShopDriver")!;
        object? Choose() => planner.GetMethod("Choose", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { inventory });
        int Index(object? choice) => choice is null ? -1 : (int)choice.GetType().GetProperty("Index")!.GetValue(choice)!;
        string Fingerprint() => (string)driver.GetMethod("Fingerprint", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { inventory })!;
        // Changed for community-elo-draft: LIFT's below-skip community Elo means
        // the shop no longer buys it, so this fixture uses a card the Elo
        // baseline actually values. Team-support valuation is still covered by
        // the reward-path team-fit probes in BuildValueScenarios; this check is
        // about the shop's card-purchase mechanics.
        // The purchase mechanics need a real deck that can use draw/energy.
        for (var i = 0; i < 5; i++) bot.Deck.AddInternal(state.CreateCard<StrikeIronclad>(bot));
        for (var i = 0; i < 4; i++) bot.Deck.AddInternal(state.CreateCard<DefendIronclad>(bot));
        var card = state.CreateCard<Adrenaline>(bot);
        var entry = new MerchantCardEntry(bot, Array.Empty<CardModel>(), CardType.Skill);
        typeof(MerchantCardEntry).GetProperty("CreationResult")!.SetValue(entry, new CardCreationResult(card));
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(entry, 40);
        ((List<MerchantCardEntry>)inventory.CharacterCardEntries).Add(entry);
        Check(Index(Choose()) == 0, "An affordable card the community Elo values should be considered for purchase.");
        bot.Gold = 20; Check(Choose() is null, "Never use the human's gold to afford a bot item."); bot.Gold = 200;
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(entry, 1000);
        Check(Choose() is null, "Do not buy above budget.");
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(entry, 40);
        var member = ModelDb.Relic<MembershipCard>().ToMutable(); member.Owner = bot;
        Check(member.ModifyMerchantPrice(bot, entry, 100) == 50, "Virtual bot owner receives membership discount without local-human identity.");
        Check(member.ModifyMerchantPrice(human, entry, 100) == 100, "Bot membership never discounts another player's purchases.");

        var message = new BotShopMessage { Sequence = 7, Bot = bot.NetId, Entry = 0, Removal = -1, Price = 40,
            Gold = bot.Gold, Key = card.Id.Entry, State = Fingerprint(), Location = new RunLocation(0, null, 2) };
        var writer = new PacketWriter(); message.Serialize(writer);
        var reader = new PacketReader(); reader.Reset(writer.Buffer); var decoded = new BotShopMessage(); decoded.Deserialize(reader);
        Check(decoded.Bot == bot.NetId && decoded.Sequence == 7 && decoded.Price == 40 && decoded.State == message.State
            && decoded.Key == card.Id.Entry && decoded.Location.Equals(message.Location) && !decoded.ShouldBroadcast,
            "Network round trip preserves actor, price, precondition and location without client broadcasting.");

        var execute = driver.GetMethod("Execute", BindingFlags.Static | BindingFlags.NonPublic)!;
        bool Execute(BotShopMessage m) => ((Task<bool>)execute.Invoke(null, new object[] { m, state })!).GetAwaiter().GetResult();
        decoded.Gold = 199; Check(!Execute(decoded) && bot.Gold == 200, "Reject stale balance without mutation.");
        decoded.Gold = 200; decoded.Bot = human.NetId;
        Check(!Execute(decoded) && human.Gold == 123, "Reject a human as the transaction actor.");
        decoded.Bot = bot.NetId; decoded.Price = 39;
        Check(!Execute(decoded), "Reject stale price before changing inventory.");

        // Supply only the normally initialized reward synchronizer. Its local send
        // methods must be suppressed inside BotShopDriver's async transaction scope.
        var property = typeof(RunManager).GetProperty("RewardSynchronizer")!;
        var previous = property.GetValue(RunManager.Instance);
        property.SetValue(RunManager.Instance, RuntimeHelpers.GetUninitializedObject(typeof(RewardSynchronizer)));
        try
        {
            Check(Execute(message), "Execute a real MerchantCardEntry through its purchase wrapper.");
            Check(bot.Gold == 160 && human.Gold == 123 && bot.Deck.Cards.Contains(card) && !entry.IsStocked,
                "Purchase grants exactly one bot card and charges only its owner.");
            Check(!Execute(message) && bot.Gold == 160, "Replaying the instruction cannot purchase twice.");
            var copyBot = Player.CreateForNewRun<Deprived>(UnlockState.all, bot.NetId);
            var copyHuman = Player.CreateForNewRun<Deprived>(UnlockState.all, human.NetId);
            var copyState = RunState.CreateForTest(new[] { copyHuman, copyBot }, seed: "SHOP");
            copyBot.Gold = 200; copyHuman.Gold = 123; copyBot.Creature.SetCurrentHpInternal(50);
            for (var i = 0; i < 5; i++) copyBot.Deck.AddInternal(copyState.CreateCard<StrikeIronclad>(copyBot));
            for (var i = 0; i < 4; i++) copyBot.Deck.AddInternal(copyState.CreateCard<DefendIronclad>(copyBot));
            var copyRoom = new MerchantRoom(); copyState.PushRoom(copyRoom);
            var copyInventory = new MerchantInventory(copyBot); ShopFixtures.Add(copyInventory);
            var copyEntry = new MerchantCardEntry(copyBot, Array.Empty<CardModel>(), CardType.Skill);
            // Must match the primary fixture's card: the replayed message carries
            // card.Key, so a peer whose stock differs in id is a legitimate
            // rejection rather than the independent-state check under test.
            typeof(MerchantCardEntry).GetProperty("CreationResult")!.SetValue(copyEntry, new CardCreationResult(copyState.CreateCard<Adrenaline>(copyBot)));
            typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(copyEntry, 40);
            ((List<MerchantCardEntry>)copyInventory.CharacterCardEntries).Add(copyEntry);
            Check(((Task<bool>)execute.Invoke(null, new object[] { message, copyState })!).GetAwaiter().GetResult(),
                "Independent peer state can apply the same host instruction.");
            var copyFingerprint = (string)driver.GetMethod("Fingerprint", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object[] { copyInventory })!;
            Check(copyFingerprint == Fingerprint() && copyHuman.Gold == 123,
                "Independent peers finish with identical purchased inventory, deck and balances.");
            Check(driver.GetField("Scope", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!
                .GetType().GetProperty("Value")!.GetValue(driver.GetField("Scope", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)) is null,
                "Async purchase identity must not leak into later human rewards.");
        }
        finally { property.SetValue(RunManager.Instance, previous); }

        // The copy run installed its own merchant synchronizer; the rest of this
        // fixture shops on the primary run.
        ShopFixtures.Use(state);

        var curse = state.CreateCard<Injury>(bot); bot.Deck.AddInternal(curse);
        var removal = new MerchantCardRemovalEntry(bot);
        typeof(MerchantInventory).GetProperty("CardRemovalEntry")!.SetValue(inventory, removal);
        Check(Index(Choose()) == 1, "Curse removal should beat saving when affordable.");
        var removeMessage = new BotShopMessage { Sequence = 8, Bot = bot.NetId, Entry = 1,
            Removal = bot.Deck.Cards.ToList().IndexOf(curse), Price = removal.Cost, Gold = bot.Gold,
            Key = "remove", State = Fingerprint(), Location = message.Location };
        var beforeGold = bot.Gold;
        Check(Execute(removeMessage) && !bot.Deck.Cards.Contains(curse) && removal.Used
            && bot.Gold == beforeGold - removeMessage.Price && bot.ExtraFields.CardShopRemovalsUsed == 1,
            "Real removal charges the bot, removes the chosen curse, and increments future removal pricing.");
        Check(!Execute(removeMessage), "A removal cannot be paid twice in one visit.");
        var nextRemoval = new MerchantCardRemovalEntry(bot);
        Check(nextRemoval.Cost > removeMessage.Price, "Next shop's removal price reflects previous purchases.");

        // Construct stocked entries without discovery UI/save services; purchase code is real.
        T Stock<T>(object model, int cost) where T : MerchantEntry
        {
            var item = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
            typeof(MerchantEntry).GetField("_player", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(item, bot);
            typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(item, cost);
            typeof(T).GetProperty("Model")!.SetValue(item, model);
            return item;
        }
        // Owner policy 2026-10-04: outside the third-layer last shop only Fruit
        // Juice and Fairy in a Bottle are legal potion purchases. Keep the real
        // buy path covered with the allowed bottle, not an arbitrary Block Potion.
        var potionEntry = Stock<MerchantPotionEntry>(ModelDb.Potion<FruitJuice>().ToMutable(), 30);
        ((List<MerchantPotionEntry>)inventory.PotionEntries).Add(potionEntry);
        bot.Gold = 300; bot.Creature.SetCurrentHpInternal(20);
        Check(Index(Choose()) == 1, "Fruit Juice is always an allowed shop potion with an open slot.");
        // LIVE 2026-09-29, floor 25 shop (reproduced twice, second time on a reload of the
        // same save): seat 127...3217 carried SOZU with an EMPTY two-slot belt, so the
        // planner offered DEXTERITY_POTION, and the game refused the purchase —
        // PotionCmd.TryToProcure -> Hook.ShouldProcurePotion -> Sozu returns false for its
        // owner. The refusal then faulted the shop driver and the whole party sat in the
        // shop. Never offer a shelf potion the seat cannot procure.
        var sozu = ModelDb.Relic<Sozu>().ToMutable();
        bot.AddRelicInternal(sozu);
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(entry, 1000);
        Check(Index(Choose()) == -1, "A SOZU owner must never be offered a shelf potion; the game refuses its procurement.");
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(entry, 40);
        bot.RemoveRelicInternal(sozu);
        var potionMessage = new BotShopMessage { Sequence = 9, Bot = bot.NetId, Entry = inventory.AllEntries.IndexOf(potionEntry), Removal = -1, Price = 30,
            Gold = bot.Gold, Key = potionEntry.Model!.Id.Entry, State = Fingerprint(), Location = message.Location };
        property.SetValue(RunManager.Instance, RuntimeHelpers.GetUninitializedObject(typeof(RewardSynchronizer)));
        try
        {
            Check(Execute(potionMessage) && bot.Gold == 270 && bot.Potions.Any(p => p is FruitJuice) && !potionEntry.IsStocked,
                "Real potion purchase fills the bot's slot and charges its own balance.");
            var relicEntry = Stock<MerchantRelicEntry>(ModelDb.Relic<BagOfMarbles>().ToMutable(), 120);
            inventory.testEntries.Add(relicEntry);
            var relicMessage = new BotShopMessage { Sequence = 10, Bot = bot.NetId, Entry = inventory.AllEntries.IndexOf(relicEntry), Removal = -1, Price = 120,
                Gold = bot.Gold, Key = relicEntry.Model!.Id.Entry, State = Fingerprint(), Location = message.Location };
            Check(Execute(relicMessage) && bot.Gold == 150 && bot.Relics.Any(r => r is BagOfMarbles) && !relicEntry.IsStocked,
                "Real relic purchase assigns the relic to its bot owner and consumes stock.");
            var membershipEntry = Stock<MerchantRelicEntry>(ModelDb.Relic<MembershipCard>().ToMutable(), 80);
            inventory.testEntries.Add(membershipEntry);
            var discountTarget = new MerchantCardEntry(bot, Array.Empty<CardModel>(), CardType.Skill);
            typeof(MerchantCardEntry).GetProperty("CreationResult")!.SetValue(discountTarget, new CardCreationResult(state.CreateCard<DefendIronclad>(bot)));
            typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(discountTarget, 40);
            ((List<MerchantCardEntry>)inventory.CharacterCardEntries).Add(discountTarget);
            var membershipMessage = new BotShopMessage { Sequence = 11, Bot = bot.NetId, Entry = inventory.AllEntries.IndexOf(membershipEntry), Removal = -1, Price = 80,
                Gold = bot.Gold, Key = membershipEntry.Model!.Id.Entry, State = Fingerprint(), Location = message.Location };
            Check(Execute(membershipMessage) && bot.Gold == 70 && discountTarget.Cost == 20,
                "Membership is charged at its pre-purchase price and discounts subsequent goods for the bot.");
            while (bot.HasOpenPotionSlots) bot.AddPotionInternal(ModelDb.Potion<BlockPotion>().ToMutable(), silent: true);
            var fullSlotPotion = Stock<MerchantPotionEntry>(ModelDb.Potion<BlockPotion>().ToMutable(), 10);
            ((List<MerchantPotionEntry>)inventory.PotionEntries).Add(fullSlotPotion);
            Check(Index(Choose()) != inventory.AllEntries.ToList().IndexOf(fullSlotPotion),
                "Never select a potion purchase when all potion slots are full.");
        }
        finally { property.SetValue(RunManager.Instance, previous); }

        var relicValue = assembly.GetType("CoopBots.HumanCoopAdvisor")!.GetMethod("RelicValue", BindingFlags.Static | BindingFlags.NonPublic)!;
        double Value(RelicModel relic) => ((ValueTuple<double, string>)relicValue.Invoke(null, new object[] { relic, bot })!).Item1;
        var marbles = ModelDb.Relic<BagOfMarbles>(); var before = Value(marbles);
        for (var i = 0; i < 5; i++) human.Deck.AddInternal(combat.CreateCard<StrikeIronclad>(human));
        Check(Value(marbles) > before, "Shared Vulnerable relic value must respond to allied attacks.");
        Check(Value(ModelDb.Relic<RedMask>()) > 0 && Value(ModelDb.Relic<MassiveScroll>()) > 0,
            "Shared Weak and multiplayer card reward relics must not default to zero.");
        Console.WriteLine("PASS: real shop card/potion/relic/removal purchases, independent peer replay, owner-only gold, stale-state/replay rejection, full slots, removal inflation, membership repricing and team relic value.");

        // WHO IS ALLOWED TO SHOP. This is the predicate the driver picks its branch with,
        // and it used to be spelled `NetService.Type == NetGameType.Host`. Singleplayer is
        // not Host, so the driver took its CLIENT path there: it never ran the purchase
        // loop, no seat ever reached `done`, `Finished` stayed false, and
        // BotRoomProceedDriver refused to press the shop's continue forever. That is the
        // whole floor-4 deadlock of the 2026-09-20 unattended round, with nothing in the
        // log but the periodic `where` line. Singleplayer IS the submitting peer — the
        // same rule the game uses to decide who may begin a run (LoadRunLobby.cs:368:
        // `Type == Host || Type == Singleplayer`).
        // CHECKED (R2): making Accepts() accept Host only turns this red with
        //   Shop regression: singleplayer must count as the submitting peer; ...
        Check(RunAuthority.Accepts(NetGameType.Singleplayer),
            "singleplayer must count as the submitting peer; it is the mode the unattended live run uses.");
        Check(RunAuthority.Accepts(NetGameType.Host), "the host must count as the submitting peer.");
        Check(!RunAuthority.Accepts(NetGameType.Client), "a client must never submit the run's actions.");
        Check(!RunAuthority.Accepts(NetGameType.None) && !RunAuthority.Accepts(NetGameType.Replay),
            "neither an unstarted run nor a replay may be driven as the submitting peer.");
        Console.WriteLine("PASS: the shop's submitting-peer decision accepts Host and Singleplayer and nothing else.");

        // Gold that cannot be spent is worth nothing, so the last act buys a
        // break-even item it would have saved past earlier in the run. The
        // reviewed party reached the act-3 boss holding 646 gold it never used.
        // The public setter clamps to the act list a test run actually built, so
        // the backing field is what has to move.
        void SetAct(RunState run, int act) => typeof(RunState)
            .GetField("_currentActIndex", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(run, act);
        var lateBot = Player.CreateForNewRun<Deprived>(UnlockState.all, BotRegistry.CreateId(BotDifficulty.Pro, 7, 1));
        var lateRun = RunState.CreateForTest(new[] { lateBot }, seed: "SHOP-LATE");
        var lateRoom = new MerchantRoom(); lateRun.PushRoom(lateRoom);
        var lateInventory = new MerchantInventory(lateBot); ShopFixtures.Add(lateInventory);
        lateBot.ResetCombatState();
        lateBot.Creature.SetMaxHpInternal(80); lateBot.Creature.SetCurrentHpInternal(80);
        lateBot.Gold = 10000;
        foreach (var make in new Func<CardModel>[]
                 {
                     () => lateRun.CreateCard<Bash>(lateBot), () => lateRun.CreateCard<Anger>(lateBot),
                     () => lateRun.CreateCard<Inflame>(lateBot), () => lateRun.CreateCard<PommelStrike>(lateBot),
                     () => lateRun.CreateCard<TwinStrike>(lateBot), () => lateRun.CreateCard<Uppercut>(lateBot),
                 })
            lateBot.Deck.AddInternal(make());
        object? ChooseLate() => planner.GetMethod("Choose", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { lateInventory });
        var lateCard = lateRun.CreateCard<ShrugItOff>(lateBot);
        var lateEntry = new MerchantCardEntry(lateBot, Array.Empty<CardModel>(), CardType.Attack);
        typeof(MerchantCardEntry).GetProperty("CreationResult")!.SetValue(lateEntry, new CardCreationResult(lateCard));
        // Owner 2026-10-04: the 10,000-gold fixture must now spend in BOTH acts.
        // Scarce cash still preserves the early-act bar (OwnerPolicyScenarios),
        // and the independent depth factors remain pinned below.
        double Worth() => Math.Max(0, BotShopPlanner.PermanentValue(CoopBots.Building.BuildValue.Add(lateCard, lateBot), lateBot))
            * BotShopPlanner.GoldPerDeckValue;
        var worth = Worth();
        var lateCost = (int)Math.Ceiling(worth / 0.9);
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(lateEntry, lateCost);
        ((List<MerchantCardEntry>)lateInventory.CharacterCardEntries).Add(lateEntry);
        if (worth <= 0) throw new Exception("The late-act shop probe needs a card worth buying.");
        SetAct(lateRun, 0);
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(lateEntry, (int)Math.Ceiling(Worth() / .9));
        Check(Index(ChooseLate()) == 0, "An act-1 shop with 10,000 gold must convert spare cash into a beneficial item.");
        SetAct(lateRun, 2);
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(lateEntry, (int)Math.Ceiling(Worth() / .9));
        Check(Index(ChooseLate()) == 0, "The last act must spend gold it can no longer use on a break-even item.");
        Console.WriteLine("PASS: surplus gold buys beneficial items in both the early and last act.");

        // SHOPS BUY DECK, NOT BOTTLES. The user's rule from their own play is "shop almost
        // never buys a potion, only removals and key cards", and the reviewed act-1 run is
        // the failure that rule prevents: 16 shop visits bought two potions and zero cards,
        // and the party then lost the act-1 boss on a 14-card deck.
        //
        // The probe is built so the bottle is MAXIMALLY tempting — cheaper than the card
        // (10 vs 40), a hurt buyer (so PotionValue pays the 160 rescue tier, not 65) and an
        // open slot. That is exactly the comparison the old code lost, so this assertion is
        // what goes red if the filter is removed.
        // CHECKED (R2): dropping the `offers.Any(offer => !offer.IsPotion)` filter turns this
        // red with "a shop holding a card worth buying must not spend the gold on a potion".
        var bottleBot = Player.CreateForNewRun<Deprived>(UnlockState.all, BotRegistry.CreateId(BotDifficulty.Pro, 9, 1));
        var bottleRun = RunState.CreateForTest(new[] { bottleBot }, seed: "SHOP-DECK-FIRST");
        bottleBot.ResetCombatState();
        bottleBot.Creature.SetMaxHpInternal(80);
        bottleBot.Creature.SetCurrentHpInternal(20);
        // Just short of the pair's total (40 + 10): the pair is infeasible, so the planner must
        // choose ONE item and the bottle-versus-card comparison decides it on its own. With
        // enough gold the pair (card first, potion second) would win instead and the probe would
        // pass for the wrong reason — measured, that is exactly what it did at 200 gold.
        bottleBot.Gold = 45;
        var bottleRoom = new MerchantRoom(); bottleRun.PushRoom(bottleRoom);
        var bottleInventory = new MerchantInventory(bottleBot); ShopFixtures.Add(bottleInventory);
        for (var i = 0; i < 5; i++) bottleBot.Deck.AddInternal(bottleRun.CreateCard<StrikeIronclad>(bottleBot));
        for (var i = 0; i < 4; i++) bottleBot.Deck.AddInternal(bottleRun.CreateCard<DefendIronclad>(bottleBot));
        var deckCard = bottleRun.CreateCard<Adrenaline>(bottleBot);
        var deckEntry = new MerchantCardEntry(bottleBot, Array.Empty<CardModel>(), CardType.Skill);
        typeof(MerchantCardEntry).GetProperty("CreationResult")!.SetValue(deckEntry, new CardCreationResult(deckCard));
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(deckEntry, 40);
        ((List<MerchantCardEntry>)bottleInventory.CharacterCardEntries).Add(deckEntry);
        var bottleEntry = (MerchantPotionEntry)RuntimeHelpers.GetUninitializedObject(typeof(MerchantPotionEntry));
        typeof(MerchantEntry).GetField("_player", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bottleEntry, bottleBot);
        typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bottleEntry, 10);
        typeof(MerchantPotionEntry).GetProperty("Model")!.SetValue(bottleEntry, ModelDb.Potion<BlockPotion>().ToMutable());
        ((List<MerchantPotionEntry>)bottleInventory.PotionEntries).Add(bottleEntry);
        object? ChooseBottleShop() => planner.GetMethod("Choose", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { bottleInventory });
        var bottleStock = bottleInventory.AllEntries.ToList();
        var bottleChoice = Index(ChooseBottleShop());
        Check(bottleChoice == bottleStock.IndexOf(deckEntry),
            "a shop holding a card worth buying must not spend the gold on a potion instead — the probe's "
            + $"bottle is cheaper (10 vs 40) and the buyer is hurt, so the old comparison lost: chose entry "
            + $"{bottleChoice} [{bottleStock.ElementAtOrDefault(Math.Max(0, bottleChoice))?.GetType().Name}] "
            + $"of {bottleStock.Count}.");
        Console.WriteLine("PASS: a potion is bought only when the shop has nothing else worth buying.");

        // Depth is not just the act index: a shop with another shop still ahead
        // is not the last one, and only the last one has to empty the purse. The
        // ordering is pinned here because the map walk that decides it cannot be
        // built in a test run.
        var lastShop = CoopBots.RunDepth.ShopThresholdFactor(2, lastShopBeforeBoss: true);
        var lateShop = CoopBots.RunDepth.ShopThresholdFactor(2, lastShopBeforeBoss: false);
        var earlyShop = CoopBots.RunDepth.ShopThresholdFactor(0, lastShopBeforeBoss: false);
        if (!(lastShop < lateShop && lateShop < earlyShop))
            throw new Exception($"The buying bar must fall with the run and drop hardest at the last shop: "
                + $"last={lastShop:F2}, act3={lateShop:F2}, act1={earlyShop:F2}.");
        if (earlyShop != 1.0)
            throw new Exception($"An act-1 shop with shops ahead must keep the ordinary bar, got {earlyShop:F2}.");
        Console.WriteLine($"PASS: the shop bar falls by depth and collapses at the last shop "
            + $"({earlyShop:F2} -> {lateShop:F2} -> {lastShop:F2}).");

        // The bar alone cannot buy an unmodelled relic: a score of zero fails
        // `value > cost * factor` at every factor, so the documented "at the last
        // shop anything that does not make the deck worse is bought" was never
        // reachable for one. The reviewed run left its last shop with 137 gold
        // unspent. Telling "nobody modelled this" from "modelled as worthless" is
        // what makes the speculative buy possible — and what keeps a relic with a
        // modelled downside out even then.
        var probeStrawberry = ModelDb.Relic<Strawberry>().ToMutable(); probeStrawberry.Owner = bot;
        var probeMarbles = ModelDb.Relic<BagOfMarbles>().ToMutable(); probeMarbles.Owner = bot;
        var probeBrimstone = ModelDb.Relic<Brimstone>().ToMutable(); probeBrimstone.Owner = bot;
        if (CoopBots.HumanCoopAdvisor.RelicPriced(probeStrawberry, bot))
            throw new Exception("A relic nothing models must not count as priced.");
        if (!CoopBots.HumanCoopAdvisor.RelicPriced(probeMarbles, bot))
            throw new Exception("A whitelisted relic must count as priced.");
        if (!CoopBots.HumanCoopAdvisor.RelicPriced(probeBrimstone, bot))
            throw new Exception("A relic with a modelled downside must count as priced, so it stays refused.");
        // Owner 2026-10-04 explicitly replaced the old zero prior with a low positive prior.
        if (CoopBots.HumanCoopAdvisor.RelicValue(probeStrawberry, bot).Score <= 0)
            throw new Exception("An unmodelled relic must have a positive prior on the value chain itself.");
        Console.WriteLine("PASS: an unmodelled relic is distinguishable from one modelled as worthless.");

        // CORE CARD vs REMOVAL. A starter removal converts its deck points to a very
        // large gold number; without a route premium the build-defining card loses the
        // single-purchase comparison every visit. The fixture mirrors the mined-cluster
        // probe: two signature cards on an Ironclad route, a missing signature on the
        // shelf, and a starter Strike as the removal target.
        object? ChooseFor(MerchantInventory inv) => planner.GetMethod("Choose", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { inv });
        MerchantInventory ShopWithDeck(string seed, Action<Player, RunState> fill, out Player buyer,
            out MerchantCardEntry coreEntry, out MerchantCardRemovalEntry removalEntry)
        {
            buyer = Player.CreateForNewRun<Deprived>(UnlockState.all, BotRegistry.CreateId(BotDifficulty.Pro, 11, 1));
            typeof(Player).GetField("<Character>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(buyer, ModelDb.Character<Ironclad>());
            var run = RunState.CreateForTest(new[] { buyer }, seed: seed);
            buyer.ResetCombatState();
            buyer.MaxEnergy = 3;
            buyer.Creature.SetMaxHpInternal(80); buyer.Creature.SetCurrentHpInternal(80);
            buyer.Gold = 200;
            var shopRoom = new MerchantRoom(); run.PushRoom(shopRoom);
            var shopInventory = new MerchantInventory(buyer); ShopFixtures.Add(shopInventory);
            foreach (var card in buyer.Deck.Cards.ToArray()) buyer.Deck.RemoveInternal(card);
            fill(buyer, run);
            coreEntry = new MerchantCardEntry(buyer, Array.Empty<CardModel>(), CardType.Attack);
            typeof(MerchantCardEntry).GetProperty("CreationResult")!.SetValue(coreEntry,
                new CardCreationResult(run.CreateCard<Inferno>(buyer)));
            typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(coreEntry, 75);
            ((List<MerchantCardEntry>)shopInventory.CharacterCardEntries).Add(coreEntry);
            removalEntry = new MerchantCardRemovalEntry(buyer);
            typeof(MerchantEntry).GetField("_cost", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(removalEntry, 75);
            typeof(MerchantInventory).GetProperty("CardRemovalEntry")!.SetValue(shopInventory, removalEntry);
            return shopInventory;
        }

        var routeShop = ShopWithDeck("SHOP-CORE-ROUTE", (p, run) =>
        {
            p.Deck.AddInternal(run.CreateCard<Bloodletting>(p));
            p.Deck.AddInternal(run.CreateCard<Breakthrough>(p));
            for (var i = 0; i < 8; i++) p.Deck.AddInternal(run.CreateCard<StrikeIronclad>(p));
            for (var i = 0; i < 4; i++) p.Deck.AddInternal(run.CreateCard<DefendIronclad>(p));
        }, out var routeBot, out var routeCore, out var routeRemoval);
        var routeStock = routeShop.AllEntries.ToList();
        var routeCoreCard = routeCore.CreationResult!.Card;
        var routePremium = CoopBots.Building.Archetypes.CorePremium(CoopBots.Building.CardProfile.Of(routeCoreCard),
            routeCoreCard, routeBot.Deck.Cards.ToList(), routeBot, out var routeName);
        Check(routePremium > 0,
            $"a missing signature of the recognised route must get a core premium, got {routePremium:F1}.");
        Check(!string.IsNullOrEmpty(routeName),
            "the premium must name the route that paid it, or the log cannot explain the purchase.");
        routeBot.Gold = 100; // One purchase: compare the shared model without pair ordering.
        var routeChoice = Index(ChooseFor(routeShop));
        var corePoints = BotShopPlanner.PermanentValue(CoopBots.Building.BuildValue.Add(routeCoreCard, routeBot), routeBot);
        var removePoints = routeBot.Deck.Cards.Where(c => c.IsRemovable).Max(c => BotShopPlanner.RemovalValue(c, routeBot));
        Check(routeChoice == routeStock.IndexOf(corePoints > removePoints ? routeCore : routeRemoval),
            "route membership must not override the common buy/remove strength comparison.");

        var plainShop = ShopWithDeck("SHOP-CORE-PLAIN", (p, run) =>
        {
            for (var i = 0; i < 8; i++) p.Deck.AddInternal(run.CreateCard<StrikeIronclad>(p));
            for (var i = 0; i < 4; i++) p.Deck.AddInternal(run.CreateCard<DefendIronclad>(p));
        }, out var plainBot, out var plainCore, out var plainRemoval);
        var plainStock = plainShop.AllEntries.ToList();
        plainBot.Gold = 100; // Compare one purchase, like the route fixture above.
        var plainCoreCard = plainCore.CreationResult!.Card;
        var plainPremium = CoopBots.Building.Archetypes.CorePremium(CoopBots.Building.CardProfile.Of(plainCoreCard),
            plainCoreCard, plainBot.Deck.Cards.ToList(), plainBot, out _);
        Check(plainPremium == 0,
            "a card with no recognised route must not receive a core premium.");
        var plainChoice = Index(ChooseFor(plainShop));
        var plainCardPoints = BotShopPlanner.PermanentValue(CoopBots.Building.BuildValue.Add(plainCoreCard, plainBot), plainBot);
        var plainRemovePoints = plainBot.Deck.Cards.Where(c => c.IsRemovable).Max(c => BotShopPlanner.RemovalValue(c, plainBot));
        Check(plainChoice == plainStock.IndexOf(plainCardPoints > plainRemovePoints ? plainCore : plainRemoval),
            "without a route, the actual purchase must still follow the common card/removal score");
        Console.WriteLine("PASS: route membership does not override the common card/removal purchase score.");
    }
}
