using System.Diagnostics;
using System.IO;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Optionally launches Discord after the bypass connects.
    /// </summary>
    public static class DiscordLauncherService
    {
        public static bool TryLaunchIfNotRunning()
        {
            try
            {
                if (Process.GetProcessesByName("Discord").Length > 0)
                    return true;

                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(localAppData)) return false;

                var updateExe = Path.Combine(localAppData, "Discord", "Update.exe");
                if (!File.Exists(updateExe)) return false;

                var psi = new ProcessStartInfo(updateExe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("--processStart");
                psi.ArgumentList.Add("Discord.exe");
                using var _ = Process.Start(psi);
                Logger.Info("[Discord] Launched Discord client.");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Discord] Auto-launch skipped: {ex.Message}");
                return false;
            }
        }
    }
}
