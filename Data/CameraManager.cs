/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Text.Json;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Net.Sockets;
using System.IO;

using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

using System;

namespace grbl_burn_em.Data
{
    public class CameraManager : IDisposable
    {
        private static CameraManager? _instance;
        public static CameraManager Instance => _instance ??= new CameraManager();

        private MediaCapture? _mediaCapture;
        private MediaFrameReader? _frameReader;
        // private List<DirectShowDeviceInfo> _devices = new List<DirectShowDeviceInfo>(); // Removed
        private List<DeviceInformation> _deviceInfos = new List<DeviceInformation>();
        
        public event Action<Bitmap>? FrameReceived;
        public event Action? CameraStopped;
        
        public CalibrationStore CalibrationStore { get; private set; } = new();
        public List<CapturedFrame> CapturedFrames { get; private set; } = new List<CapturedFrame>();
        private readonly object _framesLock = new object();
        private ScanMosaicBuilder? _mosaicBuilder;
        public Bitmap? CompositeScanImage { get; private set; }
        public RectangleF CompositeScanBounds { get; private set; }

        /// <summary>Size of the most recently received camera frame (used to scale
        /// intrinsics to the live resolution before undistortion / FOV math).</summary>
        public int LastFrameWidth { get; private set; }
        public int LastFrameHeight { get; private set; }
        
        private volatile bool _isRunning = false;
        private volatile bool _isEmulatorCamera = false;
        private CancellationTokenSource? _emulatorCts;
        public bool IsRunning => _isRunning && (_mediaCapture != null || _isEmulatorCamera);

        public List<CapturedFrame> GetCapturedFramesSnapshot()
        {
            lock (_framesLock)
            {
                return CapturedFrames.ToList();
            }
        }

        public void BeginScanMosaic(RectangleF bounds)
        {
            lock (_framesLock)
            {
                _mosaicBuilder = new ScanMosaicBuilder(bounds);
                CompositeScanBounds = bounds;
                CompositeScanImage?.Dispose();
                CompositeScanImage = null;
            }
        }

        public bool WithCompositeScan(Action<Bitmap, RectangleF> drawAction)
        {
            lock (_framesLock)
            {
                if (CompositeScanImage == null || CompositeScanBounds.Width <= 0 || CompositeScanBounds.Height <= 0)
                    return false;
                drawAction(CompositeScanImage, CompositeScanBounds);
                return true;
            }
        }

        public void ClearCapturedFrames()
        {
            lock (_framesLock)
            {
                foreach (var f in CapturedFrames) f.Image?.Dispose();
                CapturedFrames.Clear();
                _mosaicBuilder = null;
                CompositeScanBounds = RectangleF.Empty;
                CompositeScanImage?.Dispose();
                CompositeScanImage = null;
            }
        }

        public CameraManager()
        {
            ReloadCalibration();
        }

        public void ReloadCalibration()
        {
            CalibrationStore = CalibrationStore.Load();
        }

        public List<string> GetAvailableDevices()
        {
            // Use WinRT DeviceInformation to get IDs compatible with MediaCapture
            try 
            {
                var task = DeviceInformation.FindAllAsync(DeviceClass.VideoCapture).AsTask();
                task.Wait();
                var devices = task.Result;
                _deviceInfos = devices.ToList();
                var list = _deviceInfos.Select(d => d.Name).ToList();
                list.Add("Network Camera (Emulator)"); 
                return list;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error enumerating devices: {ex.Message}");
                return new List<string>();
            }
        }

        public void StartCamera(int deviceIndex)
        {
             Task.Run(() => StartCameraAsync(deviceIndex)).GetAwaiter().GetResult();
        }

