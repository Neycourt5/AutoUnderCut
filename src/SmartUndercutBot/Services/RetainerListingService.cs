using System.Numerics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

public sealed unsafe class RetainerListingService : IRetainerListingService
{
    private const int MaximumRetainerMarketSlots = 20;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly IGameGui gameGui;
    private readonly IDataManager dataManager;

    public RetainerListingService(IClientState clientState, IObjectTable objectTable, IGameGui gameGui, IDataManager dataManager)
    {
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.gameGui = gameGui;
        this.dataManager = dataManager;
    }

    public bool IsRetainerListOpen => IsAddonVisible("RetainerList");
    public bool IsRetainerListReady
    {
        get
        {
            var addon = GetAddon("RetainerList");
            return addon != null && addon->IsReady && AvailableRetainerIndices.Count > 0;
        }
    }

    public bool TryReopenRetainerList()
    {
        if (IsRetainerListOpen || IsRetainerMenuOpen || IsSellListOpen || IsTalkOpen ||
            IsPriceEditorOpen || IsContextMenuOpen || IsBankOpen || !clientState.IsLoggedIn ||
            objectTable.LocalPlayer is not { } player) return false;
        var bell = objectTable.Where(x => x.Name.TextValue.Equals("Summoning Bell", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => Vector3.DistanceSquared(x.Position, player.Position)).FirstOrDefault();
        var target = TargetSystem.Instance();
        return bell is not null && target != null && Vector3.DistanceSquared(bell.Position, player.Position) <= 25f &&
            target->InteractWithObject((GameObject*)bell.Address, false) != 0;
    }

    public void CloseRetainerList()
    {
        var addon = GetAddon("RetainerList");
        if (addon != null) addon->Close(true);
    }
    public bool IsRetainerMenuOpen => IsAddonVisible("SelectString");
    public bool IsSellListOpen => IsAddonVisible("RetainerSellList");
    public bool IsContextMenuOpen => IsAddonVisible("ContextMenu");
    public bool IsPriceEditorOpen => IsAddonVisible("RetainerSell");
    public bool IsBankOpen => IsAddonVisible("Bank");
    public bool IsTalkOpen => IsAddonVisible("Talk");

    public int RetainerCount
    {
        get => AvailableRetainerIndices.Count;
    }

    public IReadOnlyList<int> AvailableRetainerIndices
    {
        get
        {
            var manager = RetainerManager.Instance();
            if (!IsRetainerListOpen || manager == null || !manager->IsReady)
                return [];

            var result = new List<int>(10);
            var count = Math.Min(10, (int)manager->GetRetainerCount());
            for (var index = 0; index < count; index++)
            {
                // Use the game's sorted retainer records, including entitlement,
                // instead of guessed AtkValue offsets that can report zero rows
                // while the visible list already shows active retainers.
                var retainer = manager->GetRetainerBySortedIndex((uint)index);
                if (retainer != null && retainer->RetainerId != 0 && retainer->Available)
                    result.Add(index);
            }
            return result;
        }
    }

    public IReadOnlySet<ulong> OwnedRetainerIds
    {
        get
        {
            var result = new HashSet<ulong>();
            var manager = RetainerManager.Instance();
            if (manager == null)
                return result;
            for (uint i = 0; i < manager->GetRetainerCount(); i++)
            {
                var retainer = manager->GetRetainerBySortedIndex(i);
                if (retainer != null && retainer->RetainerId != 0)
                    result.Add(retainer->RetainerId);
            }
            return result;
        }
    }

    public IReadOnlySet<ulong> LockedRetainerIds
    {
        get
        {
            var result = new HashSet<ulong>();
            var manager = RetainerManager.Instance();
            if (manager == null || !manager->IsReady)
                return result;
            for (uint i = 0; i < manager->GetRetainerCount(); i++)
            {
                var retainer = manager->GetRetainerBySortedIndex(i);
                if (retainer != null && retainer->RetainerId != 0 && !retainer->Available && retainer->MarketItemCount == 0)
                    result.Add(retainer->RetainerId);
            }
            return result;
        }
    }

    public string ActiveRetainerName
    {
        get
        {
            var manager = RetainerManager.Instance();
            var retainer = manager == null ? null : manager->GetActiveRetainer();
            return retainer == null ? "Unknown retainer" : retainer->NameString;
        }
    }

    public ulong ActiveRetainerId
    {
        get
        {
            var manager = RetainerManager.Instance();
            var retainer = manager == null ? null : manager->GetActiveRetainer();
            return retainer == null ? 0 : retainer->RetainerId;
        }
    }

    public bool IsPlayerInventoryReady
    {
        get
        {
            if (!clientState.IsLoggedIn || objectTable.LocalPlayer is null) return false;
            var manager = InventoryManager.Instance();
            if (manager == null) return false;
            foreach (var type in PlayerInventoryTypes)
            {
                var container = manager->GetInventoryContainer(type);
                if (container == null || !container->IsLoaded) return false;
            }
            return true;
        }
    }

    public bool IsSellListInventoryReady
    {
        get
        {
            var manager = InventoryManager.Instance();
            if (!IsSellListOpen || manager == null) return false;
            var container = manager->GetInventoryContainer(InventoryType.RetainerMarket);
            return container != null && container->IsLoaded;
        }
    }

    public uint PlayerGil
    {
        get
        {
            var manager = InventoryManager.Instance();
            return manager == null ? 0 : manager->GetGil();
        }
    }

    public uint ActiveRetainerGil
    {
        get
        {
            var manager = InventoryManager.Instance();
            return manager == null ? 0 : manager->GetRetainerGil();
        }
    }

    public uint ActiveRetainerTown
    {
        get
        {
            var manager = RetainerManager.Instance();
            var retainer = manager == null ? null : manager->GetActiveRetainer();
            return retainer == null ? 0 : (uint)retainer->Town;
        }
    }

    public Vector3? GetPlayerPosition() => objectTable.LocalPlayer?.Position;

    public SafetySnapshot CheckSafety(Vector3 sessionPosition)
    {
        if (!clientState.IsLoggedIn || objectTable.LocalPlayer is null)
            return new(false, "Player logged out or local player is unavailable.");
        if (Vector3.DistanceSquared(objectTable.LocalPlayer.Position, sessionPosition) > 0.0025f)
            return new(false, "Player movement detected.");
        return new(true, "Ready");
    }

    public IReadOnlyList<RetainerListing> ReadCurrentListings()
    {
        var results = new List<RetainerListing>(MaximumRetainerMarketSlots);
        var manager = InventoryManager.Instance();
        var retainerManager = RetainerManager.Instance();
        var activeRetainer = retainerManager == null ? null : retainerManager->GetActiveRetainer();
        if (manager == null || activeRetainer == null)
            return results;

        var container = manager->GetInventoryContainer(InventoryType.RetainerMarket);
        if (container == null || !container->IsLoaded || container->Size is < 0 or > MaximumRetainerMarketSlots)
            return results;

        var retainerName = activeRetainer->NameString;
        for (short slot = 0; slot < container->Size; slot++)
        {
            var item = container->GetInventorySlot(slot);
            if (item == null || item->ItemId == 0 || item->Quantity <= 0)
                continue;
            var price = manager->GetRetainerMarketPrice(slot);
            if (price is 0 or > PricingStrategyService.MaximumListingPrice)
                continue;

            var itemName = dataManager.GetExcelSheet<Item>().TryGetRow(item->ItemId, out var row)
                ? row.Name.ToString()
                : $"Item #{item->ItemId}";
            results.Add(new RetainerListing(
                activeRetainer->RetainerId,
                retainerName,
                slot,
                item->ItemId,
                itemName,
                (uint)item->Quantity,
                (uint)price,
                (item->Flags & InventoryItem.ItemFlags.HighQuality) != 0));
        }

        return results;
    }

    public bool TryReadListing(short slot, out RetainerListing? listing)
    {
        listing = ReadCurrentListings().FirstOrDefault(x => x.Slot == slot);
        return listing is not null;
    }

    public bool TryResolveOpenPriceEditor(uint itemId, IReadOnlySet<short> excludedSlots, out RetainerListing? listing)
    {
        listing = null;
        var addon = gameGui.GetAddonByName<AddonRetainerSell>("RetainerSell");
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->ItemName == null ||
            addon->Quantity == null || addon->AskingPrice == null)
            return false;

        var visibleName = MemoryHelper.ReadSeStringNullTerminated((nint)(byte*)addon->ItemName->NodeText.StringPtr).TextValue;
        var visibleQuantity = (uint)Math.Max(0, addon->Quantity->Value);
        var visiblePrice = (uint)Math.Max(0, addon->AskingPrice->Value);
        var visibleHq = visibleName.Contains('\uE03C');

        listing = RetainerEditorMatcher.Resolve(ReadCurrentListings(), excludedSlots, itemId,
            visibleName, visibleQuantity, visiblePrice, visibleHq);
        return listing is not null;
    }

