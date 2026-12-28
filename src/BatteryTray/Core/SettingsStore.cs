using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BatteryTray.Core;

/// <summary>标定条目（手动标定协议用）。</summary>
public sealed class CalibrationEntry
{
    public ushort Vid { get; set; }
    public ushort Pid { get; set; }
    public int ReportId { get; set; }
    public int ByteIndex { get; set; }
    public double Multiplier { get; set; } = 1;
    public double Offset { get; set; }
    /// <summary>可选请求帧（hex，空格分隔）；读之前先写出去。</summary>
    public string? RequestHex { get; set; }
    public int TimeoutMs { get; set; } = 800;

    [JsonIgnore]
    public byte[]? RequestFrame
    {
        get
        {
            if (string.IsNullOrWhiteSpace(RequestHex)) return null;
            var parts = RequestHex.Split(new[] { ' ', ',', '-' }, StringSplitOptions.RemoveEmptyEntries);
            var bytes = new List<byte>(parts.Length);
            foreach (var p in parts)
            {
                if (!byte.TryParse(p, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) return null;
                bytes.Add(b);
            }
            return bytes.Count == 0 ? null : bytes.ToArray();
        }
    }
}

/// <summary>应用设置（存应用目录 settings.json；不可写时回落 %LocalAppData%\BatteryTray\；旧位置自动迁移）。</summary>
public sealed class AppSettings
{
    public int IntervalSeconds { get; set; } = 60;
    public bool MonitorKeyboard { get; set; } = true;
    public List<CalibrationEntry> Calibrations { get; set; } = new();

    /// <summary>低电量提醒阈值（%），默认 15。</summary>
    public int LowBatteryPercent { get; set; } = 15;

    /// <summary>同一设备低电量提醒最小间隔（小时），默认 24；0=每次都提醒。</summary>
    public double LowBatteryIntervalHours { get; set; } = 24;

    /// <summary>各设备上次低电量提醒时间（持久化，跨启动生效“一天一次”）。</summary>
    public Dictionary<string, DateTimeOffset> LowBatteryLastAlert { get; set; } = new();
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly object Gate = new();
    private static AppSettings? _cache;
    private static bool _useLegacyFallback;

    /// <summary>应用目录（exe 所在目录）下的配置文件。</summary>
    public static string FilePath =>
        _useLegacyFallback ? LegacyFilePath : Path.Combine(AppPaths.Dir, "settings.json");

    /// <summary>旧位置（%LOCALAPPDATA%\BatteryTray\），用于一次性迁移与写入回落。</summary>
    public static string LegacyFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BatteryTray", "settings.json");

    /// <summary>LocalAppData 下的兜底目录（应用目录不可写时用）。</summary>
    public static string DirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatteryTray");

    public static AppSettings Load()
    {
        lock (Gate)
        {
            if (_cache != null) return _cache;

            // 一次性迁移：应用目录没有配置而旧位置有 → 拷贝过来
            try
            {
                if (!File.Exists(FilePath) && File.Exists(LegacyFilePath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.Copy(LegacyFilePath, FilePath, overwrite: true);
                }
            }
            catch { /* 迁移失败走默认 */ }

            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOpts);
                    if (s != null) { _cache = s; return _cache; }
                }
            }
            catch { /* 损坏 → 默认值 */ }
            _cache = new AppSettings();
            return _cache;
        }
    }

    public static void Save(AppSettings settings)
    {
        lock (Gate)
        {
            _cache = settings;
            try
            {
                SaveCore(FilePath, settings);
            }
            catch
            {
                // 应用目录不可写 → 回落 LocalAppData（仅一次）
                try
                {
                    if (!_useLegacyFallback)
                    {
                        _useLegacyFallback = true;
                        SaveCore(LegacyFilePath, settings);
                    }
                }
                catch { /* 持久化失败：内存态继续生效 */ }
            }
        }
    }

    private static void SaveCore(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOpts));
        File.Move(tmp, path, overwrite: true);
    }

    public static void InvalidateCache() { lock (Gate) _cache = null; }

    public static CalibrationEntry? FindCalibration(ushort vid, ushort pid)
    {
        var s = Load();
        foreach (var c in s.Calibrations)
            if (c.Vid == vid && c.Pid == pid) return c;
        return null;
    }

    public static void UpsertCalibration(CalibrationEntry entry)
    {
        var s = Load();
        s.Calibrations.RemoveAll(c => c.Vid == entry.Vid && c.Pid == entry.Pid);
        s.Calibrations.Add(entry);
        Save(s);
    }

    public static int IntervalMs()
    {
        int sec = Load().IntervalSeconds;
        return Math.Clamp(sec, 30, 1800) * 1000; // 30 秒 ~ 30 分钟
    }
}
