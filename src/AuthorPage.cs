using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class SettingsDialog
    {
        // The supplied JPEG has a green matte. Remove it before scaling so that
        // the pale navigation background shows through even around the lettering.
        static Bitmap LoadBadge()
        {
            using (var stream = typeof(SettingsDialog).Assembly.GetManifestResourceStream("MekakureWorks.jpg"))
            using (var source = Image.FromStream(stream))
            {
                var badge = new Bitmap(source);
                var bounds = new Rectangle(Point.Empty, badge.Size);
                var data = badge.LockBits(bounds, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try
                {
                    var row = new byte[badge.Width * 4];
                    for (int y = 0; y < badge.Height; y++)
                    {
                        var p = IntPtr.Add(data.Scan0, y * data.Stride);
                        Marshal.Copy(p, row, 0, row.Length);
                        for (int x = 0; x < row.Length; x += 4)
                        {
                            int excess = row[x+1] - Math.Max(row[x], row[x+2]);
                            if (excess <= 0) continue;
                            row[x+1] -= (byte)excess;
                            row[x+3] = (byte)Math.Max(0, 255 - excess * 6 / 5);
                        }
                        Marshal.Copy(row, 0, p, row.Length);
                    }
                }
                finally { badge.UnlockBits(data); }
                return badge;
            }
        }

        sealed class AuthorBadge : PictureBox
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                base.OnPaint(e);
            }
        }

        void BuildAuthorPage(Panel nav, Panel page)
        {
            var logo = Place(nav, new AuthorBadge { Image = LoadBadge(), SizeMode = PictureBoxSizeMode.Zoom,
                Cursor = Cursors.Hand, AccessibleName = "メカクレワークス　作成者情報を開く",
                AccessibleRole = AccessibleRole.PushButton, TabStop = false }, 34, 295, 98, 98);
            logo.Disposed += (s,e) => logo.Image.Dispose();
            logo.Click += (s,e) => { sections[5].Checked = true; sections[5].Focus(); };
            // Preserve navigation space on desktops shorter than the dialog.
            nav.Layout += (s,e) => {
                int gap = nav.LogicalToDeviceUnits(8);
                int size = Math.Min(nav.LogicalToDeviceUnits(98), nav.ClientSize.Height - sections[5].Bottom - 2*gap);
                logo.Visible = size > 0;
                if (size > 0) logo.SetBounds((nav.ClientSize.Width-size)/2, nav.ClientSize.Height-size-gap, size, size);
            };

            Caption(page, "作成者", 24, 82, 112, 36, true);
            Caption(page, "ぷりん", 150, 82, 394, 36, true).Font = heading;
            Caption(page, "メカクレワークス", 150, 119, 394, 26);
            Place(page, new Panel { BackColor = ExplorerColors.Line }, 24, 170, 534, 1);
            AuthorLink(page, "ポータル", "mekakure-works-portal.pages.dev", "https://mekakure-works-portal.pages.dev/#top", 194);
            AuthorLink(page, "X", "@Pudding_tei", "https://x.com/Pudding_tei", 245);
            Caption(page, "TabExplorer v" + Application.ProductVersion, 24, 345, 534, 30);
        }

        void AuthorLink(Panel page, string title, string text, string url, int y)
        {
            Caption(page, title, 24, y, 112, 34, true);
            var link = Place(page, new LinkLabel { Text = text, AutoSize = false, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, AccessibleName = title + "　" + text,
                AccessibleDescription = "既定のブラウザーで開く　" + url, LinkColor = ExplorerColors.Accent,
                ActiveLinkColor = ExplorerColors.BadgeInk }, 150, y, 406, 34);
            link.Links.Clear();
            link.Links.Add(0, text.Length, url);
            link.GotFocus += (s,e) => link.BackColor = ExplorerColors.Badge;
            link.LostFocus += (s,e) => link.BackColor = ExplorerColors.Surface;
            link.LinkClicked += (s,e) => {
                string target = (string)e.Link.LinkData;
                try
                {
                    var browser = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                    if (browser != null) browser.Dispose();
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    MessageBox.Show(this, "ブラウザーを開けませんでした。\n" + target,
                        "作成者情報", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
        }
    }
}
