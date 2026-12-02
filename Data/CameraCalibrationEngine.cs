/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System.Drawing;
using System.Runtime.InteropServices;
using Emgu.CV;
using Emgu.CV.Aruco;
using Emgu.CV.Structure;
using Emgu.CV.CvEnum;
using Emgu.CV.Util;

namespace grbl_burn_em.Data;

public class CameraCalibrationEngine
{
    public CharucoBoardConfig BoardConfig { get; set; }

    public CameraCalibrationEngine(CharucoBoardConfig config)
    {
        BoardConfig = config;
    }

    public DetectionResult DetectBoard(Mat image, int minCorners = 6)
    {
        var result = new DetectionResult();
        if (image.IsEmpty) return result;

        using var board = BoardConfig.CreateBoard();
        using var dict = BoardConfig.GetDictionary();
        var param = DetectorParameters.GetDefault();

        using var grey = new Mat();
        if (image.NumberOfChannels > 1)
            CvInvoke.CvtColor(image, grey, ColorConversion.Bgr2Gray);
        else
            image.CopyTo(grey);

        using var corners = new VectorOfVectorOfPointF();
        using var ids = new VectorOfInt();
        using var rejected = new VectorOfVectorOfPointF();

        ArucoInvoke.DetectMarkers(grey, dict, corners, ids, param, rejected);

        if (ids.Size < 2)
            return result;

        using var charucoCorners = new VectorOfPointF();
        using var charucoIds = new VectorOfInt();

        ArucoInvoke.InterpolateCornersCharuco(corners, ids, grey, board, charucoCorners, charucoIds);

        result.Detected = charucoIds.Size >= minCorners;
        if (charucoIds.Size > 0 || ids.Size > 0)
        {
            result.CharucoCorners = new VectorOfPointF(charucoCorners.ToArray());
            result.CharucoIds = new VectorOfInt(charucoIds.ToArray());
            result.MarkerCorners = new VectorOfVectorOfPointF(corners.ToArrayOfArray());
            result.MarkerIds = new VectorOfInt(ids.ToArray());
        }

        return result;
    }

    public CameraIntrinsics? CalibrateSingleView(Mat image)
    {
        if (image.IsEmpty) return null;

        using var board = BoardConfig.CreateBoard();
        using var dict = BoardConfig.GetDictionary();
        var param = DetectorParameters.GetDefault();

        using var grey = new Mat();
        if (image.NumberOfChannels > 1)
            CvInvoke.CvtColor(image, grey, ColorConversion.Bgr2Gray);
        else
            image.CopyTo(grey);

        using var corners = new VectorOfVectorOfPointF();
        using var ids = new VectorOfInt();
        using var rejected = new VectorOfVectorOfPointF();
        ArucoInvoke.DetectMarkers(grey, dict, corners, ids, param, rejected);

        if (ids.Size < 6) return null;

        using var charucoCorners = new VectorOfPointF();
        using var charucoIds = new VectorOfInt();
        ArucoInvoke.InterpolateCornersCharuco(corners, ids, grey, board, charucoCorners, charucoIds);

        if (charucoIds.Size < 6) return null;

        int imgW = image.Width, imgH = image.Height;
        double fInit = Math.Max(imgW, imgH);
        using var cameraMatrix = MatFromArray(new double[] {
            fInit, 0, imgW / 2.0,
            0, fInit, imgH / 2.0,
            0, 0, 1
        }, 3, 3);
        using var distCoeffs = MatFromArray(new double[5], 5, 1);

        using var allCorners = new VectorOfVectorOfPointF();
        allCorners.Push(charucoCorners);
        using var allIds = new VectorOfVectorOfInt();
        allIds.Push(charucoIds);

        using var rvecs = new VectorOfMat();
        using var tvecs = new VectorOfMat();

        var flags = CalibType.UseIntrinsicGuess | CalibType.FixAspectRatio
                  | CalibType.FixPrincipalPoint | CalibType.ZeroTangentDist
                  | CalibType.FixK2 | CalibType.FixK3;

        double rmse;
        try
        {
            rmse = ArucoInvoke.CalibrateCameraCharuco(
                allCorners, allIds, board, new Size(imgW, imgH),
                cameraMatrix, distCoeffs, rvecs, tvecs, flags,
                new MCvTermCriteria(30, 0.001));
        }
        catch
        {
            return null;
        }

        double[] cm = new double[9];
        double[] dc = new double[5];
        Marshal.Copy(cameraMatrix.DataPointer, cm, 0, 9);
        Marshal.Copy(distCoeffs.DataPointer, dc, 0, Math.Min(5, distCoeffs.Rows * distCoeffs.Cols));

        if (rmse > 5 || double.IsNaN(rmse) || Math.Abs(dc[0]) > 10 || Math.Abs(dc[1]) > 10)
            return null;

        if (!IsDistortionMonotonic(imgW, imgH, cm[0], cm[4], cm[2], cm[5], dc[0], dc[1]))
            return null;

        double calibratedHeightMm = 0;
        if (rvecs.Size > 0 && tvecs.Size > 0)
        {
            double[] rvec = ExtractVec3(rvecs[0]);
            double[] tvec = ExtractVec3(tvecs[0]);
            calibratedHeightMm = ComputeCameraHeightFromPose(rvec, tvec);
        }

        if (calibratedHeightMm <= 0 || double.IsNaN(calibratedHeightMm) || double.IsInfinity(calibratedHeightMm))
            return null;

        return new CameraIntrinsics
        {
            CameraMatrix = cm,
            DistCoeffs = dc,
            ReprojectionError = rmse,
            UsedViewCount = 1,
            CalibratedImageWidth = imgW,
            CalibratedImageHeight = imgH,
            CalibratedHeightMm = calibratedHeightMm,
            IsCoplanarCalibration = true
        };
    }

    private static double[] ExtractVec3(Mat mat)
    {
        double[] v = new double[3];
        if (mat.IsEmpty) return v;
        if (mat.Depth == DepthType.Cv64F)
        {
            Marshal.Copy(mat.DataPointer, v, 0, Math.Min(3, mat.Rows * mat.Cols));
            return v;
        }
        using var f64 = new Mat();
        mat.ConvertTo(f64, DepthType.Cv64F);
        Marshal.Copy(f64.DataPointer, v, 0, Math.Min(3, f64.Rows * f64.Cols));
        return v;
    }

    private static double ComputeCameraHeightFromPose(double[] rvec, double[] tvec)
    {
        double[] r = RodriguesToMatrix(rvec);
        double cbz = -(r[2] * tvec[0] + r[5] * tvec[1] + r[8] * tvec[2]);
        return Math.Abs(cbz);
    }

    /// <summary>
    /// Verifies that the radial distortion curve r_d = r * (1 + k1*r^2 + k2*r^4 + k3*r^6)
    /// stays strictly positive and monotonically increasing across the full image frame
    /// so cv::undistort will not fold the image inside-out near corners.
    /// </summary>
    public static bool IsDistortionMonotonic(
        int imgW, int imgH, double fx, double fy, double cx, double cy,
        double k1, double k2, double k3 = 0)
    {
        if (imgW <= 0 || imgH <= 0 || fx <= 0 || fy <= 0) return false;

        double maxR2 = 0;
        double[] xs = { 0, imgW };
        double[] ys = { 0, imgH };
        foreach (double px in xs)
            foreach (double py in ys)
            {
                double xn = (px - cx) / fx;
                double yn = (py - cy) / fy;
                double r2 = xn * xn + yn * yn;
                if (r2 > maxR2) maxR2 = r2;
            }

        double rMax = Math.Sqrt(maxR2);
        const int steps = 64;
        for (int i = 0; i <= steps; i++)
        {
            double r = rMax * i / steps;
            double r2 = r * r;
            double r4 = r2 * r2;
            double r6 = r4 * r2;
            double radial = 1.0 + k1 * r2 + k2 * r4 + k3 * r6;
            double deriv = 1.0 + 3.0 * k1 * r2 + 5.0 * k2 * r4 + 7.0 * k3 * r6;
            if (radial <= 0.1 || deriv <= 0.1)
                return false;
        }
        return true;
    }

    private sealed class DetectedView
    {
        public PointF[] ImgPts = Array.Empty<PointF>();
        public PointF[] BoardPts = Array.Empty<PointF>();
        public int[] Ids = Array.Empty<int>();
        public int Width;
        public int Height;
        public PointF? MachinePos;
    }

    public CameraIntrinsics? CalibrateLens(List<Mat> images, IReadOnlyList<PointF?>? machinePositions = null)
    {
        if (images == null || images.Count < 6) return null;

        using var board = BoardConfig.CreateBoard();
        using var dict = BoardConfig.GetDictionary();
        var param = DetectorParameters.GetDefault();

        var views = new List<DetectedView>();
        for (int idx = 0; idx < images.Count; idx++)
        {
            var image = images[idx];
            if (image.IsEmpty) continue;
            using var grey = new Mat();
            if (image.NumberOfChannels > 1)
                CvInvoke.CvtColor(image, grey, ColorConversion.Bgr2Gray);
            else
                image.CopyTo(grey);

            using var corners = new VectorOfVectorOfPointF();
            using var ids = new VectorOfInt();
            using var rejected = new VectorOfVectorOfPointF();
            ArucoInvoke.DetectMarkers(grey, dict, corners, ids, param, rejected);

            if (ids.Size < 2) continue;

            using var charucoCorners = new VectorOfPointF();
            using var charucoIds = new VectorOfInt();
            ArucoInvoke.InterpolateCornersCharuco(corners, ids, grey, board, charucoCorners, charucoIds);

            if (charucoIds.Size < 4) continue;

            var idArr = charucoIds.ToArray();
            views.Add(new DetectedView
            {
                ImgPts = charucoCorners.ToArray(),
                BoardPts = GetBoardPoints(idArr),
                Ids = idArr,
                Width = image.Width,
                Height = image.Height,
                MachinePos = (machinePositions != null && idx < machinePositions.Count) ? machinePositions[idx] : null
            });
        }

        if (views.Count < 6) return null;

        if (AreViewsCoplanar(views))
        {
            var coplanar = CalibrateLensCoplanar(views, views[0].Width, views[0].Height, BoardConfig.SquareLengthMm);
            if (coplanar != null) return coplanar;
        }

        return CalibrateLens3D(views, board, images[0].Width, images[0].Height);
    }

