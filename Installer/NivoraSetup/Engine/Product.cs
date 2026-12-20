using System;
using System.IO;
using System.Reflection;

namespace NivoraSetup.Engine
{
    /// <summary>Static facts about the product being installed.</summary>
    public static class Product
    {
        public const string Name = "NIVORA";
        public const string Publisher = "NIVORA";
        public const string MainExe = "NIVORA.exe";
        public const string UninstallerExe = "Uninstall NIVORA.exe";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NIVORA";
        public const string AppCompatKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
        public const string Description = "Центр мониторинга оборудования и системы Windows";

        public static string Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v.Build >= 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
            }
        }

        public static string DefaultInstallDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);

        /// <summary>User data folder written by the app itself (settings, reports).</summary>
        public static string UserDataDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);

        public static string DesktopShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".lnk");

        public static string StartMenuShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk");

        public static string SelfPath => Assembly.GetExecutingAssembly().Location;
    }
}
