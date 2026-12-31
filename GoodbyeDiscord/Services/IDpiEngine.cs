namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Pluggable DPI bypass backend abstraction (GoodbyeDPI, optional Zapret/winws).
    /// </summary>
    public interface IDpiEngine : IDisposable
    {
        string EngineId { get; }
        string DisplayName { get; }
        bool SupportsUdpDesync { get; }
        bool IsAvailable { get; }

        event EventHandler<GoodbyeDpiExitedEventArgs>? UnexpectedExit;

        void Start(IReadOnlyList<string> arguments);
        void Stop();
    }
}
