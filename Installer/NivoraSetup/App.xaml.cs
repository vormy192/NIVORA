using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using NivoraSetup.Engine;

namespace NivoraSetup
{
    public enum SetupMode { Install, Uninstall }

    /// <summary>Parsed command line.</summary>
    public sealed class SetupArgs
    {
        public bool Silent;
        public string Dir;
        public bool? Desktop, StartMenu, Admin, Launch;
        public bool ElevatedInstall;
        public bool FromTemp;
        public string UninstallDir;
        public string Preview;       // dev: open a given page without doing anything
        public string Snapshot;      // dev: save a PNG of the window after Delay ms
        public int Delay = 3500;
        public double PreviewProgress = 0.62;
        public bool ForceUninstallMode;

        public static SetupArgs Parse(string[] a)
        {
            var r = new SetupArgs();
            for (int i = 0; i < a.Length; i++)
            {
                string s = a[i];
                string next() => i + 1 < a.Length ? a[++i] : null;
                bool flag() { var v = next(); return v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase); }
                switch (s.ToLowerInvariant())
                {
                    case "/s": case "/silent": case "--silent": r.Silent = true; break;
                    case "/nodesktop": r.Desktop = false; break;
                    case "/nostartmenu": r.StartMenu = false; break;
                    case "/launch": r.Launch = true; break;
                    case "--elevated-install": r.ElevatedInstall = true; break;
                    case "--dir": r.Dir = next(); break;
                    case "--desktop": r.Desktop = flag(); break;
                    case "--startmenu": r.StartMenu = flag(); break;
                    case "--admin": r.Admin = flag(); break;
                    case "--launch": r.Launch = flag(); break;
                    case "--from-temp": r.FromTemp = true; break;
                    case "--uninstall-dir": r.UninstallDir = next(); break;
                    case "--uninstall": r.ForceUninstallMode = true; break;
                    case "--preview": r.Preview = next(); break;
                    case "--snapshot": r.Snapshot = next(); break;
                    case "--delay": int.TryParse(next(), out r.Delay); break;
                    case "--progress": double.TryParse(next(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out r.PreviewProgress); break;
                    default:
                        if (s.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) r.Dir = s.Substring(3).Trim('"');
                        break;
                }
            }
            return r;
        }
    }

    public partial class App : Application
    {
        public static SetupArgs Args { get; private set; }
        public static SetupMode Mode { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Args = SetupArgs.Parse(e.Args);
            if (Args.Preview != null)
                Mode = Args.Preview.StartsWith("uninstall") ? SetupMode.Uninstall : SetupMode.Install;
            else
                Mode = Payload.IsPresent && !Args.ForceUninstallMode ? SetupMode.Install : SetupMode.Uninstall;

            DispatcherUnhandledException += (s, ex) =>
            {
                MessageBox.Show("Непредвиденная ошибка установщика:\n" + ex.Exception.Message, "NIVORA", MessageBoxButton.OK, MessageBoxImage.Error);
                ex.Handled = true;
            };

            if (Args.Preview == null && Mode == SetupMode.Uninstall)
            {
                if (string.IsNullOrEmpty(Args.UninstallDir))
                    Args.UninstallDir = File.Exists(Path.Combine(Path.GetDirectoryName(Product.SelfPath), Product.MainExe))
                        ? Path.GetDirectoryName(Product.SelfPath)
                        : InstallEngine.FindExistingInstallDir();

                // The uninstaller lives inside the folder it must delete: hand over to a temp copy first.
                if (!Args.FromTemp && !string.IsNullOrEmpty(Args.UninstallDir) &&
                    Product.SelfPath.StartsWith(Args.UninstallDir, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string temp = Path.Combine(Path.GetTempPath(), "nivora-uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                        File.Copy(Product.SelfPath, temp, true);
                        string args = "--from-temp --uninstall-dir \"" + Args.UninstallDir.TrimEnd('\\') + "\"" + (Args.Silent ? " /S" : "");
                        Process.Start(new ProcessStartInfo(temp, args) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
                        Shutdown(0);
                        return;
                    }
                    catch { /* fall through and try in place */ }
                }
            }

            if (Args.Silent && Args.Preview == null)
            {
                int code = RunSilent();
                Shutdown(code);
                return;
            }

            var w = new MainWindow();
            MainWindow = w;
            w.Show();
        }

        private static int RunSilent()
        {
            try
            {
                if (Mode == SetupMode.Install)
                {
                    var o = new InstallOptions
                    {
                        InstallDir = Args.Dir ?? InstallEngine.FindExistingInstallDir() ?? Product.DefaultInstallDir,
                        DesktopShortcut = Args.Desktop ?? true,
                        StartMenuShortcut = Args.StartMenu ?? true,
                        RunAsAdmin = Args.Admin ?? false,
                        LaunchAfter = Args.Launch ?? false,
                    };
                    InstallEngine.Install(o, null, CancellationToken.None);
                    if (o.LaunchAfter) InstallEngine.Launch(o.InstallDir);
                }
                else
                {
                    if (string.IsNullOrEmpty(Args.UninstallDir)) return 2;
                    InstallEngine.Uninstall(Args.UninstallDir, keepUserData: true, null, CancellationToken.None);
                    InstallEngine.ScheduleSelfDelete();
                }
                return 0;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "nivora-setup-error.log"), ex.ToString()); } catch { }
                return 1;
            }
        }
    }
}