    private bool AreViewsCoplanar(List<DetectedView> views)
    {
        int w0 = views[0].Width;
        int h0 = views[0].Height;
        foreach (var v in views)
            if (v.Width != w0 || v.Height != h0) return false;

        int cornersPerRow = BoardConfig.SquaresX - 1;
        if (cornersPerRow < 2) return false;

        var viewAngles = new List<double>();
        var viewScales = new List<double>();
        var trapRatios = new List<double>();
        double maxTrapRatio = 1.0;

        foreach (var v in views)
        {
            var idToIdx = new Dictionary<int, int>(v.Ids.Length);
            for (int i = 0; i < v.Ids.Length; i++)
                idToIdx[v.Ids[i]] = i;

            double sumCos = 0, sumSin = 0;
            double sumScale = 0;
            int pairCount = 0;

            for (int i = 0; i < v.Ids.Length; i++)
            {
                int id = v.Ids[i];
                int row = id / cornersPerRow;
                int col = id % cornersPerRow;

                if (col + 1 < cornersPerRow && idToIdx.TryGetValue(id + 1, out int rightIdx))
                {
                    double dx = v.ImgPts[rightIdx].X - v.ImgPts[i].X;
                    double dy = v.ImgPts[rightIdx].Y - v.ImgPts[i].Y;
                    double dImg = Math.Sqrt(dx * dx + dy * dy);
                    double dBoard = v.BoardPts[rightIdx].X - v.BoardPts[i].X;
                    if (dImg > 1e-3 && dBoard > 1e-3)
                    {
                        sumCos += dx / dImg;
                        sumSin += dy / dImg;
                        sumScale += dImg / dBoard;
                        pairCount++;
                    }
                }

                if (idToIdx.TryGetValue(id + cornersPerRow, out int downIdx))
                {
                    double dx = v.ImgPts[downIdx].X - v.ImgPts[i].X;
                    double dy = v.ImgPts[downIdx].Y - v.ImgPts[i].Y;
                    double dImg = Math.Sqrt(dx * dx + dy * dy);
                    double dBoard = v.BoardPts[downIdx].Y - v.BoardPts[i].Y;
                    if (dImg > 1e-3 && dBoard > 1e-3)
                    {
                        // +Y board axis is rotated +90 deg from +X in image coords.
                        sumCos += dy / dImg;
                        sumSin += -dx / dImg;
                        sumScale += dImg / dBoard;
                        pairCount++;
                    }
                }

                // Check 2x2 quad foreshortening (trapezoid ratio) if all 4 corners exist.
                if (col + 1 < cornersPerRow &&
                    idToIdx.TryGetValue(id + 1, out int tr) &&
                    idToIdx.TryGetValue(id + cornersPerRow, out int bl) &&
                    idToIdx.TryGetValue(id + cornersPerRow + 1, out int br))
                {
                    double topLen = Dist2D(v.ImgPts[i], v.ImgPts[tr]);
                    double botLen = Dist2D(v.ImgPts[bl], v.ImgPts[br]);
                    double leftLen = Dist2D(v.ImgPts[i], v.ImgPts[bl]);
                    double rightLen = Dist2D(v.ImgPts[tr], v.ImgPts[br]);
                    if (topLen > 1 && botLen > 1)
                    {
                        double r = Math.Max(topLen, botLen) / Math.Min(topLen, botLen);
                        trapRatios.Add(r);
                        maxTrapRatio = Math.Max(maxTrapRatio, r);
                    }
                    if (leftLen > 1 && rightLen > 1)
                    {
                        double r = Math.Max(leftLen, rightLen) / Math.Min(leftLen, rightLen);
                        trapRatios.Add(r);
                        maxTrapRatio = Math.Max(maxTrapRatio, r);
                    }
                }
            }

            if (pairCount == 0) return false;
            viewAngles.Add(Math.Atan2(sumSin, sumCos));
            viewScales.Add(sumScale / pairCount);
        }

        // Angular spread around the circular mean.
        double mCos = 0, mSin = 0;
        foreach (double a in viewAngles) { mCos += Math.Cos(a); mSin += Math.Sin(a); }
        double meanAngle = Math.Atan2(mSin, mCos);
        double maxAngDiff = 0;
        foreach (double a in viewAngles)
        {
            double diff = Math.Abs(Math.Atan2(Math.Sin(a - meanAngle), Math.Cos(a - meanAngle)));
            if (diff > maxAngDiff) maxAngDiff = diff;
        }

        double minScale = viewScales.Min();
        double maxScale = viewScales.Max();
        double scaleRatio = minScale > 1e-6 ? maxScale / minScale : double.MaxValue;

        double medianTrapRatio = 1.0;
        if (trapRatios.Count > 0)
        {
            trapRatios.Sort();
            medianTrapRatio = trapRatios[trapRatios.Count / 2];
        }

        return maxAngDiff < (10.0 * Math.PI / 180.0)
            && scaleRatio < 1.4
            && medianTrapRatio < 1.15
            && maxTrapRatio < 1.35;
    }

