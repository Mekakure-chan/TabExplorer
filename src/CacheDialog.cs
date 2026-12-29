using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class SettingsDialog : Form
    {
        readonly CheckBox disk = new CheckBox { Text = "再起動後もサムネイルを再利用する", AutoSize = true };
        // NumericUpDown normally clamps a draft as soon as focus leaves the field.
        // Keep invalid text across pages, and never read Value to validate a draft.
        sealed class CacheLimit : NumericUpDown
        {
            internal int? Entered
            {
                get
                {
                    int n;
                    var culture = System.Globalization.CultureInfo.CurrentCulture;
                    var style = ThousandsSeparator ? System.Globalization.NumberStyles.AllowThousands :
                        System.Globalization.NumberStyles.None;
                    if (!Int32.TryParse(Text, style, culture, out n) || n < Minimum || n > Maximum) return null;
                    if (ThousandsSeparator && Text.Contains(culture.NumberFormat.NumberGroupSeparator) &&
                        Text != n.ToString("N0", culture)) return null;
                    return n;
                }
            }

            // Losing focus also calls UpdateEditText directly on Windows Forms.
            protected override void UpdateEditText()
            {
                if (UserEdit && !Entered.HasValue) return;
                base.UpdateEditText();
            }

            protected override void ValidateEditText()
            {
                if (Entered.HasValue) base.ValidateEditText();
            }

            internal string RangeHint(string name)
            {
                return String.Format("サムネイル　{0}は {1:N0}～{2:N0} MB の整数", name, Minimum, Maximum);
            }
        }

        readonly CacheLimit limit = new CacheLimit { Minimum = 256, Maximum = 32768, Increment = 256, ThousandsSeparator = true };
        readonly CacheLimit ram = new CacheLimit { Minimum = 16, Maximum = 512, Increment = 16 };
        readonly TextBox location = new TextBox { ReadOnly = true };
        readonly ListBox skip = new ListBox { HorizontalScrollbar = true, IntegralHeight = false };
        readonly Label status = new Label { Text = "使用状況を確認しています…", UseMnemonic = false };
        string root;
        bool busy;

        bool requestedStatus;
        Button ActionButton(Panel page, string label, int x, int y, int width, Action run)
        {
            var b = Place(page,new Button { Text = label, UseVisualStyleBackColor = true }, x, y, width, 32);
            b.Click += (s,e) => run();
            return b;
        }
        void ShowLocation()
        {
            location.Text = String.IsNullOrEmpty(root) ? Path.GetDirectoryName(host.Cache.DatabasePath) : root;
            if (String.IsNullOrEmpty(root) && !String.IsNullOrEmpty(host.Model.Cache.Location))
                location.Text = "標準の保存先（アプリ設定フォルダー内）";
            location.Select(0,0);
        }
        void AddExclusion(string path)
        {
            // Select the rule that already covers this folder instead of adding duplicates.
            for(int i=0;i<skip.Items.Count;i++)
                if(ThumbnailCache.Within(path,(string)skip.Items[i]))
                {
                    skip.SelectedIndex=i;
                    return;
                }
            skip.SelectedIndex=skip.Items.Add(path);
            Changed();
        }
        void Browse(bool exclude)
        {
            using (var d = new FolderBrowserDialog { Description = exclude ? "除外するフォルダーまたはドライブ" : "キャッシュの保存先（ローカルディスク）" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!exclude) { root = d.SelectedPath; ShowLocation(); Changed(); }
                else AddExclusion(d.SelectedPath);
            }
        }
        Label pathInfo, diskUse, memoryUse;
        readonly LocationLabel clearTarget = new LocationLabel { AccessibleName = "消去対象のフォルダー", UseMnemonic = false };
        Button here;
        CacheSettings savingOptions;
        internal void FollowPaths(PathRename change)
        {
            if (savingOptions != null) savingOptions.FollowPaths(change);
            var paths = skip.Items.Cast<string>().ToArray();
            if (paths.Any(change.Includes))
            {
                string selected = change.Map(skip.SelectedItem as string);
                skip.BeginUpdate();
                try
                {
                    skip.Items.Clear();
                    skip.Items.AddRange(CacheSettings.MapExclusions(paths,change));
                    if (selected != null) skip.SelectedItem = selected;
                }
                finally { skip.EndUpdate(); }
                Changed();
            }
            here.AccessibleDescription = change.Map(here.AccessibleDescription);
            pathInfo.Text = "現在の場所　" + here.AccessibleDescription;
            clearTarget.Text = here.AccessibleDescription;
        }
        void BuildCache()
        {
            var page = pages[2];
            var options = host.Model.Cache;
            disk.Checked = options.Disk;
            Place(page,disk,24,64,534,30);
            Caption(page,"ディスク上限（MB）",24,101,145,26);
            Place(page,limit,172,101,105,28).Value = options.DiskMB;
            Caption(page,"メモリ上限（MB）",308,101,136,26);
            Place(page,ram,450,101,108,28).Value = options.MemoryMB;
            diskUse = Caption(page,"使用量を確認中…",24,129,253,24);
            memoryUse = Caption(page,"使用量を確認中…",308,129,250,24);
            Caption(page,"保存先",24,168,56,24);
            Place(page,location,82,168,312,28);
            root = options.Location;
            ShowLocation();
            var choose = ActionButton(page,"変更…",402,164,76,() => Browse(false));
            var reset = ActionButton(page,"標準",484,164,74,() => { root = ""; ShowLocation(); Changed(); });
            Action enable = () => limit.Enabled = location.Enabled = choose.Enabled = reset.Enabled = disk.Checked;
            disk.CheckedChanged += (s,e) => { enable(); Changed(); };
            limit.TextChanged += (s,e) => Changed();
            ram.TextChanged += (s,e) => Changed();
            enable();
            Caption(page,"保存しない場所（サブフォルダーを含む）",24,211,534,26,true);
            Place(page,skip,24,243,376,106).Items.AddRange(options.Excluded);
            string current=host.Active.Tab.Path;
            here=ActionButton(page,"現在の場所を追加",410,243,148,() => AddExclusion(here.AccessibleDescription));
            here.AccessibleDescription=current;
            ActionButton(page,"場所を選んで追加…",410,280,148,() => Browse(true));
            var remove=ActionButton(page,"除外を解除",410,317,148,() => {
                int i=skip.SelectedIndex;
                if(i<0)return;
                skip.Items.RemoveAt(i);
                skip.SelectedIndex=Math.Min(i,skip.Items.Count-1);
                Changed();
            });
            remove.Enabled=false;
            skip.SelectedIndexChanged+=(s,e)=>remove.Enabled=skip.SelectedIndex>=0;
            pathInfo = Caption(page,"現在の場所　" + current,24,357,534,26);
            pathInfo.AutoEllipsis = true;

            page = pages[3];
            Caption(page,"サムネイルキャッシュの使用状況",24,62,528,24,true);
            status.BackColor = ExplorerColors.Heading;
            status.Padding = new Padding(8,5,4,2);
            Place(page,status,24,90,534,86);
            Caption(page,"この場所",24,181,76,26,true);
            Place(page,clearTarget,102,181,456,26).Text = current;
            ActionButton(page,"使用状況を更新",24,212,128,RefreshUsage);
            ActionButton(page,"今すぐ整理",159,212,104,() => Run(host.Cache.Clean, false));
            ActionButton(page,"この場所の分を消去…",284,212,150,() => {
                string path = clearTarget.Text;
                if (MessageBox.Show(this, "このフォルダー直下のキャッシュだけを削除しますか？\n" + path +
                    "\n画像ファイルやフォルダーは削除されません。", Text, MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                {
                    if (path == clearTarget.Text) Run(() => host.Cache.ClearFolder(path), false);
                    else MessageBox.Show(this,"対象の場所が変わりました。確認してからもう一度お試しください。",Text);
                }
            });
            ActionButton(page,"全件を消去…",441,212,117,() => {
                if (MessageBox.Show(this, "現在の保存先のキャッシュをすべて削除しますか？\n元画像とタブ設定は残ります。", Text,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                    Run(host.Cache.Clear, false);
            });
            Caption(page,"「この場所」は直下のみ、「全件」は全フォルダーが対象です。元画像は残ります。",24,246,534,29);
            Place(page,new Panel { BackColor = ExplorerColors.Line },24,277,534,1);
        }
        void DisplayUsage(ThumbnailCache.Usage usage)
        {
            diskUse.Text = "現在の使用量　" + usage.Disk;
            memoryUse.Text = "現在の使用量　" + usage.Memory;
            status.Text = usage.Details;
        }
        async void RefreshUsage()
        {
            if (reading || busy) return;
            requestedStatus = reading = true;
            int request = ++statusRequest;
            try
            {
                var usage = await Task.Run(() => host.Cache.ReadUsage());
                if (!IsDisposed && request == statusRequest) DisplayUsage(usage);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && request == statusRequest)
                {
                    diskUse.Text = memoryUse.Text = "使用量を取得できません";
                    status.Text = ex.Message;
                }
            }
            finally { reading = false; }
        }
        bool reading;
        int statusRequest;
        string ReadLimits(out int diskMB, out int memoryMB)
        {
            var d = limit.Entered;
            var m = ram.Entered;
            diskMB = d ?? host.Model.Cache.DiskMB;
            memoryMB = m ?? host.Model.Cache.MemoryMB;
            if (disk.Checked && !d.HasValue) return limit.RangeHint("ディスク上限");
            if (!m.HasValue) return ram.RangeHint("メモリ上限");
            return null;
        }
        bool CacheChanged(int diskMB, int memoryMB)
        {
            var old = host.Model.Cache;
            return old.Disk != disk.Checked || diskMB != old.DiskMB || memoryMB != old.MemoryMB ||
                old.Location != root || !skip.Items.Cast<string>().SequenceEqual(old.Excluded);
        }
        void SaveOptions()
        {
            int diskMB, memoryMB;
            if (busy || ReadLimits(out diskMB, out memoryMB) != null) return;
            if (!CacheChanged(diskMB, memoryMB)) { Commit(); return; }
            var next = new CacheSettings { Disk = disk.Checked, DiskMB = diskMB, MemoryMB = memoryMB,
                Location = root, Excluded = skip.Items.Cast<string>().ToArray() };
            var old=host.Model.Cache;
            bool added=next.Excluded.Any(p=>!old.Excluded.Any(existing=>ThumbnailCache.Within(p,existing)));
            savingOptions = next;
            if (added || next.Location != old.Location || !next.Disk && old.Disk)
            {
                var answer = MessageBox.Show(this, "これまでの保存先にあるキャッシュもすべて削除しますか？\n「いいえ」を選ぶと保存済みの縮小画像は残ります。",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (answer == DialogResult.Cancel) { savingOptions = null; return; }
                Run(() => host.Cache.Configure(next, answer == DialogResult.Yes), true, next);
            }
            else Run(() => host.Cache.Configure(next), true, next);
        }
        async void Run(Action work, bool save, CacheSettings next = null)
        {
            if (busy) return;
            busy = true;
            statusRequest++;
            Enabled = false;
            try
            {
                await Task.Run(work);
                if (!save) DisplayUsage(await Task.Run(() => host.Cache.ReadUsage()));
                if (save)
                {
                    host.Model.Cache = next;
                    if (!String.IsNullOrEmpty(host.Cache.Problem)) MessageBox.Show(this, host.Cache.Problem, Text);
                }
            }
            catch (Exception ex) { status.Text = ex.Message; save = false; MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning); }
            finally { savingOptions = null; busy = false; Enabled = true; }
            if (save) Commit();
        }
    }
}
