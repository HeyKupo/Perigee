namespace ICE.ConfigFiles;

/// <summary>Perigee's own settings that don't belong to Dailies (Config_Dailies) or the conditions module
/// (Config_Conditions). Kept out of ICE's config files so upstream changes merge cleanly; moving a setting between
/// these partial files doesn't change the saved config (keys are the property names).</summary>
public partial class Config
{
    /// <summary>Perigee: reach Red Alert sites with the hub's Red Alert NPC (Lefleda) teleport. Default on. Replaces
    /// ICE's UseRedAlertNpc (default off), which Perigee no longer reads.</summary>
    public bool Perigee_RedAlertNpc { get; set; } = true;

    /// <summary>Perigee: Gold Completion picks from every class's board (GoldPool), not only the class it started on.</summary>
    public bool Perigee_GoldAllCrafters { get; set; } = true;

    /// <summary>Perigee: EX and EX+ missions use the Expert column's food and medicine even on a standard recipe (the
    /// solver still follows the recipe type), so routine missions spend nothing. Off by default.</summary>
    public bool Perigee_ExConsumables { get; set; } = false;

    /// <summary>Perigee: Relic Grind picks the class as the Dailies relic perk does (RelicClass); off → the class you start on.</summary>
    public bool Perigee_RelicPickClass { get; set; } = true;
}
