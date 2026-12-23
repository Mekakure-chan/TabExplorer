using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class Entry
    {
        internal bool MatchesRecycleFile(string path)
        {
            if (Folder || path != Path) return false;
            var file = new FileInfo(path);
            return file.Exists && (file.Attributes & (FileAttributes.Directory | FileAttributes.System)) == 0 &&
                   file.Length == Size && file.LastWriteTimeUtc.Ticks == Modified &&
                   ((file.Attributes & FileAttributes.Hidden) != 0) == Hidden;
        }
    }

    sealed partial class Pane
    {
        internal Entry[] RecycleSelection()
        {
            if (!loaded || applyingRows || List.VirtualListSize != rows.Length) return new Entry[0];
            return List.SelectedIndices.Cast<int>().Select(i => rows[i]).ToArray();
        }

        // A modal confirmation pumps the message loop. A watcher may have replaced the
        // list in the meantime. Compare the displayed snapshot, without rewalking a tree.
        internal bool StillSelected(Entry[] snapshot)
        {
            if (!live || cancel != null || (watcher != null && watcher.Pending)) return false;
            var now = RecycleSelection();
            if (now.Length == 0 || now.Length != snapshot.Length) return false;
            for (int i = 0; i < now.Length; i++)
                if (now[i].Path != snapshot[i].Path || now[i].Folder != snapshot[i].Folder ||
                    now[i].Hidden != snapshot[i].Hidden || now[i].Modified != snapshot[i].Modified ||
                    now[i].Size != snapshot[i].Size) return false;
            return true;
        }
    }

    sealed class RecycleReview : Form
    {
        internal static bool Required(Entry[] entries)
        {
            return entries.Length != 1 || entries[0].Folder;
        }

        internal RecycleReview(Font font, string folder, Entry[] entries)
        {
            Text = "ごみ箱へ移動";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MinimizeBox = MaximizeBox = false;
            Font = font;
            AutoScaleDimensions = new SizeF(96,96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(612, 418);
            MinimumSize = new Size(480, 300);
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            Padding = new Padding(16,12,16,12);

            int folders = entries.Count(e => e.Folder);
            int hidden = entries.Count(e => e.Hidden);
            var heading = new Label { Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.MiddleLeft,
                Text = String.Format("選択した {0:N0} 件をごみ箱に移動しますか？", entries.Length) };
            var counts = new Label { Dock = DockStyle.Top, Height = 27, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = hidden > 0 ? ExplorerColors.ErrorInk : ExplorerColors.SecondaryInk,
                Text = String.Format("フォルダー {0:N0} 件　ファイル {1:N0} 件", folders, entries.Length - folders) +
                       (hidden == 0 ? "" : "　（うち隠し項目 " + hidden.ToString("N0") + " 件）") };
            var source = new TextBox { Text = folder, ReadOnly = true, Dock = DockStyle.Top,
                BackColor = ExplorerColors.Toolbar, ForeColor = ExplorerColors.Ink, AccessibleName = "対象の場所",
                BorderStyle = BorderStyle.FixedSingle, TabIndex = 2 };
            var list = new FileNameList { View = View.Details, Dock = DockStyle.Fill, VirtualMode = true,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle,
                MultiSelect = false, FullRowSelect = true, ShowItemToolTips = true, TabIndex = 1,
                AccessibleName = "ごみ箱に移動するすべての項目" };
            list.Columns.Add("名前");
            list.Columns.Add("種類", 100);
            list.Columns.Add("サイズ", 98, HorizontalAlignment.Right);
            list.RetrieveVirtualItem += (s,e) => {
                var entry = entries[e.ItemIndex];
                int width = Math.Max(1, list.Columns[0].Width - LogicalToDeviceUnits(12));
                string caption = Entry.FitName(entry.Caption, list.Font, width);
                e.Item = new ListViewItem(new[] { caption, entry.Folder ? "フォルダー" :
                    (entry.Kind.Length == 0 ? "ファイル" : entry.Kind), entry.Folder ? "—" : Pane.DisplaySize(entry.Size) });
                if (caption != entry.Caption) e.Item.ToolTipText = entry.Caption;
            };
            list.VirtualListSize = entries.Length;
            var name = new TextBox { ReadOnly = true, Dock = DockStyle.Bottom, TabIndex = 3,
                BackColor = ExplorerColors.Toolbar, ForeColor = ExplorerColors.Ink, AccessibleName = "確認中の項目名",
                BorderStyle = BorderStyle.FixedSingle };
            list.SelectedIndexChanged += (s,e) => {
                name.Text = list.SelectedIndices.Count == 0 ? "行を選ぶと、ここに名前を表示します" :
                    entries[list.SelectedIndices[0]].Name;
                name.Select(name.TextLength, 0);
                name.ScrollToCaret();
            };
            name.Text = "行を選ぶと、ここに名前を表示します";
            Action fit = () => {
                list.Columns[1].Width = LogicalToDeviceUnits(100);
                list.Columns[2].Width = LogicalToDeviceUnits(98);
                list.Columns[0].Width = Math.Max(LogicalToDeviceUnits(180),
                    list.Width - SystemInformation.VerticalScrollBarWidth - list.Columns[1].Width - list.Columns[2].Width - LogicalToDeviceUnits(6));
            };
            list.Resize += (s,e) => fit();
            var note = new Label { Dock = DockStyle.Bottom, Height = 34, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = ExplorerColors.SecondaryInk, Text = folders > 0 ?
                "フォルダー内の項目も対象です。対象を変えるにはキャンセルしてください。" :
                "対象を変えるにはキャンセルして、一覧で選び直してください。" };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, TabIndex = 0,
                FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, TabIndex = 0, Size = new Size(110,34) };
            var confirm = new Button { Text = "ごみ箱へ移動", DialogResult = DialogResult.OK, TabIndex = 1,
                Size = new Size(136,34), ForeColor = ExplorerColors.ErrorInk };
            buttons.Controls.AddRange(new Control[]{cancel,confirm});
            Controls.AddRange(new Control[]{list,name,note,buttons,counts,source,heading});
            AcceptButton = CancelButton = cancel;
            Shown += (s,e) => { fit(); cancel.Focus(); };
        }
    }
}
