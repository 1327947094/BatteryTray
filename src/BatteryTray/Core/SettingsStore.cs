using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BatteryTray.Core;

/// <summary>标定条目（手动标定协议用）。</summary>
public sealed class CalibrationEntry
{
    internal CalibrationEntry Copy() => (CalibrationEntry)MemberwiseClone();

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
    internal AppSettings Copy()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.Calibrations = Calibrations.ConvertAll(c => c.Copy());
        copy.LowBatteryLastAlert = new(LowBatteryLastAlert);
        return copy;
    }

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
    public static string LegacyFilePath => Path.Combine(DirectoryPath, "settings.json");

    public static string DirectoryPath => AppPaths.LocalDataDir;

    public static AppSettings Load()
    {
        lock (Gate)
        {
            if (_cache != null) return _cache.Copy();

            // 回退写入后应用目录可能仍保留旧文件。重启时优先使用更新的配置。
            _useLegacyFallback = false;
            string primary = FilePath;
            if (File.Exists(LegacyFilePath))
            {
                try
                {
                    if (!File.Exists(primary))
                        File.Copy(LegacyFilePath, primary, overwrite: false);
                    else if (File.GetLastWriteTimeUtc(LegacyFilePath) > File.GetLastWriteTimeUtc(primary))
                        _useLegacyFallback = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _useLegacyFallback = true;
                }
            }

            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOpts);
                    if (s != null) { Normalize(s); _cache = s; return _cache.Copy(); }
                    throw new JsonException("settings.json 内容为空对象");
                }
            }
            catch (Exception ex)
            {
                // 损坏 → 先备份原文件再用默认值，避免静默丢掉用户标定/设置
                try
                {
                    if (File.Exists(FilePath))
                    {
                        string bad = FilePath + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                        if (File.Exists(bad)) bad += "-" + Guid.NewGuid().ToString("N")[..8];
                        File.Copy(FilePath, bad);
                        RuntimeLog.Write($"[设置] settings.json 损坏（{ex.GetType().Name}: {ex.Message}），已备份为 {Path.GetFileName(bad)}，改用默认值");
                    }
                }
                catch { /* 备份失败也要继续用默认值 */ }
            }
            _cache = new AppSettings();
            return _cache.Copy();
        }
    }

    // 在同一临界区内基于最新快照修改，避免 UI、提醒和标定相互覆盖。
    public static void Update(Func<AppSettings, bool> change)
    {
        lock (Gate)
        {
            var snapshot = Load();
            if (change(snapshot)) Save(snapshot);
        }
    }

    private static void Save(AppSettings settings)
    {
        lock (Gate)
        {
            Normalize(settings);
            _cache = settings.Copy();
            try
            {
                SaveCore(FilePath, settings);
            }
            catch (Exception ex)
            {
                if (!_useLegacyFallback)
                {
                    try
                    {
                        SaveCore(LegacyFilePath, settings);
                        _useLegacyFallback = true;
                        return;
                    }
                    catch (Exception fallback) { RuntimeLog.WriteException("设置回退保存", fallback); }
                }
                RuntimeLog.WriteException("设置保存", ex);
            }
        }
    }

    private static void SaveCore(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // 唯一 tmp 名：多实例/并发保存不互相踩踏；Move 覆盖保持原子写
        string tmp = path + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    /// <summary>Load/Save 后统一钳制：手改/损坏的数值不进运行时逻辑。格式保持兼容。</summary>
    private static void Normalize(AppSettings s)
    {
        s.Calibrations ??= new List<CalibrationEntry>();
        s.Calibrations.RemoveAll(c => c == null);
        s.LowBatteryLastAlert ??= new Dictionary<string, DateTimeOffset>();
        s.IntervalSeconds = Math.Clamp(s.IntervalSeconds, 30, 1800);
        s.LowBatteryPercent = Math.Clamp(s.LowBatteryPercent, 1, 100);
        if (!double.IsFinite(s.LowBatteryIntervalHours)) s.LowBatteryIntervalHours = 24;
        s.LowBatteryIntervalHours = Math.Clamp(s.LowBatteryIntervalHours, 0, 720);
        foreach (var c in s.Calibrations)
        {
            c.ReportId = Math.Clamp(c.ReportId, 0, 255);
            c.ByteIndex = Math.Clamp(c.ByteIndex, 0, 1024);
            c.TimeoutMs = Math.Clamp(c.TimeoutMs, 0, 10000); // 0=走协议默认超时
            if (!double.IsFinite(c.Multiplier)) c.Multiplier = 1;
            if (!double.IsFinite(c.Offset)) c.Offset = 0;
        }
    }

    public static void InvalidateCache() { lock (Gate) _cache = null; }

    public static CalibrationEntry? FindCalibration(ushort vid, ushort pid)
    {
        lock (Gate)
        {
            var s = Load();
            foreach (var c in s.Calibrations)
                if (c.Vid == vid && c.Pid == pid) return c;
            return null;
        }
    }

    public static void UpsertCalibration(CalibrationEntry entry)
    {
        lock (Gate)
        {
            var s = Load();
            s.Calibrations.RemoveAll(c => c.Vid == entry.Vid && c.Pid == entry.Pid);
            s.Calibrations.Add(entry.Copy());
            Save(s);
        }
    }

    public static int IntervalMs()
    {
        int sec = Load().IntervalSeconds;
        return Math.Clamp(sec, 30, 1800) * 1000; // 30 秒 ~ 30 分钟
    }
}
