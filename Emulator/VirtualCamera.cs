using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace grbl_burn_em_emulator;

public class VirtualCamera
{
    private static VirtualCamera? _instance;
    public static VirtualCamera Instance => _instance ??= new VirtualCamera();

    public float OffsetX { get; set; } = 50f;
    public float OffsetY { get; set; } = 0f;
    public float OffsetZ { get; set; } = 100f;

    public float FovWidth { get; set; } = 140f; // mm - covers 120mm board
    public float FovHeight { get; set; } = 105f; // mm (4:3 with 1280x960)

    public int ResX { get; set; } = 1280;
    public int ResY { get; set; } = 960;

    public bool SimulateDistortion { get; set; } = false;
    public float DistortionK1 { get; set; } = 0f;
    public float DistortionK2 { get; set; } = 0f;

    public bool DrawCrosshair { get; set; } = true;
    public float NoiseLevel { get; set; } = 2f;

    private readonly object _lutLock = new();
    private DistortionLut? _cachedLut;

    private sealed class DistortionLut
    {
        public int ResX, ResY;
        public float FovW, FovH, K1, K2;
        public float[] MapX = Array.Empty<float>();
        public float[] MapY = Array.Empty<float>();
        public byte[] Valid = Array.Empty<byte>();
    }

    public Bitmap Capture(Bitmap bed, float bedScale)
    {
        float headX = EmulatorLogic.Instance.X;
        float headY = EmulatorLogic.Instance.Y;

        float camX = headX + OffsetX;
        float camY = headY + OffsetY;

        float cncLeft = camX - FovWidth / 2;
        float cncTop = camY + FovHeight / 2;

        float px = cncLeft * bedScale;
        float py = bed.Height - (cncTop * bedScale);
        float pw = FovWidth * bedScale;
        float ph = FovHeight * bedScale;

        var frame = new Bitmap(ResX, ResY, PixelFormat.Format24bppRgb);
        bool applyDist = SimulateDistortion && (Math.Abs(DistortionK1) > 1e-6f || Math.Abs(DistortionK2) > 1e-6f);

        if (applyDist)
        {
            var lut = GetOrBuildDistortionLut(ResX, ResY, FovWidth, FovHeight, DistortionK1, DistortionK2);
            SampleDistortedFromBed(bed, frame, px, py, pw, ph, lut);
        }
        else
        {
            using var g = Graphics.FromImage(frame);
            g.Clear(Color.Black);
            var srcRect = new RectangleF(px, py, pw, ph);
            var dstRect = new RectangleF(0, 0, ResX, ResY);
            lock (bed)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bed, dstRect, srcRect, GraphicsUnit.Pixel);
            }
        }

        if (NoiseLevel > 0)
            ApplyNoise(frame, NoiseLevel);

        if (DrawCrosshair)
        {
            using var g = Graphics.FromImage(frame);
            int cx = ResX / 2, cy = ResY / 2;
            using var pen = new Pen(Color.FromArgb(128, 0, 255, 0), 1f);
            g.DrawLine(pen, cx - 20, cy, cx + 20, cy);
            g.DrawLine(pen, cx, cy - 20, cx, cy + 20);
            g.DrawEllipse(pen, cx - 5, cy - 5, 10, 10);
        }

        // The camera is mounted "upside down" (image up = machine -Y). This mirrors the
        // frame so the ChArUco board content appears unmirrored, keeping ArUco markers
        // detectable while the board's axes stay aligned with the machine axes.
        frame.RotateFlip(RotateFlipType.RotateNoneFlipY);

        return frame;
    }

    private DistortionLut GetOrBuildDistortionLut(int w, int h, float fovW, float fovH, float k1, float k2)
    {
        lock (_lutLock)
        {
            if (_cachedLut != null &&
                _cachedLut.ResX == w && _cachedLut.ResY == h &&
                _cachedLut.FovW == fovW && _cachedLut.FovH == fovH &&
                _cachedLut.K1 == k1 && _cachedLut.K2 == k2)
            {
                return _cachedLut;
            }
        }

        int n = w * h;
        var mapX = new float[n];
        var mapY = new float[n];
        var valid = new byte[n];

        double cx = w / 2.0;
        double cyPost = h / 2.0;
        double cyPre = (h - 1) - cyPost;
        double normX = Math.Max(w, h);
        double normY = (fovH > 0 && fovW > 0)
            ? normX * ((double)fovW * h) / ((double)w * fovH)
            : normX;

        for (int y = 0; y < h; y++)
        {
            double yd = (y - cyPre) / normY;
            int rowOff = y * w;
            for (int x = 0; x < w; x++)
            {
                double xd = (x - cx) / normX;
                double rd = Math.Sqrt(xd * xd + yd * yd);
                int idx = rowOff + x;

                if (rd < 1e-12)
                {
                    mapX[idx] = (float)cx;
                    mapY[idx] = (float)cyPre;
                    valid[idx] = 1;
                    continue;
                }

                // Solve rd = ru * (1 + k1*ru^2 + k2*ru^4) via Newton-Raphson.
                double ru = rd;
                bool ok = true;
                for (int iter = 0; iter < 12; iter++)
                {
                    double r2 = ru * ru;
                    double r4 = r2 * r2;
                    double f = ru * (1.0 + k1 * r2 + k2 * r4) - rd;
                    double df = 1.0 + 3.0 * k1 * r2 + 5.0 * k2 * r4;
                    if (df <= 0.05)
                    {
                        ok = false;
                        break;
                    }
                    double step = f / df;
                    ru -= step;
                    if (ru < 0) ru = 0;
                    if (Math.Abs(step) < 1e-7) break;
                }

                if (ok)
                {
                    double r2 = ru * ru;
                    double r4 = r2 * r2;
                    double res = Math.Abs(ru * (1.0 + k1 * r2 + k2 * r4) - rd);
                    double df = 1.0 + 3.0 * k1 * r2 + 5.0 * k2 * r4;
                    if (df <= 0.05 || ru < 0 || res >= 1e-4)
                        ok = false;
                }

                if (ok)
                {
                    double scale = ru / rd;
                    mapX[idx] = (float)(cx + xd * scale * normX);
                    mapY[idx] = (float)(cyPre + yd * scale * normY);
                    valid[idx] = 1;
                }
            }
        }

        var lut = new DistortionLut
        {
            ResX = w, ResY = h, FovW = fovW, FovH = fovH, K1 = k1, K2 = k2,
            MapX = mapX, MapY = mapY, Valid = valid
        };
        lock (_lutLock)
        {
            _cachedLut = lut;
        }
        return lut;
    }

    private static void SampleDistortedFromBed(
        Bitmap bed, Bitmap frame, float px, float py, float pw, float ph, DistortionLut lut)
    {
        int fw = frame.Width, fh = frame.Height;
        float scaleX = pw / fw;
        float scaleY = ph / fh;

        var dstData = frame.LockBits(new Rectangle(0, 0, fw, fh), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            lock (bed)
            {
                int bw = bed.Width, bh = bed.Height;
                int bedCh = Image.GetPixelFormatSize(bed.PixelFormat) / 8;
                if (bedCh < 3)
                {
                    // Unsupported pixel format fallback: clear frame
                    unsafe
                    {
                        byte* dstPtr = (byte*)dstData.Scan0;
                        for (int y = 0; y < fh; y++)
                            new Span<byte>(dstPtr + y * dstData.Stride, fw * 3).Clear();
                    }
                    return;
                }

                var bedData = bed.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.ReadOnly, bed.PixelFormat);
                try
                {
                    int bedStride = bedData.Stride;
                    int dstStride = dstData.Stride;
                    unsafe
                    {
                        byte* srcPtr = (byte*)bedData.Scan0;
                        byte* dstPtr = (byte*)dstData.Scan0;
                        fixed (float* mapXPtr = lut.MapX)
                        fixed (float* mapYPtr = lut.MapY)
                        fixed (byte* validPtr = lut.Valid)
                        {
                            for (int y = 0; y < fh; y++)
                            {
                                byte* dstRow = dstPtr + y * dstStride;
                                int lutRow = y * fw;
                                for (int x = 0; x < fw; x++)
                                {
                                    int li = lutRow + x;
                                    int doff = x * 3;
                                    if (validPtr[li] == 0)
                                    {
                                        dstRow[doff] = 0;
                                        dstRow[doff + 1] = 0;
                                        dstRow[doff + 2] = 0;
                                        continue;
                                    }

                                    float bx = px + mapXPtr[li] * scaleX;
                                    float by = py + mapYPtr[li] * scaleY;

                                    if (bx < 0f || bx >= bw - 1 || by < 0f || by >= bh - 1)
                                    {
                                        dstRow[doff] = 0;
                                        dstRow[doff + 1] = 0;
                                        dstRow[doff + 2] = 0;
                                        continue;
                                    }

                                    int ix = (int)bx;
                                    int iy = (int)by;
                                    float fx = bx - ix;
                                    float fy = by - iy;
                                    float fx1 = 1f - fx;
                                    float fy1 = 1f - fy;

                                    float w00 = fx1 * fy1;
                                    float w10 = fx * fy1;
                                    float w01 = fx1 * fy;
                                    float w11 = fx * fy;

                                    byte* r0 = srcPtr + iy * bedStride + ix * bedCh;
                                    byte* r1 = r0 + bedStride;
                                    byte* r01 = r0 + bedCh;
                                    byte* r11 = r1 + bedCh;

                                    dstRow[doff] = (byte)(r0[0] * w00 + r01[0] * w10 + r1[0] * w01 + r11[0] * w11 + 0.5f);
                                    dstRow[doff + 1] = (byte)(r0[1] * w00 + r01[1] * w10 + r1[1] * w01 + r11[1] * w11 + 0.5f);
                                    dstRow[doff + 2] = (byte)(r0[2] * w00 + r01[2] * w10 + r1[2] * w01 + r11[2] * w11 + 0.5f);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    bed.UnlockBits(bedData);
                }
            }
        }
        finally
        {
            frame.UnlockBits(dstData);
        }
    }

    private static void ApplyNoise(Bitmap bmp, float level)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        var rng = new Random();
        int stride = data.Stride;
        int w = bmp.Width, h = bmp.Height;

        unsafe
        {
            byte* ptr = (byte*)data.Scan0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int off = y * stride + x * 3;
                    int n = (int)((rng.NextDouble() * 2 - 1) * level);
                    ptr[off] = (byte)Math.Clamp(ptr[off] + n, 0, 255);
                    ptr[off + 1] = (byte)Math.Clamp(ptr[off + 1] + n, 0, 255);
                    ptr[off + 2] = (byte)Math.Clamp(ptr[off + 2] + n, 0, 255);
                }
            }
        }

        bmp.UnlockBits(data);
    }
}
