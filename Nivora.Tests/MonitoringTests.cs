using System.Buffers.Binary;
using Nivora.Core.Enums;
using Nivora.Core.Models;
using Nivora.Core.Monitoring;
using Nivora.Infrastructure.Hardware;
using Nivora.Infrastructure.Processes;
using Nivora.Infrastructure.Services;
using Nivora.Infrastructure.Storage;
using Nivora.Infrastructure.Windows;
using Nivora.Tests.Mocks;
using Xunit;

namespace Nivora.Tests;

public class CalculatorTests
{
    [Fact]
    public void CpuPercent_IsNormalisedByLogicalProcessors()
    {
        // 1 s of CPU time during 1 s on 4 logical CPUs = 25 %
        double v = TelemetryCalculators.CalculateCpuPercent(TimeSpan.Zero, TimeSpan.FromSeconds(1), 1000, 4);
        Assert.Equal(25, v, 3);
    }

    [Fact]
    public void CpuPercent_HandlesZeroElapsedAndCounterReset()
    {
        Assert.Equal(0, TelemetryCalculators.CalculateCpuPercent(TimeSpan.Zero, TimeSpan.FromSeconds(1), 0, 4));
        Assert.Equal(0, TelemetryCalculators.CalculateCpuPercent(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 1000, 4));
    }

    [Fact]
    public void BytesPerSecond_UsesElapsedTime()
    {
        Assert.Equal(2048, TelemetryCalculators.CalculateBytesPerSecond(0, 1024, 500), 3);
        Assert.Equal(0, TelemetryCalculators.CalculateBytesPerSecond(1000, 10, 1000));
    }

    [Fact]
    public void EffectiveClock_ScalesBaseClock()
    {
        Assert.Equal(3750, TelemetryCalculators.EffectiveClockMhz(2500, 150), 3);
    }

