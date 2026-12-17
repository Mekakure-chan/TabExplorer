using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TabExplorer
{
    // One user-protected data key per database. No unencrypted disk fallback.
    // All calls are serialized by ThumbnailCache. Each value has a fresh 96-bit
    // nonce and a 128-bit tag. The path digest, timestamp and length are AAD.
    sealed class ThumbnailCipher : IDisposable
    {
        const string Lib = "bcrypt.dll";
        const int Header = 32;
        [StructLayout(LayoutKind.Sequential)]
        struct Auth
        {
            public int Size, Version;
            public IntPtr Nonce; public int NonceLength;
            public IntPtr Associated; public int AssociatedLength;
            public IntPtr Tag; public int TagLength;
            public IntPtr Context; public int ContextLength, Aad;
            public long Data;
            public int Flags;
        }
        [DllImport(Lib, CharSet=CharSet.Unicode, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr provider, string algorithm, string implementation, int flags);
        [DllImport(Lib, CharSet=CharSet.Unicode, ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int BCryptSetProperty(IntPtr provider, string property, byte[] value, int length, int flags);
        [DllImport(Lib)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int BCryptGenerateSymmetricKey(IntPtr provider, out IntPtr key, IntPtr buffer, int size, byte[] data, int length, int flags);
        [DllImport(Lib)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int BCryptEncrypt(IntPtr key, IntPtr input, int length, ref Auth auth, IntPtr iv, int ivLength,
            IntPtr output, int capacity, out int actual, int flags);
        [DllImport(Lib)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int BCryptDecrypt(IntPtr key, IntPtr input, int length, ref Auth auth, IntPtr iv, int ivLength,
            IntPtr output, int capacity, out int actual, int flags);
        [DllImport(Lib)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int BCryptDestroyKey(IntPtr key);
        [DllImport(Lib)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int BCryptCloseAlgorithmProvider(IntPtr provider, int flags);

        IntPtr key, provider;
        readonly RNGCryptoServiceProvider random = new RNGCryptoServiceProvider();
        static readonly byte[] purpose = Encoding.ASCII.GetBytes("TabExplorer.ThumbnailStore.1");
        static void Check(int result)
        {
            if (result != 0) throw new CryptographicException(result);
        }
        public ThumbnailCipher(byte[] wrapped, Action<byte[]> save)
        {
            byte[] raw = null;
            try
            {
                if (wrapped == null)
                {
                    raw = new byte[32];
                    random.GetBytes(raw);
                    save(ProtectedData.Protect(raw, purpose, DataProtectionScope.CurrentUser));
                }
                else raw = ProtectedData.Unprotect(wrapped, purpose, DataProtectionScope.CurrentUser);
                if (raw.Length != 32) throw new CryptographicException();
                Check(BCryptOpenAlgorithmProvider(out provider, "AES", null, 0));
                var mode = Encoding.Unicode.GetBytes("ChainingModeGCM\0");
                Check(BCryptSetProperty(provider, "ChainingMode", mode, mode.Length, 0));
                Check(BCryptGenerateSymmetricKey(provider, out key, IntPtr.Zero, 0, raw, raw.Length, 0));
            }
            catch { Dispose(); throw; }
            finally { if (raw != null) Array.Clear(raw, 0, raw.Length); }
        }
        public byte[] Transform(string id, long stamp, long size, byte[] input, bool encrypt)
        {
            // Original Ver1.17 DPAPI records remain readable without rebuilding them.
            if (!encrypt && (input.Length <= Header || input[0] != 'T' || input[1] != 'E' || input[2] != 'G' || input[3] != 1))
                return ProtectedData.Unprotect(input, Encoding.ASCII.GetBytes(id), DataProtectionScope.CurrentUser);

            var associated = Encoding.ASCII.GetBytes(id + "|" + stamp.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + size.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var data = encrypt ? input : new byte[input.Length - Header];
            var value = encrypt ? new byte[data.Length + Header] : input;
            if (encrypt)
            {
                value[0] = (byte)'T'; value[1] = (byte)'E'; value[2] = (byte)'G'; value[3] = 1;
                byte[] nonce = new byte[12];
                random.GetBytes(nonce);
                Buffer.BlockCopy(nonce,0,value,4,nonce.Length);
            }
            GCHandle body = default(GCHandle), packet = default(GCHandle), aad = default(GCHandle);
            try
            {
                body = GCHandle.Alloc(data, GCHandleType.Pinned);
                packet = GCHandle.Alloc(value, GCHandleType.Pinned);
                aad = GCHandle.Alloc(associated, GCHandleType.Pinned);
                IntPtr clear = body.AddrOfPinnedObject(), start = packet.AddrOfPinnedObject();
                var auth = new Auth { Size = Marshal.SizeOf(typeof(Auth)), Version = 1,
                    Nonce = start + 4, NonceLength = 12, Tag = start + 16, TagLength = 16,
                    Associated = aad.AddrOfPinnedObject(), AssociatedLength = associated.Length };
                int count, n = data.Length;
                if (encrypt) Check(BCryptEncrypt(key,clear,n,ref auth,IntPtr.Zero,0,start+Header,n,out count,0));
                else Check(BCryptDecrypt(key,start+Header,n,ref auth,IntPtr.Zero,0,clear,n,out count,0));
                if (count != n) throw new CryptographicException();
                return encrypt ? value : data;
            }
            finally
            {
                if (body.IsAllocated) body.Free();
                if (packet.IsAllocated) packet.Free();
                if (aad.IsAllocated) aad.Free();
            }
        }
        public void Dispose()
        {
            if (key != IntPtr.Zero) BCryptDestroyKey(key);
            if (provider != IntPtr.Zero) BCryptCloseAlgorithmProvider(provider,0);
            key = provider = IntPtr.Zero;
            random.Dispose();
        }
    }
}