        public async Task StartCameraAsync(int deviceIndex)
        {
            if (_isRunning) await StopCameraAsync().ConfigureAwait(false);

            if (_deviceInfos == null) return;
            
            // Check if Network Camera (Index out of range of _deviceInfos)
            if (deviceIndex == _deviceInfos.Count)
            {
                 StartEmulatorCamera("127.0.0.1", 2346);
                 return;
            }
            
            if (deviceIndex < 0 || deviceIndex >= _deviceInfos.Count)
                return;

            try
            {
                var device = _deviceInfos[deviceIndex];
                
                var settings = new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = device.Id,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    SharingMode = MediaCaptureSharingMode.SharedReadOnly
                };

                _mediaCapture = new MediaCapture();
                await _mediaCapture.InitializeAsync(settings);
                
                // Create Frame Reader
                if (_mediaCapture.FrameSources.Count == 0)
                {
                    System.Windows.Forms.MessageBox.Show("No FrameSources found on this device!", "Camera Debug");
                    return;
                }

                var frameSource = _mediaCapture.FrameSources.FirstOrDefault().Value;
                if (frameSource != null)
                {
                    // Debug info about format
                    var formats = frameSource.SupportedFormats.Select(f => $"{f.Subtype} {f.VideoFormat.Width}x{f.VideoFormat.Height}").Take(5);
                    // System.Windows.Forms.MessageBox.Show($"Selected Source: {frameSource.Id}\nFormats: {string.Join(", ", formats)}", "Camera Debug");

                    _frameReader = await _mediaCapture.CreateFrameReaderAsync(frameSource, Windows.Media.MediaProperties.MediaEncodingSubtypes.Bgra8);
                    _frameReader.FrameArrived += OnFrameArrived;
                    await _frameReader.StartAsync();
                    _isRunning = true;
                    // System.Windows.Forms.MessageBox.Show("FrameReader Started", "Camera Debug");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Camera Start Error: {ex.Message}");
                System.Windows.Forms.MessageBox.Show($"Camera Start Error: {ex.Message}\n\nStackTrace: {ex.StackTrace}", "Camera Error", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
                _mediaCapture?.Dispose();
                _mediaCapture = null;
                _isRunning = false;
            }
        }

        public async Task StartEmulatorCameraAsync(string host, int port)
        {
            if (_isRunning) await StopCameraAsync().ConfigureAwait(false);
            StartEmulatorCamera(host, port);
        }

        private void StartEmulatorCamera(string host, int port)
        {
            _isEmulatorCamera = true;
            _isRunning = true;
            var cts = new CancellationTokenSource();
            var oldCts = Interlocked.Exchange(ref _emulatorCts, cts);
            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }
            _ = Task.Run(() => RunEmulatorLoopAsync(host, port, cts.Token), cts.Token);
        }

