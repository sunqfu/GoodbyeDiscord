using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Tries each profile on the user's own line and picks the one that
    /// opens the most sites (prioritizing Discord and region-appropriate compatibility sites).
    /// </summary>
    public static class ProfileFinder
    {
        private static readonly string[] TurkeySites =
        [
            "discord.com", "gateway.discord.gg", "cdn.discordapp.com",
            "www.roblox.com", "www.wattpad.com", "www.pastebin.com", "www.youtube.com",
            "www.isbank.com.tr", "www.ptt.gov.tr", "www.metu.edu.tr", "www.turkiye.gov.tr",
        ];

        private static readonly string[] GlobalSites =
        [
            "discord.com", "gateway.discord.gg", "cdn.discordapp.com",
            "www.roblox.com", "www.wattpad.com", "www.pastebin.com", "www.youtube.com",
            "github.com", "cloudflare.com", "wikipedia.org", "reddit.com",
        ];

        private const int Rounds = 2;
        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(2500);

        public static string[] GetSitesForLanguage(string? languageCode) =>
            string.Equals(languageCode, "tr-TR", StringComparison.OrdinalIgnoreCase)
                ? TurkeySites
                : GlobalSites;

        public static int MaxScore => TurkeySites.Length * Rounds;

        public static async Task<(Preset? Best, int Score)> FindAsync(
            IDpiEngine service,
            IReadOnlyList<Preset> candidates,
            IProgress<(int Index, Preset Preset)> progress,
            SettingsFile? userSettings = null,
            CancellationToken cancellationToken = default)
        {
            var sites = GetSitesForLanguage(userSettings?.Language);
            var maxScore = sites.Length * Rounds;
            Preset? best = null;
            var bestScore = 0; // Require at least 1 successful connection; never overwrite on 0/22.
            var tried = new HashSet<string>(StringComparer.Ordinal);
            string? targetListPath = null;
            if (userSettings is { TargetedMode: true })
            {
                try { targetListPath = GoodbyeDpiService.WriteTargetList(userSettings); }
                catch { targetListPath = null; }
            }

            for (var i = 0; i < candidates.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var preset = candidates[i];
                var settings = new SettingsFile
                {
                    AdBlockEnabled = userSettings?.AdBlockEnabled ?? false,
                    TargetedMode = targetListPath != null,
                    TargetSites = userSettings?.TargetSites ?? "",
                };
                settings.UsePreset(preset);
                var arguments = GoodbyeDpiService.BuildArguments(settings, targetListPath);
                var signature = string.Join('\0', arguments);
                if (!tried.Add(signature)) continue;

                progress.Report((i, preset));
                try
                {
                    await Task.Run(() => service.Start(arguments), cancellationToken);
                    var score = 0;
                    for (var round = 0; round < Rounds; round++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var results = await Task.WhenAll(sites.Select(s => ProbeAsync(s, cancellationToken)));
                        score += results.Count(ok => ok);
                        var failed = sites.Where((_, n) => !results[n]).ToList();
                        if (failed.Count > 0)
                            Logger.Info($"[Finder] {preset.Name} round {round + 1} failed: {string.Join(", ", failed)}");
                    }
                    Logger.Info($"[Finder] {preset.Name}: {score}/{maxScore}");

                    if (score > bestScore) (best, bestScore) = (preset, score);
                    if (score == maxScore) break;
                }
                finally
                {
                    await Task.Run(service.Stop);
                }
            }
            return (best, bestScore);
        }

        /// <summary>
        /// Completes a TLS 1.2/1.3 handshake with full certificate validation so
        /// a provider's block page counts as a failure.
        /// </summary>
        public static async Task<bool> ProbeAsync(string host, CancellationToken cancellationToken = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(ProbeTimeout);
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cts.Token);
                if (addresses.Length == 0) return false;

                using var tcp = new TcpClient(AddressFamily.InterNetwork);
                await tcp.ConnectAsync(addresses[0], 443, cts.Token);
                await using var tls = new SslStream(tcp.GetStream());
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, cts.Token);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Finder] {host}: {ex.GetType().Name}");
                return false;
            }
        }
    }
}
