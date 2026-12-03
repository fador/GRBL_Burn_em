using grbl_burn_em.Tools;
using System.Reflection;

namespace grbl_burn_em;

public partial class MainForm
{
    private static readonly Color ToolActiveBack = Color.FromArgb(204, 228, 247);
    private static readonly Color ToolActiveBorder = Color.FromArgb(0, 120, 215);
    private static readonly Color ToolHoverBack = Color.FromArgb(229, 241, 251);
    private const int ToolButtonSize = 48;
    private const int ToolIconSize = 36;

    // Tool palette: label, tool, icon, single-key shortcut (e.g. "V" = Select).
    private static readonly (string Name, ToolType Type, string Icon, Keys Key)[] ToolDefs =
    {
        ("Select", ToolType.Select, "tool_select.png", Keys.V),
        ("Line", ToolType.DrawLine, "tool_line.png", Keys.L),
        ("Box", ToolType.DrawBox, "tool_box.png", Keys.B),
        ("Circle", ToolType.DrawCircle, "tool_circle.png", Keys.C),
        ("Bezier", ToolType.DrawBezier, "tool_bezier.png", Keys.P),
        ("Text", ToolType.Text, "tool_text.png", Keys.T),
        ("Rotate", ToolType.Rotate, "tool_rotate.png", Keys.R),
        ("Ruler", ToolType.Ruler, "tool_ruler.png", Keys.M),
        ("Move Laser", ToolType.ClickToMove, "tool_move.png", Keys.G)
    };

    private void InitializeTools()
    {
        foreach (var def in ToolDefs)
        {
            var btn = new Button
            {
                Size = new Size(ToolButtonSize, ToolButtonSize),
                Margin = new Padding(1, 2, 1, 2),
                Tag = def.Type,
                FlatStyle = FlatStyle.Flat,
                ImageAlign = ContentAlignment.MiddleCenter
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = SystemColors.ControlLight;
            btn.FlatAppearance.MouseOverBackColor = ToolHoverBack;

            // Load from Embedded Resource
            string resourceName = $"grbl_burn_em.Icons.{def.Icon}";
            bool iconLoaded = false;

            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
                {
                    if (stream != null)
                    {
                        using (var originalImage = Image.FromStream(stream))
                        {
                           btn.Image = ResizeImage(originalImage, ToolIconSize, ToolIconSize);
                        }
                        iconLoaded = true;
                    }
                }
            }
            catch(Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load icon {resourceName}: {ex.Message}");
            }

            if (!iconLoaded)
            {
                btn.Text = def.Name;
            }

            _toolTip.SetToolTip(btn, $"{def.Name} ({def.Key})");

            btn.Click += (s, e) =>
            {
                ToolManager.Instance.SetTool((ToolType)btn.Tag);
            };

            _toolsPanel.Controls.Add(btn);
        }

        // Highlight the active tool with a filled background and accent border.
        EventHandler<ToolType> onToolChanged = (s, tool) =>
        {
            if (_toolsPanel.IsDisposed)
            {
                return;
            }

            foreach (Control c in _toolsPanel.Controls)
            {
                if (c is not Button b)
                {
                    continue;
                }

                bool active = b.Tag is ToolType t && t == tool;
                b.BackColor = active ? ToolActiveBack : SystemColors.ControlLight;
                b.FlatAppearance.BorderColor = active ? ToolActiveBorder : SystemColors.ControlLight;
            }
        };
        ToolManager.Instance.ToolChanged += onToolChanged;
        _toolsPanel.Disposed += (s, e) => ToolManager.Instance.ToolChanged -= onToolChanged;
        onToolChanged(this, ToolManager.Instance.CurrentTool);
    }

    // Grids take letters as type-to-edit, so tool keys must not fire there.
    private static bool IsGridFocused(Control? control)
    {
        while (control is ContainerControl container && container.ActiveControl != null && container.ActiveControl != control)
        {
            control = container.ActiveControl;
        }
        return control is DataGridView;
    }

    // Single-key tool switch; Esc returns to Select. Caller guards text input focus.
    private bool TrySelectToolKey(Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            ToolManager.Instance.SetTool(ToolType.Select);
            return true;
        }

        foreach (var def in ToolDefs)
        {
            if (def.Key != keyData)
            {
                continue;
            }

            ToolManager.Instance.SetTool(def.Type);
            return true;
        }

        return false;
    }
}
