using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Utilities.Dailies;

/// <summary>
/// A short fingerprint of a class's gear, for the gold record: "same setup" means the same gear item levels and soul
/// crystal, so a crafter that ran out of materials twice won't do better without a change. Read from the class's first
/// gearset (works for any class, not just the one you're on): total item level of the gear, and whether a soul crystal
/// is in it. "" when the class has no gearset.
/// </summary>
public static unsafe class GearSetup
{
    private const int SoulCrystalSlot = 13;

    public static string For(uint job)
    {
        try
        {
            var module = RaptureGearsetModule.Instance();
            if (module == null)
                return "";
            var items = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
            foreach (ref var gs in module->Entries)
            {
                if (!module->IsValidGearset(gs.Id) || gs.ClassJob != job)
                    continue;
                uint total = 0;
                var crystal = false;
                for (var slot = 0; slot < gs.Items.Length; slot++)
                {
                    var id = gs.Items[slot].ItemId % 1_000_000; // HQ ids are +1,000,000
                    if (id == 0)
                        continue;
                    if (slot == SoulCrystalSlot)
                        crystal = Holds(id); // a relinquished crystal stays listed in the gearset
                    else if (items.TryGetRow(id, out var row))
                        total += row.LevelItem.RowId;
                }
                return $"ilvl {total}{(crystal ? ", soul crystal" : "")}";
            }
        }
        catch (Exception ex)
        {
            IceLogging.Error($"[Gold record] couldn't read the gearset: {ex.Message}");
        }
        return "";
    }

    /// <summary>True when the item is in the soul crystal armoury or equipped. True as well when the armoury isn't
    /// readable yet (just logged in), so a gearset's crystal isn't dropped by mistake.</summary>
    private static bool Holds(uint itemId)
    {
        var im = InventoryManager.Instance();
        if (im == null)
            return true;
        var armoury = im->GetInventoryContainer(InventoryType.ArmorySoulCrystal);
        if (armoury == null || armoury->Size == 0)
            return true;
        foreach (var type in new[] { InventoryType.ArmorySoulCrystal, InventoryType.EquippedItems })
        {
            var c = im->GetInventoryContainer(type);
            if (c == null)
                continue;
            for (var i = 0; i < c->Size; i++)
                if (c->Items[i].ItemId % 1_000_000 == itemId)
                    return true;
        }
        return false;
    }
}