    private static double Dist2D(PointF a, PointF b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static CameraIntrinsics? CalibrateLensCoplanar(
        List<DetectedView> views, int imgW, int imgH, float boardSquareLengthMm)
    {
        int nViews = views.Count;
        double fBase = Math.Max(imgW, imgH);

        // Estimate initial linear scale and orientation from observed board/image pairs.
        double sumS = 0;
        int cntS = 0;
        double cSum = 0, sSum = 0;
        foreach (var v in views)
        {
            for (int i = 0; i < v.BoardPts.Length; i++)
            {
                for (int j = i + 1; j < v.BoardPts.Length; j++)
                {
                    double dbx = v.BoardPts[j].X - v.BoardPts[i].X;
                    double dby = v.BoardPts[j].Y - v.BoardPts[i].Y;
                    double dix = v.ImgPts[j].X - v.ImgPts[i].X;
                    double diy = v.ImgPts[j].Y - v.ImgPts[i].Y;
                    double bn = Math.Sqrt(dbx * dbx + dby * dby);
                    double in_ = Math.Sqrt(dix * dix + diy * diy);
                    if (bn > 1e-3 && in_ > 1e-3)
                    {
                        sumS += in_ / bn;
                        cntS++;
                        cSum += (dbx * dix + dby * diy) / (bn * in_);
                        sSum += (dbx * diy - dby * dix) / (bn * in_);
                    }
                }
            }
        }

        double s0 = cntS > 0 ? sumS / cntS : 10.0;
        double mag = Math.Sqrt(cSum * cSum + sSum * sSum);
        double cosT = mag > 1e-6 ? cSum / mag : 1.0;
        double sinT = mag > 1e-6 ? sSum / mag : 0.0;

        double[] p1 = new double[7 + 2 * nViews];
        p1[0] = s0 * cosT; p1[1] = -s0 * sinT;
        p1[2] = s0 * sinT; p1[3] = s0 * cosT;
        p1[4] = imgW / 2.0;
        p1[5] = imgH / 2.0;
        p1[6] = 0.0;

        for (int v = 0; v < nViews; v++)
        {
            var dv = views[v];
            double mx = 0, my = 0;
            for (int i = 0; i < dv.BoardPts.Length; i++)
            {
                mx += dv.ImgPts[i].X - (p1[0] * dv.BoardPts[i].X + p1[1] * dv.BoardPts[i].Y);
                my += dv.ImgPts[i].Y - (p1[2] * dv.BoardPts[i].X + p1[3] * dv.BoardPts[i].Y);
            }
            p1[7 + 2 * v] = mx / dv.BoardPts.Length;
            p1[7 + 2 * v + 1] = my / dv.BoardPts.Length;
        }

        var sol1 = SolveCoplanarLM(views, imgW, imgH, fBase, p1, fitK2: false);
        if (sol1 == null) return null;

        var weights = ComputeRobustCornerWeights(views, sol1.Value.Params, fBase, fitK2: false, out bool hasOutliers);
        if (hasOutliers && weights != null)
        {
            var sol1Robust = SolveCoplanarLM(views, imgW, imgH, fBase, sol1.Value.Params, fitK2: false, cornerWeights: weights);
            if (sol1Robust != null)
            {
                sol1 = sol1Robust;
                weights = ComputeRobustCornerWeights(views, sol1.Value.Params, fBase, fitK2: false, out _);
            }
        }

        var (bestParams, rmse1, fx1, fy1, maxR2) = sol1.Value;
        double[] acceptedParams = bestParams;
        bool usedK2 = false;
        double cxBest = bestParams[4], cyBest = bestParams[5];
        double k1Best = bestParams[6], k2Best = 0.0;
        double rmseBest = rmse1;

        // Only fit k2 when corners reach meaningful normalized radius and k2 genuinely improves fit.
        if (maxR2 >= 0.16)
        {
            double[] p2 = new double[8 + 2 * nViews];
            Array.Copy(bestParams, 0, p2, 0, 7);
            p2[7] = 0.0;
            Array.Copy(bestParams, 7, p2, 8, 2 * nViews);

            var sol2 = SolveCoplanarLM(views, imgW, imgH, fBase, p2, fitK2: true, cornerWeights: weights);
            if (sol2 != null)
            {
                var (prm2, rmse2, fx2, fy2, _) = sol2.Value;
                if (rmse2 < rmse1 * 0.90 &&
                    (rmse1 - rmse2) > 0.05 &&
                    Math.Abs(prm2[7]) <= 2.0 &&
                    IsDistortionMonotonic(imgW, imgH, fx2, fy2, prm2[4], prm2[5], prm2[6], prm2[7]))
                {
                    acceptedParams = prm2;
                    usedK2 = true;
                    fx1 = fx2;
                    fy1 = fy2;
                    cxBest = prm2[4];
                    cyBest = prm2[5];
                    k1Best = prm2[6];
                    k2Best = prm2[7];
                    rmseBest = rmse2;
                }
            }
        }

        if (!IsDistortionMonotonic(imgW, imgH, fx1, fy1, cxBest, cyBest, k1Best, k2Best))
            return null;

        int nGlobal = usedK2 ? 8 : 7;
        double boardSx = Math.Sqrt(acceptedParams[0] * acceptedParams[0] + acceptedParams[1] * acceptedParams[1]);
        double calibratedHeightMm = boardSx > 1e-6 ? fx1 / boardSx : 0;
        double measuredSquareLengthMm = 0;

        if (TryEstimateMachineScale(views, acceptedParams, nGlobal, out double suMachine, out _))
        {
            calibratedHeightMm = fx1 / suMachine;
            if (boardSquareLengthMm > 0 && boardSx > 1e-6)
                measuredSquareLengthMm = boardSquareLengthMm * (boardSx / suMachine);
        }

        return new CameraIntrinsics
        {
            CameraMatrix = new[] { fx1, 0, cxBest, 0, fy1, cyBest, 0, 0, 1 },
            DistCoeffs = new[] { k1Best, k2Best, 0, 0, 0 },
            ReprojectionError = rmseBest,
            UsedViewCount = nViews,
            CalibratedImageWidth = imgW,
            CalibratedImageHeight = imgH,
            CalibratedHeightMm = calibratedHeightMm,
            IsCoplanarCalibration = true,
            MeasuredSquareLengthMm = measuredSquareLengthMm
        };
    }

    private static bool TryEstimateMachineScale(
        List<DetectedView> views, double[] prm, int nGlobal,
        out double suMachine, out double svMachine)
    {
        suMachine = 0;
        svMachine = 0;

        var samples = new List<(double hx, double hy, double tx, double ty)>();
        for (int v = 0; v < views.Count; v++)
        {
            if (views[v].MachinePos is { } pos)
            {
                samples.Add((pos.X, pos.Y, prm[nGlobal + 2 * v], prm[nGlobal + 2 * v + 1]));
            }
        }

        int count = samples.Count;
        if (count < 2) return false;

        double mx = 0, my = 0, mtx = 0, mty = 0;
        foreach (var s in samples)
        {
            mx += s.hx; my += s.hy;
            mtx += s.tx; mty += s.ty;
        }
        mx /= count; my /= count;
        mtx /= count; mty /= count;

        double sxx = 0, sxy = 0, syy = 0;
        double rxx = 0, rxy = 0, ryx = 0, ryy = 0;
        foreach (var s in samples)
        {
            double dhx = s.hx - mx, dhy = s.hy - my;
            double dtx = s.tx - mtx, dty = s.ty - mty;
            sxx += dhx * dhx;
            sxy += dhx * dhy;
            syy += dhy * dhy;
            rxx += dtx * dhx;
            rxy += dtx * dhy;
            ryx += dty * dhx;
            ryy += dty * dhy;
        }

        double det = sxx * syy - sxy * sxy;
        if (count >= 3 && sxx > 10.0 && syy > 10.0 && det > 10.0)
        {
            double m00 = (rxx * syy - rxy * sxy) / det;
            double m01 = (rxy * sxx - rxx * sxy) / det;
            double m10 = (ryx * syy - ryy * sxy) / det;
            double m11 = (ryy * sxx - ryx * sxy) / det;

            double sumSqErr = 0;
            foreach (var s in samples)
            {
                double dhx = s.hx - mx, dhy = s.hy - my;
                double dtx = s.tx - mtx, dty = s.ty - mty;
                double ex = dtx - (m00 * dhx + m01 * dhy);
                double ey = dty - (m10 * dhx + m11 * dhy);
                sumSqErr += ex * ex + ey * ey;
            }
            double fitRms = Math.Sqrt(sumSqErr / count);
            if (fitRms >= 3.0) return false;

            double su = Math.Sqrt(m00 * m00 + m01 * m01);
            double sv = Math.Sqrt(m10 * m10 + m11 * m11);
            double mDet = Math.Abs(m00 * m11 - m01 * m10);
            if (su > 0.5 && sv > 0.5 && mDet / (su * sv) > 0.85)
            {
                suMachine = su;
                svMachine = sv;
                return true;
            }
            return false;
        }

        if (sxx + syy >= 100.0)
        {
            double angle = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
            double ux = Math.Cos(angle), uy = Math.Sin(angle);
            double denom = 0, mxNum = 0, myNum = 0;
            foreach (var s in samples)
            {
                double dh = (s.hx - mx) * ux + (s.hy - my) * uy;
                double dtx = s.tx - mtx, dty = s.ty - mty;
                denom += dh * dh;
                mxNum += dtx * dh;
                myNum += dty * dh;
            }
            if (denom < 100.0) return false;

            double mx1 = mxNum / denom, my1 = myNum / denom;
            double sumSqErr = 0;
            foreach (var s in samples)
            {
                double dh = (s.hx - mx) * ux + (s.hy - my) * uy;
                double ex = (s.tx - mtx) - mx1 * dh;
                double ey = (s.ty - mty) - my1 * dh;
                sumSqErr += ex * ex + ey * ey;
            }
            double fitRms = Math.Sqrt(sumSqErr / count);
            if (fitRms >= 3.0) return false;

            double s1 = Math.Sqrt(mx1 * mx1 + my1 * my1);
            if (s1 > 0.5)
            {
                suMachine = s1;
                svMachine = s1;
                return true;
            }
        }

        return false;
    }

    private static double[][]? ComputeRobustCornerWeights(
        List<DetectedView> views, double[] prm, double fBase, bool fitK2, out bool hasOutliers)
    {
        hasOutliers = false;
        int nGlobal = fitK2 ? 8 : 7;
        int nViews = views.Count;
        double sx = Math.Sqrt(prm[0] * prm[0] + prm[1] * prm[1]);
        double sy = Math.Sqrt(prm[2] * prm[2] + prm[3] * prm[3]);
        double fx = fBase;
        double fy = sx > 1e-6 ? fBase * (sy / sx) : fBase;
        double cx = prm[4], cy = prm[5], k1 = prm[6], k2 = fitK2 ? prm[7] : 0.0;

        var residuals = new double[nViews][];
        var allR = new List<double>();
        for (int v = 0; v < nViews; v++)
        {
            var dv = views[v];
            double tx = prm[nGlobal + 2 * v], ty = prm[nGlobal + 2 * v + 1];
            var viewR = new double[dv.BoardPts.Length];
            for (int i = 0; i < dv.BoardPts.Length; i++)
            {
                double uu = prm[0] * dv.BoardPts[i].X + prm[1] * dv.BoardPts[i].Y + tx;
                double vu = prm[2] * dv.BoardPts[i].X + prm[3] * dv.BoardPts[i].Y + ty;
                double xn = (uu - cx) / fx;
                double yn = (vu - cy) / fy;
                double r2 = xn * xn + yn * yn;
                double rad = 1.0 + k1 * r2 + k2 * r2 * r2;
                double ex = cx + fx * xn * rad - dv.ImgPts[i].X;
                double ey = cy + fy * yn * rad - dv.ImgPts[i].Y;
                double r = Math.Sqrt(ex * ex + ey * ey);
                viewR[i] = r;
                allR.Add(r);
            }
            residuals[v] = viewR;
        }

        if (allR.Count == 0) return null;
        allR.Sort();
        double medianR = allR[allR.Count / 2];
        double sigma = Math.Max(0.4, 1.4826 * medianR);
        double huberCut = 2.5 * sigma;
        double rejectCut = 5.0 * sigma;

        var weights = new double[nViews][];
        int activeViews = 0;
        int activeCorners = 0;
        for (int v = 0; v < nViews; v++)
        {
            var viewR = residuals[v];
            var viewW = new double[viewR.Length];
            int viewActive = 0;
            for (int i = 0; i < viewR.Length; i++)
            {
                double r = viewR[i];
                if (r <= huberCut)
                {
                    viewW[i] = 1.0;
                    viewActive++;
                }
                else if (r <= rejectCut)
                {
                    viewW[i] = huberCut / r;
                    hasOutliers = true;
                    viewActive++;
                }
                else
                {
                    viewW[i] = 0.0;
                    hasOutliers = true;
                }
            }
            if (viewActive >= 2) activeViews++;
            activeCorners += viewActive;
            weights[v] = viewW;
        }

        if (activeViews < 6 || activeCorners * 2 < allR.Count)
        {
            hasOutliers = false;
            return null;
        }

        return weights;
    }

    private static (double[] Params, double Rmse, double Fx, double Fy, double MaxR2)? SolveCoplanarLM(
        List<DetectedView> views, int imgW, int imgH, double fBase, double[] initParams, bool fitK2,
        double[][]? cornerWeights = null)
    {
        int nGlobal = fitK2 ? 8 : 7;
        int nViews = views.Count;
        int nParams = nGlobal + 2 * nViews;
        double[] p = (double[])initParams.Clone();

        const double ppRegWeight = 1e-4;
        double halfW = imgW / 2.0, halfH = imgH / 2.0;

        static void GetFxFy(double[] prm, double fB, out double fx, out double fy)
        {
            double sx = Math.Sqrt(prm[0] * prm[0] + prm[1] * prm[1]);
            double sy = Math.Sqrt(prm[2] * prm[2] + prm[3] * prm[3]);
            fx = fB;
            fy = sx > 1e-6 ? fB * (sy / sx) : fB;
        }

        (double totalCost, double pixelCost, double wPts, double maxR2) EvalCost(double[] prm)
        {
            GetFxFy(prm, fBase, out double fx, out double fy);
            double cx = prm[4], cy = prm[5], k1 = prm[6], k2 = fitK2 ? prm[7] : 0.0;
            double pixCost = 0;
            double wPts = 0;
            double mR2 = 0;
            for (int v = 0; v < nViews; v++)
            {
                var dv = views[v];
                double tx = prm[nGlobal + 2 * v], ty = prm[nGlobal + 2 * v + 1];
                for (int i = 0; i < dv.BoardPts.Length; i++)
                {
                    double w = cornerWeights != null ? cornerWeights[v][i] : 1.0;
                    if (w <= 0) continue;
                    double uu = prm[0] * dv.BoardPts[i].X + prm[1] * dv.BoardPts[i].Y + tx;
                    double vu = prm[2] * dv.BoardPts[i].X + prm[3] * dv.BoardPts[i].Y + ty;
                    double xn = (uu - cx) / fx;
                    double yn = (vu - cy) / fy;
                    double r2 = xn * xn + yn * yn;
                    if (r2 > mR2) mR2 = r2;
                    double rad = 1.0 + k1 * r2 + k2 * r2 * r2;
                    double ex = cx + fx * xn * rad - dv.ImgPts[i].X;
                    double ey = cy + fy * yn * rad - dv.ImgPts[i].Y;
                    pixCost += w * (ex * ex + ey * ey);
                    wPts += w;
                }
            }
            double reg = ppRegWeight * ((cx - halfW) * (cx - halfW) + (cy - halfH) * (cy - halfH));
            return (pixCost + reg, pixCost, wPts, mR2);
        }

        double lambda = 1e-3;
        var eval0 = EvalCost(p);
        double curCost = eval0.totalCost;
        double[] JtJ = new double[nParams * nParams];
        double[] Jtr = new double[nParams];
        double[] dp = new double[nParams];
        double[] pTry = new double[nParams];
        double[] pPlus = new double[nParams];
        double[] pMinus = new double[nParams];
        double[] jx = new double[nGlobal + 2];
        double[] jy = new double[nGlobal + 2];
        int[] idx = new int[nGlobal + 2];
        for (int g = 0; g < nGlobal; g++) idx[g] = g;

        for (int iter = 0; iter < 50; iter++)
        {
            Array.Clear(JtJ, 0, JtJ.Length);
            Array.Clear(Jtr, 0, Jtr.Length);

            GetFxFy(p, fBase, out double fx, out double fy);
            double cx = p[4], cy = p[5], k1 = p[6], k2 = fitK2 ? p[7] : 0.0;

            // Precompute fx/fy for central-difference global derivatives so dfy/da is exact.
            double[] gDelta = new double[nGlobal];
            double[] fxPlus = new double[nGlobal], fyPlus = new double[nGlobal];
            double[] fxMinus = new double[nGlobal], fyMinus = new double[nGlobal];
            for (int g = 0; g < nGlobal; g++)
            {
                gDelta[g] = (g == 4 || g == 5) ? 1e-3 : 1e-6;
                Array.Copy(p, pPlus, nGlobal);
                Array.Copy(p, pMinus, nGlobal);
                pPlus[g] += gDelta[g];
                pMinus[g] -= gDelta[g];
                GetFxFy(pPlus, fBase, out fxPlus[g], out fyPlus[g]);
                GetFxFy(pMinus, fBase, out fxMinus[g], out fyMinus[g]);
            }

            for (int v = 0; v < nViews; v++)
            {
                var dv = views[v];
                int tvIdx = nGlobal + 2 * v;
                idx[nGlobal] = tvIdx;
                idx[nGlobal + 1] = tvIdx + 1;
                double tx = p[tvIdx], ty = p[tvIdx + 1];

                for (int i = 0; i < dv.BoardPts.Length; i++)
                {
                    double w = cornerWeights != null ? cornerWeights[v][i] : 1.0;
                    if (w <= 0) continue;

                    double bx = dv.BoardPts[i].X, by = dv.BoardPts[i].Y;
                    double uu = p[0] * bx + p[1] * by + tx;
                    double vu = p[2] * bx + p[3] * by + ty;
                    double xn = (uu - cx) / fx;
                    double yn = (vu - cy) / fy;
                    double r2 = xn * xn + yn * yn;
                    double rad = 1.0 + k1 * r2 + k2 * r2 * r2;
                    double drad_dr2 = k1 + 2.0 * k2 * r2;
                    double ex = cx + fx * xn * rad - dv.ImgPts[i].X;
                    double ey = cy + fy * yn * rad - dv.ImgPts[i].Y;

                    for (int g = 0; g < nGlobal; g++)
                    {
                        double d = gDelta[g];
                        double a0 = g == 0 ? p[0] + d : p[0];
                        double a1 = g == 1 ? p[1] + d : p[1];
                        double a2 = g == 2 ? p[2] + d : p[2];
                        double a3 = g == 3 ? p[3] + d : p[3];
                        double cxp = g == 4 ? cx + d : cx;
                        double cyp = g == 5 ? cy + d : cy;
                        double k1p = g == 6 ? k1 + d : k1;
                        double k2p = g == 7 ? k2 + d : k2;
                        double uup = a0 * bx + a1 * by + tx;
                        double vup = a2 * bx + a3 * by + ty;
                        double xnp = (uup - cxp) / fxPlus[g];
                        double ynp = (vup - cyp) / fyPlus[g];
                        double r2p = xnp * xnp + ynp * ynp;
                        double radp = 1.0 + k1p * r2p + k2p * r2p * r2p;
                        double udp = cxp + fxPlus[g] * xnp * radp;
                        double vdp = cyp + fyPlus[g] * ynp * radp;

                        double b0 = g == 0 ? p[0] - d : p[0];
                        double b1 = g == 1 ? p[1] - d : p[1];
                        double b2 = g == 2 ? p[2] - d : p[2];
                        double b3 = g == 3 ? p[3] - d : p[3];
                        double cxm = g == 4 ? cx - d : cx;
                        double cym = g == 5 ? cy - d : cy;
                        double k1m = g == 6 ? k1 - d : k1;
                        double k2m = g == 7 ? k2 - d : k2;
                        double uum = b0 * bx + b1 * by + tx;
                        double vum = b2 * bx + b3 * by + ty;
                        double xnm = (uum - cxm) / fxMinus[g];
                        double ynm = (vum - cym) / fyMinus[g];
                        double r2m = xnm * xnm + ynm * ynm;
                        double radm = 1.0 + k1m * r2m + k2m * r2m * r2m;
                        double udm = cxm + fxMinus[g] * xnm * radm;
                        double vdm = cym + fyMinus[g] * ynm * radm;

                        jx[g] = (udp - udm) / (2.0 * d);
                        jy[g] = (vdp - vdm) / (2.0 * d);
                    }

                    jx[nGlobal] = rad + 2.0 * xn * xn * drad_dr2;
                    jx[nGlobal + 1] = 2.0 * (fx / fy) * xn * yn * drad_dr2;
                    jy[nGlobal] = 2.0 * (fy / fx) * xn * yn * drad_dr2;
                    jy[nGlobal + 1] = rad + 2.0 * yn * yn * drad_dr2;

                    int m = nGlobal + 2;
                    for (int a = 0; a < m; a++)
                    {
                        int ia = idx[a];
                        Jtr[ia] += w * (jx[a] * ex + jy[a] * ey);
                        for (int b = a; b < m; b++)
                        {
                            int ib = idx[b];
                            double val = w * (jx[a] * jx[b] + jy[a] * jy[b]);
                            JtJ[ia * nParams + ib] += val;
                            if (a != b) JtJ[ib * nParams + ia] += val;
                        }
                    }
                }
            }

            JtJ[4 * nParams + 4] += ppRegWeight;
            Jtr[4] += ppRegWeight * (cx - halfW);
            JtJ[5 * nParams + 5] += ppRegWeight;
            Jtr[5] += ppRegWeight * (cy - halfH);

            double[,] A = new double[nParams, nParams];
            double[] rhs = new double[nParams];
            for (int r = 0; r < nParams; r++)
            {
                rhs[r] = -Jtr[r];
                for (int c = 0; c < nParams; c++)
                    A[r, c] = JtJ[r * nParams + c];
                A[r, r] += lambda * Math.Max(A[r, r], 1.0);
            }

            if (!SolveLinearSystem(A, rhs, dp))
            {
                lambda *= 10.0;
                continue;
            }

            for (int k = 0; k < nParams; k++) pTry[k] = p[k] + dp[k];
            var evalTry = EvalCost(pTry);
            if (evalTry.totalCost < curCost)
            {
                Array.Copy(pTry, p, nParams);
                double rel = (curCost - evalTry.totalCost) / Math.Max(curCost, 1e-12);
                curCost = evalTry.totalCost;
                lambda = Math.Max(lambda * 0.3, 1e-9);
                if (rel < 1e-9) break;
            }
            else
            {
                lambda *= 5.0;
                if (lambda > 1e12) break;
            }
        }

        var finalEval = EvalCost(p);
        GetFxFy(p, fBase, out double fxF, out double fyF);
        double rmse = Math.Sqrt(finalEval.pixelCost / Math.Max(1e-6, finalEval.wPts));
        if (double.IsNaN(rmse) || double.IsInfinity(rmse)) return null;
        return (p, rmse, fxF, fyF, finalEval.maxR2);
    }

    private static bool SolveLinearSystem(double[,] A, double[] b, double[] x)
    {
        int n = b.Length;
        double[,] M = (double[,])A.Clone();
        double[] r = (double[])b.Clone();
        for (int i = 0; i < n; i++)
        {
            int piv = i;
            double maxV = Math.Abs(M[i, i]);
            for (int j = i + 1; j < n; j++)
            {
                if (Math.Abs(M[j, i]) > maxV)
                {
                    maxV = Math.Abs(M[j, i]);
                    piv = j;
                }
            }
            if (maxV < 1e-15) return false;
            if (piv != i)
            {
                for (int k = i; k < n; k++)
                {
                    double t = M[i, k];
                    M[i, k] = M[piv, k];
                    M[piv, k] = t;
                }
                double tr = r[i];
                r[i] = r[piv];
                r[piv] = tr;
            }
            double diag = M[i, i];
            for (int j = i + 1; j < n; j++)
            {
                double f = M[j, i] / diag;
                for (int k = i + 1; k < n; k++)
                    M[j, k] -= f * M[i, k];
                r[j] -= f * r[i];
            }
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double s = r[i];
            for (int k = i + 1; k < n; k++)
                s -= M[i, k] * x[k];
            x[i] = s / M[i, i];
        }
        return true;
    }

    private static CameraIntrinsics? CalibrateLens3D(
        List<DetectedView> views, CharucoBoard board, int imgW, int imgH)
    {
        using var allCharucoCorners = new VectorOfVectorOfPointF();
        using var allCharucoIds = new VectorOfVectorOfInt();
        int validCount = 0;

        foreach (var v in views)
        {
            if (v.Ids.Length < 6) continue;
            using var cc = new VectorOfPointF(v.ImgPts);
            using var ci = new VectorOfInt(v.Ids);
            allCharucoCorners.Push(cc);
            allCharucoIds.Push(ci);
            validCount++;
        }

        if (validCount < 6) return null;

        var imgSize = new System.Drawing.Size(imgW, imgH);
        double fInit = Math.Max(imgW, imgH);

        CameraIntrinsics? RunOpenCv(CalibType flags)
        {
            using var cameraMatrix = MatFromArray(new double[] {
                fInit, 0, imgW / 2.0,
                0, fInit, imgH / 2.0,
                0, 0, 1
            }, 3, 3);
            using var distCoeffs = MatFromArray(new double[5], 5, 1);
            using var rvecs = new VectorOfMat();
            using var tvecs = new VectorOfMat();

            double rmse;
            try
            {
                rmse = ArucoInvoke.CalibrateCameraCharuco(
                    allCharucoCorners, allCharucoIds, board, imgSize,
                    cameraMatrix, distCoeffs, rvecs, tvecs,
                    flags, new MCvTermCriteria(30, 0.001));
            }
            catch
            {
                return null;
            }

            double[] cm = new double[9];
            double[] dc = new double[5];
            Marshal.Copy(cameraMatrix.DataPointer, cm, 0, 9);
            Marshal.Copy(distCoeffs.DataPointer, dc, 0, Math.Min(5, distCoeffs.Rows * distCoeffs.Cols));

            if (double.IsNaN(rmse) || double.IsInfinity(rmse)) return null;

            var heights = new List<double>();
            int poseCount = Math.Min(rvecs.Size, tvecs.Size);
            for (int i = 0; i < poseCount; i++)
            {
                double hMm = ComputeCameraHeightFromPose(ExtractVec3(rvecs[i]), ExtractVec3(tvecs[i]));
                if (hMm > 0 && !double.IsNaN(hMm) && !double.IsInfinity(hMm))
                    heights.Add(hMm);
            }
            double medianHeightMm = 0;
            if (heights.Count > 0)
            {
                heights.Sort();
                medianHeightMm = heights[heights.Count / 2];
            }

            return new CameraIntrinsics
            {
                CameraMatrix = cm,
                DistCoeffs = dc,
                ReprojectionError = rmse,
                UsedViewCount = validCount,
                CalibratedImageWidth = imgW,
                CalibratedImageHeight = imgH,
                CalibratedHeightMm = medianHeightMm,
                IsCoplanarCalibration = false
            };
        }

        var baseFlags = CalibType.UseIntrinsicGuess | CalibType.FixK3 | CalibType.ZeroTangentDist;
        var res = RunOpenCv(baseFlags);
        if (res != null &&
            Math.Abs(res.DistCoeffs[0]) <= 5.0 &&
            Math.Abs(res.DistCoeffs[1]) <= 5.0 &&
            IsDistortionMonotonic(imgW, imgH, res.CameraMatrix[0], res.CameraMatrix[4],
                res.CameraMatrix[2], res.CameraMatrix[5], res.DistCoeffs[0], res.DistCoeffs[1]))
        {
            return res;
        }

        var fallback = RunOpenCv(baseFlags | CalibType.FixK2);
        return fallback ?? res;
    }

    public (double[] rvec, double[] tvec, double reprojError)? SolveCameraPose(
        Mat image, CameraIntrinsics intrinsics)
    {
        if (!intrinsics.IsValid || image.IsEmpty) return null;

        using var detection = DetectBoard(image);
        if (!detection.Detected) return null;

        int cornerCount = detection.CharucoIds!.Size;
        if (cornerCount < 6) return null;

        using var board = BoardConfig.CreateBoard();
        using var cm = MatFromArray(intrinsics.CameraMatrix, 3, 3);
        using var dc = MatFromArray(intrinsics.DistCoeffs, 5, 1);
        using var rvecMat = new Mat();
        using var tvecMat = new Mat();

        bool ok;
        try
        {
            ok = ArucoInvoke.EstimatePoseCharucoBoard(
                detection.CharucoCorners!, detection.CharucoIds, board, cm, dc, rvecMat, tvecMat, false);
        }
        catch
        {
            return null;
        }
        if (!ok) return null;

        double[] rvec = new double[3], tvec = new double[3];
        Marshal.Copy(rvecMat.DataPointer, rvec, 0, 3);
        Marshal.Copy(tvecMat.DataPointer, tvec, 0, 3);

        double reproj = ComputeCharucoReprojectionError(detection, rvec, tvec, cm, dc);
        return (rvec, tvec, reproj);
    }

    public (double[]? homography, double[]? rvec, double[]? tvec, double reprojError)?
        ComputeWorkAreaHomographyWithPose(
        Mat image, CameraIntrinsics intrinsics,
        float boardWorldX, float boardWorldY, float boardWorldRotationDeg)
    {
        var pose = SolveCameraPose(image, intrinsics);
        if (pose == null) return null;
        var (rvec, tvec, reproj) = pose.Value;

        var h = ComputeHomographyFromPose(rvec, tvec, intrinsics, boardWorldX, boardWorldY, boardWorldRotationDeg);
        return (h, rvec, tvec, reproj);
    }

    public double[]? ComputeWorkAreaHomography(
        Mat image, CameraIntrinsics intrinsics,
        float boardWorldX, float boardWorldY, float boardWorldRotationDeg)
    {
        return ComputeWorkAreaHomographyWithPose(image, intrinsics, boardWorldX, boardWorldY, boardWorldRotationDeg)?.homography;
    }

    private double[]? ComputeHomographyFromPose(
        double[] rvec, double[] tvec, CameraIntrinsics intrinsics,
        float boardWorldX, float boardWorldY, float boardWorldRotationDeg)
    {

        using var rvecMat = MatFromArray(rvec, 3, 1);
        using var tvecMat = MatFromArray(tvec, 3, 1);
        using var rotMat = new Mat();
        CvInvoke.Rodrigues(rvecMat, rotMat);

        double[] R = new double[9];
        Marshal.Copy(rotMat.DataPointer, R, 0, 9);

        double fx = intrinsics.CameraMatrix[0];
        double fy = intrinsics.CameraMatrix[4];
        double cx = intrinsics.CameraMatrix[2];
        double cy = intrinsics.CameraMatrix[5];

        var H = new double[9];
        H[0] = fx * R[0] + cx * R[6]; H[1] = fx * R[1] + cx * R[7]; H[2] = fx * tvec[0] + cx * tvec[2];
        H[3] = fy * R[3] + cy * R[6]; H[4] = fy * R[4] + cy * R[7]; H[5] = fy * tvec[1] + cy * tvec[2];
        H[6] = R[6]; H[7] = R[7]; H[8] = tvec[2];

        double boardH = BoardConfig.SquaresY * BoardConfig.SquareLengthMm;
        double rad = boardWorldRotationDeg * Math.PI / 180.0;
        double cosR = Math.Cos(rad);
        double sinR = Math.Sin(rad);
        var Tw = new double[9];
        Tw[0] = cosR; Tw[1] = sinR;  Tw[2] = (double)boardWorldX - sinR * boardH;
        Tw[3] = sinR; Tw[4] = -cosR; Tw[5] = (double)boardWorldY + cosR * boardH;
        Tw[6] = 0;    Tw[7] = 0;     Tw[8] = 1;

        var invH = InvertMat3x3(H);
        return MultiplyMat(Tw, invH, 3);
    }

    public void UndistortImage(Mat src, Mat dst, CameraIntrinsics intrinsics)
    {
        if (!intrinsics.IsValid || src.IsEmpty) return;
        using var cm = MatFromArray(intrinsics.CameraMatrix, 3, 3);
        using var dc = MatFromArray(intrinsics.DistCoeffs, 5, 1);
        CvInvoke.Undistort(src, dst, cm, dc);
    }

    public Mat UndistortImage(Mat src, CameraIntrinsics intrinsics)
    {
        if (!intrinsics.IsValid || src.IsEmpty) return src.Clone();
        var dst = new Mat();
        UndistortImage(src, dst, intrinsics);
        return dst;
    }

    /// <summary>
    /// Returns a copy of the intrinsics scaled to a different image resolution
    /// (fx, fy, cx, cy scale proportionally; distortion coefficients are unchanged).
    /// Intrinsics calibrated at one resolution must be scaled before use with frames
    /// of another resolution, otherwise undistortion and FOV math are wrong.
    /// </summary>
    public static CameraIntrinsics ScaleIntrinsics(CameraIntrinsics src, int newWidth, int newHeight)
    {
        if (!src.IsValid || newWidth <= 0 || newHeight <= 0) return src;
        int oldW = src.CalibratedImageWidth > 0 ? src.CalibratedImageWidth : newWidth;
        int oldH = src.CalibratedImageHeight > 0 ? src.CalibratedImageHeight : newHeight;
        if (oldW == newWidth && oldH == newHeight) return src;

        double sx = (double)newWidth / oldW;
        double sy = (double)newHeight / oldH;
        var cm = (double[])src.CameraMatrix.Clone();
        cm[0] *= sx; cm[2] *= sx;
        cm[4] *= sy; cm[5] *= sy;

        return new CameraIntrinsics
        {
            CameraMatrix = cm,
            DistCoeffs = (double[])src.DistCoeffs.Clone(),
            ReprojectionError = src.ReprojectionError,
            UsedViewCount = src.UsedViewCount,
            CalibratedImageWidth = newWidth,
            CalibratedImageHeight = newHeight,
            CalibratedHeightMm = src.CalibratedHeightMm,
            IsCoplanarCalibration = src.IsCoplanarCalibration,
            MeasuredSquareLengthMm = src.MeasuredSquareLengthMm
        };
    }

    /// <summary>
    /// Computes the world FOV and principal-point offset for a head-mounted scan
    /// frame at the given height, using intrinsics scaled to the live frame size.
    /// fovW/fovH are the frame's size in the world (mm); shiftX/shiftY is where the
    /// frame center sits relative to the camera position (principal point offset).
    /// </summary>
    public static (float fovW, float fovH, float shiftX, float shiftY) ComputeScanGeometry(
        CameraIntrinsics intrinsics, float cameraHeightMm, int frameWidth, int frameHeight)
    {
        var scaled = ScaleIntrinsics(intrinsics, frameWidth, frameHeight);
        double fx = scaled.CameraMatrix[0];
        double fy = scaled.CameraMatrix[4];
        double cx = scaled.CameraMatrix[2];
        double cy = scaled.CameraMatrix[5];

        float fovW = (float)(frameWidth * cameraHeightMm / fx);
        float fovH = (float)(frameHeight * cameraHeightMm / fy);
        float shiftX = (float)((frameWidth / 2.0 - cx) * cameraHeightMm / fx);
        // Standard top-down camera: image +Y down maps to CNC -Y.
        float shiftY = (float)((cy - frameHeight / 2.0) * cameraHeightMm / fy);
        return (fovW, fovH, shiftX, shiftY);
    }

    /// <summary>
    /// Converts a captured scan frame to a 32bpp ARGB bitmap whose alpha is:
    /// - zero outside the valid interior region of the undistorted image (eroding the
    ///   black-interpolated border halo that appears when distortion pulls content inward), and
    /// - smoothly feathered inward from the valid boundary via a distance transform so
    ///   overlapping scan frames blend together without hard seams.
    /// </summary>
    public static Bitmap CreateScanFrame(Bitmap src, CameraIntrinsics? intrinsics, float featherFraction = 0.12f)
    {
        int w = src.Width, h = src.Height;
        var dst = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        byte[]? alphaMask = null;
        if (featherFraction > 0f)
        {
            alphaMask = GetFeatheredScanAlpha(w, h, intrinsics, featherFraction);
        }
        else if (intrinsics != null && intrinsics.IsValid)
        {
            alphaMask = GetUndistortValidity(w, h, intrinsics);
        }

        var srcData = src.LockBits(new Rectangle(0, 0, w, h),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, src.PixelFormat);
        var dstData = dst.LockBits(new Rectangle(0, 0, w, h),
            System.Drawing.Imaging.ImageLockMode.WriteOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int srcChannels = System.Drawing.Image.GetPixelFormatSize(src.PixelFormat) / 8;
            byte[] srcRow = new byte[w * srcChannels];
            byte[] dstRow = new byte[w * 4];

            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(srcData.Scan0 + y * srcData.Stride, srcRow, 0, srcRow.Length);
                int rowOff = y * w;
                for (int x = 0; x < w; x++)
                {
                    int soff = x * srcChannels;
                    byte b, g, r;
                    if (srcChannels >= 3)
                    {
                        b = srcRow[soff];
                        g = srcRow[soff + 1];
                        r = srcRow[soff + 2];
                    }
                    else
                    {
                        byte gray = srcRow[soff];
                        b = g = r = gray;
                    }

                    byte a = alphaMask != null ? alphaMask[rowOff + x] : (byte)255;
                    int doff = x * 4;
                    dstRow[doff] = b;
                    dstRow[doff + 1] = g;
                    dstRow[doff + 2] = r;
                    dstRow[doff + 3] = a;
                }
                Marshal.Copy(dstRow, 0, dstData.Scan0 + y * dstData.Stride, dstRow.Length);
            }
        }
        finally
        {
            src.UnlockBits(srcData);
            dst.UnlockBits(dstData);
        }
        return dst;
    }

