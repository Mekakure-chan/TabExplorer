using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;
using System.Windows.Forms;

namespace TabExplorer
{
    // Indexes are stored in session.xml. Zero always uses the normal tab style.
    static class TabPalette
    {
        public static readonly string[] Names = { "なし", "赤", "橙", "黄", "緑", "青緑", "青", "紫", "桃" };
        static readonly int[] dots = { 0, 0xD3383E, 0xDC650F, 0xCE9900, 0x228349, 0x028589, 0x3268D4, 0x8145C8, 0xC63285 };
        static readonly int[] fills = { 0, 0xFCE1E1, 0xFFE5CC, 0xFFF1B5, 0xD6F1DC, 0xCDF1EF, 0xD9E7FF, 0xEADDFB, 0xFADBEF };
        public static Color Fill(int index, Color plain)
        {
            return index == 0 || SystemInformation.HighContrast ? plain : Color.FromArgb(255, Color.FromArgb(fills[index]));
        }
        public static void Dot(Graphics g, Rectangle box, int index)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (index == 0)
            {
                using (var pen = new Pen(ExplorerColors.SecondaryInk, Math.Max(1, box.Width / 14f)))
                {
                    g.DrawEllipse(pen, box);
                    int margin = box.Width / 7;
                    g.DrawLine(pen, box.Left + margin, box.Bottom - margin, box.Right - margin, box.Top + margin);
                }
            }
            else
            {
                using (var brush = new SolidBrush(Color.FromArgb(255, Color.FromArgb(dots[index]))))
                    g.FillEllipse(brush, box);
                if (SystemInformation.HighContrast) g.DrawEllipse(SystemPens.WindowText, box);
            }
            g.SmoothingMode = old;
        }
        internal const int MaxAlias = 64;
        public static string CleanAlias(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) return "";
            var value = new StringBuilder();
            for (int i = 0; i < input.Length && value.Length < MaxAlias; i++)
            {
                char c = input[i];
                if (Char.IsSurrogatePair(input, i))
                {
                    if (value.Length + 2 > MaxAlias) break;
                    value.Append(c).Append(input[++i]);
                }
                else if (Char.IsControl(c)) value.Append(' ');
                else if (System.Xml.XmlConvert.IsXmlChar(c)) value.Append(c);
            }
            return value.ToString().Trim();
        }
    }

    sealed class TabAppearance : Form
    {
        sealed class Swatch : RadioButton
        {
            public readonly int Index;
            public Swatch(int index)
            {
                Index = index;
                Appearance = Appearance.Button;
                Text = AccessibleName = TabPalette.Names[index];
                FlatStyle = FlatStyle.Flat;
                Cursor = Cursors.Hand;
                Size = new Size(46, 58);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(ExplorerColors.Surface);
                bool hot = ClientRectangle.Contains(PointToClient(MousePosition));
                int r = LogicalToDeviceUnits(6);
                if (Checked || hot)
                    Chrome.Fill(g, ClientRectangle, Checked ? ExplorerColors.Accent : ExplorerColors.Line, r);
                int border = LogicalToDeviceUnits(2);
                Chrome.Fill(g, Rectangle.Inflate(ClientRectangle, -border, -border),
                    Checked ? TabPalette.Fill(Index, ExplorerColors.Surface) : ExplorerColors.Surface, r - border);
                int d = LogicalToDeviceUnits(19);
                TabPalette.Dot(g, new Rectangle((Width - d) / 2, LogicalToDeviceUnits(8), d, d), Index);
                TextRenderer.DrawText(g, Text, Font, Rectangle.FromLTRB(0, Height / 2, Width, Height - border),
                    ExplorerColors.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4));
            }
        }

        readonly TextBox alias = new WordTextBox { AccessibleName = "タブの別名", MaxLength = 2048,
            Left = 18, Top = 80, Width = 330, TabIndex = 0 };
        readonly Label length = new Label { Left = 286, Top = 48, Height = 24, Width = 178,
            TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false };
        readonly Button clear = new Button { Text = "別名だけ消す", Left = 356, Top = 77, Width = 108,
            Height = 30, TabIndex = 1, FlatStyle = FlatStyle.Flat };
        readonly Button apply = new Button { Text = "適用", Left = 268, Width = 94, DialogResult = DialogResult.OK, TabIndex = 13 };
        readonly FolderButton sample;
        readonly FolderTab draft;
        readonly ToolTip tips = new ToolTip();
        internal string Alias { get { return TabPalette.CleanAlias(alias.Text); } }
        internal int ColorIndex { get { return draft.TabColor; } }

        internal TabAppearance(Font font, FolderTab source)
        {
            SuspendLayout();
            Text = "タブの色と別名";
            Font = font;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            ClientSize = new Size(482, 296);
            var path = new LocationLabel { Text = source.Path, Left = 16, Top = 12, Width = 450, Height = 24,
                UseMnemonic = false, ForeColor = ExplorerColors.SecondaryInk };
            tips.SetToolTip(path, source.Path);
            Controls.Add(path);
            Controls.Add(new Label { Text = "別名", Left = 16, Top = 52, AutoSize = true });
            Controls.Add(new Label { Text = "空欄でフォルダー名を表示", Left = 65, Top = 52, AutoSize = true,
                ForeColor = ExplorerColors.SecondaryInk });
            alias.Text = source.Alias;
            Controls.Add(alias);
            Controls.Add(length);
            clear.FlatAppearance.BorderColor = ExplorerColors.Line;
            clear.Click += (s,e) => { alias.Clear(); alias.Focus(); };
            Controls.Add(clear);
            draft = new FolderTab(source.Path) { Pinned = source.Pinned, TabColor = source.TabColor };
            var rail = new Panel { Left = 18, Top = 197, Width = 446, Height = 38, BackColor = ExplorerColors.Rail };
            rail.Controls.Add(new Label { Text = "プレビュー", Left = 10, Top = 9, AutoSize = true, ForeColor = ExplorerColors.SecondaryInk });
            sample = new FolderButton { Tag = draft, Left = 100, Top = 4, Height = 30, FlatStyle = FlatStyle.Flat,
                TabStop = false, UseMnemonic = false, ForeColor = ExplorerColors.Ink };
            rail.Controls.Add(sample);
            Controls.Add(rail);
            alias.TextChanged += (s, e) => ShowSample();
            var colors = new Swatch[TabPalette.Names.Length];
            for (int i = 0; i < TabPalette.Names.Length; i++)
            {
                var choice = new Swatch(i) { Left = 18 + 50 * i, Top = 122, TabIndex = i + 2 };
                colors[i] = choice;
                choice.CheckedChanged += (s, e) => {
                    choice.Invalidate();
                    if (choice.Checked) { draft.TabColor = choice.Index; ShowSample(); }
                };
                Controls.Add(choice);
                choice.Checked = i == source.TabColor;
            }
            var reset = new Button { Text = "色と別名を消す", Left = 18, Width = 122, TabIndex = 11 };
            reset.Click += (s, e) => { alias.Clear(); colors[0].Checked = true; alias.Focus(); };
            var undo = new Button { Text = "編集前に戻す", Left = 148, Width = 110, TabIndex = 12 };
            undo.Click += (s,e) => {
                alias.Text = source.Alias;
                colors[source.TabColor].Checked = true;
                alias.Focus();
                alias.SelectAll();
            };
            var cancel = new Button { Text = "キャンセル", Left = 370, Width = 94, DialogResult = DialogResult.Cancel, TabIndex = 14 };
            foreach (var button in new[] { reset, undo, apply, cancel })
            {
                button.Top = 248;
                button.Height = 32;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = ExplorerColors.Line;
                Controls.Add(button);
            }
            apply.FlatAppearance.BorderSize = 0;
            apply.BackColor = ExplorerColors.Accent;
            apply.ForeColor = ExplorerColors.OnAccent;
            AcceptButton = apply;
            CancelButton = cancel;
            Shown += (s, e) => { ShowSample(); alias.Focus(); alias.SelectAll(); };
            ResumeLayout(true);
        }

        void ShowSample()
        {
            int used = alias.TextLength;
            apply.Enabled = used <= TabPalette.MaxAlias;
            apply.BackColor = apply.Enabled ? ExplorerColors.Accent : ExplorerColors.Line;
            clear.Enabled = used != 0;
            length.Text = (apply.Enabled ? "" : "長すぎます　") + used + " / " + TabPalette.MaxAlias;
            length.ForeColor = apply.Enabled ? ExplorerColors.SecondaryInk : ExplorerColors.ErrorInk;
            draft.Alias = Alias;
            sample.Text = draft.Title;
            tips.SetToolTip(sample, sample.Text);
            int extra = LogicalToDeviceUnits((draft.Pinned ? 14 : 0) + (ColorIndex == 0 ? 0 : 13));
            sample.Padding = new Padding(LogicalToDeviceUnits(5) + extra, 0, LogicalToDeviceUnits(3), 0);
            sample.Width = Math.Max(LogicalToDeviceUnits(60), Math.Min(LogicalToDeviceUnits(168),
                TextRenderer.MeasureText(sample.Text, Font).Width + LogicalToDeviceUnits(21) + extra));
            sample.BackColor = sample.FlatAppearance.MouseOverBackColor = TabPalette.Fill(ColorIndex, ExplorerColors.Rail);
            sample.Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }
}