using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    public static class DiagnosticsService
    {
        private static readonly Regex UserProfilePath = new(
            @"(?i)\b[A-Z]:[\\/]Users[\\/][^\\/:*?""<>|\r\n]+",
            RegexOptions.CultureInvariant);
        private static readonly Regex SecurityIdentifier = new(
            @"(?i)\bS-1-\d+(?:-\d+)+\b",
            RegexOptions.CultureInvariant);

        public static string BuildTextSummary(SettingsFile settings)
        {
            var vpn = NetworkContextService.GetActiveVpnAdapterName();
            var driver = WinDivertService.GetDriverStatusSummary();
            var sb = new StringBuilder();
            sb.AppendLine($"Goodbye Discord v{UpdateService.CurrentVersion}");
            sb.AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})");
            sb.AppendLine($"Admin: {App.IsAdmin} | Engine: {settings.PreferredEngine} | Lang: {settings.Language}");
            sb.AppendLine($"TargetedMode: {settings.TargetedMode} ({InputValidator.ParseHosts(settings.TargetSites).Count} sites) | AdBlock: {settings.AdBlockEnabled}");
            sb.AppendLine($"VPN Adapter: {vpn ?? "none"} | WinDivert: {driver}");
            return SanitizeDiagnosticText(sb.ToString());
        }

        public static void Export(string destination, SettingsFile settings)
        {
            if (string.IsNullOrWhiteSpace(destination)) throw new ArgumentException("Destination is required.", nameof(destination));

            var destinationFull = Path.GetFullPath(destination);
            var directory = Path.GetDirectoryName(destinationFull);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var tmpPath = destinationFull + ".tmp";
            if (File.Exists(tmpPath)) File.Delete(tmpPath);

            var report = new
            {
                GeneratedAtUtc = DateTime.UtcNow,
                App = new
                {
                    Name = "Goodbye Discord",
                    Version = UpdateService.CurrentVersion.ToString(),
                    Administrator = App.IsAdmin,
                    Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    PreferredEngine = settings.PreferredEngine,
                    ZapretAvailable = File.Exists(ZapretEngineService.ExePath),
                },
                Windows = new
                {
                    OSVersion = Environment.OSVersion.VersionString,
                    OSType = RuntimeInformation.OSDescription,
                    Culture = System.Globalization.CultureInfo.CurrentUICulture.Name,
                    WinDivertState = WinDivertService.GetDriverStatusSummary(),
                    ActiveVpnAdapter = NetworkContextService.GetActiveVpnAdapterName() ?? "none",
                },
                Configuration = new
                {
                    settings.Language,
                    settings.TargetedMode,
                    settings.AdBlockEnabled,
                    settings.AutoRestartOnCrash,
                    settings.CheckForUpdates,
                    settings.CloseToTray,
                    settings.LaunchDiscordOnConnect,
                    settings.AutoPauseOnVpn,
                    settings.VerboseLogging,
                    TargetProfile = SanitizeDiagnosticText(settings.TargetProfile),
                    TargetSiteCount = InputValidator.ParseHosts(settings.TargetSites).Count,
                },
                Logs = ReadRecentLogLines(),
            };

            try
            {
                using (var archive = ZipFile.Open(tmpPath, ZipArchiveMode.Create))
                {
                    var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
                    var reportEntry = archive.CreateEntry("diagnostics.json");
                    using (var writer = new StreamWriter(reportEntry.Open(), new UTF8Encoding(false)))
                        writer.Write(json);

                    foreach (var file in Directory.Exists(Logger.LogDirectory)
                                 ? new DirectoryInfo(Logger.LogDirectory).GetFiles("app-*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(3)
                                 : [])
                    {
                        var entry = archive.CreateEntry("logs/" + file.Name);
                        using var source = new StreamReader(file.OpenRead(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                        using var target = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                        string? line;
                        while ((line = source.ReadLine()) != null)
                            target.WriteLine(SanitizeDiagnosticText(line));
                    }
                }

                File.Move(tmpPath, destinationFull, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        }

        public static string SanitizeDiagnosticText(string? value)
        {
            var sanitized = InputValidator.SanitizeForLog(value, 4096);
            sanitized = ReplacePath(sanitized, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            sanitized = ReplacePath(sanitized, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            sanitized = ReplacePath(sanitized, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            sanitized = ReplacePath(sanitized, AppPaths.UserDataDirectory);
            sanitized = sanitized.Replace("%USERPROFILE%", "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase)
                .Replace("%LOCALAPPDATA%", "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase)
                .Replace("%APPDATA%", "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase);
            sanitized = UserProfilePath.Replace(sanitized, "[REDACTED-USER-PATH]");

            var machineName = Environment.MachineName;
            if (!string.IsNullOrWhiteSpace(machineName))
                sanitized = Regex.Replace(sanitized,
                    $@"(?<![\p{{L}}\p{{N}}_.-]){Regex.Escape(machineName)}(?![\p{{L}}\p{{N}}_.-])",
                    "[REDACTED-MACHINE]",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            var userName = Environment.UserName;
            if (!string.IsNullOrWhiteSpace(userName))
                sanitized = Regex.Replace(sanitized,
                    $@"(?<![\p{{L}}\p{{N}}_.-]){Regex.Escape(userName)}(?![\p{{L}}\p{{N}}_.-])",
                    "[REDACTED-USER]",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            return SecurityIdentifier.Replace(sanitized, "[REDACTED-SID]");
        }

        private static string ReplacePath(string value, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return value;
            var trimmed = Path.TrimEndingDirectorySeparator(path);
            var forward = trimmed.Replace('\\', '/');
            value = value.Replace(trimmed, "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase);
            return value.Replace(forward, "[REDACTED-USER-PATH]", StringComparison.OrdinalIgnoreCase);
        }

        private static string[] ReadRecentLogLines()
        {
            var file = Directory.Exists(Logger.LogDirectory)
                ? new DirectoryInfo(Logger.LogDirectory).GetFiles("app-*.log")
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
                : null;
            if (file == null) return [];
            return File.ReadLines(file.FullName).TakeLast(40).Select(SanitizeDiagnosticText).ToArray();
        }
    }
}
