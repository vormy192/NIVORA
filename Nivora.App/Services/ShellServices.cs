using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nivora.App.Services;

/// <summary>Small file icons for processes/startup entries, cached by path (UI thread only).</summary>
public static class IconCache
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static ImageSource? _fallback;

    public static ImageSource? Get(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Fallback;
        if (Cache.TryGetValue(path, out var cached)) return cached ?? Fallback;
        ImageSource? img = null;
        try
        {
            var info = new SHFILEINFO();
            IntPtr r = SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 | 0x1 /* SHGFI_ICON | SHGFI_SMALLICON */);
            if (r != IntPtr.Zero && info.hIcon != IntPtr.Zero)
            {
                img = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                img.Freeze();
                DestroyIcon(info.hIcon);
            }
        }
        catch { }
        Cache[path] = img;
        return img ?? Fallback;
    }

    private static ImageSource? Fallback
    {
        get
        {
            if (_fallback != null) return _fallback;
            try
            {
                var info = new SHFILEINFO();
                // generic executable icon (no file access)
                IntPtr r = SHGetFileInfo(".exe", 0x80, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 | 0x1 | 0x10 /* USEFILEATTRIBUTES */);
                if (r != IntPtr.Zero && info.hIcon != IntPtr.Zero)
                {
                    _fallback = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    _fallback.Freeze();
                    DestroyIcon(info.hIcon);
                }
            }
            catch { }
            return _fallback;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}

/// <summary>Explorer integrations: open file location, file properties, clipboard.</summary>
public static class ShellActions
{
    public static bool OpenLocation(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else return false;
            return true;
        }
        catch { return false; }
    }

    public static bool OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    /// <summary>Opens the standard Windows "Properties" dialog of a file.</summary>
    public static bool ShowProperties(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            lpVerb = "properties",
            lpFile = path,
            nShow = 5,
            fMask = 0x0000000C, // SEE_MASK_INVOKEIDLIST
        };
        return ShellExecuteEx(ref info);
    }

    public static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        for (int i = 0; i < 3; i++)
        {
            try { Clipboard.SetText(text); return; }
            catch (COMException) { Thread.Sleep(40); }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string lpVerb;
        public string lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);
}
