/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace grbl_burn_em.Data;

/// <summary>
/// Composites overlapping feathered scan frames into a single world-space bitmap
/// using normalized weighted averaging so overlap zones have uniform opacity and
/// seamless transitions.
/// </summary>
public class ScanMosaicBuilder
{
    public RectangleF Bounds { get; }
    public int Width { get; }
    public int Height { get; }

    private readonly float[] _sumR;
    private readonly float[] _sumG;
    private readonly float[] _sumB;
    private readonly float[] _sumW;

    public ScanMosaicBuilder(RectangleF bounds, float? pixelsPerMm = null)
    {
        Bounds = bounds;
        float maxDim = Math.Max(1f, Math.Max(bounds.Width, bounds.Height));
        float pxPerMm = pixelsPerMm ?? Math.Clamp(2000f / maxDim, 1f, 6f);
        Width = Math.Clamp((int)Math.Ceiling(bounds.Width * pxPerMm), 1, 2048);
        Height = Math.Clamp((int)Math.Ceiling(bounds.Height * pxPerMm), 1, 2048);

        int n = Width * Height;
        _sumR = new float[n];
        _sumG = new float[n];
        _sumB = new float[n];
        _sumW = new float[n];
    }

    public void Clear()
    {
        Array.Clear(_sumR, 0, _sumR.Length);
        Array.Clear(_sumG, 0, _sumG.Length);
        Array.Clear(_sumB, 0, _sumB.Length);
        Array.Clear(_sumW, 0, _sumW.Length);
    }

