using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace grbl_burn_em_emulator;

public class TcpServer
{
    private static TcpServer? _instance;
    public static TcpServer Instance => _instance ??= new TcpServer();

    private TcpListener? _listener;
    private TcpClient? _client;
    private CancellationTokenSource? _listenCts;
    public bool IsConnected => _client != null && _client.Connected;

    private readonly ConcurrentQueue<string> _commandQueue = new();

    public event Action<string>? Log;

    public void Start(int port)
    {
        try
        {
            Stop();

            _listenCts = new CancellationTokenSource();
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            _listener = listener;
            Log?.Invoke($"Server starting on {port}...");
            var token = _listenCts.Token;
            _ = Task.Run(() => ListenLoop(listener, token));
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Server Start Error: {ex.Message}");
        }
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _listenCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        var listener = Interlocked.Exchange(ref _listener, null);
        if (listener != null)
        {
            try { listener.Stop(); } catch { }
        }
        var client = Interlocked.Exchange(ref _client, null);
        if (client != null)
        {
            try { client.Close(); } catch { }
        }
    }

    public void EnqueueLine(string line) => _commandQueue.Enqueue(line);
    public bool TryDequeueLine(out string? line) => _commandQueue.TryDequeue(out line);
    public void ClearQueue() { while (_commandQueue.TryDequeue(out _)) { } }

    private async Task ListenLoop(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(token);
                Log?.Invoke("Client Connected!");
                _client = client;

                Send("Grbl 1.1h ['$' for help]\r\n");

                using var stream = client.GetStream();
                var lineBuffer = new StringBuilder();
                byte[] buffer = new byte[4096];

                while (!token.IsCancellationRequested && client.Connected)
                {
                    int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, token);
                    if (bytesRead == 0) break;

                    string data = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                    lineBuffer.Append(data);

                    ProcessBuffer(lineBuffer);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Log?.Invoke($"Client Error: {ex.Message}");
            }
            finally
            {
                client?.Close();
                if (ReferenceEquals(_client, client))
                {
                    _client = null;
                }
                ClearQueue();
                Log?.Invoke("Client Disconnected");
            }
        }
    }

    private void ProcessBuffer(StringBuilder lineBuffer)
    {
        string buf = lineBuffer.ToString();

        while (true)
        {
            int qIdx = buf.IndexOf('?');
            int rstIdx = buf.IndexOf('\u0018');
            int nIdx = buf.IndexOf('\n');

            int idx = -1;
            if (qIdx >= 0) idx = qIdx;
            if (rstIdx >= 0 && (idx < 0 || rstIdx < idx)) idx = rstIdx;
            if (nIdx >= 0 && (idx < 0 || nIdx < idx)) idx = nIdx;
            if (idx < 0) break;

            if (idx == nIdx)
            {
                string line = buf.Substring(0, idx).TrimEnd('\r', '\n', ' ');
                buf = buf.Substring(idx + 1);

                if (!string.IsNullOrEmpty(line))
                {
                    Log?.Invoke($"RX: {line}");
                    EmulatorLogic.Instance.ParseLine(line);
                }
            }
            else
            {
                string rtCmd = (idx == qIdx) ? "?" : "\u0018";
                string before = buf.Substring(0, idx).TrimEnd('\r', ' ');
                buf = buf.Substring(idx + 1);

                if (!string.IsNullOrEmpty(before))
                {
                    var subBuffer = new StringBuilder(before);
                    ProcessBuffer(subBuffer);
                    if (subBuffer.Length > 0)
                    {
                        buf = subBuffer.ToString() + buf;
                    }
                }
                EmulatorLogic.Instance.ParseLine(rtCmd);
            }
        }

        lineBuffer.Clear();
        lineBuffer.Append(buf);
    }

    private readonly object _sendLock = new();
    public void Send(string data)
    {
        if (!IsConnected) return;
        try
        {
            lock (_sendLock)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(data);
                _client!.GetStream().Write(bytes, 0, bytes.Length);
            }
        }
        catch { }
    }
}
