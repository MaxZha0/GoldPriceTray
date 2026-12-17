using System.IO;
using System.Text.Json;

namespace GoldPriceTray;

/// <summary>界面显示配置，持久化到 %LOCALAPPDATA%\GoldPriceTray\config.json。</summary>
public sealed class AppConfig
{
    public bool ShowGold { get; set; } = true;
    public bool ShowSilver { get; set; } = true;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GoldPriceTray", "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath)) ?? new AppConfig();
        }
        catch
        {
            // 配置损坏则回退默认值
        }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch
        {
            // 写配置失败不影响主流程
        }
    }
}
