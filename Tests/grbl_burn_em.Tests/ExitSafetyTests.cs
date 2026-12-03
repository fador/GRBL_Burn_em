/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using grbl_burn_em.Controls;
using grbl_burn_em.Data;
using grbl_burn_em.Forms;
using Xunit;

namespace grbl_burn_em.Tests
{
    [Collection("Emulator")]
    public class ExitSafetyTests
    {
        private sealed class StubCameraServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _cts = new();
            private readonly byte[] _jpegBytes;

            public int Port { get; }

            public StubCameraServer()
            {
                using var bmp = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.CornflowerBlue);
                }
                using var ms = new MemoryStream();
                bmp.Save(ms, ImageFormat.Jpeg);
                _jpegBytes = ms.ToArray();

                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptLoopAsync);
            }

            private async Task AcceptLoopAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient? client = null;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync(_cts.Token);
                        _ = Task.Run(() => HandleClientAsync(client), _cts.Token);
                    }
                    catch
                    {
                        client?.Dispose();
                        break;
                    }
                }
            }

            private async Task HandleClientAsync(TcpClient client)
            {
                using var _ = client;
                using var cancelReg = _cts.Token.Register(() => { try { client.Close(); } catch { } });
                try
                {
                    using var stream = client.GetStream();
                    byte[] cmd = new byte[1];
                    byte[] lenBytes = BitConverter.GetBytes(_jpegBytes.Length);
                    while (!_cts.IsCancellationRequested && client.Connected)
                    {
                        int read = await stream.ReadAsync(cmd, _cts.Token);
                        if (read <= 0) break;
                        if (cmd[0] == (byte)'S')
                        {
                            await stream.WriteAsync(lenBytes, _cts.Token);
                            await stream.WriteAsync(_jpegBytes, _cts.Token);
                            await stream.FlushAsync(_cts.Token);
                        }
                    }
                }
                catch
                {
                }
            }

            public void Dispose()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch { }
                _cts.Dispose();
            }
        }

        private sealed class StubGrblServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly CancellationTokenSource _cts = new();

            public int Port { get; }

            public StubGrblServer()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptLoopAsync);
            }

            private async Task AcceptLoopAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    TcpClient? client = null;
                    try
                    {
                        client = await _listener.AcceptTcpClientAsync(_cts.Token);
                        _ = Task.Run(() => HandleClientAsync(client), _cts.Token);
                    }
                    catch
                    {
                        client?.Dispose();
                        break;
                    }
                }
            }

            private async Task HandleClientAsync(TcpClient client)
            {
                using var _ = client;
                using var cancelReg = _cts.Token.Register(() => { try { client.Close(); } catch { } });
                try
                {
                    using var stream = client.GetStream();
                    byte[] banner = Encoding.ASCII.GetBytes("Grbl 1.1h ['$' for help]\r\n");
                    await stream.WriteAsync(banner, _cts.Token);
                    await stream.FlushAsync(_cts.Token);

                    byte[] buf = new byte[1024];
                    byte[] status = Encoding.ASCII.GetBytes("<Idle|MPos:0.000,0.000,0.000>\r\nok\r\n");
                    while (!_cts.IsCancellationRequested && client.Connected)
                    {
                        int read = await stream.ReadAsync(buf, _cts.Token);
                        if (read <= 0) break;
                        await stream.WriteAsync(status, _cts.Token);
                        await stream.FlushAsync(_cts.Token);
                    }
                }
                catch
                {
                }
            }

            public void Dispose()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch { }
                _cts.Dispose();
            }
        }

        private static void RunStaWithTimeout(Action action, int timeoutMs)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();

            bool finished = thread.Join(timeoutMs);
            Assert.True(finished, $"STA thread hung / deadlocked after {timeoutMs} ms.");
            if (captured != null)
                throw new Exception("STA thread threw an exception", captured);
        }

        [Fact]
        public void CameraManager_StopCamera_WithActiveCameraControlOnStaThread_DoesNotDeadlock()
        {
            using var camServer = new StubCameraServer();
            try
            {
                RunStaWithTimeout(() =>
                {
                    using var form = new Form { Width = 400, Height = 500, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
                    var camCtrl = new CameraControl { Dock = DockStyle.Fill };
                    form.Controls.Add(camCtrl);

                    var frameSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Action<Bitmap> onFrame = _ => frameSeen.TrySetResult(true);
                    CameraManager.Instance.FrameReceived += onFrame;

                    form.Shown += async (_, _) =>
                    {
                        try
                        {
                            await CameraManager.Instance.StartEmulatorCameraAsync("127.0.0.1", camServer.Port);
                            await Task.WhenAny(frameSeen.Task, Task.Delay(1500));

                            // Calling StopCamera() directly on the STA UI thread previously deadlocked
                            // against CameraControl.OnCameraStopped()'s synchronous Control.Invoke().
                            CameraManager.Instance.StopCamera();
                        }
                        finally
                        {
                            CameraManager.Instance.FrameReceived -= onFrame;
                            if (!form.IsDisposed) form.Close();
                        }
                    };

                    Application.Run(form);
                }, timeoutMs: 5000);

                Assert.False(CameraManager.Instance.IsRunning);
            }
            finally
            {
                CameraManager.Instance.StopCamera();
            }
        }

        [Fact]
        public void MainForm_CloseWithHiddenCameraSettingsAndSerialConnection_ExitsCleanly()
        {
            using var camServer = new StubCameraServer();
            using var grblServer = new StubGrblServer();
            try
            {
                ProjectState.Instance.Objects.Clear();
                ProjectState.Instance.SelectedObjects = new List<LaserObject>();

                RunStaWithTimeout(() =>
                {
                    using var mainForm = MainForm.Instance;
                    mainForm.ShowInTaskbar = false;

                    var frameSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Action<Bitmap> onFrame = _ => frameSeen.TrySetResult(true);
                    CameraManager.Instance.FrameReceived += onFrame;

                    mainForm.Shown += async (_, _) =>
                    {
                        try
                        {
                            // Open Camera Settings via the menu and hide it (simulating user clicking X)
                            var toolsMenu = mainForm.MainMenuStrip?.Items
                                .OfType<ToolStripMenuItem>()
                                .FirstOrDefault(m => m.Text == "Tools");
                            var camSettingsItem = toolsMenu?.DropDownItems
                                .OfType<ToolStripItem>()
                                .FirstOrDefault(i => i.Text == "Camera Settings...");
                            camSettingsItem?.PerformClick();

                            var settingsForm = Application.OpenForms.OfType<CameraSettingsForm>().FirstOrDefault();
                            Assert.NotNull(settingsForm);
                            settingsForm!.Close(); // Hides on UserClosing rather than disposing

                            await CameraManager.Instance.StartEmulatorCameraAsync("127.0.0.1", camServer.Port);
                            SerialInterface.Instance.Connect($"TCP:127.0.0.1:{grblServer.Port}", 115200);

                            await Task.WhenAny(frameSeen.Task, Task.Delay(1500));
                        }
                        finally
                        {
                            CameraManager.Instance.FrameReceived -= onFrame;
                            if (!mainForm.IsDisposed) mainForm.Close();
                        }
                    };

                    Application.Run(mainForm);
                }, timeoutMs: 7000);

                Assert.False(CameraManager.Instance.IsRunning);
                Assert.False(SerialInterface.Instance.IsConnected);
                Assert.Null(MainForm.ActiveInstance);
                Assert.DoesNotContain(Application.OpenForms.OfType<CameraSettingsForm>(), f => !f.IsDisposed);
            }
            finally
            {
                SerialInterface.Instance.Disconnect();
                CameraManager.Instance.StopCamera();
            }
        }

        [Fact]
        public void SerialInterface_Disconnect_IsIdempotentAndFiresOnce()
        {
            using var grblServer = new StubGrblServer();
            int disconnectEvents = 0;
            Action<bool> handler = connected =>
            {
                if (!connected) Interlocked.Increment(ref disconnectEvents);
            };

            SerialInterface.Instance.ConnectionStatusChanged += handler;
            try
            {
                SerialInterface.Instance.Connect($"TCP:127.0.0.1:{grblServer.Port}", 115200);
                Assert.True(SerialInterface.Instance.IsConnected);

                Parallel.Invoke(
                    () => SerialInterface.Instance.Disconnect(),
                    () => SerialInterface.Instance.Disconnect()
                );
                SerialInterface.Instance.Disconnect();

                Assert.False(SerialInterface.Instance.IsConnected);
                Assert.Equal(1, disconnectEvents);
            }
            finally
            {
                SerialInterface.Instance.ConnectionStatusChanged -= handler;
                SerialInterface.Instance.Disconnect();
            }
        }

        [Fact]
        public void MainForm_Dispose_UnsubscribesFromProjectState()
        {
            ProjectState.Instance.Objects.Clear();
            ProjectState.Instance.SelectedObjects = new List<LaserObject>();

            RunStaWithTimeout(() =>
            {
                var form = new MainForm();
                form.Dispose();
            }, timeoutMs: 5000);

            var rect = new LaserRectangle { Position = new PointF(5, 5), Size = new SizeF(10, 10) };
            ProjectState.Instance.Objects.Add(rect);
            ProjectState.Instance.SelectedObjects = new List<LaserObject> { rect };
            ProjectState.Instance.SelectedObjects = new List<LaserObject>();
            ProjectState.Instance.Objects.Clear();
        }
    }
}