    [Fact]
    public void Staleness_MarksOldAvailableValues()
    {
        var now = DateTimeOffset.Now;
        Assert.Equal(SensorStatus.StaleData, TelemetryCalculators.EvaluateStaleness(SensorStatus.Available, now.AddSeconds(-30), now, TimeSpan.FromSeconds(10)));
        Assert.Equal(SensorStatus.Available, TelemetryCalculators.EvaluateStaleness(SensorStatus.Available, now.AddSeconds(-2), now, TimeSpan.FromSeconds(10)));
        Assert.Equal(SensorStatus.AccessDenied, TelemetryCalculators.EvaluateStaleness(SensorStatus.AccessDenied, now.AddHours(-1), now, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void FormatBytes_UsesRussianUnits()
    {
        Assert.Equal("1 КБ", TelemetryCalculators.FormatBytes(1024));
        Assert.EndsWith("ГБ", TelemetryCalculators.FormatBytes(12L * 1024 * 1024 * 1024));
        Assert.EndsWith("/с", TelemetryCalculators.FormatRate(2048));
    }
}

public class ProcessTreeTests
{
    [Fact]
    public void BuildsHierarchyAndCountsDescendants()
    {
        var list = new[]
        {
            ProcessFactory.Create(1, 0, "root", created: 10),
            ProcessFactory.Create(2, 1, "child-b", created: 20),
            ProcessFactory.Create(3, 1, "child-a", created: 20),
            ProcessFactory.Create(4, 3, "grandchild", created: 30),
        };
        var roots = TelemetryCalculators.BuildProcessTree(list);
        var root = Assert.Single(roots);
        Assert.Equal(3, root.DescendantCount);
        Assert.Equal("child-a", root.Children[0].Process.Name); // sorted by name
        Assert.Single(root.Children[0].Children);
    }

    [Fact]
    public void ReusedParentPid_IsNotTreatedAsParent()
    {
        // pid 5's original parent (pid 1) exited; a newer process reused pid 1
        var list = new[]
        {
            ProcessFactory.Create(1, 0, "newer", created: 500),
            ProcessFactory.Create(5, 1, "orphan", created: 100),
        };
        var roots = TelemetryCalculators.BuildProcessTree(list);
        Assert.Equal(2, roots.Count);
    }

    [Fact]
    public void GroupByApplication_SumsResources()
    {
        var groups = TelemetryCalculators.GroupByApplication(
        [
            ProcessFactory.Create(10, 1, "chrome", cpu: 2, mem: 100),
            ProcessFactory.Create(11, 1, "Chrome", cpu: 3, mem: 50),
            ProcessFactory.Create(12, 1, "code", cpu: 1, mem: 10),
        ]);
        var chrome = groups.Single(g => g.Name.Equals("chrome", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, chrome.Count);
        Assert.Equal(5, chrome.CpuPercent, 3);
        Assert.Equal(150, chrome.MemoryBytes);
    }

    [Theory]
    [InlineData("csrss", 700, true)]
    [InlineData("lsass.exe", 900, true)]
    [InlineData("Idle", 0, true)]
    [InlineData("notepad", 1234, false)]
    public void CriticalProcesses_AreProtected(string name, int pid, bool expected)
    {
        Assert.Equal(expected, ProtectedProcessGuard.IsProtected(name, pid));
    }
}

public class HistoryTests
{
    [Fact]
    public void RingBuffer_KeepsOnlyCapacity()
    {
        var rb = new RingBuffer<int>(3);
        for (int i = 1; i <= 5; i++) rb.Add(i);
        Assert.Equal(3, rb.Count);
        Assert.Equal([3, 4, 5], rb.ToList());
        Assert.Equal(5, rb.Last);
    }

    [Fact]
    public void TimeSeries_IsBoundedAndFiltersByTime()
    {
        var ts = new TimeSeries("k", "n", "%", finePoints: 10, coarsePoints: 10);
        var t0 = DateTime.Now.AddMinutes(-1);
        for (int i = 0; i < 25; i++) ts.Add(t0.AddSeconds(i), i);
        Assert.Equal(10, ts.Count);
        var recent = ts.Since(t0.AddSeconds(20));
        Assert.All(recent, p => Assert.True(p.Time >= t0.AddSeconds(20)));
        Assert.Equal(24, ts.Last!.Value.Value);
    }

    [Fact]
    public void MetricHistory_SkipsMissingValues()
    {
        var h = new MetricHistory(finePoints: 100);
        h.Record("cpu.temp", "Температура CPU", "°C", DateTime.Now, null);
        h.Record("cpu.load", "Загрузка CPU", "%", DateTime.Now, 10);
        Assert.Equal(0, h.Get("cpu.temp")?.Count ?? 0); // no fake zeros for unavailable sensors
        Assert.Equal(1, h.Get("cpu.load")!.Count);
    }

    [Fact]
    public void RangeToSpan_MapsRanges()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), TimeSeries.RangeToSpan(HistoryRange.FiveMinutes));
        Assert.Equal(TimeSpan.MaxValue, TimeSeries.RangeToSpan(HistoryRange.Session));
    }
}

public class SensorRegistryTests
{
    [Fact]
    public void TracksMinMaxAndMarksStaleData()
    {
        var reg = new SensorRegistry();
        var t = DateTimeOffset.Now.AddSeconds(-60);
        reg.Apply([MockHardwareProvider.Reading("a", "A", SensorCategory.Cpu, 40, "°C", t)]);
        reg.Apply([MockHardwareProvider.Reading("a", "A", SensorCategory.Cpu, 60, "°C", t.AddSeconds(1))]);
        var snap = Assert.Single(reg.Snapshot(DateTimeOffset.Now, TimeSpan.FromSeconds(10)));
        Assert.Equal(SensorStatus.StaleData, snap.Status); // old value is never shown as current
        Assert.Equal(40, snap.Min);
        Assert.Equal(60, snap.Max);
    }

    [Fact]
    public void UnavailableSensors_HaveNoValue()
    {
        var reg = new SensorRegistry();
        reg.Apply([MockHardwareProvider.Reading("t", "Temp", SensorCategory.Cpu, 0, "°C", DateTimeOffset.Now, SensorStatus.AccessDenied)]);
        var snap = Assert.Single(reg.Snapshot(DateTimeOffset.Now, TimeSpan.FromSeconds(10)));
        Assert.Null(snap.Value);
        Assert.Equal(SensorStatus.AccessDenied, snap.Status);
    }
}

public class PollingTests
{
    [Fact]
    public async Task PollingService_NeverRunsTwoPollsAtOnce()
    {
        var provider = new MockHardwareProvider { PollDelayMs = 200 };
        var service = new SensorPollingService(provider, capacity: 5);
        var a = service.PollOnceAsync();
        var b = service.PollOnceAsync();
        await Task.WhenAll(a, b);
        Assert.Equal(1, provider.PollCount);
        Assert.Equal(2, (await a).Count);
    }

