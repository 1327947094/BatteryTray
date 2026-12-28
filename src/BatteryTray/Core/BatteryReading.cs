namespace BatteryTray.Core;

/// <summary>充电状态（未知/正常/普通充电/快充）。</summary>
public enum ChargeState
{
    Unknown = 0,
    Normal = 1,
    Charging = 2,
    FastCharging = 3,
}

public sealed class BatteryReading
{
    public required string Key { get; init; }
    public required string DisplayName { get; init; }
    public int? Percent { get; init; }
    /// <summary>数据来源（协议名 / 失败原因）。</summary>
    public required string Source { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public string? Hint { get; init; }
    public bool Success => Percent.HasValue;

    /// <summary>充电状态（协议状态字节映射）。</summary>
    public ChargeState Charge { get; init; } = ChargeState.Unknown;

    /// <summary>充电态短文案："" / "充电中" / "快充"。</summary>
    public string ChargeText => Charge switch
    {
        ChargeState.Charging => "充电中",
        ChargeState.FastCharging => "快充",
        _ => "",
    };

    public string PercentText => Percent.HasValue ? $"{Percent.Value}%" : "--";

    /// <summary>颜色分级：≥60 绿 / 30–59 黄 / &lt;30 红。</summary>
    public string LevelHex => Percent switch
    {
        null => "#8A93A6",
        >= 60 => "#54D98C",
        >= 30 => "#F0C33C",
        _ => "#E8615A",
    };
}