    private static readonly object ValidityCacheLock = new();
    private static readonly Dictionary<(int W, int H, long Key), byte[]> ValidityCache = new();
    private static readonly Dictionary<(int W, int H, long Key, int FeatherBits), byte[]> FeatheredAlphaCache = new();

    private static long ComputeIntrinsicsKey(CameraIntrinsics? intrinsics)
    {
        if (intrinsics == null || !intrinsics.IsValid) return 0L;
        long key = 17;
        foreach (var v in intrinsics.CameraMatrix) key = key * 31 + BitConverter.DoubleToInt64Bits(v);
        foreach (var v in intrinsics.DistCoeffs) key = key * 31 + BitConverter.DoubleToInt64Bits(v);
        return key;
    }

    /// <summary>
    /// Per-pixel mask of the undistorted image: 255 strictly inside the valid source
    /// region (2 px eroded from image boundaries to drop the black interpolation halo),
    /// 0 outside. Computed once per (size, intrinsics) and cached.
    /// </summary>
    private static byte[] GetUndistortValidity(int w, int h, CameraIntrinsics intrinsics)
    {
        long key = ComputeIntrinsicsKey(intrinsics);

        lock (ValidityCacheLock)
        {
            if (ValidityCache.TryGetValue((w, h, key), out var cached)) return cached;
        }

        var mask = ComputeUndistortValidity(w, h, intrinsics);

        lock (ValidityCacheLock)
        {
            if (ValidityCache.Count > 16) ValidityCache.Clear();
            ValidityCache[(w, h, key)] = mask;
        }
        return mask;
    }

