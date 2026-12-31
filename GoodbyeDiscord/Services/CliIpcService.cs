using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Per-user Named Pipe IPC allowing CLI flags (--connect, --disconnect, --toggle, --profile &lt;name&gt;)
    /// to control the already-running Goodbye Discord instance.
    /// </summary>
    public sealed class CliIpcService : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Action<string> _onCommand;
        private bool _disposed;

        private static string PipeName
        {
            get
            {
                using var identity = WindowsIdentity.GetCurrent();
                var sid = identity.User?.Value ?? "anon";
                return $"GoodbyeDiscord_IPC_{sid}";
            }
        }

        public CliIpcService(Action<string> onCommand)
        {
            _onCommand = onCommand;
            _ = Task.Run(ListenLoopAsync);
        }

        public static bool TryExtractCliCommand(string[] args, out string command)
        {
            for (int i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg.Equals("--connect", StringComparison.OrdinalIgnoreCase))
                {
                    command = "connect";
                    return true;
                }
                if (arg.Equals("--disconnect", StringComparison.OrdinalIgnoreCase))
                {
                    command = "disconnect";
                    return true;
                }
                if (arg.Equals("--toggle", StringComparison.OrdinalIgnoreCase))
                {
                    command = "toggle";
                    return true;
                }
                if (arg.Equals("--profile", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    var name = InputValidator.SanitizeForLog(args[i + 1], 80);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        command = "profile:" + name;
                        return true;
                    }
                }
            }
            command = "";
            return false;
        }

        public static bool TrySendCommand(string command, int timeoutMs = 1500)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(timeoutMs);
                var bytes = Encoding.UTF8.GetBytes(command + "\n");
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
                return true;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[IPC] Could not send command '{command}': {ex.Message}");
                return false;
            }
        }

        private async Task ListenLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 2,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                    var line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        var safe = InputValidator.SanitizeForLog(line.Trim(), 128);
                        Logger.Info($"[IPC] Received CLI command: {safe}");
                        _onCommand(safe);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logger.Debug($"[IPC] Listener error: {ex.Message}");
                    try { await Task.Delay(500, _cts.Token).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
        }
    }
}
