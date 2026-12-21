using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Admin.Http;
using BetterRusted.Json;
using BetterRusted.Logging;

namespace BetterRusted.Admin.Live
{
    /// <summary>Server-Sent Events fan-out for the live console log and live chat.</summary>
    public sealed class SseHub : IDisposable
    {
        /// <summary>Stream kinds.</summary>
        public enum Kind
        {
            /// <summary>Framework log lines.</summary>
            Console,
            /// <summary>Chat lines.</summary>
            Chat
        }

        private const int Backlog = 200;
        private const int MaxStreamsPerSession = 4;
        private const int ClientQueueLimit = 1000;
        private readonly AdminAuth _auth;
        private readonly object _gate = new object();
        private readonly List<Client> _clients = new List<Client>();
        private readonly LinkedList<string> _consoleBacklog = new LinkedList<string>();
        private readonly LinkedList<string> _chatBacklog = new LinkedList<string>();
        private readonly Dictionary<ulong, int> _perSession = new Dictionary<ulong, int>();

        /// <summary>Subscribes to the live feed.</summary>
        public SseHub(AdminAuth auth)
        {
            _auth = auth;
            BRLiveFeed.Instance.Log += OnLog;
            BRLiveFeed.Instance.Chat += OnChat;
        }

        /// <summary>Connected stream count.</summary>
        public int ClientCount
        {
            get
            {
                lock (_gate)
                {
                    return _clients.Count;
                }
            }
        }

        /// <summary>Creates the streaming response for an authenticated session.</summary>
        public HttpResponse Open(Kind kind, ulong sessionId, string token)
        {
            string[] backlog;
            Client client;
            lock (_gate)
            {
                _perSession.TryGetValue(sessionId, out var n);
                if (n >= MaxStreamsPerSession)
                {
                    return HttpResponse.Error(429, "too_many_streams", "Too many live streams for this session");
                }
                _perSession[sessionId] = n + 1;
                client = new Client(kind, sessionId);
                _clients.Add(client);
                backlog = new List<string>(kind == Kind.Console ? _consoleBacklog : _chatBacklog).ToArray();
            }
            var response = new HttpResponse
            {
                Stream = (stream, ct) => PumpAsync(client, token, backlog, stream, ct)
            };
            return response.With("Content-Type", "text/event-stream; charset=utf-8").With("Cache-Control", "no-store").With("X-Accel-Buffering", "no");
        }

        /// <inheritdoc />
        public void Dispose()
        {
            BRLiveFeed.Instance.Log -= OnLog;
            BRLiveFeed.Instance.Chat -= OnChat;
            lock (_gate)
            {
                foreach (var c in _clients)
                {
                    c.Close();
                }
            }
        }

        /// <summary>Formats one SSE event; data is single-line JSON.</summary>
        internal static string Format(string eventName, JsonObject data) => "event: " + eventName + "\ndata: " + BRJson.Serialize(data) + "\n\n";

        private void OnLog(BRLogEntry e) => Publish(Kind.Console, _consoleBacklog, Format("log", new JsonObject
        {
            ["t"] = e.TimestampUtc,
            ["level"] = e.Level.ToString().ToUpperInvariant(),
            ["source"] = e.Source,
            ["message"] = e.Message
        }));

        private void OnChat(BRChatLine c) => Publish(Kind.Chat, _chatBacklog, Format("chat", new JsonObject
        {
            ["t"] = c.TimestampUtc,
            ["steamId"] = c.SteamId.ToString(),
            ["name"] = c.Name,
            ["channel"] = c.Channel.ToString().ToLowerInvariant(),
            ["message"] = c.Message,
            ["blocked"] = c.Blocked
        }));

        private void Publish(Kind kind, LinkedList<string> backlog, string payload)
        {
            lock (_gate)
            {
                backlog.AddLast(payload);
                if (backlog.Count > Backlog)
                {
                    backlog.RemoveFirst();
                }
                foreach (var c in _clients)
                {
                    if (c.Kind == kind)
                    {
                        c.Push(payload);
                    }
                }
            }
        }

        private async Task PumpAsync(Client client, string token, string[] backlog, Stream stream, CancellationToken ct)
        {
            var lastAuth = DateTime.UtcNow;
            try
            {
                var sb = new StringBuilder("retry: 3000\n\n");
                foreach (var b in backlog)
                {
                    sb.Append(b);
                }
                await WriteAsync(stream, sb.ToString(), ct).ConfigureAwait(false);
                while (!ct.IsCancellationRequested && !client.Closed)
                {
                    await client.WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                    var batch = client.Drain();
                    await WriteAsync(stream, batch.Length == 0 ? ": keepalive\n\n" : batch, ct).ConfigureAwait(false);
                    if (DateTime.UtcNow - lastAuth > TimeSpan.FromSeconds(60))
                    {
                        lastAuth = DateTime.UtcNow;
                        var session = await _auth.AuthenticateAsync(token).ConfigureAwait(false);
                        if (session == null || session.Id != client.SessionId || session.User.MustChangePassword)
                        {
                            break;
                        }
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                BRLog.Debug("Sse", "Stream ended: " + ex.Message);
            }
            finally
            {
                lock (_gate)
                {
                    _clients.Remove(client);
                    if (_perSession.TryGetValue(client.SessionId, out var n))
                    {
                        if (n <= 1)
                        {
                            _perSession.Remove(client.SessionId);
                        }
                        else
                        {
                            _perSession[client.SessionId] = n - 1;
                        }
                    }
                }
            }
        }

        private static async Task WriteAsync(Stream stream, string text, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        private sealed class Client
        {
            private readonly ConcurrentQueue<string> _queue = new ConcurrentQueue<string>();
            private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
            private int _count;

            public Client(Kind kind, ulong sessionId)
            {
                Kind = kind;
                SessionId = sessionId;
            }

            public Kind Kind { get; }

            public ulong SessionId { get; }

            public bool Closed { get; private set; }

            public void Push(string payload)
            {
                if (Interlocked.Increment(ref _count) > ClientQueueLimit)
                {
                    Interlocked.Decrement(ref _count);
                    return;
                }
                _queue.Enqueue(payload);
                _signal.Release();
            }

            public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);

            public string Drain()
            {
                var sb = new StringBuilder();
                while (_queue.TryDequeue(out var s))
                {
                    Interlocked.Decrement(ref _count);
                    sb.Append(s);
                }
                return sb.ToString();
            }

            public void Close()
            {
                Closed = true;
                _signal.Release();
            }
        }
    }
}
