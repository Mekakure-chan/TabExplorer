using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

namespace TabExplorer
{
    internal static class WebViewSetup
    {
        // Use the same loader and default runtime search as SumiWorker.
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
        [DllImport(@"Sumi\WebView2Loader.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int GetAvailableCoreWebView2BrowserVersionString(string folder,
            [MarshalAs(UnmanagedType.LPWStr)] out string version);

        internal static bool Available()
        {
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Sumi");
            foreach (var name in new[] { "SumiWorker.exe", "Microsoft.Web.WebView2.Core.dll", "WebView2Loader.dll" })
                if (!File.Exists(Path.Combine(folder, name)))
                    throw new IOException("Sumi フォルダーが不完全です。配布 ZIP をすべて展開してください。");
            string version;
            int hr = GetAvailableCoreWebView2BrowserVersionString(null, out version);
            if (hr == unchecked((int)0x80070002)) return false;
            if (hr < 0) throw new IOException("WebView2 の確認に失敗しました（" + hr.ToString("X8") + "）。");
            return !String.IsNullOrWhiteSpace(version);
        }

        const string Bootstrapper = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
        const string SetupFile = "MicrosoftEdgeWebview2Setup.exe";

        internal static bool Official(Uri uri)
        {
            return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                uri.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase);
        }

        static void Download(string path, CancellationToken token)
        {
            var url = new Uri(Bootstrapper);
            for (int hop = 0; hop < 6 && Official(url); hop++)
            {
                token.ThrowIfCancellationRequested();
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.AllowAutoRedirect = false;
                request.Timeout = request.ReadWriteTimeout = 30000;
                using (token.Register(request.Abort))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                    {
                        url = new Uri(url, response.Headers["Location"]);
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK ||
                        !url.AbsolutePath.EndsWith("/" + SetupFile, StringComparison.OrdinalIgnoreCase)) break;
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[65536];
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            if (output.Length + n > 16 * 1024 * 1024) throw new InvalidDataException();
                            output.Write(buffer, 0, n);
                        }
                    }
                    return;
                }
            }
            throw new IOException("Microsoft 公式の配布先を確認できませんでした。");
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        sealed class FileInfoTrust
        {
            public int Size = Marshal.SizeOf(typeof(FileInfoTrust));
            public string Path;
            public IntPtr Handle, Subject;
        }

        [StructLayout(LayoutKind.Sequential)]
        sealed class TrustData
        {
            public int Size = Marshal.SizeOf(typeof(TrustData));
            public IntPtr Policy, Client;
            public int UI = 2, Revocation = 0, Choice = 1;
            public IntPtr File;
            public int Action = 0;
            public IntPtr State, Url;
            public int Flags = 0x80, Context = 0; // check chain except root
            public IntPtr Settings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        static extern int WinVerifyTrust(IntPtr window, ref Guid action, [In] TrustData data);

        internal static bool Trusted(string path)
        {
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var info = new FileInfoTrust { Path = path };
            var data = new TrustData { File = Marshal.AllocHGlobal(info.Size) };
            try
            {
                Marshal.StructureToPtr(info, data.File, false);
                try
                {
                    if (WinVerifyTrust(new IntPtr(-1), ref action, data) != 0) return false;
                }
                finally { Marshal.DestroyStructure(data.File, typeof(FileInfoTrust)); }
            }
            finally { Marshal.FreeHGlobal(data.File); }
            using (var cert = X509Certificate.CreateFromSignedFile(path))
            using (var publisher = new X509Certificate2(cert))
                return publisher.GetNameInfo(X509NameType.SimpleName, false) == "Microsoft Corporation" &&
                    String.Equals(FileVersionInfo.GetVersionInfo(path).OriginalFilename,
                        "MicrosoftEdgeUpdateSetup.exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static void Install(CancellationToken token, IProgress<string> progress)
        {
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "TabExplorer-" + Guid.NewGuid().ToString("N")));
            string path = Path.Combine(dir.FullName, SetupFile);
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(2));
                    Download(path, timeout.Token);
                }
                token.ThrowIfCancellationRequested();
                progress.Report("WebView2 の署名を確認中…");
                // Prevent replacement between signature validation and process creation.
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (!Trusted(path)) throw new IOException("Microsoft の署名を確認できないため、実行を中止しました。");
                    token.ThrowIfCancellationRequested();
                    if (Available()) return;
                    token.ThrowIfCancellationRequested();
                    progress.Report("WebView2 をインストール中…");
                    using (var process = Process.Start(new ProcessStartInfo(path, "/silent /install") {
                        WorkingDirectory = dir.FullName, UseShellExecute = false, CreateNoWindow = true }))
                    {
                        // Never terminate the Microsoft installer, even if the image queue is cancelled.
                        if (!process.WaitForExit(300000))
                            throw new IOException("インストールの完了を確認できませんでした。");
                        // Publication of the installed runtime can lag the bootstrapper exit.
                        for (int attempt = 0; attempt < 12; attempt++)
                        {
                            if (Available()) return;
                            token.ThrowIfCancellationRequested();
                            Thread.Sleep(500);
                        }
                        throw new IOException("WebView2 を検出できませんでした（終了コード " + process.ExitCode + "）。");
                    }
                }
            }
            finally
            {
                try { File.Delete(path); dir.Delete(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
