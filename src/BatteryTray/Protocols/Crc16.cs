namespace BatteryTray.Protocols;

/// <summary>CRC16-CCITT-FALSE（poly 0x1021, init 0xFFFF, 无反射, 无异或输出）。</summary>
public static class Crc16
{
    public static ushort CcittFalse(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= (ushort)(data[i] << 8);
            for (int b = 0; b < 8; b++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }
        }
        return crc;
    }
}
