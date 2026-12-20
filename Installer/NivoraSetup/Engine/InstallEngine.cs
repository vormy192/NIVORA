using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.AccessControl;
using System.Threading;
using Microsoft.Win32;

namespace NivoraSetup.Engine
{
    public sealed class InstallOptions
    {
        public string InstallDir = Product.DefaultInstallDir;
        public bool DesktopShortcut = true;
        public bool StartMenuShortcut = true;
        public bool RunAsAdmin = false;
        public bool LaunchAfter = true;
    }

    public struct ProgressInfo
    {
        public double Fraction;   // 0..1
        public string Stage;      // human readable stage
        public string Detail;     // current file etc.
    }

    public sealed class AccessNeededException : Exception
    {
        public AccessNeededException(string dir, Exception inner) : base("Нет прав на запись в " + dir, inner) { }
    }

    /// <summary>Installs / uninstalls NIVORA. Pure logic, no UI.</summary>
    public static class InstallEngine
    {
        // ---------- Discovery ----------

        public static string FindExistingInstallDir()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Product.UninstallKey))
                {
                    var dir = key?.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, Product.MainExe))) return dir;
                }
            }
            catch { }
            return null;
        }

        public static bool CanWriteTo(string dir)
        {
            try
            {
                string probeRoot = dir;
                while (!string.IsNullOrEmpty(probeRoot) && !Directory.Exists(probeRoot))
                    probeRoot = Path.GetDirectoryName(probeRoot);
                if (string.IsNullOrEmpty(probeRoot)) return false;
                string probe = Path.Combine(probeRoot, ".nivora-write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        public static long FreeSpace(string dir)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(dir));
                return new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return -1; }
        }

        public static Process[] RunningInstances(string installDir)
        {
            var name = Path.GetFileNameWithoutExtension(Product.MainExe);
            var result = new List<Process>();
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    var path = p.MainModule?.FileName;
                    if (installDir == null || path == null ||
                        path.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                        result.Add(p);
                }
                catch { result.Add(p); }
            }
            return result.ToArray();
        }

        public static void CloseRunningInstances(string installDir)
        {
            foreach (var p in RunningInstances(installDir))
            {
                try
                {
                    p.CloseMainWindow();
                    if (!p.WaitForExit(3000)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
            }
        }

        // ---------- Install ----------

        public static void Install(InstallOptions o, IProgress<ProgressInfo> progress, CancellationToken ct)
        {
            string dir = Path.GetFullPath(o.InstallDir);
            bool existedBefore = File.Exists(Path.Combine(dir, Product.MainExe));
            var created = new List<string>();

            Report(progress, 0.0, "Подготовка", "Проверяем место установки…");
            try { Directory.CreateDirectory(dir); }
            catch (UnauthorizedAccessException ex) { throw new AccessNeededException(dir, ex); }
            if (!CanWriteTo(dir)) throw new AccessNeededException(dir, null);

            CloseRunningInstances(dir);

            try
            {
                using (var stream = Payload.Open())
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var entries = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                    long total = Math.Max(1, entries.Sum(e => e.Length));
                    long done = 0;
                    var buffer = new byte[1 << 17];
                    // Files occupy 0..92% of the bar, registration the rest.
                    foreach (var entry in entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        string target = Path.GetFullPath(Path.Combine(dir, entry.FullName));
                        if (!target.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                            continue; // zip-slip guard
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        Report(progress, 0.92 * done / total, "Распаковка файлов", entry.FullName.Replace('/', '\\'));

                        if (!File.Exists(target)) created.Add(target);
                        WriteWithRetry(target, entry, buffer, ct, b =>
                        {
                            done += b;
                            Report(progress, 0.92 * done / total, "Распаковка файлов", entry.FullName.Replace('/', '\\'));
                        });
                        File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
                    }
                }
            }
            catch (UnauthorizedAccessException ex) { Rollback(dir, created, existedBefore); throw new AccessNeededException(dir, ex); }
            catch { Rollback(dir, created, existedBefore); throw; }

            ct.ThrowIfCancellationRequested();
            string exe = Path.Combine(dir, Product.MainExe);
            string uninstaller = Path.Combine(dir, Product.UninstallerExe);

            Report(progress, 0.94, "Создание ярлыков", "Меню «Пуск» и рабочий стол");
            string desktopLnk = null, startLnk = null;
            if (o.StartMenuShortcut)
            {
                try { ShellLink.Create(Product.StartMenuShortcut, exe, dir, Product.Description, exe); startLnk = Product.StartMenuShortcut; } catch { }
            }
            if (o.DesktopShortcut)
            {
                try { ShellLink.Create(Product.DesktopShortcut, exe, dir, Product.Description, exe); desktopLnk = Product.DesktopShortcut; } catch { }
            }

            Report(progress, 0.97, "Регистрация в системе", "Программы и компоненты");
            SetRunAsAdmin(exe, o.RunAsAdmin);
            Register(dir, exe, uninstaller, desktopLnk, startLnk);
            Native.NotifyShellAssociationsChanged();

            Report(progress, 1.0, "Готово", "NIVORA установлен");
        }

        private static void WriteWithRetry(string target, ZipArchiveEntry entry, byte[] buffer, CancellationToken ct, Action<int> onBytes)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
                    using (var input = entry.Open())
                    using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                    {
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                            onBytes(read);
                        }
                    }
                    return;
                }
                catch (IOException) when (attempt < 4)
                {
                    Thread.Sleep(400 * (attempt + 1)); // file briefly locked (AV scan, closing app)
                }
            }
        }

        private static void Rollback(string dir, List<string> created, bool existedBefore)
        {
            foreach (var f in created) { try { File.Delete(f); } catch { } }
            if (!existedBefore) { try { Directory.Delete(dir, true); } catch { } }
        }

        private static void Register(string dir, string exe, string uninstaller, string desktopLnk, string startLnk)
        {
            long sizeKb = 0;
            try { sizeKb = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024; } catch { }

            using (var key = Registry.CurrentUser.CreateSubKey(Product.UninstallKey))
            {
                key.SetValue("DisplayName", Product.Name);
                key.SetValue("DisplayVersion", Product.Version);
                key.SetValue("Publisher", Product.Publisher);
                key.SetValue("Comments", Product.Description + " · бесплатно");
                key.SetValue("DisplayIcon", exe + ",0");
                key.SetValue("InstallLocation", dir);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                key.SetValue("UninstallString", "\"" + uninstaller + "\"");
                key.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /S");
                key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeKb), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("NivoraDesktopShortcut", desktopLnk ?? "");
                key.SetValue("NivoraStartMenuShortcut", startLnk ?? "");
            }
        }

        private static void SetRunAsAdmin(string exe, bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Product.AppCompatKey))
                {
                    if (enable) key.SetValue(exe, "~ RUNASADMIN");
                    else if (key.GetValue(exe) != null) key.DeleteValue(exe, false);
                }
            }
            catch { }
        }

        public static void Launch(string installDir)
        {
            var exe = Path.Combine(installDir, Product.MainExe);
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = installDir });
        }

        // ---------- Uninstall ----------

        public static void Uninstall(string dir, bool keepUserData, IProgress<ProgressInfo> progress, CancellationToken ct)
        {
            Report(progress, 0.02, "Подготовка", "Закрываем NIVORA…");
            CloseRunningInstances(dir);

            string desktopLnk = null, startLnk = null;
            using (var key = Registry.CurrentUser.OpenSubKey(Product.UninstallKey))
            {
                desktopLnk = key?.GetValue("NivoraDesktopShortcut") as string;
                startLnk = key?.GetValue("NivoraStartMenuShortcut") as string;
            }

            Report(progress, 0.08, "Удаление ярлыков", "Рабочий стол и меню «Пуск»");
            foreach (var lnk in new[] { desktopLnk, startLnk, Product.DesktopShortcut, Product.StartMenuShortcut })
            {
                if (string.IsNullOrEmpty(lnk)) continue;
                try
                {
                    if (File.Exists(lnk) && LooksLikeOurShortcut(lnk, dir)) File.Delete(lnk);
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                var files = new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories);
                int i = 0;
                foreach (var f in files)
                {
                    ct.ThrowIfCancellationRequested();
                    i++;
                    Report(progress, 0.1 + 0.8 * i / Math.Max(1, files.Length), "Удаление файлов", f.FullName.Substring(dir.Length).TrimStart('\\'));
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try { f.Attributes = FileAttributes.Normal; f.Delete(); break; }
                        catch (IOException) { Thread.Sleep(300); }
                        catch (UnauthorizedAccessException) { Thread.Sleep(300); }
                    }
                }
                try { Directory.Delete(dir, true); } catch { }
            }

            Report(progress, 0.93, "Очистка системы", "Записи реестра");
            try { SetRunAsAdmin(Path.Combine(dir ?? "", Product.MainExe), false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(Product.UninstallKey, false); } catch { }

            if (!keepUserData)
            {
                Report(progress, 0.97, "Очистка системы", "Настройки и отчёты");
                try { if (Directory.Exists(Product.UserDataDir)) Directory.Delete(Product.UserDataDir, true); } catch { }
            }
            Native.NotifyShellAssociationsChanged();
            Report(progress, 1.0, "Готово", "NIVORA удалён");
        }

        private static bool LooksLikeOurShortcut(string lnk, string dir)
        {
            // The shortcut stores the target path as UTF-16 text; a cheap check that it points into our folder.
            try
            {
                if (string.IsNullOrEmpty(dir)) return true;
                var bytes = File.ReadAllBytes(lnk);
                var text = System.Text.Encoding.Unicode.GetString(bytes) + System.Text.Encoding.Default.GetString(bytes);
                return text.IndexOf(Product.MainExe, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return true; }
        }

        /// <summary>Schedules deletion of the running (temp) uninstaller after it exits.</summary>
        public static void ScheduleSelfDelete()
        {
            try
            {
                var self = Product.SelfPath;
                if (!self.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;
                Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & del /f /q \"" + self + "\"")
                {
                    CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden
                });
            }
            catch { }
        }

        private static void Report(IProgress<ProgressInfo> p, double f, string stage, string detail)
        {
            p?.Report(new ProgressInfo { Fraction = Math.Max(0, Math.Min(1, f)), Stage = stage, Detail = detail });
        }
    }
}
