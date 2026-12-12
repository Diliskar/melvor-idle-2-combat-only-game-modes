using System;
using CombatOnlyGameModes.Core;
using GamesByMalcs.Melvor2.Components.Inventories;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;

namespace CombatOnlyGameModes.Features;

/// <summary>
/// Combat-only modes: a new character finds a few items in its bank (vanilla gives none), once, in the very first
/// session of the character. Nothing is kept by the mod: the items are in the save from its first autosave on, and
/// later sessions are not new.
/// </summary>
public sealed class StartingItems : IFeature
{
    /// <summary>What a new combat-only character gets (item ids confirmed in the game data).</summary>
    // Keep in step with the Combat Only text in ModePicker.Describe, which names these items to the player.
    internal static readonly (string ItemId, int Quantity)[] Kit =
    [
        ("MelvorBase:Shrimp", 30),       // food, heals 15
        ("MelvorBase:StoneSword", 1),    // weapon, Attack 1
    ];

    const string BankEntityId = "MelvorBase:Bank";

    /// <summary>
    /// AddItemFlags.None, not the default Found. Found (BankInventoryComponent.cs:715-718, StackableInventory.cs:295)
    /// counts the items in the BankItemFound statistic, which is what the Completion Log calls "found"
    /// (ItemCompletionComponent.cs:109, ItemFoundStatistic.cs:33-39), shows the "new item found" and "+30 Shrimp"
    /// notifications (BankPassiveView.cs:45-64) and puts them in the bank's recent items. A gift is not a find; the game
    /// itself adds refunded items with None (ShopComponent.cs:524). The bank, food and equipment views still update:
    /// ItemQuantityChanged is raised either way.
    /// </summary>
    const AddItemFlags GiftFlags = AddItemFlags.None;

    public string Name => "Starting items";

    public bool AppliesTo(GameMode mode) => mode.IsCombatOnly();

    public void Start(GameSession session)
    {
        if (!session.IsNewSave)
        {
            session.Report(Name, "existing character — nothing to give");
            return;
        }

        // decomp GamesByMalcs.Melvor2.Entities.Bank\BankEntity.cs:27 (DefaultLocalId "Bank"), :37 (Inventory)
        if (!session.Game.Entities.TryGetObjectById(BankEntityId, out GameEntity? entity) || entity is not BankEntity bank)
        {
            session.Report(Name, $"the entity {BankEntityId} was not found, nothing given. The game was updated?");
            return;
        }

        foreach ((string itemId, int quantity) in Kit)
        {
            try
            {
                // decomp GamesByMalcs.Melvor2.Data\DataManager.cs:197-200
                if (!session.Game.Data.TryGetObject<Item>(itemId, out Item? item))
                {
                    session.Report(Name, $"{itemId}: no such item, not given. The game was updated?");
                    continue;
                }
                // returns how many went in; 0 when the bank has no free slot (BankInventoryComponent.cs:669-720)
                int added = bank.Inventory.AddQuantity(item, quantity, GiftFlags);
                session.Report(Name, added == quantity
                    ? $"{itemId}: gave {added}"
                    : $"{itemId}: asked for {quantity}, only {added} went into the bank (bank full?)");
            }
            catch (Exception e)   // one item going wrong must not stop the other
            {
                session.Report(Name, $"{itemId}: giving it failed: {e.Message}");
                session.Log($"{Name}: giving {quantity} x {itemId} failed: {e}");
            }
        }
    }

    public void Stop(GameSession session) { }
}
