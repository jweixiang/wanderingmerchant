using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Rooms;

public static partial class MerchantQA
{
    private static async Task WinMerchantFight(CombatRoom room)
    {
        var combat = CombatManager.Instance;
        bool Ready() => combat.IsInProgress && !combat.PlayerActionsDisabled && combat.IsPartOfPlayerTurn(Hero) &&
            Hero.PlayerCombatState?.Hand.Cards.Count > 0 && Visible<NEndTurnButton>().Any(b => b.IsEnabled);
        await Until(Ready, "merchant player turn");
        var merchant = room.CombatState.HittableEnemies.Single();
        int hp = Ascension >= 8 ? 106 : 96;
        Check(merchant.Monster?.GetType().FullName == "WanderingMerchant.WanderingMerchantMonster" &&
              merchant.Name == "游商" && merchant.CurrentHp == hp && merchant.MaxHp == hp,
            $"Fighting {merchant.Name} ({merchant.ModelId}) with {merchant.CurrentHp}/{merchant.MaxHp} HP");
        int saleDamage = Ascension >= 9 ? 12 : 10;
        int strengthStep = Ascension >= 9 ? 4 : 3;
        int changeDamage = Ascension >= 9 ? 5 : 4;
        var monster = merchant.Monster!;
        var node = merchant.GetCreatureNode()!;
        var visuals = node.Visuals;
        Check(visuals.SpineBody?.HasAnimation("animation") == true && visuals.SpineBody.HasAnimation("done") &&
              visuals.IntentPosition.Position.Y < visuals.Bounds.Position.Y && visuals.Bounds.GetRect().HasPoint(visuals.VfxSpawnPosition.Position),
            "Standing merchant has a visible intent anchor and a hit effect inside the target bounds");
        var player = Hero.PlayerCombatState!;
        var display = node.GetNode<NCreatureStateDisplay>("%HealthBar");
        var merchantPowers = display.GetNode<NPowerContainer>("%PowerContainer");
        var playerPowers = Hero.Creature.GetCreatureNode()!.GetNode<NCreatureStateDisplay>("%HealthBar")
            .GetNode<NPowerContainer>("%PowerContainer");
        static bool IsSale(PowerModel power) => power.GetType().FullName == "WanderingMerchant.FirstThreeFreePower";
        NPower? SaleIcon() => playerPowers.GetChildren().OfType<NPower>().SingleOrDefault(p => IsSale(p.Model));

        async Task CheckTurn(string id)
        {
            await Until(() => !Visible<NPlayerTurnBanner>().Any(), "turn banner cleared");
            bool sale = id == "SALE_MOVE";
            Check(monster.NextMove.StateId == id && player.Energy == (sale ? 4 : 3) &&
                  player.Hand.Cards.Count == (sale ? 7 : 5),
                $"Expected {id}, got {monster.NextMove.StateId}, {player.Energy} energy, {player.Hand.Cards.Count} cards");
            Check(!merchant.Powers.Any(IsSale) && !merchantPowers.GetChildren().OfType<NPower>().Any(p => IsSale(p.Model)),
                $"No sale power on the merchant during {id}");
            if (!sale)
                Check(!Hero.Creature.Powers.Any(IsSale) && SaleIcon() == null, $"No sale power on the player during {id}");
        }

        // Read the displayed value without calling UpdateIntent. A stale label
        // must fail even if the underlying move already computes the right hit.
        NIntent IntentNode(int index = 0) => node.IntentContainer.GetChild<NIntent>(index);
        static bool HasVisibleIcon(NIntent view) =>
            view.GetNode<Godot.Sprite2D>("%Intent") is { Texture: not null } sprite &&
            sprite.IsVisibleInTree() && view.GetNode<Godot.Control>("%IntentHolder").Modulate.A > 0;

        void CheckStrength(int expected)
        {
            var power = merchant.Powers.OfType<StrengthPower>().SingleOrDefault();
            var view = merchantPowers.GetChildren().OfType<NPower>().SingleOrDefault(p => p.Model is StrengthPower);
            if (expected == 0)
            {
                Check(power == null && view == null, $"No Strength or Strength icon during {monster.NextMove.StateId}");
                return;
            }

            var icon = view?.GetNode<Godot.TextureRect>("%Icon");
            var amount = view?.GetNode<Godot.Label>("%AmountLabel");
            Check(power?.Amount == expected && ReferenceEquals(view?.Model, power) &&
                  icon?.IsVisibleInTree() == true && icon.Texture != null &&
                  amount?.IsVisibleInTree() == true && amount.Text == expected.ToString(),
                $"Merchant Strength {power?.Amount}, UI '{amount?.Text}', expected {expected}");
        }

        void CheckAttack(int played, int strength, int repeats = 1)
        {
            CheckStrength(strength);
            int hit = (repeats == 3 ? changeDamage : saleDamage) + strength;
            var intents = monster.NextMove.Intents;
            if (repeats == 3)
                Check(intents is [MultiAttackIntent, DebuffIntent] &&
                      node.IntentContainer.GetChildren().OfType<NIntent>().ToArray() is [var attackView, var debuffView] &&
                      HasVisibleIcon(attackView) && HasVisibleIcon(debuffView), "Change displays attack and debuff icons");
            else
                Check(intents is [SingleAttackIntent], "Sale displays a single attack");
            var intent = (AttackIntent)intents[0];
            int total = intent.GetTotalDamage([Hero.Creature], merchant);
            var label = IntentNode().GetNode<Godot.RichTextLabel>("%Value");
            string text = label.GetParsedText();
            var numbers = System.Text.RegularExpressions.Regex.Matches(text, @"\d+").Select(m => int.Parse(m.Value));
            Check(intent.Repeats == repeats && total == hit * repeats && label.IsVisibleInTree() &&
                  numbers.SequenceEqual(repeats == 1 ? [hit] : [hit, repeats]),
                $"{monster.NextMove.StateId} after {played} plays: UI '{text}', total {total}, expected {hit} x {repeats}");
            if (monster.NextMove.StateId != "SALE_MOVE") return;

            var power = Hero.Creature.Powers.Single(IsSale);
            var view = SaleIcon() ?? throw new InvalidOperationException("Missing sale power under player HP");
            var icon = view.GetNode<Godot.TextureRect>("%Icon");
            var amount = view.GetNode<Godot.Label>("%AmountLabel");
            int remaining = Math.Max(3 - played, 0);
            Check(power.Owner == Hero.Creature && power.Applier == merchant &&
                  power.Type == PowerType.Buff && power.Amount == 3 &&
                  ReferenceEquals(view.Model, power) && icon.IsVisibleInTree() && icon.Texture != null &&
                  amount.IsVisibleInTree() && amount.Text == remaining.ToString() && power.DisplayAmount == remaining,
                $"Sale after {played} plays: power {power.DisplayAmount}, UI '{amount.Text}', expected {remaining}");
        }

        async Task CheckSaleTip(string snapshot)
        {
            string expected = "促销开始时，你额外获得1点能量，多抽2张牌。\n" +
                $"从你打出的第4张牌起，每打出一张牌，游商便获得{strengthStep}点临时力量，最多获得{strengthStep * 3}点，持续至游商回合结束。";
            string text = await CheckTip(SaleIcon()!, "前三件免费", snapshot);
            Check(text.ReplaceLineEndings("\n") == expected, $"Sale tooltip '{text}', expected '{expected}'");
        }

        async Task<string> CheckTip(Godot.Control view, string heading, string snapshot, params string[] expected)
        {
            void Hover(Godot.Vector2 pos) =>
                View.PushInput(new Godot.InputEventMouseMotion
                    { Position = pos, GlobalPosition = pos, Relative = Godot.Vector2.One }, true);
            Hover(view.GetGlobalTransformWithCanvas() * (view.Size * .5f));
            await Wait(.5);
            var hit = View.GuiGetHoveredControl();
            Check(hit == view || (hit != null && view.IsAncestorOf(hit)), $"Hovered {heading}");
            var title = Visible<NHoverTipSet>().SelectMany(t => t.FindChildren("Title", owned: false))
                .OfType<Godot.Label>().SingleOrDefault(t => t.IsVisibleInTree() && t.Text.Contains(heading));
            var body = title?.GetNode<Godot.RichTextLabel>("%Description");
            var text = body?.GetParsedText() ?? "";
            Check(body?.IsVisibleInTree() == true && expected.All(text.Contains),
                $"Tooltip '{title?.Text}': '{text}', expected {string.Join(", ", expected)}");
            Snapshot(snapshot);
            Hover(new Godot.Vector2(50, 300));
            return text;
        }

        async Task PlayAttack(CardModel card)
        {
            int health = merchant.CurrentHp + merchant.Block;
            Check(card.TryManualPlay(merchant), $"Queued {card.Id} against the merchant");
            await Until(() => merchant.CurrentHp + merchant.Block < health &&
                              Manager.ActionExecutor.CurrentlyRunningAction == null && Ready(), $"resolved {card.Id}");
        }

        // Generated Shivs exhaust and never enter the saved deck. Play each
        // through the native queue to exercise the real card-play hooks.
        async Task PlayShiv()
        {
            var shiv = room.CombatState.CreateCard<Shiv>(Hero);
            await CardPileCmd.AddGeneratedCardToCombat(shiv, PileType.Hand, Hero);
            await PlayAttack(shiv);
        }

        async Task<T> CardInHand<T>() where T : CardModel
        {
            if (player.Hand.Cards.OfType<T>().FirstOrDefault() is { } card) return card;
            var generated = room.CombatState.CreateCard<T>(Hero);
            await CardPileCmd.AddGeneratedCardToCombat(generated, PileType.Hand, Hero);
            return generated;
        }

        async Task EndTurn()
        {
            var turn = player.TurnNumber;
            Manager.ActionQueueSynchronizer.RequestEnqueue(new EndPlayerTurnAction(Hero, turn));
            await Until(() => player.TurnNumber > turn && Ready(), $"merchant completed turn {turn}");
        }

        async Task FinishChange(int hit)
        {
            // Observe the grant in real time. A replacement on the player's
            // turn could look identical after the turn banner.
            var hits = new List<int>();
            var grants = new List<(PowerModel Power, CombatSide Side, int Hits)>();
            void OnHpChanged(int oldHp, int newHp) => hits.Add(oldHp - newHp);
            void OnPowerApplied(PowerModel power)
            {
                if (IsSale(power)) grants.Add((power, room.CombatState.CurrentSide, hits.Count));
            }
            Hero.Creature.CurrentHpChanged += OnHpChanged;
            Hero.Creature.PowerApplied += OnPowerApplied;
            try
            {
                await EndTurn();
            }
            finally
            {
                Hero.Creature.CurrentHpChanged -= OnHpChanged;
                Hero.Creature.PowerApplied -= OnPowerApplied;
            }
            await CheckTurn("SALE_MOVE");
            Check(hits.SequenceEqual([hit, hit, hit]),
                $"Change dealt [{string.Join(", ", hits)}], expected {hit} x 3");
            Check(grants is [(var granted, CombatSide.Enemy, 3)] && ReferenceEquals(granted, Hero.Creature.Powers.Single(IsSale)),
                "Change granted the sale once after the third hit on the enemy turn and kept it into the player turn");
        }

        await CheckTurn("CHANGE_MOVE");
        CheckArmPose(visuals, tucked: true);
        CheckAttack(0, 0, 3);
        Snapshot("merchant-fight");
        await CheckTip(IntentNode(1), "弱化", "merchant-change-tip", "前三件免费", "下回合", "第4张牌", "临时力量");
        await FinishChange(changeDamage);
        CheckAttack(0, 0);
        Check(IntentNode().FindChild("WanderingMerchantSaleTag", owned: false) == null,
            "No sale tag above the attack intent");
        await CheckSaleTip("merchant-sale-tip");

        await PlayAttack(await CardInHand<StrikeIronclad>());
        CheckAttack(1, 0);
        Snapshot("merchant-hit");
        for (int played = 2; played <= 7; played++)
        {
            await PlayShiv();
            CheckAttack(played, strengthStep * Math.Clamp(played - 3, 0, 3));
            if (played is 2 or 3 or 4 or 7)
            {
                await Wait(1.3); // Let the floating Shiv damage clear the intent.
                Snapshot($"merchant-sale-{played}");
                if (played is 3 or 4 or 7) await CheckSaleTip($"merchant-sale-{played}-tip");
            }
        }
        int before = Hero.Creature.CurrentHp;
        var saleAttack = EndTurn();
        await Until(() => Hero.Creature.CurrentHp < before || saleAttack.IsCompleted, "merchant attack");
        CheckArmPose(visuals, tucked: false);
        Snapshot("merchant-attack");
        await saleAttack;
        await CheckTurn("RESTOCK_MOVE");
        CheckStrength(0);
        CheckArmPose(visuals, tucked: true);
        Snapshot("merchant-recovered");
        int damage = saleDamage + 3 * strengthStep;
        Check(merchant.IsAlive && Hero.Creature.IsAlive && before - Hero.Creature.CurrentHp == damage,
            $"Sale attack dealt {before - Hero.Creature.CurrentHp} damage, expected {damage}");
        Check(monster.NextMove.Intents is [DefendIntent, BuffIntent], "Restock shows defense and buff");
        before = Hero.Creature.CurrentHp;
        await EndTurn();
        await CheckTurn("CHANGE_MOVE");
        Check(before == Hero.Creature.CurrentHp && merchant.Block == 6 && merchant.GetPowerAmount<StrengthPower>() == 1,
            "Restock dealt no damage and gave the merchant 6 Block and 1 Strength");
        CheckAttack(0, 1, 3);
        Snapshot("merchant-change");
        for (int i = 0; i < 4; ++i) await PlayShiv();
        CheckAttack(4, 1, 3);
        Check(!Hero.Creature.Powers.Any(IsSale) && SaleIcon() == null, "Change plays did not start the sale");
        await FinishChange(changeDamage + 1);
        CheckAttack(0, 1);
        Snapshot("merchant-sale-reset");

        // A new sale must grant three new free plays. The fourth card counts
        // even when it is a skill with no enemy target.
        for (int i = 0; i < 3; ++i) await PlayShiv();
        CheckAttack(3, 1);
        var defend = await CardInHand<DefendIronclad>();
        Check(defend.TryManualPlay(null), "Queued Defend as the fourth card of the new sale");
        await Until(() => Hero.Creature.Block > 0 && Manager.ActionExecutor.CurrentlyRunningAction == null &&
                          Ready(), "resolved Defend");
        CheckAttack(4, 1 + strengthStep);

        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), Hero.Creature, 250, Hero.Creature, null);

        var attack = await CardInHand<StrikeIronclad>();
        Check(attack.TryManualPlay(merchant), $"Queued {attack.Id} against the merchant");
        await Until(() => merchant.IsDead && !combat.IsInProgress, "merchant defeated");
        Check(Hero.Creature.IsAlive, "Player survived the merchant fight");
    }

    private static void CheckArmPose(NCreatureVisuals visuals, bool tucked)
    {
        var sleeves = visuals.Body.GetNode<Godot.Sprite2D>("FoldedSleeves");
        var slots = visuals.SpineBody!.GetSkeleton()!.BoundObject.Call("get_draw_order").AsGodotArray();
        int checkedMeshes = 0;
        for (int i = 0; i < slots.Count; i++)
        {
            string name = slots[i].AsGodotObject().Call("get_data").AsGodotObject().Call("get_name").AsString();
            if (name is not ("l_thumb" or "l_arm_extended" or "l_index" or "l_pinky" or "r_arm")) continue;
            var mesh = visuals.Body.GetChild<Godot.Node2D>(i, true);
            if (tucked ? mesh.Modulate.A > .01f : mesh.Modulate.A < .99f)
                throw new InvalidOperationException($"Unexpected {name} opacity {mesh.Modulate.A} (tucked={tucked})");
            checkedMeshes++;
        }
        Check(checkedMeshes == 5 && (tucked
                ? sleeves.IsVisibleInTree() && sleeves.Modulate.A > .99f && sleeves.Texture != null
                : !sleeves.Visible),
            tucked ? "Both hands are tucked at the chest" : "Merchant unfolds both arms to attack");
    }
}
