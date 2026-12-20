using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Nivora.Infrastructure.Windows;

/// <summary>
/// Authenticode check through WinVerifyTrust, with Windows catalog lookup for in-box files.
/// Revocation checks are disabled and URL retrieval is cache-only, so nothing is sent over the network.
/// </summary>
public static class SignatureVerifier
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private static readonly Dictionary<string, (string Status, string Publisher)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();

    public static (string Status, string Publisher) Verify(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return ("Файл не найден", "");
        lock (Sync)
        {
            if (Cache.TryGetValue(path, out var cached)) return cached;
        }
        var result = VerifyCore(path);
        lock (Sync) Cache[path] = result;
        return result;
    }

    private static (string, string) VerifyCore(string path)
    {
        string publisher = "";
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            publisher = cert.GetNameInfo(X509NameType.SimpleName, false);
        }
        catch { /* not embedded-signed */ }

        int embedded = VerifyEmbedded(path);
        if (embedded == 0) return ("Подписан", publisher);
        if (publisher == "" && VerifyCatalog(path) is string catalogSigner) return ("Подписан (каталог Windows)", catalogSigner);
        if (embedded == unchecked((int)0x800B0100)) // TRUST_E_NOSIGNATURE
            return ("Не подписан", CompanyFromVersion(path));
        if (publisher != "") return ("Подпись недействительна", publisher);
        return ("Не подписан", CompanyFromVersion(path));
    }

    private static string CompanyFromVersion(string path)
    {
        try { return System.Diagnostics.FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim() ?? ""; }
        catch { return ""; }
    }

    private static int VerifyEmbedded(string path)
    {
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,            // WTD_UI_NONE
                fdwRevocationChecks = 0,   // WTD_REVOKE_NONE
                dwUnionChoice = 1,         // WTD_CHOICE_FILE
                pUnion = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x1000 | 0x80, // WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE
            };
            var guid = GenericVerifyV2;
            return WinVerifyTrust(new IntPtr(-1), ref guid, ref data);
        }
        catch { return -1; }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }

    private static string? VerifyCatalog(string path)
    {
        IntPtr admin = IntPtr.Zero;
        try
        {
            if (!CryptCATAdminAcquireContext2(out admin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int size = 0;
            CryptCATAdminCalcHashFromFileHandle2(admin, fs.SafeFileHandle.DangerousGetHandle(), ref size, null, 0);
            if (size <= 0) return null;
            var hash = new byte[size];
            if (!CryptCATAdminCalcHashFromFileHandle2(admin, fs.SafeFileHandle.DangerousGetHandle(), ref size, hash, 0)) return null;
            IntPtr cat = CryptCATAdminEnumCatalogFromHash(admin, hash, size, 0, IntPtr.Zero);
            if (cat == IntPtr.Zero) return null;
            CryptCATAdminReleaseCatalogContext(admin, cat, 0);
            return "Microsoft Windows";
        }
        catch { return null; }
        finally
        {
            if (admin != IntPtr.Zero) CryptCATAdminReleaseContext(admin, 0);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pUnion;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem, string hashAlgorithm, IntPtr strongHashPolicy, uint flags);
    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, IntPtr file, ref int hashSize, byte[]? hash, uint flags);
    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash, int hashSize, uint flags, IntPtr prevCatalog);
    [DllImport("wintrust.dll")]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catalog, uint flags);
    [DllImport("wintrust.dll")]
    private static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);
}