    private static byte[] GetFeatheredScanAlpha(int w, int h, CameraIntrinsics? intrinsics, float featherFraction)
    {
        long key = ComputeIntrinsicsKey(intrinsics);
        int featherBits = BitConverter.SingleToInt32Bits(featherFraction);

        lock (ValidityCacheLock)
        {
            if (FeatheredAlphaCache.TryGetValue((w, h, key, featherBits), out var cached)) return cached;
        }

        byte[]? validity = (intrinsics != null && intrinsics.IsValid)
            ? GetUndistortValidity(w, h, intrinsics)
            : null;

        var alpha = ComputeFeatheredScanAlpha(w, h, validity, featherFraction);

        lock (ValidityCacheLock)
        {
            if (FeatheredAlphaCache.Count > 16) FeatheredAlphaCache.Clear();
            FeatheredAlphaCache[(w, h, key, featherBits)] = alpha;
        }
        return alpha;
    }

    private static byte[] ComputeUndistortValidity(int w, int h, CameraIntrinsics intrinsics)
    {
        using var cm = MatFromArray(intrinsics.CameraMatrix, 3, 3);
        using var dc = MatFromArray(intrinsics.DistCoeffs, 5, 1);
        using var identity = MatFromArray(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, 3, 3);
        using var mapX = new Mat();
        using var mapY = new Mat();
        var size = new System.Drawing.Size(w, h);
        CvInvoke.InitUndistortRectifyMap(cm, dc, identity, cm, size, DepthType.Cv32F, 1, mapX, mapY);

        var bytes = new byte[w * h];
        float[] rowX = new float[w];
        float[] rowY = new float[w];
        float maxX = w - 3f;
        float maxY = h - 3f;

        for (int y = 0; y < h; y++)
        {
            Marshal.Copy(mapX.DataPointer + y * mapX.Step, rowX, 0, w);
            Marshal.Copy(mapY.DataPointer + y * mapY.Step, rowY, 0, w);
            int off = y * w;
            for (int x = 0; x < w; x++)
            {
                float sx = rowX[x];
                float sy = rowY[x];
                bytes[off + x] = (sx >= 2f && sx <= maxX && sy >= 2f && sy <= maxY) ? (byte)255 : (byte)0;
            }
        }
        return bytes;
    }

