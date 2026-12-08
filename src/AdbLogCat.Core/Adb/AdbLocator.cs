namespace AdbLogCat.Core.Adb;

/// <summary>定位 adb.exe：显式路径 → ANDROID_HOME → PATH → 常见安装位置。</summary>
public static class AdbLocator
{
    public static string? Locate(string? preferred = null)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && File.Exists(preferred))
        {
            return preferred;
        }

        foreach (var variable in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
        {
            var root = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrWhiteSpace(root)) continue;

            var candidate = Path.Combine(root, "platform-tools", "adb.exe");
            if (File.Exists(candidate)) return candidate;
        }

        var onPath = SearchPath("adb.exe");
        if (onPath is not null) return onPath;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var common = new[]
        {
            Path.Combine(local, "Android", "Sdk", "platform-tools", "adb.exe"),
            @"C:\Android\platform-tools\adb.exe",
            @"C:\platform-tools\adb.exe",
        };
        foreach (var candidate in common)
        {
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static string? SearchPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // PATH 里有非法字符的目录，跳过
            }
        }

        return null;
    }
}
