namespace AdbLogCat.Core.Tests;

/// <summary>测试用临时目录。放在输出目录下，避免受限环境下 %TEMP% 不可写。</summary>
internal static class TestPaths
{
    public static string NewDirectory(string prefix)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-tmp");
        Directory.CreateDirectory(root);
        var directory = Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    public static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // 文件仍被占用时忽略
        }
        catch (UnauthorizedAccessException)
        {
            // 忽略
        }
    }
}
