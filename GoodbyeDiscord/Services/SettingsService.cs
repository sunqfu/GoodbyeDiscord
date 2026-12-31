using GoodbyeDiscord.Models;
using System.IO;
using System.Text.Json;
using System.Globalization;
using System.Linq;

namespace GoodbyeDiscord.Services
{
    public class SettingsService
    {
        private static string FilePath => AppPaths.SettingsFilePath;

        // Hard cap to defend against malicious/oversized JSON files.
        private const long MaxSettingsBytes = 1 * 1024 * 1024; // 1 MB
        private static readonly JsonSerializerOptions ReadOptions = new() { MaxDepth = 8 };
        private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

        public SettingsFile Data { get; private set; }

        public SettingsService()
        {
            Data = new SettingsFile();
        }

        public void Load()
        {
            if (!File.Exists(FilePath))
            {
                Data = new SettingsFile();
                ApplyDefaults();
                return;
            }

            try
            {
                var info = new FileInfo(FilePath);
                if (info.Length > MaxSettingsBytes)
                {
                    Logger.Error($"Settings file too large ({info.Length} bytes). Backing up and using defaults.");
                    BackupCorruptFile();
                    Data = new SettingsFile();
                    ApplyDefaults();
                    return;
                }

                string content = File.ReadAllText(FilePath);
                Data = JsonSerializer.Deserialize<SettingsFile>(content, ReadOptions) ?? new SettingsFile();
                Sanitize(Data);
            }
            catch (Exception ex)
            {
                Logger.Error($"Error loading settings from '{FilePath}'. Backing up and using defaults.", ex);
                BackupCorruptFile();
                Data = new SettingsFile();
                ApplyDefaults();
            }
        }

        private static void BackupCorruptFile()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var backup = $"{FilePath}.corrupt-{DateTime.UtcNow:yyyyMMdd-HHmmss}.bak";
                File.Copy(FilePath, backup, overwrite: true);
                Logger.Warn($"Backed up corrupt settings to '{backup}'.");
            }
            catch (Exception ex)
            {
                Logger.Debug($"Could not back up corrupt settings file: {ex.Message}");
            }
        }

        private static void Sanitize(SettingsFile data)
        {
            data.Language = InputValidator.IsValidLanguageCode(data.Language) ? data.Language.Trim() : "en-US";
            data.Modeset = InputValidator.IsModeset(data.Modeset) ? data.Modeset.Trim() : "";
            data.TTL = InputValidator.IsTtl(data.TTL) ? data.TTL.Trim() : "";
            data.V4Address = InputValidator.IsIp(data.V4Address) ? data.V4Address.Trim() : "";
            data.V6Address = InputValidator.IsIp(data.V6Address) ? data.V6Address.Trim() : "";
            data.V4Port = InputValidator.IsPort(data.V4Port) ? data.V4Port.Trim() : "";
            data.V6Port = InputValidator.IsPort(data.V6Port) ? data.V6Port.Trim() : "";
            data.ExtraArgs = InputValidator.TryNormalizeExtraArgs(data.ExtraArgs, out var extra) ? extra : "";
            data.TargetSites ??= "";
            data.TargetProfile = string.IsNullOrWhiteSpace(data.TargetProfile) ? "Custom" : data.TargetProfile.Trim();
            data.PreferredEngine = string.Equals(data.PreferredEngine, "zapret", StringComparison.OrdinalIgnoreCase)
                ? "zapret"
                : "goodbyedpi";
        }

        /// <summary>Returns to factory settings, keeping only the language.</summary>
        public void ResetToDefaults()
        {
            var language = Data.Language;
            Data = new SettingsFile();
            ApplyDefaults();
            Data.Language = InputValidator.IsValidLanguageCode(language) ? language : "en-US";
        }

        private void ApplyDefaults()
        {
            try
            {
                var culture = CultureInfo.CurrentUICulture;
                var available = LocalizationService.Instance.AvailableLanguages;

                var exact = available.FirstOrDefault(x => x.Code.Equals(culture.Name, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    Data.Language = exact.Code;
                }
                else
                {
                    var twoLetter = culture.TwoLetterISOLanguageName;
                    var match = available.FirstOrDefault(l => l.Code.StartsWith(twoLetter, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        Data.Language = match.Code;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("Auto-detect language failed.", ex);
            }

            Data.UsePreset(PresetService.Recommended);
        }

        public void Save()
        {
            Data ??= new SettingsFile();
            Sanitize(Data);

            try
            {
                Directory.CreateDirectory(AppPaths.UserDataDirectory);
                string content = JsonSerializer.Serialize(Data, WriteOptions);

                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, content);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
            }
            catch (Exception ex)
            {
                Logger.Error($"Error saving settings to '{FilePath}'.", ex);
                throw;
            }
        }
    }
}