    [Fact]
    public void PollingService_HistoryIsBounded()
    {
        var service = new SensorPollingService(new MockHardwareProvider(), capacity: 3);
        for (int i = 0; i < 10; i++) service.PollOnce();
        Assert.Equal(3, service.HistoryCount);
    }
}

public class StorageTests
{
    [Fact]
    public void NvmeHealthLog_IsParsed()
    {
        var log = new byte[512];
        log[0] = 0;                                       // critical warning
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1), 323); // 323 K ≈ 49.85 °C
        log[3] = 100;                                     // available spare
        log[4] = 10;                                      // threshold
        log[5] = 7;                                       // percentage used
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(32), 1000);  // data units read
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(48), 2000);  // data units written
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(112), 42);   // power cycles
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(128), 5383); // power-on hours
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(144), 3);    // unsafe shutdowns

        var h = NvmeHealthReader.Parse(log);
        Assert.Equal(49.85, h.TemperatureC, 2);
        Assert.Equal(100, h.AvailableSparePercent);
        Assert.Equal(7, h.PercentageUsed);
        Assert.Equal(1000 * 512_000.0, h.DataReadBytes);
        Assert.Equal(2000 * 512_000.0, h.DataWrittenBytes);
        Assert.Equal(5383, h.PowerOnHours);
        Assert.Equal(42, h.PowerCycles);
        Assert.Equal(3, h.UnsafeShutdowns);
    }
}

public class StartupTests
{
    [Theory]
    [InlineData(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x07, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, false)]
    public void StartupApprovedFlag_IsDecoded(byte[] value, bool enabled)
    {
        Assert.Equal(enabled, StartupMonitoringService.IsEnabledFlag(value));
    }

    [Fact]
    public void MissingStartupApprovedValue_MeansEnabled()
    {
        Assert.True(StartupMonitoringService.IsEnabledFlag(null));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --tray", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Tools\\tool.exe /silent", "C:\\Tools\\tool.exe")]
    [InlineData("C:\\Program Files\\Some App\\run.exe -x", "C:\\Program Files\\Some App\\run.exe")]
    public void ExecutableIsExtractedFromCommand(string command, string expected)
    {
        Assert.Equal(expected, StartupMonitoringService.ExtractExecutable(command));
    }

    [Fact]
    public void ChangeWithoutConfirmation_IsRefused()
    {
        var svc = new StartupMonitoringService();
        var entry = new StartupEntry("x", "X", "C:\\x.exe", "Реестр: HKCU\\...\\Run", true, "", "", true,
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "X", "C:\\x.exe");
        var result = svc.SetEntryEnabled(entry, false, userConfirmed: false);
        Assert.False(result.Success);
    }
}

public class SettingsTests
{
    [Fact]
    public void SettingsRoundTripAndAreClamped()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nivora-test-{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(path);
            var s = svc.Load();
            Assert.Equal(1000, s.PollingIntervalMs);
            s.PollingIntervalMs = 50;        // too fast
            s.BackgroundOpacity = 3;         // out of range
            s.AccentTheme = "Indigo";
            svc.Save(s);
            var loaded = new SettingsService(path).Load();
            Assert.Equal(500, loaded.PollingIntervalMs);
            Assert.Equal(1, loaded.BackgroundOpacity);
            Assert.Equal("Indigo", loaded.AccentTheme);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CorruptSettingsFile_FallsBackToDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nivora-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ not json");
        try
        {
            var s = new SettingsService(path).Load();
            Assert.Equal(1000, s.PollingIntervalMs);
        }
        finally { File.Delete(path); }
    }
}

public class ExportTests
{
    [Fact]
    public void SensorsCsv_EscapesAndKeepsMissingValuesEmpty()
    {
        var exp = new ReportExportService();
        var csv = exp.SerializeSensorsCsv(
        [
            MockHardwareProvider.Reading("a", "Name, with comma", SensorCategory.Cpu, 1.5, "%", DateTimeOffset.Now),
            MockHardwareProvider.Reading("b", "Temp", SensorCategory.Cpu, null, "°C", DateTimeOffset.Now, SensorStatus.AccessDenied),
        ]);
        Assert.Contains("\"Name, with comma\"", csv);
        Assert.DoesNotContain(";0;°C", csv);
    }

    [Fact]
    public void HtmlReport_EncodesContent()
    {
        var html = new ReportExportService().BuildHtmlReport("Отчёт", [("Раздел", [("Ключ", "<script>")])]);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<script>", html);
    }
}