    public bool IsOpenPriceEditorFor(RetainerListing expected, bool requirePriceMatch)
    {
        var addon = gameGui.GetAddonByName<AddonRetainerSell>("RetainerSell");
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->ItemName == null ||
            addon->Quantity == null || addon->AskingPrice == null)
            return false;

        var visibleName = MemoryHelper.ReadSeStringNullTerminated((nint)(byte*)addon->ItemName->NodeText.StringPtr).TextValue;
        var visibleQuantity = (uint)Math.Max(0, addon->Quantity->Value);
        var visiblePrice = (uint)Math.Max(0, addon->AskingPrice->Value);
        var visibleHq = visibleName.Contains('\uE03C');
        var priceMatches = visiblePrice == expected.CurrentPrice ||
                           (MarketPriceSafety.IsSafetySeedRepresentation(visiblePrice, visibleQuantity) &&
                            MarketPriceSafety.IsSafetySeedRepresentation(expected.CurrentPrice, expected.Quantity));
        return RetainerEditorMatcher.NameMatches(visibleName, expected.ItemName) &&
               visibleQuantity == expected.Quantity && visibleHq == expected.IsHighQuality &&
               (!requirePriceMatch || priceMatches);
    }

    public bool SelectRetainer(int index)
    {
        var addon = GetAddon("RetainerList");
        if (addon == null || !addon->IsReady || index < 0 || index >= 10 || !AvailableRetainerIndices.Contains(index))
            return false;
        FireCallback(addon, 2, index);
        return true;
    }

    public bool SelectSellItems()
    {
        var addon = GetAddon("SelectString");
        if (addon == null)
            return false;
        // The retainer menu's third entry is "Sell items in your inventory on the market."
        FireCallback(addon, 2);
        return true;
    }

    public bool OpenListingContextMenu(int rowIndex)
    {
        var addon = GetAddon("RetainerSellList");
        if (addon == null || rowIndex < 0 || rowIndex >= MaximumRetainerMarketSlots)
            return false;
        FireCallback(addon, 0, rowIndex, 1);
        return true;
    }

    public bool SelectAdjustPrice()
    {
        var addon = GetAddon("ContextMenu");
        if (addon == null)
            return false;
        // Adjust Price is the first entry for ordinary market listings.
        FireCallback(addon, 0, 0, 0, 0, 0);
        return true;
    }

    public bool RequestComparePrices()
    {
        var addon = gameGui.GetAddonByName<AddonRetainerSell>("RetainerSell");
        if (addon == null || !addon->AtkUnitBase.IsVisible)
            return false;
        FireCallback(&addon->AtkUnitBase, 4);
        return true;
    }

    public bool TryReadSellerFeePercent(out decimal feePercent)
    {
        feePercent = 5m;
        var addon = gameGui.GetAddonByName<AddonRetainerSell>("RetainerSell");
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->Tax == null)
            return false;

        var match = Regex.Match(addon->Tax->NodeText.ToString(), @"(?<rate>\d+(?:[\.,]\d+)?)\s*%",
            RegexOptions.CultureInvariant);
        if (!match.Success)
            return false;

        var value = match.Groups["rate"].Value.Replace(',', '.');
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ||
            parsed is < 0 or > 100)
            return false;

        feePercent = parsed;
        return true;
    }

    public void CloseComparePrices()
    {
        var addon = GetAddon("ItemSearchResult");
        if (addon != null)
            addon->Close(true);
    }

    public void CloseContextMenu()
    {
        var addon = GetAddon("ContextMenu");
        if (addon != null)
            addon->Close(true);
    }

    public void CancelPriceEditor()
    {
        var addon = gameGui.GetAddonByName<AddonRetainerSell>("RetainerSell");
        if (addon == null)
            return;
        FireCallback(&addon->AtkUnitBase, 1);
        addon->AtkUnitBase.Close(true);
    }

    public PriceUpdateResult CommitPrice(RetainerListing expected, uint targetPrice)
    {
        if (targetPrice is 0 or > PricingStrategyService.MaximumListingPrice)
            return new(false, "Target price is outside valid game bounds.");

        var addon = gameGui.GetAddonByName<AddonRetainerSell>("RetainerSell");
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->AskingPrice == null)
            return new(false, "The Adjust Price window is no longer available.");
        if (!IsOpenPriceEditorFor(expected, requirePriceMatch: false))
            return new(false, "The open Adjust Price item or quantity changed after evaluation.");
        if (!TryReadListing(expected.Slot, out var current) || current is null ||
            current.RetainerId != expected.RetainerId || current.ItemId != expected.ItemId ||
            current.Quantity != expected.Quantity || current.CurrentPrice != expected.CurrentPrice ||
            current.IsHighQuality != expected.IsHighQuality)
            return new(false, current is null
                ? $"Slot {expected.Slot} could not be re-read before the write; update was cancelled."
                : $"The listing changed after evaluation; update was cancelled. Expected {expected.ItemName} " +
                  $"x{expected.Quantity} at {expected.CurrentPrice:N0} in slot {expected.Slot}, " +
                  $"found {current.ItemName} x{current.Quantity} at {current.CurrentPrice:N0}.");

        // SetValue is the same safe component path used by established repricers. It
        // overwrites any Penny Pincher prefill and dispatches the numeric-input change.
        addon->AskingPrice->SetValue((int)targetPrice);

        // Some UI revisions do not propagate SetValue into RetainerSell's AtkValues.
        // Callback 2 is the addon's native asking-price update path, so use it as a
        // fallback and verify both representations before the Confirm callback.
        if (addon->AskingPrice->Value != targetPrice || addon->AtkUnitBase.AtkValues == null ||
            addon->AtkUnitBase.AtkValuesCount <= 5 || addon->AtkUnitBase.AtkValues[5].Int != targetPrice)
            FireCallback(&addon->AtkUnitBase, 2, (int)targetPrice);
        if (addon->AskingPrice->Value != targetPrice || addon->AtkUnitBase.AtkValues == null ||
            addon->AtkUnitBase.AtkValuesCount <= 5 || addon->AtkUnitBase.AtkValues[5].Int != targetPrice)
            return new(false,
                $"The Adjust Price input did not accept {targetPrice:N0}. The field reads " +
                $"{addon->AskingPrice->Value:N0} and the addon value reads " +
                $"{(addon->AtkUnitBase.AtkValues != null && addon->AtkUnitBase.AtkValuesCount > 5 ? addon->AtkUnitBase.AtkValues[5].Int : -1)}.");
        if (addon->Confirm == null || !addon->Confirm->IsEnabled)
            return new(false,
                $"The Adjust Price confirm button is unavailable with {targetPrice:N0} entered " +
                $"(button present: {addon->Confirm != null}). The game usually disables it when it has not " +
                "registered a changed price.");

        // Callback 0 is RetainerSell's native Confirm action. Do not synthesize a raw
        // ReceiveEvent here: the event object requires game-owned data and caused an
        // access violation in AddonRetainerSell.ReceiveEvent on 2026-06-19.
        FireCallback(&addon->AtkUnitBase, 0);
        addon->AtkUnitBase.Close(true);
        return new(true, "Set the numeric price and submitted the Adjust Price confirmation callback.");
    }

    public bool CloseSellList()
    {
        var addon = GetAddon("RetainerSellList");
        if (addon == null)
            return false;
        addon->Close(true);
        return true;
    }

    public bool SelectEntrustGil(out string message)
    {
        message = string.Empty;
        var addon = gameGui.GetAddonByName<AddonSelectString>("SelectString");
        if (addon == null || !addon->AtkUnitBase.IsVisible ||
            addon->PopupMenu.PopupMenu.EntryNames == null)
        {
            message = "The active retainer menu is unavailable.";
            return false;
        }

        var expected = dataManager.GetExcelSheet<Addon>().TryGetRow(2379, out var row)
            ? row.Text.ToDalamudString().TextValue.Trim()
            : string.Empty;

        var count = Math.Clamp(addon->PopupMenu.PopupMenu.EntryCount, 0, 32);
        var entries = new List<string>(count);
        for (var index = 0; index < count; index++)
        {
            var pointer = addon->PopupMenu.PopupMenu.EntryNames[index].Value;
            entries.Add(pointer == null
                ? string.Empty
                : MemoryHelper.ReadSeStringNullTerminated((nint)pointer).TextValue.Trim());
        }

        var match = RetainerMenuMatcher.FindEntrustGilEntry(entries, expected);
        if (match >= 0)
        {
            FireCallback(&addon->AtkUnitBase, match);
            message = $"Selected retainer menu row {match + 1}: {entries[match]}";
            return true;
        }

        var choices = entries.Count == 0
            ? "no visible choices"
            : string.Join(" | ", entries.Select((entry, index) => $"{index + 1}:{entry}"));
        message = $"Could not match localized gil entry '{expected}'. Menu choices: {choices}.";
        return false;
    }

    public bool SetWithdrawAllRetainerGil(out uint amount, out string message)
    {
        amount = 0;
        message = string.Empty;
        var addon = GetAddon("Bank");
        if (addon == null)
        {
            message = "The retainer gil window is not open.";
            return false;
        }

        var retainerGil = ActiveRetainerGil;
        var playerGil = PlayerGil;
        var capacity = PricingStrategyService.MaximumListingPrice > playerGil
            ? PricingStrategyService.MaximumListingPrice - playerGil
            : 0;
        amount = Math.Min(retainerGil, capacity);
        if (amount == 0)
        {
            message = retainerGil == 0
                ? "The retainer has no gil to collect."
                : "Player gil is at the game cap; no retainer gil can be collected.";
            return false;
        }

        var values = stackalloc AtkValue[2];
        values[0].Type = AtkValueType.Int;
        values[0].Int = 3;
        values[1].Type = AtkValueType.UInt;
        values[1].UInt = amount;
        addon->FireCallback(2, values, true);
        message = $"Prepared to withdraw {amount:N0} gil.";
        return true;
    }

    public bool ConfirmGilWithdrawal()
    {
        var addon = GetAddon("Bank");
        if (addon == null)
            return false;

        var values = stackalloc AtkValue[2];
        values[0].Type = AtkValueType.Int;
        values[0].Int = 0;
        values[1] = default;
        addon->FireCallback(2, values, true);
        addon->Close(true);
        return true;
    }

    public void CancelBankDialog()
    {
        var addon = GetAddon("Bank");
        if (addon == null)
            return;
        var values = stackalloc AtkValue[2];
        values[0].Type = AtkValueType.Int;
        values[0].Int = 1;
        values[1] = default;
        addon->FireCallback(2, values, true);
        addon->Close(true);
    }

    public bool CloseRetainerMenu()
    {
        var addon = GetAddon("SelectString");
        if (addon == null)
            return false;
        addon->Close(true);
        return true;
    }

    public bool AdvanceTalk()
    {
        var addon = GetAddon("Talk");
        if (addon == null)
            return false;

        var evt = stackalloc AtkEvent[1]
        {
            new()
            {
                Listener = (AtkEventListener*)addon,
                Target = &AtkStage.Instance()->AtkEventTarget,
                State = new AtkEventState { StateFlags = (AtkEventStateFlags)132 },
            },
        };
        var data = stackalloc AtkEventData[1];
        *data = default;
        addon->ReceiveEvent(AtkEventType.MouseDown, 0, evt, data);
        addon->ReceiveEvent(AtkEventType.MouseClick, 0, evt, data);
        addon->ReceiveEvent(AtkEventType.MouseUp, 0, evt, data);
        return true;
    }

    public bool TryAutoListPurchase(
        ProcurementLedger ledger, Func<ProcurementLedgerEntry, uint, decimal?>? worthOfListing, out PendingAutoListing? pending)
    {
        pending = null;
        var manager = InventoryManager.Instance();
        if (manager == null)
            return false;
        var market = manager->GetInventoryContainer(InventoryType.RetainerMarket);
        if (market == null || !market->IsLoaded || market->Size is <= 0 or > MaximumRetainerMarketSlots)
            return false;

        short destinationSlot = -1;
        for (short slot = 0; slot < market->Size; slot++)
        {
            var item = market->GetInventorySlot(slot);
            if (item != null && item->ItemId == 0)
            {
                destinationSlot = slot;
                break;
            }
        }
        if (destinationSlot < 0)
            return false;

        var inventoryTypes = new[]
        {
            InventoryType.Inventory1,
            InventoryType.Inventory2,
            InventoryType.Inventory3,
            InventoryType.Inventory4,
        };
        (InventoryType Type, ushort Slot, uint Quantity, ProcurementLedgerEntry Entry, decimal Worth)? best = null;
        foreach (var type in inventoryTypes)
        {
            var inventory = manager->GetInventoryContainer(type);
            if (inventory == null || !inventory->IsLoaded)
                continue;
            for (ushort sourceSlot = 0; sourceSlot < inventory->Size; sourceSlot++)
            {
                var item = inventory->GetInventorySlot(sourceSlot);
                var isHighQuality = item != null &&
                                    (item->Flags & InventoryItem.ItemFlags.HighQuality) != 0;
                if (item == null || item->ItemId == 0 || item->Quantity <= 0 ||
                    !ledger.TryGetPending(item->ItemId, isHighQuality, out var entry) || entry is null)
                    continue;
                if (entry.RequireFullStacks && item->Quantity < entry.TargetStackSize)
                    continue;
                var quantity = entry.RequireFullStacks
                    ? (uint)entry.TargetStackSize
                    : ListingSizePolicy.Next(Math.Min((uint)item->Quantity, entry.PendingQuantity), entry.TargetStackSize);
                quantity = Math.Min(quantity, entry.PendingQuantity);
                var bagQuantity = GetBagQuantity(manager, entry.ItemId, entry.IsHighQuality);
                var surplus = bagQuantity > entry.ReserveQuantity ? bagQuantity - entry.ReserveQuantity : 0;
                quantity = Math.Min(quantity, surplus);
                if (quantity == 0 || entry.RequireFullStacks && quantity < entry.TargetStackSize ||
                    !MarketPriceSafety.IsSafeAutomaticUnitPrice(entry.ItemName, entry.TargetSalePrice, quantity))
                    continue;

                // Bags are in no useful order, and a free slot is worth more under one
                // stack than another. The first of equals wins, as before.
                var worth = worthOfListing is null ? 0m : worthOfListing(entry, quantity);
                if (worth is { } value && (best is null || value > best.Value.Worth))
                    best = (type, sourceSlot, quantity, entry, value);
            }
        }
        if (best is not { } chosen)
            return false;

        manager->MoveToRetainerMarket(chosen.Type, chosen.Slot, InventoryType.RetainerMarket,
            (ushort)destinationSlot, chosen.Quantity, chosen.Entry.TargetSalePrice);
        pending = new(chosen.Entry.ItemId, chosen.Entry.ItemName, chosen.Quantity, chosen.Entry.TargetSalePrice,
            destinationSlot, chosen.Entry.IsHighQuality);
        return true;
    }

    private readonly List<(InventoryType Type, ushort Slot, uint ItemId, uint Quantity, bool HighQuality)> bagSlots = [];
    private (InventoryType Type, ushort Slot, uint ItemId, uint Quantity, bool HighQuality)[] bagSlotsBefore = [];
    private BagListingCandidate[]? bagCandidates;

    public IReadOnlyList<BagListingCandidate> ReadBagListingCandidates()
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return [];

        // The slots are read every time, because purchase checks depend on what is really in
        // them. Names, facts and sorting are only worked out again when something changed.
        bagSlots.Clear();
        foreach (var type in PlayerInventoryTypes)
        {
            var inventory = manager->GetInventoryContainer(type);
            if (inventory == null || !inventory->IsLoaded)
                continue;
            for (ushort slot = 0; slot < inventory->Size; slot++)
            {
                var item = inventory->GetInventorySlot(slot);
                if (item != null && item->ItemId != 0 && item->Quantity > 0)
                    bagSlots.Add((type, slot, item->ItemId, (uint)item->Quantity, (item->Flags & InventoryItem.ItemFlags.HighQuality) != 0));
            }
        }
        if (bagCandidates is not null && CollectionsMarshal.AsSpan(bagSlots).SequenceEqual(bagSlotsBefore))
            return bagCandidates;

        bagSlotsBefore = bagSlots.ToArray();
        var results = new List<BagListingCandidate>();
        var itemSheet = dataManager.GetExcelSheet<Item>();
        foreach (var (type, slot, itemId, quantity, highQuality) in bagSlots)
            if (itemSheet.TryGetRow(itemId, out var row) && row.StackSize != 0 && !row.IsUntradable && row.ItemSearchCategory.RowId != 0)
                results.Add(new(type, slot, itemId, row.Name.ToString(), quantity, highQuality, row.StackSize));
        return bagCandidates = results
            .OrderBy(x => x.ItemName, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(x => x.IsHighQuality)
            .ThenBy(x => x.SourceType)
            .ThenBy(x => x.SourceSlot)
            .ToArray();
    }

    public bool TryListBagItem(
        BagListingCandidate candidate,
        uint quantity,
        uint unitPrice,
        out PendingAutoListing? pending,
        out string message)
    {
        pending = null;
        message = string.Empty;
        if (!IsSellListOpen)
        {
            message = "Open a retainer's market sell list first.";
            return false;
        }
        if (quantity == 0 || quantity > candidate.Quantity || quantity > candidate.StackSize)
        {
            message = "Quantity is outside the selected stack's valid range.";
            return false;
        }
        if (unitPrice is 0 or > PricingStrategyService.MaximumListingPrice)
        {
            message = "Unit price is outside the market-board range.";
            return false;
        }

        var manager = InventoryManager.Instance();
        var source = manager == null ? null : manager->GetInventoryContainer(candidate.SourceType);
        var market = manager == null ? null : manager->GetInventoryContainer(InventoryType.RetainerMarket);
        if (manager == null || source == null || !source->IsLoaded || market == null || !market->IsLoaded ||
            candidate.SourceSlot >= source->Size)
        {
            message = "The bag or retainer inventory is not currently available.";
            return false;
        }
        var item = source->GetInventorySlot(candidate.SourceSlot);
        if (item == null || item->ItemId != candidate.ItemId || item->Quantity < quantity ||
            ((item->Flags & InventoryItem.ItemFlags.HighQuality) != 0) != candidate.IsHighQuality)
        {
            message = "The selected bag stack changed; refresh and select it again.";
            return false;
        }

        short destinationSlot = -1;
        for (short slot = 0; slot < market->Size; slot++)
        {
            var destination = market->GetInventorySlot(slot);
            if (destination != null && destination->ItemId == 0)
            {
                destinationSlot = slot;
                break;
            }
        }
        if (destinationSlot < 0)
        {
            message = "This retainer has no free market sale slots.";
            return false;
        }

        manager->MoveToRetainerMarket(candidate.SourceType, candidate.SourceSlot, InventoryType.RetainerMarket,
            (ushort)destinationSlot, quantity, unitPrice);
        pending = new(candidate.ItemId, candidate.ItemName, quantity, unitPrice, destinationSlot,
            candidate.IsHighQuality);
        message = $"Submitted {candidate.ItemName} x{quantity:N0} at {unitPrice:N0} gil.";
        return true;
    }

    public bool VerifyAutoListing(PendingAutoListing pending)
    {
        var manager = InventoryManager.Instance();
        var market = manager == null ? null : manager->GetInventoryContainer(InventoryType.RetainerMarket);
        if (manager == null || market == null || !market->IsLoaded || pending.MarketSlot < 0 || pending.MarketSlot >= market->Size)
            return false;
        var item = market->GetInventorySlot(pending.MarketSlot);
        return item != null && item->ItemId == pending.ItemId && item->Quantity == pending.Quantity &&
               ((item->Flags & InventoryItem.ItemFlags.HighQuality) != 0) == pending.IsHighQuality &&
               manager->GetRetainerMarketPrice(pending.MarketSlot) == pending.UnitPrice;
    }

    private AtkUnitBase* GetAddon(string name)
    {
        var addon = gameGui.GetAddonByName<AtkUnitBase>(name);
        return addon != null && addon->IsVisible ? addon : null;
    }

    private bool IsAddonVisible(string name) => GetAddon(name) != null;

    private static uint GetBagQuantity(InventoryManager* manager, uint itemId, bool isHighQuality)
    {
        uint total = 0;
        foreach (var type in PlayerInventoryTypes)
        {
            var inventory = manager->GetInventoryContainer(type);
            if (inventory == null || !inventory->IsLoaded)
                continue;
            for (ushort slot = 0; slot < inventory->Size; slot++)
            {
                var item = inventory->GetInventorySlot(slot);
                if (item != null && item->ItemId == itemId && item->Quantity > 0 &&
                    ((item->Flags & InventoryItem.ItemFlags.HighQuality) != 0) == isHighQuality)
                    total += (uint)item->Quantity;
            }
        }
        return total;
    }

    private static readonly InventoryType[] PlayerInventoryTypes =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
    ];

    private static void FireCallback(AtkUnitBase* addon, params int[] values)
    {
        var atkValues = stackalloc AtkValue[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            atkValues[i].Type = AtkValueType.Int;
            atkValues[i].Int = values[i];
        }
        addon->FireCallback((uint)values.Length, atkValues, true);
    }
}
