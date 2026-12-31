using System.IO;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Detects active VPN/tunnel adapters (which can conflict with WinDivert),
    /// computes a privacy-safe network fingerprint, and remembers the best profile
    /// per network for automatic switching.
    /// </summary>
    public static class NetworkContextService
    {
        private static readonly string[] VpnIndicators =
        [
            "wireguard", "wintun", "openvpn", "tap-windows", "cloudflarewarp",
            "warp", "tailscale", "zerotier", "nordlynx", "protonvpn", "mullvad",
        ];

        private static string StorePath => Path.Combine(AppPaths.UserDataDirectory, "network_profiles.json");

        public static bool IsVpnAdapterName(string? name, string? description)
        {
            var combined = ((name ?? "") + " " + (description ?? "")).ToLowerInvariant();
            foreach (var indicator in VpnIndicators)
            {
                if (combined.Contains(indicator, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static string? GetActiveVpnAdapterName()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback) continue;
                    if (IsVpnAdapterName(ni.Name, ni.Description))
                        return ni.Name;
                }
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Network] VPN detection skipped: {ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// Computes a hashed fingerprint of the current active physical network
        /// (gateway IP + DNS suffix) without storing raw network identifiers.
        /// </summary>
        public static string? GetCurrentNetworkFingerprint()
        {
            try
            {
                var parts = new List<string>();
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    if (IsVpnAdapterName(ni.Name, ni.Description)) continue;

                    var props = ni.GetIPProperties();
                    var gateways = props.GatewayAddresses
                        .Select(g => g.Address.ToString())
                        .Where(a => !string.IsNullOrWhiteSpace(a) && a != "0.0.0.0" && a != "::")
                        .OrderBy(a => a, StringComparer.Ordinal)
                        .ToList();
                    if (gateways.Count == 0) continue;

                    parts.Add($"{ni.NetworkInterfaceType}|{string.Join(',', gateways)}|{props.DnsSuffix}");
                }

                if (parts.Count == 0) return null;
                parts.Sort(StringComparer.Ordinal);
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(';', parts)));
                return Convert.ToHexString(hash)[..16].ToLowerInvariant();
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Network] Fingerprint failed: {ex.Message}");
                return null;
            }
        }

        public static string? GetPreferredPresetForCurrentNetwork()
        {
            var fp = GetCurrentNetworkFingerprint();
            if (fp == null) return null;
            var map = LoadMap();
            return map.TryGetValue(fp, out var presetName) ? presetName : null;
        }

        public static void RememberPresetForCurrentNetwork(string presetName)
        {
            if (string.IsNullOrWhiteSpace(presetName)) return;
            var fp = GetCurrentNetworkFingerprint();
            if (fp == null) return;
            try
            {
                var map = LoadMap();
                map[fp] = presetName;
                if (map.Count > 50)
                {
                    foreach (var key in map.Keys.Take(map.Count - 50).ToList())
                        map.Remove(key);
                }
                Directory.CreateDirectory(AppPaths.UserDataDirectory);
                var tmp = StorePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
                if (File.Exists(StorePath)) File.Replace(tmp, StorePath, null);
                else File.Move(tmp, StorePath);
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Network] Could not save network profile: {ex.Message}");
            }
        }

        private static Dictionary<string, string> LoadMap()
        {
            try
            {
                if (!File.Exists(StorePath)) return new(StringComparer.OrdinalIgnoreCase);
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(StorePath))
                    ?? new(StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return new(StringComparer.OrdinalIgnoreCase);
            }
        }
    }
}
