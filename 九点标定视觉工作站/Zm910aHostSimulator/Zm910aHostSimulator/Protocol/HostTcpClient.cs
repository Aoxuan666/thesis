using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Zm910aHostSimulator.Protocol
{
    public sealed class ProtocolFrameEventArgs : EventArgs
    {
        public ProtocolFrameEventArgs(string direction, ProtocolEnvelope envelope, string rawJson, int byteLength)
        {
            TimestampLocal = DateTime.Now;
            Direction = direction;
            Envelope = envelope;
            RawJson = rawJson;
            ByteLength = byteLength;
        }

        public DateTime TimestampLocal { get; private set; }
        public string Direction { get; private set; }
        public ProtocolEnvelope Envelope { get; private set; }
        public string RawJson { get; private set; }
        public int ByteLength { get; private set; }
    }

    public sealed class ConnectionStateEventArgs : EventArgs
    {
        public ConnectionStateEventArgs(bool connected, string endpoint, string reason)
        {
            Connected = connected;
            Endpoint = endpoint;
            Reason = reason;
        }

        public bool Connected { get; private set; }
        public string Endpoint { get; private set; }
        public string Reason { get; private set; }
    }

    /// <summary>
    /// ZM910A 上位机 TCP Client（协议 v1.1）。
    /// 完整实现 [4字节大端长度 + UTF-8 JSON] 流式拆包/粘包、串行发送锁、请求-应答 correlationId 关联等待与无活动监控。
    /// </summary>
    public sealed class HostTcpClient : IDisposable
    {
        public const int DefaultMaxMessageBytes = 1024 * 1024;

        private readonly SemaphoreSlim _sendGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, TaskCompletionSource<ProtocolEnvelope>> _pendingResponses =
            new ConcurrentDictionary<string, TaskCompletionSource<ProtocolEnvelope>>(StringComparer.OrdinalIgnoreCase);

        private readonly object _sync = new object();
        private TcpClient _client;
        private NetworkStream _stream;
        private CancellationTokenSource _receiveCts;
        private string _endpoint = string.Empty;
        private long _lastReceiveTicks;
        private bool _disposed;

        public event EventHandler<ConnectionStateEventArgs> ConnectionChanged;
        public event EventHandler<ProtocolFrameEventArgs> MessageSent;
        public event EventHandler<ProtocolFrameEventArgs> MessageReceived;
        public event EventHandler<string> TransportLog;

        public int MaxMessageBytes { get; set; } = DefaultMaxMessageBytes;
        public bool EnableInactivityWatchdog { get; set; } = true;
        public int InactivityTimeoutMilliseconds { get; set; } = 6000;

        public bool IsConnected
        {
            get
            {
                lock (_sync)
                {
                    return _client != null && _client.Connected && _stream != null;
                }
            }
        }

        public string RemoteEndpoint
        {
            get
            {
                lock (_sync) return _endpoint;
            }
        }

        public async Task ConnectAsync(string host, int port, int timeoutMs = 4000)
        {
            ThrowIfDisposed();
            Disconnect("Reconnecting");

            string normalizedHost = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
            IPAddress targetIp = ResolvePreferredAddress(normalizedHost);
            int totalTimeoutMs = Math.Max(500, timeoutMs);
            Stopwatch deadline = Stopwatch.StartNew();
            Exception lastError = null;
            TcpClient client = null;

            while (true)
            {
                int remainingMs = totalTimeoutMs - (int)deadline.ElapsedMilliseconds;
                if (remainingMs <= 0)
                {
                    if (lastError != null)
                    {
                        throw new TimeoutException(
                            "连接视觉工作站超时 (" + normalizedHost + ":" + port + "): " + lastError.Message,
                            lastError);
                    }
                    throw new TimeoutException("连接视觉工作站超时 (" + normalizedHost + ":" + port + ")。");
                }

                TcpClient attempt = new TcpClient(targetIp.AddressFamily);
                try
                {
                    attempt.NoDelay = true;
                    try
                    {
                        attempt.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    }
                    catch { }

                    int attemptBudgetMs = Math.Min(remainingMs, 1500);
                    Task connectTask = attempt.ConnectAsync(targetIp, port);
                    Task completed = await Task.WhenAny(connectTask, Task.Delay(attemptBudgetMs)).ConfigureAwait(false);
                    if (!ReferenceEquals(completed, connectTask))
                    {
                        try { attempt.Close(); } catch { }
                        lastError = new TimeoutException("单次连接尝试超时 (" + targetIp + ":" + port + ")");
                    }
                    else
                    {
                        await connectTask.ConfigureAwait(false);
                        client = attempt;
                        break;
                    }
                }
                catch (SocketException ex)
                {
                    try { attempt.Close(); } catch { }
                    lastError = ex;
                    // 若视觉工作站刚启动尚未完成端口监听（ConnectionRefused），在总超时预算内短暂重试
                    if (ex.SocketErrorCode != SocketError.ConnectionRefused &&
                        ex.SocketErrorCode != SocketError.TimedOut)
                    {
                        throw;
                    }
                }
                catch (Exception ex)
                {
                    try { attempt.Close(); } catch { }
                    lastError = ex;
                    throw;
                }

                int sleepMs = Math.Min(250, totalTimeoutMs - (int)deadline.ElapsedMilliseconds);
                if (sleepMs > 0)
                {
                    await Task.Delay(sleepMs).ConfigureAwait(false);
                }
            }

            NetworkStream stream = client.GetStream();
            CancellationTokenSource cts = new CancellationTokenSource();
            string endpoint = normalizedHost + ":" + port;

            lock (_sync)
            {
                _client = client;
                _stream = stream;
                _receiveCts = cts;
                _endpoint = endpoint;
                _lastReceiveTicks = DateTime.UtcNow.Ticks;
            }

            RaiseTransportLog("TCP 已连接至 " + endpoint + " (" + targetIp + ":" + port + ")");
            RaiseConnectionChanged(true, endpoint, "Connected");

            _ = Task.Run(() => ReceiveLoopAsync(client, stream, endpoint, cts.Token));
            _ = Task.Run(() => WatchdogLoopAsync(client, endpoint, cts.Token));
        }

        /// <summary>无侵入检测本机指定 TCP 端口是否已处于监听状态（不发起试探连接，不会顶掉单客户端连接）。</summary>
        public static bool IsLocalPortListening(int port)
        {
            try
            {
                IPEndPoint[] listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
                return listeners != null && listeners.Any(ep => ep != null && ep.Port == port);
            }
            catch
            {
                return false;
            }
        }

        private static IPAddress ResolvePreferredAddress(string host)
        {
            if (string.IsNullOrWhiteSpace(host) ||
                string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                return IPAddress.Loopback;
            }

            IPAddress parsed;
            if (IPAddress.TryParse(host, out parsed))
            {
                return parsed;
            }

            IPAddress[] addresses = Dns.GetHostAddresses(host);
            IPAddress ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 != null) return ipv4;
            IPAddress first = addresses.FirstOrDefault();
            if (first == null)
            {
                throw new ArgumentException("无法解析视觉工作站主机地址: " + host, nameof(host));
            }
            return first;
        }

        public void Disconnect(string reason = "Disconnected by operator")
        {
            TcpClient oldClient;
            NetworkStream oldStream;
            CancellationTokenSource oldCts;
            string oldEndpoint;

            lock (_sync)
            {
                oldClient = _client;
                oldStream = _stream;
                oldCts = _receiveCts;
                oldEndpoint = _endpoint;
                _client = null;
                _stream = null;
                _receiveCts = null;
                _endpoint = string.Empty;
            }

            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }

            if (oldStream != null)
            {
                try { oldStream.Close(); } catch { }
            }

            if (oldClient != null)
            {
                try { oldClient.Close(); } catch { }
                CancelAllPending(new IOException("TCP connection closed: " + reason));
                RaiseTransportLog("TCP 连接已关闭: " + reason);
                RaiseConnectionChanged(false, oldEndpoint, reason);
            }
        }

        public async Task SendAsync(ProtocolEnvelope envelope, CancellationToken cancellationToken = default(CancellationToken))
        {
            ThrowIfDisposed();
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));

            string rawJson = ProtocolJsonCodec.SerializeToString(envelope);
            byte[] payload = ProtocolJsonCodec.Serialize(envelope);
            if (payload.Length == 0 || payload.Length > MaxMessageBytes)
            {
                throw new InvalidOperationException("Message payload length out of range: " + payload.Length);
            }

            byte[] frame = new byte[4 + payload.Length];
            uint len = (uint)payload.Length;
            frame[0] = (byte)((len >> 24) & 0xFF);
            frame[1] = (byte)((len >> 16) & 0xFF);
            frame[2] = (byte)((len >> 8) & 0xFF);
            frame[3] = (byte)(len & 0xFF);
            Buffer.BlockCopy(payload, 0, frame, 4, payload.Length);

            await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                NetworkStream stream;
                lock (_sync) stream = _stream;
                if (stream == null) throw new InvalidOperationException("尚未建立 TCP 连接。");

                await stream.WriteAsync(frame, 0, frame.Length, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }

            EventHandler<ProtocolFrameEventArgs> handler = MessageSent;
            if (handler != null)
            {
                handler(this, new ProtocolFrameEventArgs("TX", envelope, rawJson, payload.Length));
            }
        }

        public async Task<ProtocolEnvelope> SendAndWaitResponseAsync(
            ProtocolEnvelope request,
            int timeoutMs,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            TaskCompletionSource<ProtocolEnvelope> waiter =
                new TaskCompletionSource<ProtocolEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);

            if (!_pendingResponses.TryAdd(request.MessageId, waiter))
            {
                throw new InvalidOperationException("Pending waiter already exists for messageId=" + request.MessageId);
            }

            try
            {
                await SendAsync(request, cancellationToken).ConfigureAwait(false);
                using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    linked.CancelAfter(timeoutMs);
                    using (linked.Token.Register(() =>
                    {
                        waiter.TrySetException(new TimeoutException(
                            "等待应答超时 (" + request.Type + ", timeout=" + timeoutMs + "ms, msgId=" + request.MessageId + ")"));
                    }))
                    {
                        return await waiter.Task.ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                TaskCompletionSource<ProtocolEnvelope> removed;
                _pendingResponses.TryRemove(request.MessageId, out removed);
            }
        }

        private async Task WatchdogLoopAsync(TcpClient ownedClient, string endpoint, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(500, token).ConfigureAwait(false);
                    if (!EnableInactivityWatchdog) continue;
                    lock (_sync)
                    {
                        if (!ReferenceEquals(_client, ownedClient)) return;
                    }

                    long lastTicks = Interlocked.Read(ref _lastReceiveTicks);
                    double idleMs = (DateTime.UtcNow.Ticks - lastTicks) / (double)TimeSpan.TicksPerMillisecond;
                    if (idleMs > InactivityTimeoutMilliseconds)
                    {
                        RaiseTransportLog("超过 " + InactivityTimeoutMilliseconds + "ms 未收到视觉端任何有效帧，判定链路超时断开。");
                        CloseIfOwned(ownedClient, "Inactivity timeout (" + InactivityTimeoutMilliseconds + "ms)");
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        private async Task ReceiveLoopAsync(TcpClient ownedClient, NetworkStream stream, string endpoint, CancellationToken token)
        {
            byte[] header = new byte[4];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    bool gotHeader = await ReadExactAsync(stream, header, 4, token).ConfigureAwait(false);
                    if (!gotHeader)
                    {
                        CloseIfOwned(ownedClient, "Remote closed connection");
                        return;
                    }

                    uint length = ((uint)header[0] << 24) |
                                  ((uint)header[1] << 16) |
                                  ((uint)header[2] << 8) |
                                  header[3];

                    if (length == 0 || length > (uint)MaxMessageBytes)
                    {
                        CloseIfOwned(ownedClient, "Invalid frame length: " + length);
                        return;
                    }

                    byte[] payload = new byte[length];
                    bool gotPayload = await ReadExactAsync(stream, payload, (int)length, token).ConfigureAwait(false);
                    if (!gotPayload)
                    {
                        CloseIfOwned(ownedClient, "Remote closed connection during payload");
                        return;
                    }

                    Interlocked.Exchange(ref _lastReceiveTicks, DateTime.UtcNow.Ticks);

                    ProtocolEnvelope envelope = ProtocolJsonCodec.Deserialize(payload);
                    string rawJson = System.Text.Encoding.UTF8.GetString(payload);

                    if (!string.IsNullOrWhiteSpace(envelope.CorrelationId))
                    {
                        TaskCompletionSource<ProtocolEnvelope> waiter;
                        if (_pendingResponses.TryRemove(envelope.CorrelationId, out waiter))
                        {
                            waiter.TrySetResult(envelope);
                        }
                    }

                    EventHandler<ProtocolFrameEventArgs> handler = MessageReceived;
                    if (handler != null)
                    {
                        handler(this, new ProtocolFrameEventArgs("RX", envelope, rawJson, payload.Length));
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                CloseIfOwned(ownedClient, "Receive error: " + ex.Message);
            }
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, int count, CancellationToken token)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = await stream.ReadAsync(buffer, offset, count - offset, token).ConfigureAwait(false);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        private void CloseIfOwned(TcpClient ownedClient, string reason)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_client, ownedClient)) return;
            }
            Disconnect(reason);
        }

        private void CancelAllPending(Exception ex)
        {
            foreach (string key in _pendingResponses.Keys)
            {
                TaskCompletionSource<ProtocolEnvelope> waiter;
                if (_pendingResponses.TryRemove(key, out waiter))
                {
                    waiter.TrySetException(ex);
                }
            }
        }

        private void RaiseConnectionChanged(bool connected, string endpoint, string reason)
        {
            EventHandler<ConnectionStateEventArgs> handler = ConnectionChanged;
            if (handler != null) handler(this, new ConnectionStateEventArgs(connected, endpoint, reason));
        }

        private void RaiseTransportLog(string text)
        {
            EventHandler<string> handler = TransportLog;
            if (handler != null) handler(this, text);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(HostTcpClient));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Disconnect("Disposed");
            _sendGate.Dispose();
        }
    }
}
