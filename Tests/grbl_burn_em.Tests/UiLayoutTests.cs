using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using grbl_burn_em.Data;
using grbl_burn_em.Forms;
using Xunit;

namespace grbl_burn_em.Tests
{
    public class UiLayoutTests
    {
        private static void RunOnStaThread(Action action)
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
            thread.Start();
            thread.Join();
            if (captured != null) throw new Exception("STA UI test failed", captured);
        }

        private static IEnumerable<Control> GetAllControls(Control root)
        {
            foreach (Control c in root.Controls)
            {
                yield return c;
                foreach (var child in GetAllControls(c))
                    yield return child;
            }
        }

        [Fact]
        public void AboutForm_DisplaysVersionAndLicenseInfo()
        {
            RunOnStaThread(() =>
            {
                using var dlg = new AboutForm();
                Assert.Equal("About GRBL Burn'Em", dlg.Text);
                Assert.Contains("GRBL Burn'Em", dlg.AppTitle);
                Assert.Contains("Version", dlg.VersionText);
                Assert.NotNull(dlg.AcceptButton);
                Assert.NotNull(dlg.CancelButton);

                var labels = GetAllControls(dlg).OfType<Label>().Select(l => l.Text).ToList();
                Assert.Contains(labels, t => t.Contains("MIT License"));
                Assert.Contains(labels, t => t.Contains("Marko Viitanen"));
            });
        }

        [Fact]
        public void MainForm_HelpMenuReplacesBrokenAboutMenu_AndControlPanelClean()
        {
            RunOnStaThread(() =>
            {
                ProjectState.Instance.Objects.Clear();
                ProjectState.Instance.SelectedObjects = new List<LaserObject>();

                using var form = new MainForm();
                Assert.NotNull(form.MainMenuStrip);

                var topMenus = form.MainMenuStrip!.Items.Cast<ToolStripMenuItem>().Select(m => m.Text).ToList();
                Assert.Contains("File", topMenus);
                Assert.Contains("Edit", topMenus);
                Assert.Contains("Layers", topMenus);
                Assert.Contains("Insert", topMenus);
                Assert.Contains("Tools", topMenus);
                Assert.Contains("Help", topMenus);
                Assert.DoesNotContain("About", topMenus);
                Assert.DoesNotContain("Tool", topMenus);

                var helpMenu = form.MainMenuStrip.Items.Cast<ToolStripMenuItem>().First(m => m.Text == "Help");
                var helpItems = helpMenu.DropDownItems.Cast<ToolStripItem>().Select(i => i.Text).ToList();
                Assert.Contains("About GRBL Burn'Em...", helpItems);
                Assert.Contains("Replay Splash Screen", helpItems);

                // Ensure no ASCII "--------" divider labels remain
                var allLabels = GetAllControls(form).OfType<Label>().Select(l => l.Text).ToList();
                Assert.DoesNotContain(allLabels, t => t.Contains("--------"));
            });
        }
    }
}
