using System.Diagnostics;
using System.IO;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Inspects and repairs stale WinDivert kernel driver services left behind
    /// by crashed bypass processes or third-party tools.
    /// </summary>
    public static class WinDivertService
    {
        private static readonly string[] DriverNames = ["WinDivert", "WinDivert1.4"];
        private const int TimeoutMs = 8000;

        public static string GetDriverStatusSummary()
        {
            var states = new List<string>();
            foreach (var name in DriverNames)
            {
                var (code, output) = RunSc("query", name);
                if (code != 0) continue;
                var stateLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault(l => l.Contains("STATE", StringComparison.OrdinalIgnoreCase));
                states.Add(stateLine != null ? $"{name}: {stateLine}" : $"{name}: present");
            }
            return states.Count == 0 ? "none" : string.Join("; ", states);
        }

        /// <summary>
        /// Stops and unloads any lingering WinDivert kernel driver service.
        /// Returns true if at least one driver service was stopped/removed or none were stuck.
        /// </summary>
        public static bool RepairDriver()
        {
            var ok = true;
            foreach (var name in DriverNames)
            {
                var (qCode, _) = RunSc("query", name);
                if (qCode != 0) continue;

                var (stopCode, stopOut) = RunSc("stop", name);
                Logger.Info($"[WinDivert] sc stop {name} -> {stopCode}: {InputValidator.SanitizeForLog(stopOut, 200)}");

                var (delCode, delOut) = RunSc("delete", name);
                Logger.Info($"[WinDivert] sc delete {name} -> {delCode}: {InputValidator.SanitizeForLog(delOut, 200)}");

                if (stopCode != 0 && stopCode != 1062 && delCode != 0 && delCode != 1060)
                    ok = false;
            }
            GoodbyeDpiService.FlushDns();
            return ok;
        }

        private static (int Code, string Output) RunSc(params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                if (p == null) return (-1, "Could not start sc.exe");
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(TimeoutMs))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    return (-2, "sc.exe timed out");
                }
                return (p.ExitCode, (stdout.GetAwaiter().GetResult() + "\n" + stderr.GetAwaiter().GetResult()).Trim());
            }
            catch (Exception ex)
            {
                return (-1, ex.Message);
            }
        }
    }
}
