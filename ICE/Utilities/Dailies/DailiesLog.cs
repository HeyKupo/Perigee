using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using System.IO;
using System.Text;

namespace ICE.Utilities.Dailies;

/// <summary>
/// Optional local log of what Dailies decided and how it went, for tuning: the moon choice when a run starts,
/// the full planner report at every pick, every mission end (result, time taken, why it was picked), leveling
/// classes settling for less than gold, and why a run stopped. One plain-text file per local day
/// ("dailies-YYYY-MM-DD.log"), appended. Off by default (setting <c>Dailies_LogToFile</c>, Dailies debug tab).
/// Never throws: a write error is logged (at most once a minute) and the run goes on.
/// </summary>
public static class DailiesLog
{
    private static readonly object Lock = new();

    public static bool Enabled => C.Dailies_LogToFile;

    /// <summary>Default folder: "logs" in Perigee's config folder.</summary>
    public static string DefaultFolder => Path.Combine(Svc.PluginInterface.ConfigDirectory.FullName, "logs");

    public static string Folder => string.IsNullOrWhiteSpace(C.Dailies_LogFolder) ? DefaultFolder : C.Dailies_LogFolder.Trim();

    /// <summary>Appends "=== time | event | character | moon ===" and the body. Does nothing while the log is off.</summary>
    public static void Write(string evt, string body)
    {
        if (!Enabled)
            return;
        try
        {
            var now = DateTime.Now;
            var sb = new StringBuilder();
            sb.Append("=== ").Append(now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" | ").Append(evt)
              .Append(" | ").Append(Who()).Append(" | ").Append(CosmicMoonRegistry.GetDisplayName(Player.Territory.RowId))
              .Append(" | ").Append(C.SelectedMode).Append(" ===").AppendLine();
            sb.AppendLine(body.TrimEnd());
            sb.AppendLine();
            var folder = Folder;
            lock (Lock)
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"dailies-{now:yyyy-MM-dd}.log"), sb.ToString(), new UTF8Encoding(false));
            }
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("Dailies log: write error", 60_000))
                IceLogging.Error($"[Dailies log] couldn't write: {ex.Message}");
        }
    }

    private static string Who()
    {
        try
        {
            return Player.Available ? Player.Name : "?";
        }
        catch
        {
            return "?";
        }
    }
}