    private static byte[] ComputeFeatheredScanAlpha(int w, int h, byte[]? validity, float featherFraction)
    {
        using var mask = new Mat(h, w, DepthType.Cv8U, 1);
        if (validity != null)
        {
            byte[] row = new byte[w];
            for (int y = 0; y < h; y++)
            {
                Buffer.BlockCopy(validity, y * w, row, 0, w);
                if (y == 0 || y == h - 1)
                    Array.Clear(row, 0, w);
                else
                {
                    row[0] = 0;
                    row[w - 1] = 0;
                }
                Marshal.Copy(row, 0, mask.DataPointer + y * mask.Step, w);
            }
        }
        else
        {
            mask.SetTo(new MCvScalar(255));
            byte[] zeros = new byte[w];
            Marshal.Copy(zeros, 0, mask.DataPointer, w);
            if (h > 1) Marshal.Copy(zeros, 0, mask.DataPointer + (h - 1) * mask.Step, w);
            for (int y = 0; y < h; y++)
            {
                Marshal.WriteByte(mask.DataPointer + y * mask.Step, 0);
                if (w > 1) Marshal.WriteByte(mask.DataPointer + y * mask.Step + (w - 1), 0);
            }
        }

        using var dist = new Mat();
        CvInvoke.DistanceTransform(mask, dist, null, DistType.L2, 3, DistLabelType.CComp);

        float featherPx = Math.Max(1f, Math.Min(w, h) * featherFraction);
        var alpha = new byte[w * h];
        float[] distRow = new float[w];
        for (int y = 0; y < h; y++)
        {
            Marshal.Copy(dist.DataPointer + y * dist.Step, distRow, 0, w);
            int off = y * w;
            for (int x = 0; x < w; x++)
            {
                float t = Math.Clamp(distRow[x] / featherPx, 0f, 1f);
                float smooth = t * t * (3f - 2f * t);
                alpha[off + x] = (byte)(smooth * 255f);
            }
        }
        return alpha;
    }

