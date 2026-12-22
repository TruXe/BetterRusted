using System;
using BetterRusted.Threading;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Logging;

namespace BetterRusted.Admin.Http
{
    /// <summary>
    /// Minimal HTTP/1.1 server on <see cref="TcpListener"/>. Enforces connection, header, body and time limits; every request
    /// is handled on the thread pool, never on the game's main thread.
    /// </summary>
    public sealed class HttpServer : IDisposable
    {
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
        private readonly TcpListener _listener;
        private readonly Func<HttpRequest, Task<HttpResponse>> _handler;
        private readonly HttpLimits _limits;
        private readonly X509Certificate2? _certificate;
        private readonly SemaphoreSlim _connections;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private Task? _acceptLoop;

        /// <summary>Creates the server.</summary>
        public HttpServer(IPAddress address, int port, Func<HttpRequest, Task<HttpResponse>> handler, HttpLimits limits, X509Certificate2? certificate, int maxConnections = 64)
        {
            _listener = new TcpListener(address, port);
            _handler = handler;
            _limits = limits;
            _certificate = certificate;
            _connections = new SemaphoreSlim(maxConnections, maxConnections);
        }

        /// <summary>True when serving HTTPS.</summary>
        public bool IsTls => _certificate != null;

        /// <summary>Actual bound port (useful when 0 was requested).</summary>
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>Binds and starts accepting. Throws <see cref="SocketException"/> when the port is in use.</summary>
        public void Start()
        {
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, false);
            _listener.Start(128);
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        /// <summary>Stops accepting and closes the listener.</summary>
        public void Dispose()
        {
            _stop.Cancel();
            try
            {
                _listener.Stop();
            }
            catch (SocketException)
            {
            }
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException) when (_stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    BRLog.Error("AdminHttp", "Accept failed", ex);
                    await Task.Delay(100).ConfigureAwait(false);
                    continue;
                }
                if (!_connections.Wait(0))
                {
                    client.Close();
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await ServeAsync(client).ConfigureAwait(false);
                    }
                    finally
                    {
                        _connections.Release();
                    }
                });
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                client.NoDelay = true;
                var ip = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                var remote = ip == null ? "unknown" : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
                Stream stream = client.GetStream();
                try
                {
                    if (_certificate != null)
                    {
                        var ssl = new SslStream(stream, false);
                        using var handshake = new CancellationTokenSource(RequestTimeout);
                        var auth = ssl.AuthenticateAsServerAsync(_certificate, false, SslProtocols.Tls12, false);
                        if (await Task.WhenAny(auth, Task.Delay(RequestTimeout, handshake.Token)).ConfigureAwait(false) != auth)
                        {
                            auth.Observe();
                            return;
                        }
                        await auth.ConfigureAwait(false);
                        stream = ssl;
                    }
                    var reader = new HttpRequestReader(stream, _limits);
                    while (!_stop.IsCancellationRequested)
                    {
                        HttpRequest? request;
                        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                        {
                            timeout.CancelAfter(RequestTimeout);
                            try
                            {
                                request = await WithCancellation(reader.ReadAsync(timeout.Token), timeout.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                            catch (HttpParseException ex)
                            {
                                await WriteAsync(stream, HttpResponse.Error(ex.Status, "bad_request", ex.Message), false, false).ConfigureAwait(false);
                                return;
                            }
                        }
                        if (request == null)
                        {
                            return;
                        }
                        request.RemoteIp = remote;
                        HttpResponse response;
                        try
                        {
                            response = await _handler(request).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            BRLog.Error("AdminHttp", "Unhandled error for " + request.Method + " " + request.Path, ex);
                            response = HttpResponse.Error(500, "internal_error", "Internal server error");
                        }
                        if (response.Stream != null)
                        {
                            await WriteAsync(stream, response, false, request.Method == "HEAD").ConfigureAwait(false);
                            await response.Stream(stream, _stop.Token).ConfigureAwait(false);
                            return;
                        }
                        await WriteAsync(stream, response, request.KeepAlive, request.Method == "HEAD").ConfigureAwait(false);
                        if (!request.KeepAlive)
                        {
                            return;
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (AuthenticationException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch (Exception ex)
                {
                    BRLog.Error("AdminHttp", "Connection from " + remote + " failed", ex);
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        private async Task WriteAsync(Stream stream, HttpResponse response, bool keepAlive, bool headOnly)
        {
            var header = response.HeaderBytes(keepAlive, IsTls);
            await stream.WriteAsync(header, 0, header.Length).ConfigureAwait(false);
            if (!headOnly && response.Stream == null && response.Body.Length > 0)
            {
                await stream.WriteAsync(response.Body, 0, response.Body.Length).ConfigureAwait(false);
            }
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static async Task<T> WithCancellation<T>(Task<T> task, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() => tcs.TrySetResult(true)))
            {
                if (await Task.WhenAny(task, tcs.Task).ConfigureAwait(false) != task)
                {
                    // The abandoned read fails once the connection is closed; observe it so the runtime does not report an
                    // unobserved task exception (shown in the server console as SocketException / IOException).
                    task.Observe();
                    throw new OperationCanceledException(ct);
                }
            }
            return await task.ConfigureAwait(false);
        }
    }
}