    /// <summary>
    /// Accumulates a 32bpp ARGB scan frame whose world footprint is centered at
    /// (worldCenterX, worldCenterY) with size (worldWidth, worldHeight) mm.
    /// Standard top-down orientation: frame row 0 maps to the world +Y edge (fy1);
    /// row (H-1) maps to the world -Y edge (fy0); mosaic row 0 maps to Bounds.Bottom (+Y).
    /// </summary>
    public void AddFrame(Bitmap argbFrame, float worldCenterX, float worldCenterY, float worldWidth, float worldHeight)
    {
        if (argbFrame == null || worldWidth <= 0 || worldHeight <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        int fw = argbFrame.Width;
        int fh = argbFrame.Height;
        if (fw <= 0 || fh <= 0) return;

        float fx0 = worldCenterX - worldWidth / 2f;
        float fy0 = worldCenterY - worldHeight / 2f;
        float fx1 = fx0 + worldWidth;
        float fy1 = fy0 + worldHeight;

        float interMinX = Math.Max(Bounds.X, fx0);
        float interMaxX = Math.Min(Bounds.Right, fx1);
        float interMinY = Math.Max(Bounds.Y, fy0);
        float interMaxY = Math.Min(Bounds.Bottom, fy1);
        if (interMinX >= interMaxX || interMinY >= interMaxY)
            return;

        int mx0 = Math.Max(0, (int)Math.Floor((interMinX - Bounds.X) / Bounds.Width * Width));
        int mx1 = Math.Min(Width - 1, (int)Math.Ceiling((interMaxX - Bounds.X) / Bounds.Width * Width));
        int my0 = Math.Max(0, (int)Math.Floor((Bounds.Bottom - interMaxY) / Bounds.Height * Height));
        int my1 = Math.Min(Height - 1, (int)Math.Ceiling((Bounds.Bottom - interMinY) / Bounds.Height * Height));

        byte[] srcBytes = ExtractArgbBytes(argbFrame, fw, fh);

        float invMosaicW = Bounds.Width / Width;
        float invMosaicH = Bounds.Height / Height;
        float framePxPerMmX = fw / worldWidth;
        float framePxPerMmY = fh / worldHeight;

        for (int my = my0; my <= my1; my++)
        {
            float worldY = Bounds.Bottom - (my + 0.5f) * invMosaicH;
            float v = (fy1 - worldY) * framePxPerMmY - 0.5f;
            if (v < -0.5f || v > fh - 0.5f) continue;

            float vc = Math.Clamp(v, 0f, fh - 1f);
            int iy0 = (int)Math.Floor(vc);
            int iy1 = Math.Min(iy0 + 1, fh - 1);
            float fy = vc - iy0;
            float fy1m = 1f - fy;

            int mosaicRow = my * Width;
            int srcRow0 = iy0 * fw * 4;
            int srcRow1 = iy1 * fw * 4;

            for (int mx = mx0; mx <= mx1; mx++)
            {
                float worldX = Bounds.X + (mx + 0.5f) * invMosaicW;
                float u = (worldX - fx0) * framePxPerMmX - 0.5f;
                if (u < -0.5f || u > fw - 0.5f) continue;

                float uc = Math.Clamp(u, 0f, fw - 1f);
                int ix0 = (int)Math.Floor(uc);
                int ix1 = Math.Min(ix0 + 1, fw - 1);
                float fx = uc - ix0;
                float fx1m = 1f - fx;

                int i00 = srcRow0 + ix0 * 4;
                int i10 = srcRow0 + ix1 * 4;
                int i01 = srcRow1 + ix0 * 4;
                int i11 = srcRow1 + ix1 * 4;

                // Weight each sample by both bilinear weight and its own alpha so
                // zero-alpha border pixels never contaminate interior colors.
                float w00 = fx1m * fy1m * (srcBytes[i00 + 3] / 255f);
                float w10 = fx * fy1m * (srcBytes[i10 + 3] / 255f);
                float w01 = fx1m * fy * (srcBytes[i01 + 3] / 255f);
                float w11 = fx * fy * (srcBytes[i11 + 3] / 255f);

                float wSum = w00 + w10 + w01 + w11;
                if (wSum <= 1e-5f) continue;

                int mIdx = mosaicRow + mx;
                _sumB[mIdx] += w00 * srcBytes[i00] + w10 * srcBytes[i10] + w01 * srcBytes[i01] + w11 * srcBytes[i11];
                _sumG[mIdx] += w00 * srcBytes[i00 + 1] + w10 * srcBytes[i10 + 1] + w01 * srcBytes[i01 + 1] + w11 * srcBytes[i11 + 1];
                _sumR[mIdx] += w00 * srcBytes[i00 + 2] + w10 * srcBytes[i10 + 2] + w01 * srcBytes[i01 + 2] + w11 * srcBytes[i11 + 2];
                _sumW[mIdx] += wSum;
            }
        }
    }

    public Bitmap RenderBitmap()
    {
        var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        int n = Width * Height;
        byte[] dstBytes = new byte[n * 4];

        for (int i = 0; i < n; i++)
        {
            float w = _sumW[i];
            if (w <= 1e-4f) continue;

            float invW = 1f / w;
            int off = i * 4;
            dstBytes[off] = (byte)Math.Clamp(_sumB[i] * invW + 0.5f, 0f, 255f);
            dstBytes[off + 1] = (byte)Math.Clamp(_sumG[i] * invW + 0.5f, 0f, 255f);
            dstBytes[off + 2] = (byte)Math.Clamp(_sumR[i] * invW + 0.5f, 0f, 255f);
            dstBytes[off + 3] = w >= 0.05f ? (byte)255 : (byte)Math.Clamp(w / 0.05f * 255f + 0.5f, 0f, 255f);
        }

        var bd = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = Width * 4;
            if (bd.Stride == rowBytes)
            {
                Marshal.Copy(dstBytes, 0, bd.Scan0, dstBytes.Length);
            }
            else
            {
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(dstBytes, y * rowBytes, bd.Scan0 + y * bd.Stride, rowBytes);
            }
        }
        finally
        {
            bmp.UnlockBits(bd);
        }

        return bmp;
    }

    private static byte[] ExtractArgbBytes(Bitmap frame, int w, int h)
    {
        int rowBytes = w * 4;
        byte[] bytes = new byte[rowBytes * h];
        var bd = frame.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (bd.Stride == rowBytes)
            {
                Marshal.Copy(bd.Scan0, bytes, 0, bytes.Length);
            }
            else
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(bd.Scan0 + y * bd.Stride, bytes, y * rowBytes, rowBytes);
            }
        }
        finally
        {
            frame.UnlockBits(bd);
        }
        return bytes;
    }
}
