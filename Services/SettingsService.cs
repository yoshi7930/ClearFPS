using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearFPS.Models;

namespace ClearFPS.Services;

/// <summary>
/// 設定ファイルの読み込み・保存を管理するサービス
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string SettingsFilePath { get; }

    public SettingsService()
    {
        var appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ClearFPS");
        Directory.CreateDirectory(appDataDir);
        SettingsFilePath = Path.Combine(appDataDir, "settings.json");
    }

    /// <summary>設定を読み込む（存在しない・破損時はデフォルト値を返す）</summary>
    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    Sanitize(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // 読み込み失敗時はデフォルト設定で継続
        }

        var defaults = new AppSettings();
        Save(defaults);
        return defaults;
    }

    /// <summary>設定をJSONファイルへ保存する</summary>
    public void Save(AppSettings settings)
    {
        try
        {
            Sanitize(settings);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // 保存失敗時はアプリを落とさず無視
        }
    }

    private static void Sanitize(AppSettings settings)
    {
        settings.FontSize = Math.Clamp(settings.FontSize, 9.0, 48.0);
        settings.BackgroundOpacity = Math.Clamp(settings.BackgroundOpacity, 0.0, 1.0);
        settings.UpdateIntervalMs = Math.Clamp(settings.UpdateIntervalMs, 100, 2000);
        if (string.IsNullOrWhiteSpace(settings.FontFamily))
        {
            settings.FontFamily = "Consolas";
        }
    }
}
