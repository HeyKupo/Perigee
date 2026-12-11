using ICE.Utilities.Cosmic_Helper;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace ICE.Utilities.GatheringHelper;

/// <summary>
/// Perigee's own AutoHook presets and the safety net applied to every preset ICE imports.
/// </summary>
public static partial class GatheringUtil
{
    /// <summary>Registered after ICE's presets; replaces ICE's preset for the same mission.</summary>
    public static void RegisterPerigee()
    {
        // Edible Fish (Sinus Red Alert critical). ICE's preset for it is tied to a bait the mission doesn't use, so
        // AutoHook fell back to the user's global preset. This one has an All Baits entry: hook every !! and !!!, never
        // the ! (Bluemoon Loach), no bite timers; Surface Slap after Lamentorum Geayi (the other !!), so the next !! is
        // the mission's Moon Bluetail; Identical Cast after a Moon Bluetail, so the next catch is one too; Ambitious Lure
        // while Surface Slap isn't active; no Chum, so GP goes to the slap and Identical Cast.
        FishingPreset[542] = new()
        {
            "AH6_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"
        };

        // EX+ Full Bloom Fountain Specimen Survey (Auxesia, timed): one Blooming Characin and one Topiary Pirarucu.
        // ICE's preset hooks !! only in a narrow bite window with Chum always on, and the !! bites came outside it, so
        // nothing was ever caught. The approach here: no Chum at first; hook !! freely until a Fishform: Aquaflow (the
        // most common !!) is caught and Surface Slapped, then hook only the !! that bites at 16-20 s (Blooming Characin,
        // which gives Fisher's Intuition). Under Intuition: hook !! until a Fishform is slapped again, then Chum and only
        // !!! (Topiary Pirarucu, rare). Chlorotic Pleco isn't slapped (Surface Slap costs 200 GP). Ambitious Lure
        // throughout; ! never hooked. (Fishform: Aquaflow exists as several items; this hole's is 52197.)
        FishingPreset[1672] = new()
        {
            "AH6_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"
        };

        // EX+ Voyager Relic Survey I (Oizys, timed): 48 fish = three Triple Hook catches of Reliqued Coin with Multihook
        // (and Prize Catch). ICE's two-step folder already does this (cast only with GP for Triple Hook; Triple Hook on a
        // ! at 16-19 s; Multihook, Prize Catch, cordial, Thaliak's Favor). Added: Modest Lure, only with GP to spare for
        // Triple Hook on top (lures cost up to 60 GP; casting at 680 GP with lures left too little to Triple Hook the last
        // Coin), and Multihook as soon as it's up (it costs a mission charge, not GP).
        FishingPreset[1345] = new()
        {
            "AHFOLDER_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"
        };
    }

    private const string AllBaitsEntry =
        "{\"Enabled\":true,\"BaitFish\":{\"Id\":-99,\"LureMessage\":\"\",\"Name\":\"All Baits\",\"BaitType\":3}}";

    /// <summary>
    /// Makes a mission preset apply whatever bait is in use, before import. AutoHook looks hook settings up by the bait
    /// in use; when a preset only covers other baits it falls back to the user's global preset, whatever that is set to
    /// for fishing outside Cosmic Exploration. A preset with no All Baits entry:
    /// - with a single bait entry: that entry becomes All Baits, so its hook rules apply to the mission's bait. A few of
    ///   ICE's presets name the wrong bait (a copied preset; the critical missions that share one tuned for another
    ///   moon's bait) or none at all, and lost all their rules; for a preset that names the right bait nothing changes,
    ///   the mission supplies only that one.
    /// - with several: a plain All Baits entry is added (AutoHook's defaults: hook every bite, no timers).
    /// Also clears "swap to preset X" on fish entries when X isn't this preset: a single preset is imported alone, so X
    /// doesn't exist (a few of ICE's presets were exported without their second step) and AutoHook only prints
    /// "Preset X not found" on every such catch. Gzip formats only (AH4_, AH6_); anything else, or anything that fails
    /// to parse, is returned unchanged.
    /// </summary>
    public static string WithAllBaitsFallback(string preset)
    {
        try
        {
            var cut = preset.IndexOf('_');
            if (cut <= 0)
                return preset;
            var prefix = preset[..(cut + 1)];
            if (prefix is not ("AH4_" or "AH6_"))
                return preset;

            var obj = JObject.Parse(Decompress(preset[(cut + 1)..]));
            var changed = false;
            if (obj["ListOfBaits"] is JArray baits && !baits.Any(b => (int?)b["BaitFish"]?["Id"] == -99))
            {
                if (baits.Count == 1 && baits[0]["BaitFish"] is JObject only)
                {
                    IceLogging.Debug($"[Fishing] Preset bait {(string?)only["Name"]} ({(int?)only["Id"]}) → All Baits");
                    only["Id"] = -99;
                    only["Name"] = "All Baits";
                    only["BaitType"] = 3;
                }
                else
                    baits.Add(JObject.Parse(AllBaitsEntry));
                changed = true;
            }
            var own = (string?)obj["PresetName"];
            if (obj["ListOfFish"] is JArray fish)
                foreach (var f in fish.OfType<JObject>())
                {
                    var to = (string?)f["PresetToSwap"];
                    if (string.IsNullOrEmpty(to) || to == "-" || to == own)
                        continue;
                    IceLogging.Debug($"[Fishing] Cleared swap to missing preset \"{to}\"");
                    f["PresetToSwap"] = "-";
                    changed = true;
                }
            return changed ? prefix + Compress(obj.ToString(Formatting.None)) : preset;
        }
        catch (Exception ex)
        {
            IceLogging.Debug($"[Fishing] All Baits fallback skipped: {ex.Message}");
            return preset;
        }
    }

    private static string Decompress(string base64)
    {
        using var input = new MemoryStream(Convert.FromBase64String(base64));
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string Compress(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress))
            gzip.Write(bytes, 0, bytes.Length);
        return Convert.ToBase64String(output.ToArray());
    }
}