    /// <summary>
    /// Returns the valid horizontal and vertical fraction of the undistorted frame
    /// along its midlines, clamped to [0.5, 1.0]. Under pincushion distortion (k1 &gt; 0),
    /// undistortion shrinks valid content inward; scan grid step uses this scale so
    /// neighboring tiles overlap cleanly without gaps.
    /// </summary>
    public static (float fracX, float fracY) ComputeValidFovScale(int w, int h, CameraIntrinsics? intrinsics)
    {
        if (w <= 0 || h <= 0 || intrinsics == null || !intrinsics.IsValid)
            return (1f, 1f);

        byte[] validity = GetUndistortValidity(w, h, intrinsics);

        int midY = h / 2;
        int rowOff = midY * w;
        int firstX = -1, lastX = -1;
        for (int x = 0; x < w; x++)
        {
            if (validity[rowOff + x] > 0)
            {
                if (firstX < 0) firstX = x;
                lastX = x;
            }
        }
        int spanX = (firstX >= 0) ? (lastX - firstX + 1) : w;
        float fracX = spanX >= w - 6 ? 1f : Math.Clamp((float)spanX / w, 0.5f, 1f);

        int midX = w / 2;
        int firstY = -1, lastY = -1;
        for (int y = 0; y < h; y++)
        {
            if (validity[y * w + midX] > 0)
            {
                if (firstY < 0) firstY = y;
                lastY = y;
            }
        }
        int spanY = (firstY >= 0) ? (lastY - firstY + 1) : h;
        float fracY = spanY >= h - 6 ? 1f : Math.Clamp((float)spanY / h, 0.5f, 1f);

        return (fracX, fracY);
    }

    public SizeF ComputeFovMm(float cameraHeightMm, CameraIntrinsics intrinsics)
    {
        if (!intrinsics.IsValid || cameraHeightMm <= 0) return SizeF.Empty;
        float fx = (float)intrinsics.CameraMatrix[0];
        float fy = (float)intrinsics.CameraMatrix[4];
        float worldW = cameraHeightMm * intrinsics.CalibratedImageWidth / fx;
        float worldH = cameraHeightMm * intrinsics.CalibratedImageHeight / fy;
        return new SizeF(worldW, worldH);
    }

    public void DrawDetectedBoard(Mat image, DetectionResult detection)
    {
        if (!detection.Detected) return;

        if (detection.MarkerCorners != null && detection.MarkerIds != null)
            ArucoInvoke.DrawDetectedMarkers(image, detection.MarkerCorners, detection.MarkerIds,
                new Bgr(0, 255, 0).MCvScalar);

        if (detection.CharucoCorners != null && detection.CharucoIds != null)
            ArucoInvoke.DrawDetectedCornersCharuco(image, detection.CharucoCorners, detection.CharucoIds,
                new Bgr(255, 0, 0).MCvScalar);
    }

    /// <summary>
    /// Maps ChArUco corner IDs to board-plane coordinates (mm). OpenCV indexes the
    /// chessboard corners row-major with (SquaresX-1) corners per row, starting at
    /// the outer top-left corner of the board: corner id = row*(SquaresX-1) + col,
    /// position = ((col+1)*squareLength, (row+1)*squareLength).
    /// </summary>
    private MCvPoint3D32f[] GetBoardObjectPoints(int[] charucoIds)
    {
        int cornersPerRow = BoardConfig.SquaresX - 1;
        var pts = new MCvPoint3D32f[charucoIds.Length];
        for (int i = 0; i < charucoIds.Length; i++)
        {
            int row = charucoIds[i] / cornersPerRow;
            int col = charucoIds[i] % cornersPerRow;
            pts[i] = new MCvPoint3D32f(
                (col + 1) * BoardConfig.SquareLengthMm,
                (row + 1) * BoardConfig.SquareLengthMm, 0);
        }
        return pts;
    }

    /// <summary>
    /// Physical board coordinates (mm) of the given ChArUco corner IDs.
    /// </summary>
    public PointF[] GetBoardPoints(int[] charucoIds)
    {
        var pts = GetBoardObjectPoints(charucoIds);
        var result = new PointF[pts.Length];
        for (int i = 0; i < pts.Length; i++)
            result[i] = new PointF(pts[i].X, pts[i].Y);
        return result;
    }

    /// <summary>
    /// Computes the machine jog (mm) needed to bring the detected board center to the
    /// center of the camera view. Pixels are scaled to mm using the board's known
    /// physical size (works without calibrated intrinsics).
    /// Convention: standard top-down camera (image +X right = machine +X, image +Y down = machine -Y).
    /// </summary>
    public static (float dx, float dy) ComputeCenteringJog(
        DetectionResult detection, int imageWidth, int imageHeight, CharucoBoardConfig boardConfig)
    {
        if (!detection.Detected || detection.CharucoCorners == null || detection.CharucoIds == null)
            return (0, 0);

        var corners = detection.CharucoCorners.ToArray();
        var ids = detection.CharucoIds.ToArray();
        if (corners.Length < 2) return (0, 0);

        var phys = new CameraCalibrationEngine(boardConfig).GetBoardPoints(ids);

        float minPxX = float.MaxValue, minPxY = float.MaxValue, maxPxX = float.MinValue, maxPxY = float.MinValue;
        float minWx = float.MaxValue, minWy = float.MaxValue, maxWx = float.MinValue, maxWy = float.MinValue;
        for (int i = 0; i < corners.Length; i++)
        {
            minPxX = Math.Min(minPxX, corners[i].X); maxPxX = Math.Max(maxPxX, corners[i].X);
            minPxY = Math.Min(minPxY, corners[i].Y); maxPxY = Math.Max(maxPxY, corners[i].Y);
            minWx = Math.Min(minWx, phys[i].X); maxWx = Math.Max(maxWx, phys[i].X);
            minWy = Math.Min(minWy, phys[i].Y); maxWy = Math.Max(maxWy, phys[i].Y);
        }

        float pxSpanX = maxPxX - minPxX, pxSpanY = maxPxY - minPxY;
        float mmSpanX = maxWx - minWx, mmSpanY = maxWy - minWy;

        float mppX = pxSpanX > 1f ? mmSpanX / pxSpanX : 1f;
        float mppY = pxSpanY > 1f ? mmSpanY / pxSpanY : 1f;

        float boardCx = (minPxX + maxPxX) / 2f;
        float boardCy = (minPxY + maxPxY) / 2f;

        float dx = (boardCx - imageWidth / 2f) * mppX;
        float dy = -(boardCy - imageHeight / 2f) * mppY; // standard top-down: image +Y down = machine -Y
        return (dx, dy);
    }

    private double ComputeCharucoReprojectionError(
        DetectionResult detection, double[] rvec, double[] tvec, Mat cameraMatrix, Mat distCoeffs)
    {
        var objPts = GetBoardObjectPoints(detection.CharucoIds!.ToArray());
        var imgPts = detection.CharucoCorners!.ToArray();
        double[] cm = new double[9];
        double[] dc = new double[5];
        Marshal.Copy(cameraMatrix.DataPointer, cm, 0, 9);
        Marshal.Copy(distCoeffs.DataPointer, dc, 0, Math.Min(5, distCoeffs.Rows * distCoeffs.Cols));
        return ComputeReprojectionError(objPts, imgPts, rvec, tvec, cm, dc);
    }

    /// <summary>
    /// Computes the head-mounted camera-to-laser offset from the board pose.
    /// The camera center in OpenCV's board frame (top-left origin, +Y down) is
    /// C_b = -R^T * tvec; converting to bottom-left Y-up board coordinates
    /// (lx = cbx, ly = boardHeightMm - cby), rotating by boardWorldRotationDeg, and
    /// translating by (boardWorldX, boardWorldY) yields the camera world position.
    /// Note: OpenCV's board frame has its z axis pointing into the board, so a camera
    /// above the board has a negative z; OffsetZ is the perpendicular distance above
    /// the board plane (|C_b.z|), which also makes it immune to the solvePnP
    /// front/back-plane ambiguity.
    /// </summary>
    public static (float offsetX, float offsetY, float offsetZ) ComputeHeadMountedOffset(
        double[] rvec, double[] tvec,
        float boardWorldX, float boardWorldY, float boardWorldRotationDeg,
        float machineX, float machineY, float boardHeightMm)
    {
        double[] R = RodriguesToMatrix(rvec);

        double t0 = tvec[0], t1 = tvec[1], t2 = tvec[2];
        double cbx = -(R[0] * t0 + R[3] * t1 + R[6] * t2);
        double cby = -(R[1] * t0 + R[4] * t1 + R[7] * t2);
        double cbz = -(R[2] * t0 + R[5] * t1 + R[8] * t2);

        double lx = cbx;
        double ly = boardHeightMm - cby;
        double rad = boardWorldRotationDeg * Math.PI / 180.0;
        double cosR = Math.Cos(rad), sinR = Math.Sin(rad);
        double camWorldX = cosR * lx - sinR * ly + boardWorldX;
        double camWorldY = sinR * lx + cosR * ly + boardWorldY;

        return ((float)(camWorldX - machineX), (float)(camWorldY - machineY), (float)Math.Abs(cbz));
    }

