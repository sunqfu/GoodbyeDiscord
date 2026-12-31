using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;

namespace GoodbyeDiscord.Services
{
    public enum ConnectionHealth
    {
        Unknown,
        Healthy,
        Degraded,
    }

    public sealed record EndpointProbeResult(string Name, bool Reachable, string Detail);

    public sealed record HealthCheckResult(
        ConnectionHealth Health,
        int Successful,
        int Total,
        bool VoiceUdpReachable = false,
        bool? DnsPoisoningSuspected = null,
        IReadOnlyList<EndpointProbeResult>? Endpoints = null);

    public static class HealthCheckService
    {
        private static readonly string[] Hosts =
        [
            "discord.com",
            "gateway.discord.gg",
            "cdn.discordapp.com",
        ];

        public static async Task<HealthCheckResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            var tlsTasks = Hosts.Select(host => ProbeTlsAsync(host, cts.Token)).ToArray();
            var udpTask = ProbeVoiceUdpAsync(cts.Token);
            var dohTask = CheckDnsPoisoningAsync("discord.com", cts.Token);

            await Task.WhenAll([.. tlsTasks, udpTask, dohTask]).ConfigureAwait(false);

            var endpoints = new List<EndpointProbeResult>(Hosts.Length + 1);
            var successful = 0;
            for (var i = 0; i < Hosts.Length; i++)
            {
                var ok = tlsTasks[i].Result;
                if (ok) successful++;
                endpoints.Add(new EndpointProbeResult(Hosts[i], ok, ok ? "TLS OK" : "Blocked/Unreachable"));
            }

            var udpOk = udpTask.Result;
            endpoints.Add(new EndpointProbeResult("Voice/UDP (STUN)", udpOk, udpOk ? "UDP OK" : "UDP Blocked"));

            var dnsPoisoned = dohTask.Result;
            var health = successful == Hosts.Length
                ? ConnectionHealth.Healthy
                : ConnectionHealth.Degraded;

            return new HealthCheckResult(health, successful, Hosts.Length, udpOk, dnsPoisoned, endpoints);
        }

        private static async Task<bool> ProbeTlsAsync(string host, CancellationToken cancellationToken)
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellationToken);
                if (addresses.Length == 0) return false;

                using var tcp = new TcpClient(AddressFamily.InterNetwork);
                await tcp.ConnectAsync(addresses[0], 443, cancellationToken);
                await using var tls = new SslStream(tcp.GetStream());
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, cancellationToken);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Health] {host}: {ex.GetType().Name}");
                return false;
            }
        }

        /// <summary>
        /// Sends a minimal RFC 5389 STUN Binding Request over UDP to verify
        /// outbound UDP reachability required for Discord Voice / WebRTC.
        /// </summary>
        private static async Task<bool> ProbeVoiceUdpAsync(CancellationToken cancellationToken)
        {
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                // Minimal 20-byte STUN Binding Request: type 0x0001, length 0, magic cookie 0x2112A442, 12-byte txn id.
                var req = new byte[20];
                req[0] = 0x00; req[1] = 0x01;
                req[4] = 0x21; req[5] = 0x12; req[6] = 0xA4; req[7] = 0x42;
                RandomNumberGenerator.Fill(req.AsSpan(8, 12));

                await udp.SendAsync(req, "stun.l.google.com", 19302, cancellationToken).ConfigureAwait(false);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2500));
                var reply = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                return reply.Buffer.Length >= 20 && reply.Buffer[0] == 0x01 && reply.Buffer[1] == 0x01;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Health] Voice/UDP STUN probe failed: {ex.GetType().Name}");
                return false;
            }
        }

        /// <summary>
        /// Compares system DNS A-records for a host against Cloudflare DoH JSON
        /// to detect ISP DNS poisoning (e.g. redirect to sinkhole / block page IP).
        /// Returns null when DoH itself cannot be reached.
        /// </summary>
        private static async Task<bool?> CheckDnsPoisoningAsync(string host, CancellationToken cancellationToken)
        {
            try
            {
                var sysIps = (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellationToken).ConfigureAwait(false))
                    .Select(a => a.ToString())
                    .ToHashSet(StringComparer.Ordinal);
                if (sysIps.Count == 0) return null;

                using var http = HttpClientFactory.Create(TimeSpan.FromSeconds(3), allowAutoRedirect: false);
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://1.1.1.1/dns-query?name={Uri.EscapeDataString(host)}&type=A");
                req.Headers.Accept.ParseAdd("application/dns-json");
                using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;

                var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array)
                    return null;

                var dohIps = new HashSet<string>(StringComparer.Ordinal);
                foreach (var ans in answers.EnumerateArray())
                {
                    if (ans.TryGetProperty("type", out var typeProp) && typeProp.GetInt32() == 1
                        && ans.TryGetProperty("data", out var dataProp)
                        && dataProp.GetString() is string ip)
                    {
                        dohIps.Add(ip);
                    }
                }
                if (dohIps.Count == 0) return null;

                // Check if system returned private/loopback/non-matching /16 prefix compared to DoH
                static string Prefix16(string ip)
                {
                    var parts = ip.Split('.');
                    return parts.Length == 4 ? $"{parts[0]}.{parts[1]}" : ip;
                }
                var dohPrefixes = dohIps.Select(Prefix16).ToHashSet(StringComparer.Ordinal);
                var anyMatch = sysIps.Any(ip => dohPrefixes.Contains(Prefix16(ip)));
                return !anyMatch;
            }
            catch
            {
                return null;
            }
        }
    }
}
