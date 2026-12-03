/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Windows.Forms;
using grbl_burn_em.Controls;

namespace grbl_burn_em.Forms
{
    public class CameraSettingsForm : Form
    {
        private CameraControl _cameraControl = null!;
        private bool _forceClose;

        public CameraSettingsForm()
        {
            InitializeComponent();
        }

        public void ForceClose()
        {
            _forceClose = true;
            if (!IsDisposed)
            {
                Close();
            }
        }

        private void InitializeComponent()
        {
            this.Text = "Camera Settings";
            this.Size = new System.Drawing.Size(460, 700);
            this.MinimumSize = new System.Drawing.Size(360, 500);
            this.StartPosition = FormStartPosition.CenterParent;

            _cameraControl = new CameraControl
            {
                Dock = DockStyle.Fill
            };
            
            this.Controls.Add(_cameraControl);
            
            // Handle closing - hide on user close to preserve settings while open;
            // MainForm disposes it explicitly via ForceClose() on application exit.
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !_forceClose)
            {
                e.Cancel = true;
                this.Hide();
            }
            base.OnFormClosing(e);
        }
    }
}
