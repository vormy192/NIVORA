using Microsoft.Win32;
using Nivora.Core.Interfaces;
using Nivora.Core.Models;
using Nivora.Infrastructure.Windows;

namespace Nivora.Infrastructure.Services;

/// <summary>
/// Startup entries from the Run keys and Startup folders. Enabling/disabling works exactly like
/// Task Manager: only the "StartupApproved" flag is written; the original entry is never deleted.
/// </summary>
public sealed class StartupMonitoringService : IStartupMonitor
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private readonly bool _elevated = Elevation.IsElevated;

    public IReadOnlyList<StartupEntry> GetEntries()
    {
        var list = new List<StartupEntry>();
        ReadRun(list, Registry.CurrentUser, RunKey, "Реестр: HKCU\\…\\Run", "Run", true);
        ReadRun(list, Registry.LocalMachine, RunKey, "Реестр: HKLM\\…\\Run", "Run", _elevated);
        ReadRun(list, Registry.LocalMachine, RunKey32, "Реестр: HKLM\\WOW6432Node\\…\\Run", "Run32", _elevated);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, "Папка автозагрузки пользователя", true);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, "Общая папка автозагрузки", _elevated);
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public OperationResult SetEntryEnabled(StartupEntry entry, bool enabled, bool userConfirmed)
    {
        if (!userConfirmed) return new OperationResult(false, "Изменение отменено: требуется подтверждение.");
        if (string.IsNullOrEmpty(entry.ApprovedKeyPath)) return new OperationResult(false, "Для этой записи состояние не поддерживается.");
        bool machine = entry.ApprovedKeyPath.StartsWith("HKLM", StringComparison.Ordinal);
        if (machine && !_elevated)
            return new OperationResult(false, "Запись относится ко всем пользователям (HKLM). Чтобы изменить её, перезапустите NIVORA от имени администратора.", true);
        try
        {
            var root = machine ? Registry.LocalMachine : Registry.CurrentUser;
            var sub = entry.ApprovedKeyPath[5..];
            using var key = root.CreateSubKey(sub, true);
            var value = new byte[12];
            value[0] = enabled ? (byte)0x02 : (byte)0x03;
            if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(value, 4);
            key.SetValue(entry.ApprovedValueName, value, RegistryValueKind.Binary);
            return new OperationResult(true, enabled ? $"«{entry.Name}» будет запускаться вместе с Windows." : $"«{entry.Name}» больше не будет запускаться автоматически. Запись сохранена — её можно включить обратно.");
        }
        catch (UnauthorizedAccessException)
        {
            return new OperationResult(false, "Отказано в доступе к реестру. Нужен запуск от имени администратора.", true);
        }
        catch (System.Security.SecurityException)
        {
            return new OperationResult(false, "Отказано в доступе к реестру. Нужен запуск от имени администратора.", true);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, $"Не удалось изменить запись: {ex.Message}");
        }
    }

    private void ReadRun(List<StartupEntry> list, RegistryKey root, string path, string source, string approvedName, bool canModify)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            if (key is null) return;
            string prefix = root == Registry.LocalMachine ? "HKLM" : "HKCU";
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var command = key.GetValue(name)?.ToString() ?? "";
                var exe = ExtractExecutable(command);
                var enabled = ReadApproved(root, approvedName, name);
                var (sig, publisher) = SignatureVerifier.Verify(exe);
                list.Add(new StartupEntry(
                    $"{prefix}:{path}:{name}", name, exe, source, enabled, publisher, sig, canModify,
                    $"{prefix}\\{Approved}{approvedName}", name, command));
            }
        }
        catch { }
    }

    private void ReadFolder(List<StartupEntry> list, string folder, RegistryKey approvedRoot, string source, bool canModify)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            string prefix = approvedRoot == Registry.LocalMachine ? "HKLM" : "HKCU";
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string target = file, args = "";
                if (fileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    (target, args) = ShortcutReader.Read(file);
                    if (target == "") target = file;
                }
                var (sig, publisher) = SignatureVerifier.Verify(target);
                list.Add(new StartupEntry(
                    $"{prefix}:folder:{file}", Path.GetFileNameWithoutExtension(file), target, source,
                    ReadApproved(approvedRoot, "StartupFolder", fileName), publisher, sig, canModify,
                    $"{prefix}\\{Approved}StartupFolder", fileName, string.IsNullOrEmpty(args) ? file : $"{target} {args}"));
            }
        }
        catch { }
    }

    /// <summary>StartupApproved: absent or even first byte = enabled; odd first byte = disabled.</summary>
    public static bool IsEnabledFlag(byte[]? value) => value is null || value.Length == 0 || (value[0] & 1) == 0;

    private static bool ReadApproved(RegistryKey root, string approvedName, string valueName)
    {
        try
        {
            using var key = root.OpenSubKey(Approved + approvedName);
            return IsEnabledFlag(key?.GetValue(valueName) as byte[]);
        }
        catch { return true; }
    }

    /// <summary>Extracts the executable from a Run command line ("C:\x y\a.exe" -arg, or C:\a.exe /b).</summary>
    public static string ExtractExecutable(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : c.Trim('"');
        }
        int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return c[..(exe + 4)];
        int space = c.IndexOf(' ');
        return space > 0 ? c[..space] : c;
    }
}
