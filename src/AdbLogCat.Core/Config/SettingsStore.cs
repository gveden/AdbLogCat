using System.Text.Encodings.Web;
using System.Text.Json;

namespace AdbLogCat.Core.Config;

/// <summary>设置读写：<c>%APPDATA%\AdbLogCat\settings.json</c>，损坏时备份并回退默认值。</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    public SettingsStore(string? directory = null)
    {
        Root = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AdbLogCat");
        FilePath = Path.Combine(Root, "settings.json");
    }

    public string Root { get; }

    public string FilePath { get; }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();

            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        }
        catch (Exception)
        {
            TryBackupBrokenFile();
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Root);
            var json = JsonSerializer.Serialize(settings, Options);
            File.WriteAllText(FilePath, json);
        }
        catch (Exception)
        {
            // 设置保存失败不应影响使用
        }
    }

    private void TryBackupBrokenFile()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                File.Copy(FilePath, FilePath + ".bad", overwrite: true);
            }
        }
        catch (Exception)
        {
            // ignore
        }
    }
}
