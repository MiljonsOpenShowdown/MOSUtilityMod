using System;
using System.Collections.Generic;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using WebSocketSharp;

namespace MOSUtilityMod.Net
{
    /// <summary>
    /// Receive-only websocket for one TA match. Runs entirely on worker threads; snapshots are handed to
    /// <c>onSnapshot</c> on a worker thread, so the caller must marshal to Unity's main thread.
    /// Reconnects with 1s..30s backoff, cycling through the configured URLs, until disposed or the server
    /// closes with 4001 ("replaced": another client on this IP took over).
    /// </summary>
    internal sealed class MatchSocket : IDisposable
    {
        private const int MinBackoffMs = 1000;
        private const int MaxBackoffMs = 30000;
        private const ushort ReplacedCloseCode = 4001;
        private const int PreviousShutdownTimeoutMs = 6000;
        private const int ReplacedRetryDelayMs = 5000;
        // Client pings too (matches server PING_MS) so a silently dead connection is detected instead of waiting forever.
        private const int PingIntervalMs = 25000;

        private readonly IReadOnlyList<string> _urls;
        private readonly string _matchId;
        private readonly Action<Snapshot> _onSnapshot;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly object _lock = new object();
        private WebSocket _socket;

        /// <param name="previous">The socket being replaced; it is fully closed before this one connects.</param>
        public MatchSocket(IReadOnlyList<string> urls, string matchId, Action<Snapshot> onSnapshot, MatchSocket previous)
        {
            _urls = urls;
            _matchId = matchId;
            _onSnapshot = onSnapshot;
            var previousRun = previous?.Completion ?? Task.CompletedTask;
            Completion = Task.Run(() => RunAsync(previousRun));
        }

        /// <summary>Completes once the loop has exited and the socket is closed.</summary>
        public Task Completion { get; }

        public void Dispose()
        {
            _cts.Cancel();
            lock (_lock)
            {
                // Non-blocking; the worker loop also closes synchronously on its own thread.
                if (_socket != null && _socket.ReadyState == WebSocketState.Open)
                {
                    _socket.CloseAsync(CloseStatusCode.Normal);
                }
            }
        }

        private async Task RunAsync(Task previousRun)
        {
            var token = _cts.Token;
            try
            {
                await Task.WhenAny(previousRun, Task.Delay(PreviousShutdownTimeoutMs)).ConfigureAwait(false);

                int backoff = MinBackoffMs;
                int urlIndex = 0;
                bool replacedOnce = false;
                while (!token.IsCancellationRequested)
                {
                    var url = _urls[urlIndex];
                    var result = ConnectAndWait(url, token);
                    if (result == Outcome.Replaced)
                    {
                        if (replacedOnce)
                        {
                            Plugin.Log.Warn("Match socket replaced by another client on this IP again (close 4001); not reconnecting until the TA match changes or the room is re-entered.");
                            return;
                        }

                        // The first 4001 may come from our own previous socket whose slow Connect() finished late; retry once.
                        replacedOnce = true;
                        Plugin.Log.Info($"Match socket replaced (close 4001); retrying once in {ReplacedRetryDelayMs} ms.");
                        await Task.Delay(ReplacedRetryDelayMs, token).ConfigureAwait(false);
                        continue;
                    }

                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (result == Outcome.WasOpen)
                    {
                        backoff = MinBackoffMs; // keep the URL that worked
                    }
                    else
                    {
                        urlIndex = (urlIndex + 1) % _urls.Count;
                    }

                    Plugin.Log.Debug($"Match socket reconnecting in {backoff} ms ({_urls[urlIndex]}).");
                    await Task.Delay(backoff, token).ConfigureAwait(false);
                    if (result != Outcome.WasOpen)
                    {
                        backoff = Math.Min(backoff * 2, MaxBackoffMs);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Plugin.Log.Error($"Match socket loop crashed: {ex}");
            }
        }

        private enum Outcome
        {
            Failed,
            WasOpen,
            Replaced,
        }

        private Outcome ConnectAndWait(string url, CancellationToken token)
        {
            var closed = new ManualResetEventSlim(false);
            ushort closeCode = 0;
            WebSocket socket = null;
            try
            {
                socket = new WebSocket(url);
                socket.Log.Output = (data, file) => { }; // websocket-sharp logs every failed attempt; we log our own summary.
                if (url.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                {
                    socket.SslConfiguration.EnabledSslProtocols = SslProtocols.Tls12;
                }

                socket.OnMessage += (sender, e) => HandleMessage(e);
                socket.OnClose += (sender, e) =>
                {
                    closeCode = e.Code;
                    closed.Set();
                };

                lock (_lock)
                {
                    if (token.IsCancellationRequested)
                    {
                        return Outcome.Failed;
                    }

                    _socket = socket;
                }

                socket.Connect(); // blocking, worker thread only
                if (socket.ReadyState != WebSocketState.Open)
                {
                    Plugin.Log.Debug($"Match socket failed to connect to {url}.");
                    return Outcome.Failed;
                }

                if (token.IsCancellationRequested)
                {
                    return Outcome.Failed; // disposed while Connect() was blocking; finally closes it
                }

                Plugin.Log.Info($"Match socket connected: {url}");
                var handles = new[] { closed.WaitHandle, token.WaitHandle };
                while (WaitHandle.WaitAny(handles, PingIntervalMs) == WaitHandle.WaitTimeout)
                {
                    // Blocks up to socket.WaitTime for the pong. On failure the finally closes the socket and the
                    // run loop reconnects (WasOpen: same as a server close). closeCode is not read on this path.
                    if (!socket.Ping() && !token.IsCancellationRequested && !closed.IsSet)
                    {
                        Plugin.Log.Info($"Match socket ping timed out ({url}); reconnecting.");
                        return Outcome.WasOpen;
                    }
                }

                if (closeCode == ReplacedCloseCode)
                {
                    return Outcome.Replaced;
                }

                if (!token.IsCancellationRequested)
                {
                    Plugin.Log.Info($"Match socket closed by server (code {closeCode}).");
                }

                return Outcome.WasOpen;
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Match socket error for {url}: {ex.Message}");
                return Outcome.Failed;
            }
            finally
            {
                lock (_lock)
                {
                    _socket = null;
                }

                if (socket != null)
                {
                    try
                    {
                        if (socket.ReadyState == WebSocketState.Open || socket.ReadyState == WebSocketState.Connecting)
                        {
                            socket.Close(CloseStatusCode.Normal);
                        }
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.Debug($"Match socket close failed: {ex.Message}");
                    }
                }
            }
        }

        private void HandleMessage(MessageEventArgs e)
        {
            if (!e.IsText || _cts.IsCancellationRequested)
            {
                return;
            }

            try
            {
                var snapshot = Snapshot.TryParse(e.Data);
                if (snapshot == null)
                {
                    return;
                }

                if (!string.Equals(snapshot.MatchId, _matchId, StringComparison.OrdinalIgnoreCase))
                {
                    Plugin.Log.Debug($"Ignoring snapshot for match {snapshot.MatchId} (subscribed to {_matchId}).");
                    return;
                }

                _onSnapshot(snapshot);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warn($"Ignoring malformed match message: {ex.Message}");
            }
        }
    }
}
