using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    // This is a preview of top-level name matches in open panes, not a disk scan.
    // Review order never changes the paths passed to the shell.
    sealed class TransferItems
    {
        internal enum Match { None, Merge, File, DifferentKind }
        internal readonly Entry[] Rows;
        internal readonly int Folders, Merges, Files, Different;
        internal readonly bool HasListing;
        readonly Dictionary<string, bool> existing = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        internal TransferItems(Entry[] selected, IEnumerable<Entry[]> listings)
        {
            var names = new HashSet<string>(selected.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var listing in listings)
            {
                if (listing == null) continue;
                HasListing = true;
                foreach (var item in listing)
                    if (names.Contains(item.Name)) existing[item.Name] = item.Folder;
            }
            Rows = new Entry[selected.Length];
            int next = 0;
            foreach (var entry in selected)
            {
                if (entry.Folder) Folders++;
                switch (Status(entry))
                {
                    case Match.Merge: Merges++; break;
                    case Match.File: Files++; break;
                    case Match.DifferentKind: Different++; break;
                    default: continue;
                }
                Rows[next++] = entry;
            }
            foreach (var entry in selected)
                if (!existing.ContainsKey(entry.Name)) Rows[next++] = entry;
        }

        internal Match Status(Entry entry)
        {
            bool folder;
            if (!existing.TryGetValue(entry.Name, out folder)) return Match.None;
            if (entry.Folder != folder) return Match.DifferentKind;
            return folder ? Match.Merge : Match.File;
        }

        internal bool SameConflicts(TransferItems current)
        {
            if (existing.Count != current.existing.Count) return false;
            foreach (var pair in existing)
            {
                bool folder;
                if (!current.existing.TryGetValue(pair.Key, out folder) || folder != pair.Value) return false;
            }
            return true;
        }

        internal string Summary()
        {
            if (!HasListing) return "保存先の一覧を読み込んでいないため、同名項目は未確認です。";
            var labels = new List<string>();
            if (Merges > 0) labels.Add("同名フォルダー " + Merges.ToString("N0") + " 件");
            if (Files > 0) labels.Add("同名ファイル " + Files.ToString("N0") + " 件");
            if (Different > 0) labels.Add("種類が異なる同名項目 " + Different.ToString("N0") + " 件");
            return String.Join("　", labels);
        }
    }

    sealed class TransferReview : Form
    {
        internal TransferReview(Font font, Font emphasis, TransferItems items, bool copy,
            string from, string fromPath, string to, string toPath)
        {
            string action = copy ? "コピー" : "移動";
            string summary = items.Summary();
            bool alert = summary.Length > 0;
            Text = action + "先の確認";
            Font = font;
            AutoScaleDimensions = new SizeF(96,96);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = ShowInTaskbar = false;
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            Padding = new Padding(16, 10, 16, 12);
            ClientSize = new Size(728, 278 + (alert ? 32 : 0) + 22 * Math.Min(9, Math.Max(2, items.Rows.Length)));
            MinimumSize = new Size(578, 418);
            var title = Caption(String.Format((items.Rows.Length > 1 ? "一覧の {0:N0} 件すべてを" : "{0:N0} 件を") +
                "{1}しますか？　　フォルダー {2:N0} 件　ファイル {3:N0} 件",
                items.Rows.Length, action, items.Folders, items.Rows.Length - items.Folders), 32);
            title.Font = emphasis;
            var source = PathField(action + "元", fromPath, 2);
            var target = PathField(action + "先", toPath, 3);
            var origin = Caption(action + "元　" + from, 25);
            origin.ForeColor = ExplorerColors.SecondaryInk;
            var destination = Caption(action + "先　" + to, 26);
            destination.ForeColor = ExplorerColors.Accent;
            var banner = Caption(summary, alert ? 32 : 6);
            banner.BackColor = alert ? ExplorerColors.Toolbar : ExplorerColors.Surface;
            banner.ForeColor = items.HasListing ? ExplorerColors.ErrorInk : ExplorerColors.SecondaryInk;
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, VirtualMode = true,
                MultiSelect = false, FullRowSelect = true, ShowItemToolTips = true, BorderStyle = BorderStyle.FixedSingle,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, TabIndex = 1, AccessibleName = action + "する全項目",
                BackColor = ExplorerColors.Surface, ForeColor = ExplorerColors.Ink };
            list.Columns.Add("名前");
            list.Columns.Add("種類");
            list.Columns.Add(action + "先の状況");
            list.RetrieveVirtualItem += (s,e) => {
                var entry = items.Rows[e.ItemIndex];
                string state;
                var match = items.Status(entry);
                switch (match)
                {
                    case TransferItems.Match.Merge: state = "同名・中身を結合"; break;
                    case TransferItems.Match.File: state = "同名ファイルあり"; break;
                    case TransferItems.Match.DifferentKind: state = "同名・種類が異なる"; break;
                    default: state = items.HasListing ? "—" : "未確認"; break;
                }
                string name = Entry.FitName(entry.Caption, list.Font, Math.Max(1, list.Columns[0].Width - LogicalToDeviceUnits(10)));
                var row = new ListViewItem(new[] { name, entry.Folder ? "フォルダー" : "ファイル", state });
                row.ToolTipText = entry.Caption;
                if (match != TransferItems.Match.None)
                {
                    row.UseItemStyleForSubItems = false;
                    row.SubItems[2].ForeColor = ExplorerColors.ErrorInk;
                }
                e.Item = row;
            };
            list.VirtualListSize = items.Rows.Length;
            Action fit = () => {
                int width = list.Width - SystemInformation.VerticalScrollBarWidth - LogicalToDeviceUnits(6);
                list.Columns[1].Width = LogicalToDeviceUnits(86);
                list.Columns[2].Width = LogicalToDeviceUnits(144);
                list.Columns[0].Width = Math.Max(LogicalToDeviceUnits(120), width - list.Columns[1].Width - list.Columns[2].Width);
            };
            // Fit once the native list has applied its new scroll range.
            bool pending = false;
            list.SizeChanged += (s,e) => {
                if (pending || !IsHandleCreated || Disposing || IsDisposed) return;
                pending = true;
                BeginInvoke((Action)(() => {
                    pending = false;
                    if (!Disposing && !IsDisposed) fit();
                }));
            };
            var note = Caption((items.Folders > 0 ? "同名フォルダーがある場合は中身を結合します。" : "") +
                (copy ? "コピー元は残ります。" : "中断しても移動済みの項目は戻りません。") +
                "\n" + (items.HasListing ? "読み込み済みの一覧で判定しています。" : "") +
                "同名ファイルは Windows の案内に従ってください。", 62);
            note.Dock = DockStyle.Bottom;
            note.ForeColor = ExplorerColors.SecondaryInk;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true, TabIndex = 0 };
            var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, Size = new Size(106,34), TabIndex = 0 };
            var confirm = new Button { Text = (items.Merges > 0 ? "結合して" : "ここに") + action, DialogResult = DialogResult.OK,
                Size = new Size(134,34), TabIndex = 1, BackColor = ExplorerColors.Accent, ForeColor = ExplorerColors.OnAccent,
                FlatStyle = FlatStyle.Flat };
            confirm.FlatAppearance.BorderSize = 0;
            buttons.Controls.AddRange(new Control[] { cancel, confirm });
            Controls.AddRange(new Control[] { list, note, buttons, banner, target, destination, source, origin, title });
            CancelButton = cancel;
            Shown += (s,e) => {
                fit();
                foreach (var field in new[]{source, target})
                {
                    field.Select(field.TextLength, 0);
                    field.ScrollToCaret();
                }
                cancel.Focus();
            };
        }

        static Label Caption(string text, int height)
        {
            return new Label { Text = text, Height = height, Dock = DockStyle.Top, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        }

        static TextBox PathField(string label, string path, int index)
        {
            return new TextBox { AccessibleName = label, Text = path, TabIndex = index, Dock = DockStyle.Top,
                ReadOnly = true, BorderStyle = BorderStyle.FixedSingle, BackColor = ExplorerColors.Toolbar, ForeColor = ExplorerColors.Ink };
        }
    }
}
