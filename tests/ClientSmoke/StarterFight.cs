using System.Text.Json;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

public static partial class MerchantQA
{
    // A repeatable cost comparison across ZIPs. Unlike the UI coverage run,
    // this fight uses only the cards drawn by the game and the starting relic.
    private static async Task CheckStarterFight()
    {
        var potion = await VisitFirstShop();
        var deck = ChallengeDeck();
        int initialHp = Hero.Creature.CurrentHp, damage = 0;
        Check(Hero.Deck.Cards.Count == StartingCards && Stock.BlitzChoicesRemaining == 3,
            "Unmodified Ironclad deck and no purchases");
        var room = await ThrowAtMerchant(potion, "starter");
        await Until(ReadyForTurn, "starter fight");
        var player = Hero.PlayerCombatState!;
        var merchant = room.CombatState.HittableEnemies.Single();
        var turns = new List<string>();
        void CountDamage(int before, int after) => damage += Math.Max(0, before - after);
        Hero.Creature.CurrentHpChanged += CountDamage;
        try
        {
            while (Hero.Creature.IsAlive && merchant.IsAlive)
            {
                int turn = player.TurnNumber;
                if (turns.Count >= 15) throw new TimeoutException("Starter deck failed to finish within 15 turns");
                var move = merchant.Monster!.NextMove.StateId;
                string start = $"T{turn} {move}: player {Hero.Creature.CurrentHp}, merchant {merchant.CurrentHp}+{merchant.Block}";
                var plays = new List<string>();
                while (player.Energy > 0 && merchant.IsAlive)
                {
                    // Fixed policy: Bash, then Strikes, then use spare energy
                    // to block on attack turns. No deck manipulation or retries.
                    var hand = player.Hand.Cards;
                    CardModel? card = player.Energy >= 2 ? hand.OfType<Bash>().FirstOrDefault() : null;
                    card ??= hand.OfType<StrikeIronclad>().FirstOrDefault();
                    if (move != "RESTOCK_MOVE") card ??= hand.OfType<DefendIronclad>().FirstOrDefault();
                    if (card == null) break;
                    if (!card.TryManualPlay(card is DefendIronclad ? null : merchant))
                        throw new InvalidOperationException($"Cannot play {card.Id} on turn {turn}");
                    plays.Add(card.Id.Entry);
                    await Until(() => merchant.IsDead || (!hand.Contains(card) &&
                        Manager.ActionExecutor.CurrentlyRunningAction == null), $"resolved {card.Id}");
                }
                turns.Add($"{start}, plays: {string.Join(", ", plays)}");
                Log(turns[^1]);
                if (merchant.IsDead) break;
                Manager.ActionQueueSynchronizer.RequestEnqueue(new EndPlayerTurnAction(Hero, turn));
                await Until(() => Hero.Creature.IsDead || player.TurnNumber > turn && ReadyForTurn(), "starter turn");
            }
        }
        finally { Hero.Creature.CurrentHpChanged -= CountDamage; }

        bool won = merchant.IsDead && Hero.Creature.IsAlive;
        await Until(() => won ? room.IsPreFinished : Manager.HasRunEnded, "starter result", 30);
        var report = new { seed = "1", mode = Mode.ToString(), ascension = Ascension, deck, initialHp,
            merchantHp = merchant.MaxHp, won, damage, remainingHp = Hero.Creature.CurrentHp, turns };
        File.WriteAllText(Path.Combine(Work, "evidence", "starter.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Snapshot("starter-result");
        Check(ChallengeDeck() == deck && damage > 0 && (won || Hero.Creature.IsDead),
            $"Starter result: won={won}, turns={turns.Count}, HP lost before healing={damage}");
    }
}
