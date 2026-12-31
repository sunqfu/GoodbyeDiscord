using System.Diagnostics;
using System.IO;
using System.Text;
using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Optional Zapret (winws.exe) backend adapter enabling UDP/QUIC/Discord Voice
    /// WebRTC desync when the user places winws.exe under essentials/zapret/.
    /// </summary>
    public sealed class ZapretEngineService : IDpiEngine
    {
        private const int StartupProbeMs = 750;
        private const int StartupPollSliceMs = 50;

        private readonly object _lock = new();
        private Process? _process;
        private JobObject? _job;

        public string EngineId => "zapret";
        public string DisplayName => "Zapret (winws — TCP + Discord Voice UDP/QUIC)";
        public bool SupportsUdpDesync => true;

        public static string ExePath => Path.Combine(AppPaths.AppBaseDirectory, "essentials", "zapret", "winws.exe");

        public bool IsAvailable => File.Exists(ExePath);

        public event EventHandler<GoodbyeDpiExitedEventArgs>? UnexpectedExit;

        public void Start(IReadOnlyList<string> arguments)
        {
            lock (_lock)
            {
                StopLocked();
                var exe = ExePath;
                if (!File.Exists(exe))
                    throw new FileNotFoundException($"Zapret winws.exe not found at '{exe}'. Place winws.exe and WinDivert files in essentials\\zapret\\ to enable Zapret mode.", exe);

                var workDir = Path.GetDirectoryName(exe)!;
                Logger.Info($"Starting Zapret (winws): {InputValidator.SanitizeForLog(string.Join(' ', arguments))}");

                var output = new StringBuilder();
                var startInfo = new ProcessStartInfo(exe)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WorkingDirectory = workDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var arg in arguments)
                    startInfo.ArgumentList.Add(arg);

                var proc = new Process { StartInfo = startInfo };
                void OnLine(object _, DataReceivedEventArgs e)
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    Logger.Debug("[winws] " + e.Data);
                    lock (output)
                    {
                        if (output.Length < 4000) output.AppendLine(e.Data);
                    }
                }
                proc.OutputDataReceived += OnLine;
                proc.ErrorDataReceived += OnLine;

                var job = new JobObject();
                var started = false;
                try
                {
                    if (!proc.Start())
                        throw new InvalidOperationException("Could not start Zapret winws.exe.");
                    started = true;
                    if (!job.AssignProcess(proc))
                        throw new InvalidOperationException("Could not attach winws.exe to Job Object.");
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    var waited = 0;
                    var exitedEarly = false;
                    while (waited < StartupProbeMs)
                    {
                        if (proc.WaitForExit(StartupPollSliceMs))
                        {
                            exitedEarly = true;
                            break;
                        }
                        waited += StartupPollSliceMs;
                    }

                    if (exitedEarly)
                    {
                        proc.WaitForExit();
                        var reason = output.ToString().Trim();
                        throw new InvalidOperationException($"Zapret exited immediately (code {proc.ExitCode}). {reason}".Trim());
                    }

                    proc.Exited += OnProcessExited;
                    proc.EnableRaisingEvents = true;
                    _job = job;
                    _process = proc;
                }
                catch
                {
                    if (!ReferenceEquals(_process, proc))
                    {
                        job.Dispose();
                        if (started) Kill(proc);
                        else proc.Dispose();
                    }
                    throw;
                }
            }
            GoodbyeDpiService.FlushDns();
        }

        public void Stop()
        {
            var wasRunning = false;
            lock (_lock) wasRunning = StopLocked();
            if (wasRunning) GoodbyeDpiService.FlushDns();
        }

        private bool StopLocked()
        {
            var proc = _process;
            var job = _job;
            _process = null;
            _job = null;
            var hadProcess = proc != null;
            if (proc != null)
            {
                proc.Exited -= OnProcessExited;
                Kill(proc);
                Logger.Info("Zapret stopped.");
            }
            job?.Dispose();
            return hadProcess;
        }

        private static void Kill(Process p)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(1500);
                }
            }
            catch { }
            finally { p.Dispose(); }
        }

        private void OnProcessExited(object? sender, EventArgs e)
        {
            var proc = (Process)sender!;
            int code;
            lock (_lock)
            {
                if (!ReferenceEquals(_process, proc)) return;
                _process = null;
                _job?.Dispose();
                _job = null;
                try { code = proc.ExitCode; } catch { code = -1; }
                proc.Dispose();
            }
            Logger.Warn($"Zapret exited unexpectedly. Code={code}");
            UnexpectedExit?.Invoke(this, new GoodbyeDpiExitedEventArgs(code));
        }

        /// <summary>
        /// Builds safe structured winws.exe arguments for TCP HTTPS + Discord Voice UDP/QUIC desync.
        /// </summary>
        public static List<string> BuildArguments(SettingsFile s, string? targetListPath = null)
        {
            var args = new List<string>
            {
                "--wf-tcp=80,443",
                "--wf-udp=443,50000-65535",
                "--filter-tcp=443",
                "--dpi-desync=fake,split2",
                "--dpi-desync-repeats=6",
            };

            if (InputValidator.IsTtl(s.TTL))
                args.Add($"--dpi-desync-ttl={s.TTL.Trim()}");
            else
                args.Add("--dpi-desync-autottl=2");

            if (!string.IsNullOrWhiteSpace(targetListPath))
                args.Add($"--hostlist={targetListPath}");

            args.Add("--new");
            args.Add("--filter-udp=443,50000-65535");
            args.Add("--dpi-desync=fake");
            args.Add("--dpi-desync-repeats=6");
            args.Add("--dpi-desync-any-protocol");
            args.Add("--dpi-desync-cutoff=d3");

            return args;
        }

        public void Dispose() => Stop();
    }
}
