using AdbLogCat.Core.Adb;
using AdbLogCat.Core.Config;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Tests;

public class AdbTests
{
    [Fact]
    public void Parses_devices_output()
    {
        const string output =
            "List of devices attached\r\n" +
            "MEJ0222C15018191       device product:DCO-AL00P model:DCO_AL00 device:HWDCO transport_id:6\r\n" +
            "emulator-5554          unauthorized transport_id:2\r\n" +
            "\r\n";

        var devices = AdbClient.ParseDevices(output);

        Assert.Equal(2, devices.Count);
        Assert.Equal("MEJ0222C15018191", devices[0].Serial);
        Assert.True(devices[0].IsOnline);
        Assert.Equal("DCO_AL00", devices[0].Model);
        Assert.Contains("DCO_AL00", devices[0].DisplayName);
        Assert.False(devices[1].IsOnline);
        Assert.True(devices[1].IsUnauthorized);
        Assert.Contains("未授权", devices[1].Detail);
    }

    [Fact]
    public void Parses_modern_ps_output()
    {
        const string output =
            "  PID NAME\n" +
            "    1 init\n" +
            "  3136 com.android.systemui\n" +
            "  4159 com.huawei.android.launcher\n" +
            "    2 [kthreadd]\n";

        var processes = ProcessResolver.ParsePs(output);

        Assert.Equal(3, processes.Count); // [kthreadd] 被过滤
        Assert.Contains(processes, p => p is { Pid: 4159, Name: "com.huawei.android.launcher" });
        Assert.Equal(processes.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase), processes);
    }

    [Fact]
    public void Parses_legacy_ps_output()
    {
        const string output =
            "USER      PID   PPID  VSZ     RSS  WCHAN    ADDR S NAME\n" +
            "root        1     0  12345    678  SyS_epoll 0 S init\n" +
            "u0_a312  4159  1234 999999   1024  SyS_epoll 0 S com.example.shop\n";

        var processes = ProcessResolver.ParsePs(output);

        Assert.Equal(2, processes.Count);
        Assert.Contains(processes, p => p is { Pid: 4159, Name: "com.example.shop" });
    }

    [Fact]
    public void Split_arguments_honours_quotes()
    {
        var args = AdbClient.SplitArguments("-v threadtime -T 200 -b main,system \"a b\"");

        Assert.Equal(new[] { "-v", "threadtime", "-T", "200", "-b", "main,system", "a b" }, args);
    }

    [Fact]
    public void Adb_locator_prefers_existing_path()
    {
        var dir = TestPaths.NewDirectory("locator");
        var existing = Path.Combine(dir, "adb-fake.exe");
        File.WriteAllText(existing, "");
        try
        {
            Assert.Equal(existing, AdbLocator.Locate(existing));
            Assert.NotEqual(existing + ".missing", AdbLocator.Locate(existing));
        }
        finally
        {
            TestPaths.DeleteQuietly(dir);
        }
    }

    [Fact]
    public void Settings_roundtrip()
    {
        var dir = TestPaths.NewDirectory("settings");
        try
        {
            var store = new SettingsStore(dir);
            var settings = new AppSettings
            {
                AdbPath = @"C:\sdk\adb.exe",
                MaxLines = 12345,
                FilterExpression = "pkg:com.example.shop",
                FontSize = 14,
            };

            store.Save(settings);
            var loaded = store.Load();

            Assert.Equal(@"C:\sdk\adb.exe", loaded.AdbPath);
            Assert.Equal(12345, loaded.MaxLines);
            Assert.Equal("pkg:com.example.shop", loaded.FilterExpression);
            Assert.Equal(14, loaded.FontSize);
        }
        finally
        {
            TestPaths.DeleteQuietly(dir);
        }
    }

    [Fact]
    public void Settings_loads_defaults_when_file_is_broken()
    {
        var dir = TestPaths.NewDirectory("broken");
        try
        {
            var store = new SettingsStore(dir);
            File.WriteAllText(store.FilePath, "{ not json");

            var settings = store.Load();

            Assert.NotNull(settings);
            Assert.Equal(200_000, settings.MaxLines);
            Assert.True(File.Exists(store.FilePath + ".bad"));
        }
        finally
        {
            TestPaths.DeleteQuietly(dir);
        }
    }
}
