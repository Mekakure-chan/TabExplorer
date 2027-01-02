using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        void ShowSettings(bool image = false)
        {
            if (closing || MovingTab != null || dropPane != null || Active == null) return;
            FlushFilter();
            using (var dialog = new SettingsDialog(this, image))
            {
                dialog.ShowDialog(this);
                if (dialog.Install != null) RequestUpdate(dialog.Install);
            }
        }

        ToolStripControlHost enhanceHost, audioHost;

        void ApplyMediaButtons()
        {
            // Keep cancellation accessible until a running job finishes.
            bar.SuspendLayout();
            try
            {
                enhanceHost.Available = !Model.HideEnhanceButton || enhance.Busy;
                audioHost.Available = !Model.HideAudioButton || audioButton.Busy;
            }
            finally { bar.ResumeLayout(true); }
        }

        internal void ApplySettings()
        {
            ApplyMediaButtons();
            ConfigureMonitor();
            SumiTip();
            RefreshSummary();
            Dirty();
        }
    }

    sealed partial class SettingsDialog : Form
    {
        readonly MainWindow host;
        static readonly string[] titles = {"基本設定","画像の高画質化","サムネイル","管理と診断","アップデート","作成者情報"};
        readonly Panel[] pages = new Panel[titles.Length];
        readonly RadioButton[] sections = new RadioButton[titles.Length];
        readonly ComboBox transferMode = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, AccessibleName="コピー・移動" };
        readonly CheckBox showEnhance = new CheckBox(), showAudio = new CheckBox();
        readonly CheckBox help = new CheckBox(), monitor = new CheckBox();
        readonly Label hint = new Label(), dropTip = new Label(), methodTip = new Label();
        readonly Button save = new Button(), cancel = new Button();
        readonly Font heading;
        RadioButton[] drop, scale, method, format;
        int index;
        bool ready;

        // All pages edit one draft. Only the maintenance buttons act immediately.
        T Place<T>(Control parent, T control, int x, int y, int width, int height) where T : Control
        {
            control.SetBounds(x,y,width,height);
            control.TabIndex = parent.Controls.Count;
            parent.Controls.Add(control);
            return control;
        }
        Label Caption(Control parent, string text, int x, int y, int width, int height, bool bold = false)
        {
            return Place(parent, new Label { Text = text, Font = bold ? host.Emphasis : Font,
                TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
                ForeColor = bold ? ExplorerColors.Ink : ExplorerColors.SecondaryInk }, x,y,width,height);
        }
        void Toggle(Panel page, CheckBox check, string text, int y, bool value)
        {
            check.Text = text;
            check.Checked = value;
            check.CheckedChanged += (s,e) => Changed();
            Place(page,check,24,y,534,32);
        }
        static void StyleNavigation(RadioButton button)
        {
            bool on = button.Checked;
            button.BackColor = on ? ExplorerColors.Badge : ExplorerColors.Heading;
            button.ForeColor = on ? ExplorerColors.BadgeInk : ExplorerColors.Ink;
            button.FlatAppearance.CheckedBackColor = ExplorerColors.Badge;
            button.FlatAppearance.MouseOverBackColor = ExplorerColors.ToolbarHover;
            button.FlatAppearance.BorderSize = on ? 1 : 0;
            button.FlatAppearance.BorderColor = on ? ExplorerColors.Accent : ExplorerColors.Line;
        }
        RadioButton[] Choices(Panel page, string title, int y, string[] names, int current)
        {
            Caption(page,title,24,y,534,24,true);
            var group = Place(page,new Panel { AccessibleName = title },24,y+30,534,38);
            int w = (group.Width + 9) / names.Length;
            var choices = new RadioButton[names.Length];
            for (int i=0;i<names.Length;i++)
            {
                var choice = new RadioButton { Text = names[i], TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(12,0,0,0), Checked = i==current, Cursor = Cursors.Hand };
                Place(group,choice,i*w,0,w-9,38);
                choices[i] = choice;
                Action style = () => {
                    choice.BackColor = choice.Checked ? ExplorerColors.Badge : ExplorerColors.Heading;
                    choice.ForeColor = choice.Checked ? ExplorerColors.BadgeInk : ExplorerColors.Ink;
                };
                style();
                choice.CheckedChanged += (s,e) => { style(); if (choice.Checked) Changed(); };
            }
            return choices;
        }
        internal SettingsDialog(MainWindow window, bool image = false)
        {
            host = window;
            var model = host.Model;
            SuspendLayout();
            Text = "設定";
            Font = window.Font;
            heading = new Font(Font.FontFamily, Font.Size + 3, FontStyle.Bold);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = ShowIcon = MinimizeBox = MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            AutoScaleDimensions = new SizeF(96,96);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            ClientSize = new Size(750,464);
            var nav = new Panel { Dock = DockStyle.Left, Width = 166, BackColor = ExplorerColors.Heading, TabIndex = 0 };
            var footer = new Panel { Dock = DockStyle.Bottom, Width = 750, Height = 62, BackColor = ExplorerColors.Toolbar, TabIndex = 2 };
            var body = new Panel { Dock = DockStyle.Fill, TabIndex = 1 };
            Controls.AddRange(new Control[]{body,nav,footer});
            Caption(nav,"設定",20,13,128,36,true).Font = heading;
            for (int i=0;i<pages.Length;i++)
            {
                int n = i;
                var button = new RadioButton { Appearance = Appearance.Button, Text = titles[i],
                    FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(10,0,0,0), Cursor = Cursors.Hand };
                sections[i] = Place(nav,button,10,53+i*42,146,38);
                StyleNavigation(button);
                button.CheckedChanged += (s,e) => {
                    StyleNavigation(button);
                    if (button.Checked) SwitchPage(n);
                };
                var page = pages[i] = new Panel { Dock = DockStyle.Fill, AutoScroll = true,
                    AccessibleName = titles[i], Visible = false, TabIndex = i };
                body.Controls.Add(page);
                Caption(page,titles[i],24,13,528,36,true).Font = heading;
                Place(page,new Panel { BackColor = ExplorerColors.Line },24,54,534,1);
            }

            BuildAuthorPage(nav, pages[5]);
            BuildUpdatePage(pages[4]);
            var basic = pages[0];
            drop = Choices(basic,"別ドライブへのドラッグ＆ドロップ",74,
                new[]{"コピーする（元を残す）","移動する（元を残さない）"},model.MoveAcrossDrives ? 1 : 0);
            Place(basic,dropTip,24,153,534,24);
            Caption(basic,"同じドライブ内は移動します。Ctrl でコピー、Shift で移動を一時指定できます。",24,177,534,26);
            Caption(basic,"コピー・移動",24,219,145,27,true);
            transferMode.Items.AddRange(new object[] { "自動（推奨）", "低負荷（上限 30 MiB/s）", "読み書きをまとめる（HDD 向け）", "Windows 標準" });
            transferMode.SelectedIndex = model.TransferMode >= 0 && model.TransferMode <= 3 ? model.TransferMode : 0;
            transferMode.SelectedIndexChanged += (s,e) => Changed();
            Place(basic,transferMode,176,215,366,32);
            Caption(basic,"NTFS 間の大容量コピーと別ドライブへの移動が対象です。ドライブ間の移動は Ctrl+Z で戻せません。",24,254,534,48);
            Toggle(basic,help,"下部に「使い方」を表示",305,!model.HideHelp);
            Caption(basic,"非表示でも下の「基本の使い方」か F1 で開けます。",24,340,534,26);

            Caption(basic,"上部に表示",24,365,126,27,true);
            Toggle(basic,showEnhance,"高画質化",362,!model.HideEnhanceButton);
            Toggle(basic,showAudio,"音量調整",362,!model.HideAudioButton);
            showEnhance.SetBounds(176,362,162,32);
            showAudio.SetBounds(348,362,162,32);

            var photo = pages[1];
            scale = Choices(photo,"拡大倍率",71,new[]{"2倍","3倍","4倍"},model.SumiScale-2);
            method = Choices(photo,"処理方式",157,MainWindow.methodNames,Array.IndexOf(MainWindow.modes,model.SumiMode));
            methodTip.ForeColor = ExplorerColors.SecondaryInk;
            Place(photo,methodTip,24,232,534,24);
            format = Choices(photo,"保存形式",267,new[]{"PNG","JPEG","WebP"},Array.IndexOf(MainWindow.formats,model.SumiType));
            Caption(photo,"次の投入から反映します。元画像と同じ場所に別名で保存します。",24,348,534,26);
            BuildCache();
            Toggle(pages[3],monitor,"アプリの応答が3秒以上遅れたときに記録する",292,model.MonitorDelays);
            Caption(pages[3],"復帰時に時刻や待ち時間を ui-delays.log に記録します。\nファイル名やパスは記録しません。",24,326,534,50);

            Place(footer,new Panel { Dock = DockStyle.Top, BackColor = ExplorerColors.Line },0,0,750,1);
            save.Text = "保存";
            save.FlatStyle = FlatStyle.Flat;
            save.FlatAppearance.BorderSize = 0;
            save.BackColor = ExplorerColors.Accent;
            save.ForeColor = ExplorerColors.OnAccent;
            save.Click += (s,e) => SaveOptions();
            cancel.Text = "キャンセル";
            cancel.DialogResult = DialogResult.Cancel;
            Place(footer,save,507,13,104,36).Anchor = AnchorStyles.Right | AnchorStyles.Top;
            Place(footer,cancel,622,13,104,36).Anchor = AnchorStyles.Right | AnchorStyles.Top;
            hint.TextAlign = ContentAlignment.MiddleLeft;
            hint.AutoEllipsis = true;
            var guide = Place(footer,new Button { Text = "基本の使い方", UseVisualStyleBackColor = true },360,13,132,36);
            guide.Anchor = AnchorStyles.Right | AnchorStyles.Top;
            guide.Click += (s,e) => host.ShowGuide(this);
            Place(footer,hint,20,10,328,42).Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            AcceptButton = save;
            CancelButton = cancel;
            FormClosing += (s,e) => { if (busy) e.Cancel = true;
                if (updateWork != null) { e.Cancel = true; updateWork.Cancel(); } };
            sections[image ? 1 : 0].Checked = true;
            ready = true;
            Changed();
            ResumeLayout(true);
            Load += (s,e) => {
                var work = Screen.FromControl(window).WorkingArea;
                Size = new Size(Math.Min(Width,work.Width), Math.Min(Height,work.Height));
                CenterToParent();
            };
        }
        void SwitchPage(int n)
        {
            index = n;
            for(int i=0;i<pages.Length;i++) pages[i].Visible = n==i;
            if ((n == 2 || n == 3) && ready && !requestedStatus) RefreshUsage();
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (updateWork != null && (key == Keys.F1 || (key & Keys.KeyCode) == Keys.Tab && (key & Keys.Control) != 0)) return true;
            if (key == Keys.F1) { if (!busy) host.ShowGuide(this); return true; }
            if (key == (Keys.Control|Keys.Tab) || key == (Keys.Control|Keys.Shift|Keys.Tab))
            {
                int n = (index + ((key & Keys.Shift) == 0 ? 1 : pages.Length-1)) % pages.Length;
                sections[n].Checked = true;
                sections[n].Focus();
                return true;
            }
            return base.ProcessCmdKey(ref msg,key);
        }
        static int Selected(RadioButton[] buttons) { return Array.FindIndex(buttons, b => b.Checked); }
        void Changed()
        {
            if (!ready) return;
            dropTip.Text = drop[1].Checked ? "移動が完了した項目は元の場所からなくなります。" :
                "コピー先と元の場所の両方に残ります。";
            dropTip.ForeColor = drop[1].Checked ? ExplorerColors.DropEdge : ExplorerColors.SecondaryInk;
            var notes = new[]{"速度を優先して画像を拡大します。","画質を優先します。高速AIより時間がかかります。","輪郭を保って拡大します。AIによる描き足しは行いません。"};
            methodTip.Text = notes[Selected(method)];
            var m = host.Model;
            var changes = new System.Collections.Generic.List<string>();
            if (m.TransferMode != transferMode.SelectedIndex || m.MoveAcrossDrives != drop[1].Checked || m.HideHelp == help.Checked ||
                m.HideEnhanceButton == showEnhance.Checked || m.HideAudioButton == showAudio.Checked)
                changes.Add(sections[0].Text);
            if (m.SumiScale != Selected(scale)+2 || m.SumiMode != MainWindow.modes[Selected(method)] ||
                m.SumiType != MainWindow.formats[Selected(format)]) changes.Add(sections[1].Text);
            int diskMB, memoryMB;
            string error = ReadLimits(out diskMB, out memoryMB);
            if (error != null || CacheChanged(diskMB, memoryMB)) changes.Add(sections[2].Text);
            if (m.MonitorDelays != monitor.Checked) changes.Add(sections[3].Text);
            bool pending = changes.Count != 0;
            pendingOptions = pending;
            hint.Text = pending ? "未保存　" + String.Join(" ・ ",changes) : "全枠共通　　Ctrl＋Tab でページを切り替え";
            if (error != null) hint.Text = error;
            hint.ForeColor = error != null ? ExplorerColors.ErrorInk :
                pending ? ExplorerColors.BadgeInk : ExplorerColors.SecondaryInk;
            cancel.Text = pending ? "キャンセル" : "閉じる";
            save.Enabled = pending && error == null;
            save.BackColor = save.Enabled ? ExplorerColors.Accent : ExplorerColors.Rail;
        }
        void Commit()
        {
            var m = host.Model;
            m.TransferMode = transferMode.SelectedIndex;
            m.MoveAcrossDrives = drop[1].Checked;
            m.HideHelp = !help.Checked;
            m.HideEnhanceButton = !showEnhance.Checked;
            m.HideAudioButton = !showAudio.Checked;
            m.MonitorDelays = monitor.Checked;
            m.SumiScale = Selected(scale)+2;
            m.SumiMode = MainWindow.modes[Selected(method)];
            m.SumiType = MainWindow.formats[Selected(format)];
            host.ApplySettings();
            DialogResult = DialogResult.OK;
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && heading != null) heading.Dispose();
        }
    }
}
