using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        UpdatePackage installing;
        internal bool UpdateBlocked { get { return closing || IsTransferring || restoring || audioStop != null || sumiStop != null || cancelClosing; } }
        void RequestUpdate(UpdatePackage package)
        {
            if (UpdateBlocked)
            {
                package.Dispose();
                OperationMessage = "処理が終わってから更新してください。";
                return;
            }
            installing = package;
            Close();
        }
        async Task<bool> InstallOnClose()
        {
            var package = installing;
            try
            {
                if (!await SaveState()) throw new IOException("タブ配置を保存できないため、更新を中止しました。");
                await Task.Run(() => package.Apply());
                Program.RestartAfterUpdate = true;
                return true;
            }
            catch (Exception error)
            {
                closing = false;
                Enabled = true;
                if (Panes.Any(p => p.HasPendingPictures)) WakePictures();
                ScheduleSave(SaveRetryDelay);
                MessageBox.Show(this, error.Message, "アップデート", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            finally { installing = null; package.Dispose(); }
        }
    }

    sealed partial class SettingsDialog
    {
        static DateTime? lastCurrent;
        void ShowCurrent()
        {
            updateStatus.Text = "現在最新です";
            updateStatus.ForeColor = ExplorerColors.Accent;
            updateInfo.Text = "確認日時　" + lastCurrent.Value.ToString("yyyy/MM/dd HH:mm") + "　・　GitHub 正式版";
        }
        bool pendingOptions;
        CancellationTokenSource updateWork;
        ReleaseUpdate available;
        internal UpdatePackage Install { get; private set; }
        Label updateStatus, updateInfo;
        Button updateButton;
        ProgressBar updateProgress;

        void BuildUpdatePage(Panel page)
        {
            Caption(page, "現在のバージョン", 24, 75, 220, 28, true);
            Caption(page, "TabExplorer v" + Application.ProductVersion, 266, 75, 292, 28);
            Place(page, new Panel { BackColor = ExplorerColors.Line },24,121,534,1);
            updateStatus = Caption(page, "新しいバージョンを確認できます", 24, 138, 534, 31, true);
            updateInfo = Caption(page, "確認するときだけ GitHub に接続します。", 24, 172, 534, 48);
            if (lastCurrent.HasValue && DateTime.Now - lastCurrent.Value < TimeSpan.FromMinutes(10)) ShowCurrent();
            updateProgress = Place(page, new ProgressBar { Visible = false, AccessibleName = "ダウンロードの進み具合" },
                24, 224, 534, 8);
            updateButton = Place(page, new Button { Text = "更新を確認", FlatStyle = FlatStyle.Flat,
                ForeColor = ExplorerColors.OnAccent, BackColor = ExplorerColors.Accent, Cursor = Cursors.Hand },
                24, 246, 238, 39);
            updateButton.FlatAppearance.BorderSize = 0;
            updateButton.Click += (s,e) => UpdateClick();
            var link = Place(page, new LinkLabel { Text = "更新内容を開く", LinkColor = ExplorerColors.Accent,
                TextAlign = ContentAlignment.MiddleLeft, AccessibleDescription = "GitHub のリリースページを開く" },
                281, 246, 220, 39);
            link.LinkClicked += (s,e) => {
                try
                {
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        available == null ? ReleaseUpdate.Page : available.PageForVersion) { UseShellExecute = true })) { }
                }
                catch (Exception) { updateInfo.Text = "ブラウザーを開けませんでした。"; }
            };
            Caption(page, "更新時はタブと設定を保存し、アプリを再起動します。\n変更前のファイルはアプリと同じ場所にバックアップします。", 24, 306, 534, 65);
        }

        static string VersionChange(ReleaseUpdate release)
        {
            return "Ver" + Application.ProductVersion + " → Ver" + release.Number;
        }

        async void UpdateClick()
        {
            if (updateWork != null) { updateWork.Cancel(); return; }
            var release = available;
            if (release != null)
            {
                if (pendingOptions || host.UpdateBlocked)
                {
                    updateInfo.Text = pendingOptions ? "変更した設定を保存してから、もう一度開いてください。" :
                        "ファイル操作や高画質化が終わってから更新してください。";
                    return;
                }
                if (MessageBox.Show(this, VersionChange(release) + "\n\nタブと設定を保存し、更新後にアプリを再起動します。\n更新を開始しますか？",
                    "アップデート", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            }
            string current = Application.ProductVersion;
            lastCurrent = null;
            updateStatus.ForeColor = SystemColors.ControlText;
            var work = updateWork = new CancellationTokenSource();
            var token = work.Token;
            sections[0].Parent.Enabled = false;
            save.Enabled = false;
            updateButton.Text = "中止";
            updateStatus.Text = release == null ? "更新を確認しています…" : "ダウンロードしています…";
            updateInfo.Text = release == null ? "GitHub の正式リリースを確認します。" : VersionChange(release);
            updateProgress.Value = 0;
            updateProgress.Visible = true;
            updateProgress.Style = release == null ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
            UpdatePackage readyPackage = null;
            try
            {
                if (release == null)
                {
                    var result = await Task.Run(() => ReleaseUpdate.Check(current, token));
                    token.ThrowIfCancellationRequested();
                    available = result;
                    if (result == null) { lastCurrent = DateTime.Now; ShowCurrent(); }
                    else
                    {
                        updateStatus.Text = "更新できます　" + VersionChange(result);
                        updateInfo.Text = "ダウンロードサイズ　" + (result.Size / 1048576.0).ToString("N1") + " MB";
                    }
                }
                else
                {
                    var progress = new Progress<int>(p => {
                        if (updateWork != work || IsDisposed) return;
                        updateProgress.Value = p;
                        if (p == 100) updateStatus.Text = "ダウンロードしたファイルを確認しています…";
                    });
                    readyPackage = await Task.Run(() => release.Download(token, progress));
                    token.ThrowIfCancellationRequested();
                }
            }
            catch (Exception ex)
            {
                if (readyPackage != null) { readyPackage.Dispose(); readyPackage = null; }
                updateStatus.Text = token.IsCancellationRequested ? "中止しました" :
                    release == null ? "更新を確認できませんでした" : "更新を中止しました";
                updateInfo.Text = token.IsCancellationRequested ? "ファイルは変更していません。" :
                    ex is InvalidDataException ? "配布ファイルを確認できません。更新内容のページをご確認ください。" :
                    ex is IOException || ex is UnauthorizedAccessException ? "配布フォルダーの内容、書き込み権限、空き容量をご確認ください。" :
                    "接続を確認し、しばらくしてからもう一度お試しください。";
            }
            finally
            {
                updateWork = null;
                work.Dispose();
                sections[0].Parent.Enabled = true;
                updateButton.Text = available == null ? "更新を確認" : "更新してアプリを再起動";
                updateProgress.Visible = false;
                Changed();
            }
            if (readyPackage != null)
            {
                Install = readyPackage;
                DialogResult = DialogResult.OK;
            }
        }
    }
}
