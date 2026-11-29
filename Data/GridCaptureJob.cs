/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using grbl_burn_em.Controls;

namespace grbl_burn_em.Data
{
    public class GridCaptureJob
    {
        private float _overlap = 0.2f; // 20% overlap
        private AppConfiguration _config;
        private bool _cancel = false;
        
        public event Action? Finished;

        public GridCaptureJob()
        {
            _config = AppConfiguration.Instance;
        }

        public async Task Start(float w, float h)
        {
            float fovW = _config.CameraOverlayWidth;
            float fovH = _config.CameraOverlayHeight;
            
            if (fovW <= 10 || fovH <= 10) 
            {
                MessageBox.Show("Camera Field of View not defined. Please set Overlay Width/Height to approximate real world MM size.", "Error");
                return;
            }

            float stepX = fovW * (1.0f - _overlap);
            float stepY = fovH * (1.0f - _overlap);
            
            float offX = _config.CameraOverlayX;
            float offY = _config.CameraOverlayY;
            
            var points = new List<System.Drawing.PointF>();
            for (float y = fovH / 2; y < h + fovH/2; y += stepY)
            {
                if (y > h) y = h - fovH/2;

                for (float x = fovW / 2; x < w + fovW/2; x += stepX)
                {
                    if (x > w) x = w - fovW/2;
                    points.Add(new System.Drawing.PointF(x + offX, y + offY));
                }
            }
            
            CameraManager.Instance.ClearCapturedFrames();
            
            float travelSpeed = _config.ActiveProfile.DefaultTravelSpeed > 0
                ? _config.ActiveProfile.DefaultTravelSpeed
                : 5000f;

            foreach (var pt in points)
            {
                if (_cancel) break;

                string cmd = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"$J=G90 X{pt.X:F2} Y{pt.Y:F2} F{travelSpeed:F0}");
                SerialInterface.Instance.Write(cmd + "\n");
                
                await WaitForPosition(pt.X, pt.Y);
                await Task.Delay(150); // Brief settle for photo
                
                await CameraManager.Instance.CaptureCurrentFrameAsync(pt.X - offX, pt.Y - offY, fovW, fovH);
            }
            
            Finished?.Invoke();
        }
        
        private async Task WaitForPosition(float targetX, float targetY)
        {
            int timeout = 15000;
            while (timeout > 0)
            {
                if (!SerialInterface.Instance.IsConnected) return;
                SerialInterface.Instance.Write("?");
                var pos = SerialInterface.Instance.MachinePosition;
                float dist = (float)Math.Sqrt(Math.Pow(pos.X - targetX, 2) + Math.Pow(pos.Y - targetY, 2));
                if (dist < 1.0f && SerialInterface.Instance.MachineState.Equals("Idle", StringComparison.OrdinalIgnoreCase)) return;
                
                await Task.Delay(50);
                timeout -= 50;
            }
        }
        
        public void Cancel()
        {
            _cancel = true;
        }
    }
}