    private static double ComputeReprojectionError(
        MCvPoint3D32f[] objPoints, PointF[] imgPoints,
        double[] rvec, double[] tvec, double[] cameraMatrix, double[] distCoeffs)
    {
        if (cameraMatrix.Length < 6 || distCoeffs.Length < 4 || objPoints.Length == 0)
            return double.MaxValue;

        double[] R = RodriguesToMatrix(rvec);
        double fx = cameraMatrix[0], fy = cameraMatrix[4];
        double cx = cameraMatrix[2], cy = cameraMatrix[5];
        double k1 = distCoeffs[0], k2 = distCoeffs[1];
        double p1 = distCoeffs[2], p2 = distCoeffs[3];
        double k3 = distCoeffs.Length > 4 ? distCoeffs[4] : 0;

        double totalErr = 0;
        int count = Math.Min(imgPoints.Length, objPoints.Length);
        for (int i = 0; i < count; i++)
        {
            double Xc = R[0] * objPoints[i].X + R[1] * objPoints[i].Y + R[2] * objPoints[i].Z + tvec[0];
            double Yc = R[3] * objPoints[i].X + R[4] * objPoints[i].Y + R[5] * objPoints[i].Z + tvec[1];
            double Zc = R[6] * objPoints[i].X + R[7] * objPoints[i].Y + R[8] * objPoints[i].Z + tvec[2];
            if (Zc <= 0) return double.MaxValue;

            double xn = Xc / Zc, yn = Yc / Zc;
            double r2 = xn * xn + yn * yn;
            double radial = 1 + k1 * r2 + k2 * r2 * r2 + k3 * r2 * r2 * r2;
            double xd = xn * radial + 2 * p1 * xn * yn + p2 * (r2 + 2 * xn * xn);
            double yd = yn * radial + p1 * (r2 + 2 * yn * yn) + 2 * p2 * xn * yn;

            double u = fx * xd + cx;
            double v = fy * yd + cy;
            double dx = u - imgPoints[i].X;
            double dy = v - imgPoints[i].Y;
            totalErr += Math.Sqrt(dx * dx + dy * dy);
        }

        return count > 0 ? totalErr / count : double.MaxValue;
    }

    /// <summary>
    /// Converts a rotation vector (Rodrigues) to a 3x3 row-major rotation matrix.
    /// </summary>
    public static double[] RodriguesToMatrix(double[] rvec)
    {
        double theta = Math.Sqrt(rvec[0] * rvec[0] + rvec[1] * rvec[1] + rvec[2] * rvec[2]);
        var R = new double[9];
        if (theta < 1e-12)
        {
            R[0] = 1; R[4] = 1; R[8] = 1;
            return R;
        }

        double rx = rvec[0] / theta, ry = rvec[1] / theta, rz = rvec[2] / theta;
        double c = Math.Cos(theta), s = Math.Sin(theta), v = 1 - c;
        R[0] = rx * rx * v + c;     R[1] = rx * ry * v - rz * s; R[2] = rx * rz * v + ry * s;
        R[3] = rx * ry * v + rz * s; R[4] = ry * ry * v + c;     R[5] = ry * rz * v - rx * s;
        R[6] = rx * rz * v - ry * s; R[7] = ry * rz * v + rx * s; R[8] = rz * rz * v + c;
        return R;
    }

    /// <summary>
    /// Projects a board-plane point (mm, Z=0) to distorted image pixels using the
    /// pinhole + radial/tangential distortion model (identical to OpenCV).
    /// </summary>
    public static PointF ProjectBoardPoint(
        double bx, double by, double[] rvec, double[] tvec, CameraIntrinsics intrinsics)
    {
        double[] R = RodriguesToMatrix(rvec);
        double fx = intrinsics.CameraMatrix[0], fy = intrinsics.CameraMatrix[4];
        double cx = intrinsics.CameraMatrix[2], cy = intrinsics.CameraMatrix[5];
        double[] dc = intrinsics.DistCoeffs;
        double k1 = dc[0], k2 = dc[1], p1 = dc[2], p2 = dc[3], k3 = dc.Length > 4 ? dc[4] : 0;

        double Xc = R[0] * bx + R[1] * by + tvec[0];
        double Yc = R[3] * bx + R[4] * by + tvec[1];
        double Zc = R[6] * bx + R[7] * by + tvec[2];

        double xn = Xc / Zc, yn = Yc / Zc;
        double r2 = xn * xn + yn * yn;
        double radial = 1 + k1 * r2 + k2 * r2 * r2 + k3 * r2 * r2 * r2;
        double xd = xn * radial + 2 * p1 * xn * yn + p2 * (r2 + 2 * xn * xn);
        double yd = yn * radial + p1 * (r2 + 2 * yn * yn) + 2 * p2 * xn * yn;

        return new PointF((float)(fx * xd + cx), (float)(fy * yd + cy));
    }

    private static Mat MatFromArray(double[] data, int rows, int cols)
    {
        var mat = new Mat(rows, cols, DepthType.Cv64F, 1);
        Marshal.Copy(data, 0, mat.DataPointer, Math.Min(data.Length, rows * cols));
        return mat;
    }

    private static double[] MultiplyMat(double[] a, double[] b, int size)
    {
        var result = new double[size * size];
        for (int i = 0; i < size; i++)
            for (int j = 0; j < size; j++)
            {
                double sum = 0;
                for (int k = 0; k < size; k++)
                    sum += a[i * size + k] * b[k * size + j];
                result[i * size + j] = sum;
            }
        return result;
    }

    private static double[] InvertMat3x3(double[] m)
    {
        double det = m[0] * (m[4] * m[8] - m[5] * m[7])
                   - m[1] * (m[3] * m[8] - m[5] * m[6])
                   + m[2] * (m[3] * m[7] - m[4] * m[6]);

        if (Math.Abs(det) < 1e-10)
            return (double[])m.Clone();

        double invDet = 1.0 / det;
        var inv = new double[9];
        inv[0] = (m[4] * m[8] - m[5] * m[7]) * invDet;
        inv[1] = (m[2] * m[7] - m[1] * m[8]) * invDet;
        inv[2] = (m[1] * m[5] - m[2] * m[4]) * invDet;
        inv[3] = (m[5] * m[6] - m[3] * m[8]) * invDet;
        inv[4] = (m[0] * m[8] - m[2] * m[6]) * invDet;
        inv[5] = (m[2] * m[3] - m[0] * m[5]) * invDet;
        inv[6] = (m[3] * m[7] - m[4] * m[6]) * invDet;
        inv[7] = (m[1] * m[6] - m[0] * m[7]) * invDet;
        inv[8] = (m[0] * m[4] - m[1] * m[3]) * invDet;
        return inv;
    }

    public static Mat BitmapToMat(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var bd = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, bmp.PixelFormat);
        try
        {
            int channels = bmp.PixelFormat == System.Drawing.Imaging.PixelFormat.Format8bppIndexed ? 1
                : bmp.PixelFormat == System.Drawing.Imaging.PixelFormat.Format24bppRgb ? 3 : 4;
            var mat = new Mat(h, w, DepthType.Cv8U, channels);
            for (int y = 0; y < h; y++)
            {
                IntPtr src = bd.Scan0 + y * bd.Stride;
                IntPtr dst = mat.DataPointer + y * mat.Step;
                CopyMemory(dst, src, (uint)(w * channels));
            }
            bmp.UnlockBits(bd);
            if (channels == 4)
            {
                var rgb = new Mat();
                CvInvoke.CvtColor(mat, rgb, ColorConversion.Bgra2Bgr);
                mat.Dispose();
                return rgb;
            }
            return mat;
        }
        catch
        {
            bmp.UnlockBits(bd);
            throw;
        }
    }

    public static Bitmap MatToBitmap(Mat mat)
    {
        Mat? temp1 = null, temp2 = null;
        Mat display = mat;

        if (mat.NumberOfChannels == 1)
        {
            temp1 = new Mat();
            CvInvoke.CvtColor(mat, temp1, ColorConversion.Gray2Bgr);
            display = temp1;
        }
        else if (mat.NumberOfChannels == 4)
        {
            temp2 = new Mat();
            CvInvoke.CvtColor(mat, temp2, ColorConversion.Bgra2Bgr);
            display = temp2;
        }

        var bmp = new Bitmap(display.Width, display.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var bd = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
        for (int y = 0; y < display.Height; y++)
        {
            IntPtr src = display.DataPointer + y * display.Step;
            IntPtr dst = bd.Scan0 + y * bd.Stride;
            CopyMemory(dst, src, (uint)(bmp.Width * 3));
        }
        bmp.UnlockBits(bd);

        temp1?.Dispose();
        temp2?.Dispose();
        return bmp;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory", SetLastError = false)]
    private static extern void CopyMemory(IntPtr dest, IntPtr src, uint count);

    public class DetectionResult : IDisposable
    {
        public bool Detected { get; set; }
        public VectorOfPointF? CharucoCorners { get; set; }
        public VectorOfInt? CharucoIds { get; set; }
        public VectorOfVectorOfPointF? MarkerCorners { get; set; }
        public VectorOfInt? MarkerIds { get; set; }

        public void Dispose()
        {
            CharucoCorners?.Dispose();
            CharucoIds?.Dispose();
            MarkerCorners?.Dispose();
            MarkerIds?.Dispose();
            CharucoCorners = null;
            CharucoIds = null;
            MarkerCorners = null;
            MarkerIds = null;
        }
    }
}
