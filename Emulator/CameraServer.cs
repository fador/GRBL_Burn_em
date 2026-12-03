using System;
using System.Net;
using System.Net.Sockets;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace grbl_burn_em_emulator;

public class CameraServer
{
    private static CameraServer? _instance;
    public static CameraServer Instance => _instance ??= new CameraServer();
    
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    
    public Func<Bitmap>? CaptureProvider;

    public void Start(int port)
    {
        try 
        {
            Stop();
            var cts = new CancellationTokenSource();
            _cts = cts;
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            _listener = listener;
            var token = cts.Token;
            _ = Task.Run(() => ListenLoop(listener, token), token);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("CamServer Error: " + ex.Message);
        }
    }

    public void Stop()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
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
    }

    private async Task ListenLoop(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(token);
                _ = Task.Run(() => HandleClient(client, token), token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { break; }
        }
    }

    private void HandleClient(TcpClient client, CancellationToken token)
    {
        using var cancelReg = token.Register(() => { try { client.Close(); } catch { } });
        try
        {
            using var stream = client.GetStream();
            using var reader = new BinaryReader(stream);
            using var writer = new BinaryWriter(stream);
            
            // Protocol:
            // Client sends 1 byte command: 'S' (Snap)
            // Server responds:
            // [4 bytes int] Length
            // [Bytes] Jpeg Data
            
            while (!token.IsCancellationRequested && client.Connected)
            {
                byte cmd = reader.ReadByte();
                if (cmd == (byte)'S')
                {
                    Bitmap? bmp = CaptureProvider?.Invoke();
                    if (bmp != null)
                    {
                        using var ms = new MemoryStream();
                        bmp.Save(ms, ImageFormat.Jpeg);
                        byte[] data = ms.ToArray();
                        
                        writer.Write((int)data.Length);
                        writer.Write(data);
                        writer.Flush();
                        
                        bmp.Dispose();
                    }
                    else
                    {
                        writer.Write((int)0);
                        writer.Flush();
                    }
                }
            }
        }
        catch
        {
        }
        finally
        {
            client.Close();
        }
    }
}