        private static async Task<bool> ReadExactlyAsync(NetworkStream stream, byte[] buffer, CancellationToken token)
        {
            int offset = 0;
            while (offset < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), token).ConfigureAwait(false);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        private async Task RunEmulatorLoopAsync(string host, int port, CancellationToken token)
        {
            byte[] snapCmd = new[] { (byte)'S' };
            byte[] lenBuf = new byte[4];

            while (_isRunning && !token.IsCancellationRequested)
            {
                try
                {
                    using var client = new TcpClient();
                    client.ReceiveTimeout = 2000;
                    client.SendTimeout = 2000;
                    using var cancelReg = token.Register(() => { try { client.Close(); } catch { } });
                    await client.ConnectAsync(host, port, token).ConfigureAwait(false);
                    using var stream = client.GetStream();

                    while (_isRunning && !token.IsCancellationRequested && client.Connected)
                    {
                        await stream.WriteAsync(snapCmd, token).ConfigureAwait(false);
                        await stream.FlushAsync(token).ConfigureAwait(false);

                        if (!await ReadExactlyAsync(stream, lenBuf, token).ConfigureAwait(false))
                            break;

                        int len = BitConverter.ToInt32(lenBuf, 0);
                        if (len > 0 && len <= 50 * 1024 * 1024)
                        {
                            byte[] data = new byte[len];
                            if (!await ReadExactlyAsync(stream, data, token).ConfigureAwait(false))
                                break;

                            Bitmap bmp;
                            using (var ms = new MemoryStream(data))
                            using (var temp = new Bitmap(ms))
                            {
                                // Clone out of MemoryStream so GDI+ never holds a reference to closed ms.
                                bmp = new Bitmap(temp);
                            }
                            LastFrameWidth = bmp.Width;
                            LastFrameHeight = bmp.Height;
                            DispatchFrame(bmp);
                        }
                        else if (len < 0)
                        {
                            break;
                        }

                        await Task.Delay(33, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!_isRunning || token.IsCancellationRequested) break;
                    System.Diagnostics.Debug.WriteLine($"NetCam Error: {ex.Message}");
                    try { await Task.Delay(1000, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        private void DispatchFrame(Bitmap sourceBmp)
        {
            var handler = FrameReceived;
            if (handler == null)
            {
                sourceBmp.Dispose();
                return;
            }

            var delegates = handler.GetInvocationList();
            for (int i = 0; i < delegates.Length; i++)
            {
                var sub = (Action<Bitmap>)delegates[i];
                var copy = (i == delegates.Length - 1) ? sourceBmp : new Bitmap(sourceBmp);
                try
                {
                    sub(copy);
                }
                catch
                {
                    copy.Dispose();
                }
            }
        }
        
        private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
        {
            if (!_isRunning) return;

            using var frameReference = sender.TryAcquireLatestFrame();
            if (frameReference != null)
            {
                 var videoFrame = frameReference.VideoMediaFrame;
                 if (videoFrame != null && videoFrame.SoftwareBitmap != null)
                 {
                     using var sb = videoFrame.SoftwareBitmap;
                     
                     // Convert SoftwareBitmap to System.Drawing.Bitmap
                     Bitmap? bmp = SoftwareBitmapToBitmap(sb);
                     if (bmp != null)
                     {
                      LastFrameWidth = bmp.Width;
                      LastFrameHeight = bmp.Height;
                      DispatchFrame(bmp);
                     }
                 }
            }
        }

        private void SafeExecute(Action action)
        {
             Task.Run(action);
        }

        private bool _bitmapConversionErrorShown = false;
        private Bitmap? SoftwareBitmapToBitmap(SoftwareBitmap inputSb)
        {
            SoftwareBitmap? sbToUse = inputSb;
            bool shouldDisposeSb = false;

            try
            {
                // Ensure BGRA8
                if (inputSb.BitmapPixelFormat != BitmapPixelFormat.Bgra8 || inputSb.BitmapAlphaMode != BitmapAlphaMode.Ignore)
                {
                     // Convert
                     sbToUse = SoftwareBitmap.Convert(inputSb, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                     shouldDisposeSb = true;
                }
                
                int w = sbToUse.PixelWidth;
                int h = sbToUse.PixelHeight;
                
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                
                // Use standard CopyToBuffer (Avoids unsafe COM cast issues)
                int size = w * h * 4;
                var uwpBuffer = new Windows.Storage.Streams.Buffer((uint)size);
                sbToUse.CopyToBuffer(uwpBuffer);
                
                byte[] bytes = new byte[size];
                using (var reader = DataReader.FromBuffer(uwpBuffer))
                {
                    reader.ReadBytes(bytes);
                }
                
                // Lock System.Drawing.Bitmap
                BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                
                try
                {
                    int dstStride = data.Stride;
                    int srcStride = w * 4; // BGRA is packed in the byte array
                    
                    if (dstStride == srcStride)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, data.Scan0, size);
                    }
                    else
                    {
                        // Row by Row copy if stride differs (e.g. padding)
                        for (int y = 0; y < h; y++)
                        {
                            IntPtr dstPtr = data.Scan0 + (y * dstStride);
                            System.Runtime.InteropServices.Marshal.Copy(bytes, y * srcStride, dstPtr, srcStride);
                        }
                    }
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
                
                return bmp;
            }
            catch (Exception ex)
            {
                if (!_bitmapConversionErrorShown)
                {
                    _bitmapConversionErrorShown = true;
                    this.SafeExecute(() => System.Windows.Forms.MessageBox.Show($"Bitmap Conversion Failed: {ex.Message}\nType: {ex.GetType().Name}\nStack: {ex.StackTrace}", "Debug Error"));
                }
                else
                {
                    // Print to output once error is shown
                    System.Diagnostics.Debug.WriteLine($"Bitmap Conversion Failed: {ex.Message}");
                }
                return null;
            }
            finally
            {
                if (shouldDisposeSb && sbToUse != null)
                {
                    sbToUse.Dispose();
                }
            }
        }



        public async Task StopCameraAsync()
        {
            _isRunning = false;
            _isEmulatorCamera = false;

            var cts = Interlocked.Exchange(ref _emulatorCts, null);
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }

            var reader = Interlocked.Exchange(ref _frameReader, null);
            if (reader != null)
            {
                reader.FrameArrived -= OnFrameArrived;
                try
                {
                    var stopTask = reader.StopAsync().AsTask();
                    await Task.WhenAny(stopTask, Task.Delay(1500)).ConfigureAwait(false);
                }
                catch { }
                try { reader.Dispose(); } catch { }
            }

            var capture = Interlocked.Exchange(ref _mediaCapture, null);
            if (capture != null)
            {
                try { capture.Dispose(); } catch { }
            }

            var stopped = CameraStopped;
            if (stopped != null)
            {
                foreach (Action handler in stopped.GetInvocationList())
                {
                    try { handler(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"CameraStopped handler error: {ex.Message}"); }
                }
            }
        }

        public void StopCamera()
        {
            // Mark stopped and signal cancellation immediately so sync exit cannot stall.
            _isRunning = false;
            _isEmulatorCamera = false;
            try { _emulatorCts?.Cancel(); } catch { }

            try
            {
                Task.Run(() => StopCameraAsync()).Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"StopCamera error: {ex.Message}");
            }
        }
        


        private void LoadCalibration()
        {
            CalibrationStore = CalibrationStore.Load();
        }

        public void ResetCalibration()
        {
            CalibrationStore = new CalibrationStore();
        }

        public void SaveCalibration()
        {
            CalibrationStore.Save();
        }

        // --- Camera I/O ---

        public void StartScan()
        {
             var workW = AppConfiguration.Instance.ActiveProfile.WorkAreaWidth;
             var workH = AppConfiguration.Instance.ActiveProfile.WorkAreaHeight;
             var job = new GridCaptureJob();
             Task.Run(() => job.Start(workW, workH));
        }

        public void CaptureCurrentFrame(float worldX, float worldY, float width, float height)
        {
            Task.Run(() => CaptureCurrentFrameAsync(worldX, worldY, width, height)).GetAwaiter().GetResult();
        }

        public async Task<bool> CaptureCurrentFrameAsync(float worldX, float worldY, float width, float height, CancellationToken token = default)
        {
            var tcs = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<Bitmap> handler = null!;
            handler = (bmp) =>
            {
                if (!tcs.TrySetResult(bmp))
                {
                    bmp.Dispose();
                }
            };

            FrameReceived += handler;
            try
            {
                var timeoutTask = Task.Delay(2000, token);
                var completed = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(false);
                if (completed != tcs.Task)
                {
                    tcs.TrySetCanceled();
                    return false;
                }
            }
            finally
            {
                FrameReceived -= handler;
            }

            var img = await tcs.Task.ConfigureAwait(false);
            if (img == null) return false;

            using (img)
            using (Bitmap frame = UndistortFrame(img))
            {
                // Feather the edges (and mask the undistortion margins) so that
                // overlapping scan frames blend together without hard seams.
                var scaledIntrinsics = (CalibrationStore.Intrinsics != null && CalibrationStore.Intrinsics.IsValid)
                    ? CameraCalibrationEngine.ScaleIntrinsics(CalibrationStore.Intrinsics, frame.Width, frame.Height)
                    : null;
                using Bitmap scanFrame = CameraCalibrationEngine.CreateScanFrame(frame, scaledIntrinsics);

                ScanMosaicBuilder? builder;
                lock (_framesLock)
                {
                    CapturedFrames.Add(new CapturedFrame(scanFrame, worldX, worldY, width, height));
                    if (_mosaicBuilder == null)
                    {
                        var profile = AppConfiguration.Instance.ActiveProfile;
                        float workW = profile.WorkAreaWidth > 0 ? profile.WorkAreaWidth : 400f;
                        float workH = profile.WorkAreaHeight > 0 ? profile.WorkAreaHeight : 400f;
                        string origin = AppConfiguration.Instance.WorkOrigin;
                        float bx = origin == "Center" ? -workW / 2f : 0f;
                        float by = origin == "TopLeft" ? -workH : (origin == "Center" ? -workH / 2f : 0f);
                        var defaultBounds = new RectangleF(bx, by, workW, workH);
                        _mosaicBuilder = new ScanMosaicBuilder(defaultBounds);
                        CompositeScanBounds = defaultBounds;
                    }
                    builder = _mosaicBuilder;
                }

                Bitmap? newComposite = null;
                lock (builder)
                {
                    builder.AddFrame(scanFrame, worldX, worldY, width, height);
                    newComposite = builder.RenderBitmap();
                }

                lock (_framesLock)
                {
                    if (_mosaicBuilder == builder)
                    {
                        var old = CompositeScanImage;
                        CompositeScanImage = newComposite;
                        old?.Dispose();
                    }
                    else
                    {
                        newComposite.Dispose();
                    }
                }
            }
            return true;
        }

        public Bitmap UndistortFrame(Bitmap frame)
        {
            var intrinsics = CalibrationStore.Intrinsics;
            if (intrinsics == null || !intrinsics.IsValid)
                return new Bitmap(frame);

            try
            {
                // The intrinsics may have been calibrated at a different resolution
                // than the live frames - scale them before undistorting.
                var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, frame.Width, frame.Height);
                using var mat = CameraCalibrationEngine.BitmapToMat(frame);
                var engine = new CameraCalibrationEngine(CalibrationStore.BoardConfig ?? new CharucoBoardConfig());
                using var undistorted = engine.UndistortImage(mat, scaled);
                return CameraCalibrationEngine.MatToBitmap(undistorted);
            }
            catch
            {
                return new Bitmap(frame);
            }
        }

        public void Dispose()
        {
            StopCamera();
        }
    }
}
