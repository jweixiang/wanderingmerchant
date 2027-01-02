using Godot;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;

public static partial class MerchantQA
{
    // Inject raw joypad events into this isolated Godot instance. The game's
    // controller detection, action mapping, hotkeys and focus handling stay live.
    private static async Task Pad(JoyButton button, double settle = .5)
    {
        await Until(NGame.IsGameFocusedWindow, $"game window focus before {button}");
        foreach (bool pressed in new[] { true, false })
        {
            Input.ParseInputEvent(new InputEventJoypadButton { Device = 0, ButtonIndex = button, Pressed = pressed });
            await Wait(pressed ? .1 : settle);
        }
        Check(NControllerManager.Instance!.InputType == InputType.Controller,
            $"Joypad {button}, controller mode, focus={View.GuiGetFocusOwner()?.GetPath()}");
    }

    private static async Task CheckGamepad()
    {
        var potion = await VisitFirstShop();
        await Wait(.8);
        var holder = Visible<NPotionHolder>().Single(h => h.Potion?.Model == potion);
        int gold = Hero.Gold;
        var shelf = Shelf();
        var history = Run.CurrentMapPointHistoryEntry!.GetEntry(Hero.NetId);
        Log($"Godot InputEventJoypadButton, connected devices={Input.GetConnectedJoypads().Count}");
        await Pad(JoyButton.DpadLeft); // The first input switches from mouse to controller.
        await Pad(JoyButton.X);
        Check(holder.HasFocus(), "X focused the Foul Potion in the belt");

        async Task Aim()
        {
            await Pad(JoyButton.A);
            Check(View.GuiGetFocusOwner() is NPotionPopupButton { IsEnabled: true, Name: var name } &&
                  name == "UseButton", "A opened the native popup with Throw selected");
            await Pad(JoyButton.A);
            Check(NTargetManager.Instance!.IsInSelection && Shop.MerchantButton.HasFocus() &&
                  FoulPotion.GetFoulPotionMerchantTarget(Run.CurrentRoom!).Item1 == Shop.MerchantButton,
                "A targeted the wandering merchant");
        }

        await Aim();
        Snapshot("gamepad-aim");
        await Pad(JoyButton.B);
        Check(!NTargetManager.Instance!.IsInSelection && holder.HasFocus() && Hero.Potions.Contains(potion) &&
              history.PotionUsed.Count == 0 && Run.CurrentRoom is MerchantRoom && Hero.Gold == gold && Shelf() == shelf,
            "B restored belt focus without using a potion or changing the shop");
        Snapshot("gamepad-cancel");
        await Aim();
        await Pad(JoyButton.A, .3);
        Snapshot("gamepad-throw");
        await Until(ReadyForTurn, "merchant player turn", 30);
        var room = (CombatRoom)Run.CurrentRoom!;
        Check(room.Encounter.GetType().FullName == "WanderingMerchant.WanderingMerchantEncounter" &&
              Run.CurrentMapCoord == First && Run.CurrentRoomCount == 2 && !Hero.Potions.Any() && Hero.Gold == gold &&
              history.PotionUsed.Count == 1 && history.PotionUsed.Contains(potion.Id),
            "A started the fight on the same floor with one potion use and no gold gain");
        Snapshot("gamepad-fight");

        // Only accelerate the fight. Leave the controller active through victory.
        var merchant = room.CombatState.HittableEnemies.Single();
        await PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), Hero.Creature, 250, Hero.Creature, null);
        var shiv = room.CombatState.CreateCard<Shiv>(Hero);
        await CardPileCmd.AddGeneratedCardToCombat(shiv, PileType.Hand, Hero);
        Check(shiv.TryManualPlay(merchant), "Queued a finishing Shiv");
        await Until(() => room.IsPreFinished && NCombatRoom.Instance?.ProceedButton.IsEnabled == true, "combat Proceed");
        await Wait(1);
        Snapshot("gamepad-victory");
        await Pad(JoyButton.Y, 1);
        await Until(() => NMerchantRoom.Instance is NBlitzMerchantRoom, "loot table");
        Check(!Shop.Inventory.IsOpen && Shop.MerchantButton.IsEnabled && Shelf() == shelf,
            "Y returned to the table with all six offers intact");
        Snapshot("gamepad-table");
        await Pad(JoyButton.A, 1);
        CheckLootSlots(6);
        await Pad(JoyButton.DpadDown);
        var offer = Stock.BlitzEntries.OfType<BlitzMerchantPotionsEntry>().Single();
        Check(View.GuiGetFocusOwner() is NBlitzMerchantSlot slot && slot.Entry == offer,
            "D-pad down moved from removal to the potion offer");
        Snapshot("gamepad-loot");
        await Pad(JoyButton.A, 1);
        await Until(() => Visible<NRewardsScreen>().Any(), "potion rewards");
        Snapshot("gamepad-rewards");
        for (int i = 1; i <= 2; ++i)
        {
            Check(View.GuiGetFocusOwner() is NRewardButton { Reward: PotionReward, IsEnabled: true },
                $"Potion reward {i} focused");
            await Pad(JoyButton.A, 1);
            await Until(() => Hero.Potions.Count() == i, $"potion {i} added to belt");
        }
        await Until(() => !Visible<NRewardsScreen>().Any() && !offer.IsStocked, "loot shelf restored");
        CheckLootSlots(5);
        await Pad(JoyButton.B, 1);
        Check(!Shop.Inventory.IsOpen, "B closed the loot shelf");
        await Pad(JoyButton.A, 1);
        CheckLootSlots(5);
        Check(View.GuiGetFocusOwner() is NBlitzMerchantSlot { Entry.IsStocked: true } &&
              !offer.IsStocked && Hero.Potions.Count() == 2 && Hero.Gold == gold,
            "Reopening focused an available offer and kept both free potions");
        Snapshot("gamepad-claimed");
        await Pad(JoyButton.B, 1);
        await Pad(JoyButton.Y, 1);
        Check(Map.IsOpen && Map.IsTravelEnabled && !Shop.Inventory.IsOpen, "Y opened the map after taking loot");
        CheckClearedMap("gamepad-map");
    }
}
