using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class Pane
    {
        FolderEntryBar folderBar;
        internal bool EditingFolder { get { return folderBar != null && folderBar.ContainsFocus; } }

        void CloseFolderBar()
        {
            var bar = folderBar;
            folderBar = null;
            if (bar != null) bar.Dispose();
        }

        internal void BeginFolder()
        {
            CancelNameClick();
            if (folderBar != null) { folderBar.Input.Focus(); return; }
            var tab = Tab;
            string directory = tab.Path;
            var bar = new FolderEntryBar(directory, SuggestedFolderName, tab.Filter, List.SelectedIndices.Count);
            folderBar = bar;
            bar.CancelButton.Click += (s, e) => { CloseFolderBar(); FocusFiles(); };
            bar.Leave += (s, e) => {
                if (bar != folderBar || Disposing || !IsHandleCreated) return;
                BeginInvoke((Action)(() => {
                    if (bar == folderBar && !bar.ContainsFocus && !bar.Busy) CloseFolderBar();
                }));
            };
            EventHandler submit = async (s, e) => {
                if (bar != folderBar || bar.Busy || !bar.CreateButton.Enabled) return;
                bool open = s == bar.OpenButton, keep = bar.KeepSelection.Checked;
                string name = bar.Input.Text;
                bar.StartCreation();
                try { await host.CreateFolderAsync(directory, name); }
                catch (Exception error)
                {
                    if (bar != folderBar || IsDisposed) return;
                    if (!bar.ContainsFocus || host.Active != this) { CloseFolderBar(); return; }
                    var native = error as System.ComponentModel.Win32Exception;
                    bool exists = native != null && (native.NativeErrorCode == 80 || native.NativeErrorCode == 183);
                    bar.Retry(exists ? "同じ名前が既にあります。別の名前を入力してください。" : error.Message);
                    return;
                }
                // A slow drive must not take focus back after switching tabs or panes.
                if (IsDisposed || bar != folderBar) return;
                bool reveal = bar.ContainsFocus && Live && Tab == tab && tab.Path == directory && host.Active == this;
                CloseFolderBar();
                if (!reveal) return;
                string folder = Path.Combine(directory, name);
                if (open) AddTab(folder, true);
                else RevealCreatedFolder(folder, keep);
            };
            bar.CreateButton.Click += submit;
            bar.OpenButton.Click += submit;
            SuspendLayout();
            Controls.Add(bar);
            Controls.SetChildIndex(bar, Controls.GetChildIndex(List) + 1);
            ResumeLayout(true);
            bar.Input.Focus();
            bar.Input.SelectAll();
        }
    }

    sealed class FolderEntryBar : Panel
    {
        internal readonly NameInputBox Input = new NameInputBox { AccessibleName = "新しいフォルダーの名前", TabIndex = 0 };
        internal readonly CheckBox KeepSelection = new CheckBox { AutoSize = true, TabIndex = 1 };
        internal readonly Button CreateButton = Command("作成", 2);
        internal readonly Button OpenButton = Command("作成して開く", 3);
        internal readonly Button CancelButton = Command("×", 4);
        readonly Label hint = new Label { Name = "nameHint", UseMnemonic = false };
        readonly ToolTip tips = new ToolTip();
        readonly Func<string, bool> matches;
        readonly bool offerKeep;
        internal bool Busy { get { return Input.ReadOnly; } }

        static Button Command(string text, int index)
        {
            var b = new Button { Text = text, TabIndex = index, FlatStyle = FlatStyle.Flat,
                ForeColor = ExplorerColors.Ink, UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderColor = ExplorerColors.Line;
            return b;
        }

        internal FolderEntryBar(string directory, string suggestion, string filter, int count)
        {
            Dock = DockStyle.Top;
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            AccessibleName = "新しいフォルダー";
            AccessibleDescription = Input.AccessibleDescription = directory;
            tips.SetToolTip(Input, "作成先　" + directory);
            tips.SetToolTip(CreateButton, "作成　Enter");
            tips.SetToolTip(OpenButton, "作成して右隣のタブで開く　Ctrl+Enter");
            tips.SetToolTip(CancelButton, "キャンセル　Esc");
            CancelButton.AccessibleName = "キャンセル";
            CancelButton.FlatAppearance.BorderSize = CreateButton.FlatAppearance.BorderSize = 0;
            CreateButton.ForeColor = ExplorerColors.OnAccent;
            offerKeep = count > 1;
            KeepSelection.Text = "現在の選択を維持する（" + count.ToString("N0") + " 件）";
            KeepSelection.Visible = KeepSelection.Checked = offerKeep;
            matches = String.IsNullOrEmpty(filter) ? null : SearchTerms.NameFilter(filter);
            Controls.AddRange(new Control[] { Input, CreateButton, OpenButton, CancelButton, KeepSelection, hint });
            Input.Text = suggestion;
            Input.TextChanged += (s, e) => ValidateName();
            Input.CompositionChanged += ValidateName;
            Resize += (s, e) => Arrange();
            FontChanged += (s, e) => Arrange();
            ValidateName();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (Input.Composing) return base.ProcessCmdKey(ref msg, key);
            if (key == Keys.Escape) CancelButton.PerformClick();
            else if (key == (Keys.Control | Keys.Enter)) OpenButton.PerformClick();
            else if (key == Keys.Enter && (Input.Focused || KeepSelection.Focused)) CreateButton.PerformClick();
            else return base.ProcessCmdKey(ref msg, key);
            return true;
        }

        internal void StartCreation()
        {
            Input.Focus();
            Input.ReadOnly = true;
            KeepSelection.Enabled = OpenButton.Enabled = CreateButton.Enabled = CancelButton.Enabled = false;
        }

        internal void Retry(string error)
        {
            Input.ReadOnly = false;
            KeepSelection.Enabled = CancelButton.Enabled = true;
            ValidateName();
            Message(error, true);
            Input.SelectAll();
        }

        void ValidateName()
        {
            string error = Input.Composing ? "" : Actions.NameError(Input.Text);
            bool valid = !Input.Composing && error.Length == 0;
            CreateButton.Enabled = OpenButton.Enabled = valid;
            CreateButton.BackColor = valid ? ExplorerColors.Accent : ExplorerColors.Rail;
            Message(!valid ? error : matches != null && !matches(Input.Text)
                ? "「作成」では絞り込みを解除します。「作成して開く」なら維持します。" : "", !valid);
        }

        void Message(string text, bool error)
        {
            hint.ForeColor = error ? ExplorerColors.ErrorInk : ExplorerColors.SecondaryInk;
            hint.Text = text;
            hint.Visible = text.Length > 0;
            Arrange();
        }

        void Arrange()
        {
            int gap = LogicalToDeviceUnits(5), w = ClientSize.Width;
            int h = Math.Max(Input.Height + gap, Font.Height + 2 * gap);
            int create = LogicalToDeviceUnits(58), open = LogicalToDeviceUnits(112);
            int right = w - gap, left = LogicalToDeviceUnits(31);
            bool wrap = w < LogicalToDeviceUnits(390);
            int y = wrap ? gap + h + gap : gap;
            CancelButton.SetBounds(right - h, gap, h, h);
            int edge = wrap ? right : CancelButton.Left - gap;
            OpenButton.SetBounds(edge - open, y, open, h);
            CreateButton.SetBounds(OpenButton.Left - gap - create, y, create, h);
            int end = wrap ? CancelButton.Left : CreateButton.Left;
            Input.SetBounds(left, gap + (h - Input.Height) / 2, Math.Max(1, end - left - gap), Input.Height);
            y += h + gap;
            if (offerKeep)
            {
                KeepSelection.Location = new Point(gap, y);
                y += KeepSelection.Height + gap;
            }
            if (hint.Text.Length > 0)
            {
                int width = Math.Max(1, w - 2 * gap);
                int lines = TextRenderer.MeasureText(hint.Text, Font, new Size(width, 0),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                hint.SetBounds(gap, y, width, lines + 2);
                y += hint.Height + gap;
            }
            if (Height != y) Height = y;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int x = LogicalToDeviceUnits(8), y = Input.Top + Input.Height / 2;
            using (var back = new SolidBrush(Color.FromArgb(208, 143, 30)))
            using (var front = new SolidBrush(Color.FromArgb(250, 199, 74)))
            {
                e.Graphics.FillRectangle(back, x, y - x, x, x / 2);
                e.Graphics.FillRectangle(back, x, y - x + x / 4, 2 * x, x);
                e.Graphics.FillRectangle(front, x, y - x / 2, 2 * x, x + x / 4);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }
}
