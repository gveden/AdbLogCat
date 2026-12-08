using System.IO;

namespace AdbLogCat.App;

/// <summary>
/// 应用数据目录：优先 <c>%APPDATA%\AdbLogCat</c>；若该目录不可写（受限令牌、权限收紧等），
/// 回退到程序目录下的 <c>data</c>，实现绿色/便携模式；再不行才用临时目录。
/// </summary>
internal static class AppPaths
{
    private static readonly Lazy<string> LazyDirectory = new(Resolve);

    public static string DataDirectory => LazyDirectory.Value;

    public static bool IsPortable { get; private set; }

    private static string Resolve()
    {
        var roaming = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AdbLogCat");

        if (TryWrite(roaming)) return roaming;

        var portable = Path.Combine(AppContext.BaseDirectory, "data");
        if (TryWrite(portable))
        {
            IsPortable = true;
            return portable;
        }

        var temp = Path.Combine(Path.GetTempPath(), "AdbLogCat");
        Directory.CreateDirectory(temp);
        IsPortable = true;
        return temp;
    }

    private static bool TryWrite(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
