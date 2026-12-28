using BatteryTray.Core;

namespace BatteryTray.Protocols;

/// <summary>
/// DARKRIM 耳机（杰理 JL_RCSP 私有协议）：VID 0x3654，65 字节报文，无 Report ID（首字节 0x00）。
/// 帧：00 FE &lt;seq&gt; &lt;10&gt; 00 &lt;02&gt; &lt;分片&gt; &lt;more&gt; &lt;len_LE16&gt; &lt;TLV&gt; &lt;CRC_BE16&gt; 00…
/// CRC16-CCITT-FALSE 覆盖 帧[1 : 10+len]，大端存放在 帧[10+len]、帧[11+len]。
/// 查询 = TLV 0x01（长度 0）；回复里 TLV 0x01 的第一个字节即电量。
/// </summary>
public sealed class JlRcspProtocol : IProtocol
{
    public string Name => "JL_RCSP 协议";

    public bool Applies(DeviceSpec spec, HidInterfaceInfo iface)
    {
        if (spec.Key != "headset") return false;
        if (!spec.Matches(iface.VendorId, iface.ProductId)) return false;
        // 65 字节报文（含/不含 report id 时的 64~66 容差）
        return iface.InputReportByteLength is 64 or 65 or 66;
    }

    private static int _seq;

    /// <summary>查询帧：TLV=01 00（type=0x01 状态/电量，长度 0），len_LE16=2。</summary>
    public static byte[] BuildQueryFrame(int seq, byte tlvType = 0x01)
    {
        var frame = new byte[65];
        frame[0] = 0x00;          // 无 Report ID，首字节即数据
        frame[1] = 0xFE;
        frame[2] = (byte)(seq & 0xFF);
        frame[3] = 0x10;          // 请求
        frame[4] = 0x00;
        frame[5] = 0x02;          // 查询
        frame[6] = 0x00;          // 分片
        frame[7] = 0x00;          // more
        frame[8] = 0x02;          // TLV 段长度 LE16 = 2
        frame[9] = 0x00;
        frame[10] = tlvType;      // TLV: type
        frame[11] = 0x00;         // TLV: length = 0（查询）
        int len = 2;
        ushort crc = Crc16.CcittFalse(frame.AsSpan(1, 9 + len)); // 帧[1 : 10+len]
        frame[10 + len] = (byte)(crc >> 8);   // 大端
        frame[11 + len] = (byte)(crc & 0xFF);
        return frame;
    }

    public BatteryReading? TryRead(DeviceSpec spec, HidInterfaceInfo iface)
    {
        using var ch = new HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength);
        if (!ch.CanRead || !ch.CanWrite) return null;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            int seq = Interlocked.Increment(ref _seq) & 0xFF;
            byte[] frame = BuildQueryFrame(seq);
            if (!ch.WriteTimeout(frame, 500)) continue;

            byte[]? resp = ch.ReadTimeout(spec.RequestTimeoutMs);
            if (resp == null) continue;

            var tlvs = TryParseResponse(resp, seq, out string? err);
            if (tlvs == null)
            {
                Native.ConsoleHelper.WriteLine($"JL_RCSP 回复无效（{err}），len={resp.Length} hex={Convert.ToHexString(resp.AsSpan(0, Math.Min(24, resp.Length)))}");
                continue;
            }

            if (tlvs.TryGetValue(0x01, out byte[]? status) && status != null && status.Length >= 1)
            {
                int pct = status[0];
                if (pct <= 100)
                {
                    return new BatteryReading
                    {
                        Key = spec.Key,
                        DisplayName = spec.DisplayName,
                        Percent = pct,
                        Source = Name,
                        UpdatedAt = DateTimeOffset.Now,
                    };
                }
            }
        }
        return null;
    }

    /// <summary>解析回复：校验帧头/seq 回显/CRC，返回 TLV 字典（type → value）。
    /// 注：回复 type 字节（帧[3]）的期望值源码注释未给出，不猜测校验。</summary>
    public static Dictionary<byte, byte[]>? TryParseResponse(byte[] resp, out string? error)
        => TryParseResponse(resp, null, out error);

    public static Dictionary<byte, byte[]>? TryParseResponse(byte[] resp, int? expectedSeq, out string? error)
    {
        error = null;
        if (resp.Length < 12) { error = "too short"; return null; }
        if (resp[0] != 0x00 || resp[1] != 0xFE) { error = "magic"; return null; }
        if (expectedSeq != null && resp[2] != (byte)(expectedSeq.Value & 0xFF))
        {
            error = $"seq {resp[2]:X2}!={(expectedSeq.Value & 0xFF):X2}";
            return null;
        }

        int len = resp[8] | (resp[9] << 8);
        if (len < 0 || 11 + len >= resp.Length) { error = "bad len"; return null; }

        int crcPos = 10 + len;
        ushort expected = (ushort)((resp[crcPos] << 8) | resp[crcPos + 1]);
        ushort actual = Crc16.CcittFalse(resp.AsSpan(1, 9 + len));
        if (expected != actual)
        {
            error = $"crc {actual:X4}!={expected:X4}";
            return null;
        }

        var map = new Dictionary<byte, byte[]>();
        int off = 10;
        int end = 10 + len;
        while (off < end)
        {
            // TLV 截断（头或值越界）整帧拒绝，不返回半截结果
            if (off + 2 > end) { error = "tlv truncated"; return null; }
            byte type = resp[off];
            byte vlen = resp[off + 1];
            if (off + 2 + vlen > end) { error = "tlv truncated"; return null; }
            var value = new byte[vlen];
            Array.Copy(resp, off + 2, value, 0, vlen);
            map[type] = value;
            off += 2 + vlen;
        }
        return map;
    }
}
