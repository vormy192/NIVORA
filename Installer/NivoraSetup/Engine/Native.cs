using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NivoraSetup.Engine
{
    internal static class Native
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);

        /// <summary>Windows 11: native rounded corners + subtle border for a borderless window.</summary>
        public static void ApplyModernFrame(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
                int border = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
                DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
            }
            catch { /* older Windows: square corners are fine */ }
        }

        /// <summary>Tell Explorer that shortcuts / icons changed.</summary>
        public static void NotifyShellAssociationsChanged()
        {
            try { SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }
}
