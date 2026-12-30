namespace BatteryTray;

/// <summary>命令行入口：--once（读一次电量并打印两行后退出）。</summary>
public static class Commands
{
    public static int RunOnce()
    {
        try
        {
            return Core.BatteryService.RunOncePrint();
        }
        catch (Exception ex)
        {
            Native.ConsoleHelper.WriteLine($"异常: {ex.Message}");
            return 2;
        }
    }

    /// <summary>--listen VID:PID [秒]：轮询读取全部可读集合的 Input Report。</summary>
    public static int Listen(string vidPid, int seconds)
    {
        Native.ConsoleHelper.Attach();
        var parts = vidPid.Split(new[] { ':', 'x', 'X' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2
            || !ushort.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out ushort vid)
            || !ushort.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out ushort pid))
        {
            Native.ConsoleHelper.WriteLine("用法: --listen 260D:1074 [秒]");
            return 2;
        }

        var mine = Core.HidEnumerator.EnumerateAll().Where(i => i.VendorId == vid && i.ProductId == pid).ToList();
        var readable = mine.Where(i => i.InputReportByteLength >= 2 && !i.IsSystemExclusiveTopLevel).ToList();
        Native.ConsoleHelper.WriteLine($"监听 {readable.Count} 个集合，{seconds}s…");

        var channels = new List<(Core.HidInterfaceInfo info, Core.HidChannel ch)>();
        foreach (var i in readable)
        {
            var ch = new Core.HidChannel(i.DevicePath, i.InputReportByteLength, i.OutputReportByteLength, needRead: true, needWrite: false);
            if (ch.CanRead) channels.Add((i, ch));
        }

        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        int frames = 0;
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                foreach (var (info, ch) in channels)
                {
                    var resp = ch.ReadTimeout(120);
                    if (resp != null)
                    {
                        frames++;
                        string hex = string.Join(" ", resp.Select(b => b.ToString("X2")));
                        Native.ConsoleHelper.WriteLine($"[{info.UsagePage:X4}/{info.Usage:X4} len={resp.Length}] {hex}");
                    }
                }
            }
        }
        finally
        {
            foreach (var (_, ch) in channels) ch.Dispose();
        }
        Native.ConsoleHelper.WriteLine($"共 {frames} 帧");
        return frames > 0 ? 0 : 1;
    }

    /// <summary>--probe VID:PID：转储该设备全部接口的 Feature/Input，尝试 ATK 与 JL_RCSP 帧。</summary>
    public static int Probe(string vidPid)
    {
        Native.ConsoleHelper.Attach();
        var parts = vidPid.Split(new[] { ':', 'x', 'X' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2
            || !ushort.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out ushort vid)
            || !ushort.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out ushort pid))
        {
            Native.ConsoleHelper.WriteLine("用法: --probe 260D:1074");
            return 2;
        }

        var list = Core.HidEnumerator.EnumerateAll();
        var mine = list.Where(i => i.VendorId == vid && i.ProductId == pid).ToList();
        Native.ConsoleHelper.WriteLine($"匹配接口数: {mine.Count}");

        foreach (var iface in mine)
        {
            Native.ConsoleHelper.WriteLine($"--- {iface.DevicePath}");
            Native.ConsoleHelper.WriteLine($"    usage={iface.UsagePage:X4}/{iface.Usage:X4} in={iface.InputReportByteLength} out={iface.OutputReportByteLength} feat={iface.FeatureReportByteLength} sysExcl={iface.IsSystemExclusiveTopLevel}");

            // Feature 转储（access=0 打开）
            if (iface.FeatureReportByteLength > 0)
            {
                using var fh = BatteryTray.Native.KernelNative.CreateFileW(iface.DevicePath, 0,
                    BatteryTray.Native.KernelNative.FILE_SHARE_READ | BatteryTray.Native.KernelNative.FILE_SHARE_WRITE,
                    IntPtr.Zero, BatteryTray.Native.KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
                if (!fh.IsInvalid)
                {
                    bool hasPre = BatteryTray.Native.HidNative.HidD_GetPreparsedData(fh, out IntPtr pre);
                    try
                    {
                        // —— Feature Report ID 声明（HIDP_VALUE_CAPS / BUTTON_CAPS）——
                        if (hasPre)
                        {
                            var vcaps = new BatteryTray.Native.HidNative.HIDP_VALUE_CAPS[64];
                            uint vlen = 64;
                            uint stV = BatteryTray.Native.HidNative.HidPGetValueCaps(
                                BatteryTray.Native.HidNative.HidPReportType.Feature, vcaps, ref vlen, pre);
                            if (stV == BatteryTray.Native.HidNative.HIDP_STATUS_SUCCESS && vlen > 0)
                            {
                                var ids = vcaps.Take((int)vlen).Select(c => c.ReportID).Distinct().OrderBy(x => x);
                                Native.ConsoleHelper.WriteLine($"    FEAT valuecaps数={vlen} ReportIDs=[{string.Join(",", ids)}]");
                                foreach (var c in vcaps.Take((int)vlen).Take(6))
                                    Native.ConsoleHelper.WriteLine(
                                        $"      cap rid={c.ReportID} usage={c.UsagePage:X4}/{c.Usage:X4} bits={c.BitSize} count={c.ReportCount} logical=[{c.LogicalMin},{c.LogicalMax}]");
                            }
                            var bcaps = new BatteryTray.Native.HidNative.HIDP_BUTTON_CAPS[64];
                            uint blen = 64;
                            uint stB = BatteryTray.Native.HidNative.HidPGetButtonCaps(
                                BatteryTray.Native.HidNative.HidPReportType.Feature, bcaps, ref blen, pre);
                            if (stB == BatteryTray.Native.HidNative.HIDP_STATUS_SUCCESS && blen > 0)
                            {
                                var bids = bcaps.Take((int)blen).Select(c => c.ReportID).Distinct().OrderBy(x => x);
                                Native.ConsoleHelper.WriteLine($"    FEAT buttoncaps数={blen} ReportIDs=[{string.Join(",", bids)}]");
                            }
                        }

                        for (int rid = 0; rid <= 31; rid++)
                        {
                            var buf = new byte[iface.FeatureReportByteLength];
                            buf[0] = (byte)rid;
                            if (BatteryTray.Native.HidNative.HidD_GetFeature(fh, buf, (uint)buf.Length))
                            {
                                var hex = string.Join(" ", buf.Select(b => b.ToString("X2")));
                                bool nonzero = buf.Skip(1).Any(b => b != 0);
                                if (nonzero)
                                {
                                    Native.ConsoleHelper.WriteLine($"    FEAT[{rid}] = {hex}");
                                    if (hasPre)
                                    {
                                        // 标准电量 Usage 检查
                                        var st = BatteryTray.Native.HidNative.HidP_GetUsageValue(
                                            BatteryTray.Native.HidNative.HidPReportType.Feature,
                                            0x06, 0x20, 0, pre, buf, (uint)buf.Length, out uint val);
                                        Native.ConsoleHelper.WriteLine($"      06/20 status=0x{st:X8} value={val}");
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (hasPre) BatteryTray.Native.HidNative.HidD_FreePreparsedData(pre);
                    }
                }
            }

            // Input 嗅探（非系统独占才可读）
            if (iface.InputReportByteLength > 0 && !iface.IsSystemExclusiveTopLevel)
            {
                using var ch = new Core.HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength, needRead: true, needWrite: false);
                var resp = ch.ReadTimeout(350);
                if (resp != null)
                    Native.ConsoleHelper.WriteLine($"    IN  = {string.Join(" ", resp.Select(b => b.ToString("X2")))}");
                else
                    Native.ConsoleHelper.WriteLine("    IN  = (超时)");
            }

            // Output Report ID 扫描：找出可写的第一字节
            if (iface.OutputReportByteLength > 0)
            {
                using var scanCh = new Core.HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength, needRead: false, needWrite: true);
                if (scanCh.CanWrite)
                {
                    var validIds = new List<int>();
                    for (int rid = 0; rid <= 31; rid++)
                    {
                        var buf = new byte[iface.OutputReportByteLength];
                        buf[0] = (byte)rid;
                        if (scanCh.WriteTimeout(buf, 120)) validIds.Add(rid);
                    }
                    Native.ConsoleHelper.WriteLine($"    OUT 可写 ReportID: [{string.Join(",", validIds)}] lastErr={scanCh.LastError}");
                }
                else
                {
                    Native.ConsoleHelper.WriteLine("    OUT: 打开写句柄失败");
                }
            }

            // 试发 ATK 帧（64 字节）
            if (iface.OutputReportByteLength >= 64)
            {
                TryFrame(iface, BuildAtk(), "ATK", 900);
                TryFrame(iface, BatteryTray.Protocols.JlRcspProtocol.BuildQueryFrame(1), "JL", 900);
                TryFrame(iface, BatteryTray.Protocols.JlRcspProtocol.BuildQueryFrame(2, 0x02), "JL-devname", 900);

                // —— 动态：先扫出可写 Report ID，再用它作为首字节试各种帧 ——
                var validIds = new List<byte>();
                using (var scan = new Core.HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength, needRead: false, needWrite: true))
                {
                    if (scan.CanWrite)
                    {
                        for (int rid = 0; rid <= 255; rid++)
                        {
                            var b = new byte[iface.OutputReportByteLength];
                            b[0] = (byte)rid;
                            if (scan.WriteTimeout(b, 50)) validIds.Add((byte)rid);
                        }
                    }
                }
                foreach (byte id in validIds)
                {
                    var atk2 = BuildAtk(); atk2[0] = id;
                    TryFrame(iface, atk2, $"ATK[id={id:X2}]", 700);

                    var jl2 = BatteryTray.Protocols.JlRcspProtocol.BuildQueryFrame(7);
                    jl2[0] = id;
                    TryFrame(iface, jl2, $"JL[id={id:X2}]", 1200);

                    var jl3 = BatteryTray.Protocols.JlRcspProtocol.BuildQueryFrame(8, 0x01);
                    jl3[0] = id; jl3[3] = 0x11; jl3[5] = 0x03;
                    TryFrame(iface, jl3, $"JL[id={id:X2},11/03]", 1200);

                    // 极简：仅 [id, 0x01] 查询形
                    var mini = new byte[iface.OutputReportByteLength];
                    mini[0] = id; mini[1] = 0x01;
                    TryFrame(iface, mini, $"MINI[id={id:X2}]", 700);

                    // —— HC（HCHid）VID 头形：[id][35][BB][param/cmd][sub]…（响应实测 D0 35 BB 03 01 3D 01）——
                    foreach (var pair in new (byte, byte)[] { (0x03, 0x01), (0x03, 0x00), (0x01, 0x01), (0x02, 0x01), (0x00, 0x01), (0x04, 0x01) })
                    {
                        byte cmd = pair.Item1, sub = pair.Item2;
                        var hc = new byte[iface.OutputReportByteLength];
                        hc[0] = id; hc[1] = 0x35; hc[2] = 0xBB; hc[3] = cmd; hc[4] = sub;
                        TryFrame(iface, hc, $"HC[id={id:X2},{cmd:X2},{sub:X2}]", 700);
                    }

                    // —— JM 家族（JMSDK）：[id][cmd][00…][cksum=(0x55-Σ)&0xFF]，cmd 04=电量 03=检活 ——
                    foreach (byte cmd in new byte[] { 0x04, 0x03 })
                    {
                        var jmA = new byte[iface.OutputReportByteLength];
                        jmA[0] = id; jmA[1] = cmd;
                        jmA[16] = JmCksum(jmA, 0, 16); // 校验覆盖 [0..15]，置于16（17字节消息式）
                        TryFrame(iface, jmA, $"JM17[id={id:X2},cmd={cmd:X2}]", 700);

                        if (iface.OutputReportByteLength >= 18)
                        {
                            var jmB = new byte[iface.OutputReportByteLength];
                            jmB[0] = id; jmB[1] = cmd;
                            int last = jmB.Length - 1;
                            jmB[last] = JmCksum(jmB, 0, last); // 校验覆盖整报文，置于末字节
                            TryFrame(iface, jmB, $"JM64[id={id:X2},cmd={cmd:X2}]", 700);
                        }
                    }
                }
            }
            else if (iface.OutputReportByteLength > 0)
            {
                Native.ConsoleHelper.WriteLine($"    (out={iface.OutputReportByteLength}，跳过 64 字节帧)");
            }
        }
        // —— 跨集合监听：写一帧到可写接口，然后轮流读所有可读接口 ——
        var writable64 = mine.Where(i => i.OutputReportByteLength >= 64).ToList();
        if (writable64.Count > 0)
        {
            Native.ConsoleHelper.WriteLine("== 跨集合监听 ==");
            foreach (var w in writable64)
            {
                var jl = BatteryTray.Protocols.JlRcspProtocol.BuildQueryFrame(9);
                jl[0] = 0x02;
                using var chW = new Core.HidChannel(w.DevicePath, w.InputReportByteLength, w.OutputReportByteLength, needRead: false, needWrite: true);
                if (chW.CanWrite && chW.WriteTimeout(jl, 200))
                    Native.ConsoleHelper.WriteLine($"  已向 usage={w.UsagePage:X4} 写入 JL[id=02]");
                else
                    Native.ConsoleHelper.WriteLine($"  写入失败 usage={w.UsagePage:X4} err={chW.LastError}");
            }
            foreach (var r in mine.Where(i => i.InputReportByteLength >= 8 && !i.IsSystemExclusiveTopLevel))
            {
                using var chR = new Core.HidChannel(r.DevicePath, r.InputReportByteLength, r.OutputReportByteLength, needRead: true, needWrite: false);
                var resp = chR.ReadTimeout(800);
                string col = System.Text.RegularExpressions.Regex.Match(r.DevicePath, "col\\d+", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Value;
                Native.ConsoleHelper.WriteLine($"  读 {col} usage={r.UsagePage:X4}/{r.Usage:X4}: " +
                    (resp != null ? string.Join(" ", resp.Select(b => b.ToString("X2"))) : "(超时)"));
            }
        }

        // —— 输出 ID 全范围补扫（0..255）——
        foreach (var i2 in mine.Where(x => x.OutputReportByteLength > 0))
        {
            using var sc = new Core.HidChannel(i2.DevicePath, i2.InputReportByteLength, i2.OutputReportByteLength, needRead: false, needWrite: true);
            if (!sc.CanWrite) continue;
            var okIds = new List<int>();
            for (int rid = 0; rid <= 255; rid++)
            {
                var buf = new byte[i2.OutputReportByteLength];
                buf[0] = (byte)rid;
                if (sc.WriteTimeout(buf, 60)) okIds.Add(rid);
            }
            if (okIds.Count > 0)
                Native.ConsoleHelper.WriteLine($"  FULL-ID scan usage={i2.UsagePage:X4}: [{string.Join(",", okIds)}]");
        }

        return 0;
    }

    private static void TryFrame(Core.HidInterfaceInfo iface, byte[] frame, string label, int timeout)
    {
        try
        {
            using var ch = new Core.HidChannel(iface.DevicePath, iface.InputReportByteLength, iface.OutputReportByteLength);
            if (!ch.CanWrite) { Native.ConsoleHelper.WriteLine($"    {label}: 不能写(句柄)"); return; }
            if (!ch.WriteTimeout(frame, 300)) { Native.ConsoleHelper.WriteLine($"    {label}: 写失败 err={ch.LastError}"); return; }
            var resp = ch.ReadTimeout(timeout);
            Native.ConsoleHelper.WriteLine(resp != null
                ? $"    {label} resp = {string.Join(" ", resp.Select(b => b.ToString("X2")))}"
                : $"    {label} resp = (超时)");
        }
        catch (Exception ex)
        {
            Native.ConsoleHelper.WriteLine($"    {label}: 异常 {ex.Message}");
        }
    }

    private static byte JmCksum(byte[] buf, int from, int count)
    {
        int sum = 0;
        for (int i = from; i < from + count && i < buf.Length; i++) sum += buf[i];
        return (byte)((0x155 - sum) & 0xFF);
    }

    private static byte[] BuildAtk()
    {
        var f = new byte[64];
        byte[] head = { 0x08, 0x7D, 0x72, 0x02, 0x00, 0x01, 0x07, 0x01 };
        Array.Copy(head, f, head.Length);
        return f;
    }

    /// <summary>--icon-preview：渲染托盘图标到大图 PNG（设计走查用）。</summary>
    public static int PreviewIcon(string pctStr, string chargeStr, string key, string outPath)
    {
        try
        {
            Native.ConsoleHelper.Attach();
            int? pct = pctStr == "-" || pctStr == "null" ? null : int.Parse(pctStr);
            var charge = chargeStr switch
            {
                "charging" => Core.ChargeState.Charging,
                "fast" => Core.ChargeState.FastCharging,
                _ => Core.ChargeState.Normal,
            };
            var glyph = Assets.AssetStore.GetGlyphAsync(Assets.AssetStore.GlyphFile(key)).GetAwaiter().GetResult();
            if (glyph == null) { Native.ConsoleHelper.WriteLine("glyph 加载失败"); return 2; }

            const int px = 128;
            uint[] pixels = Tray.TrayArt.RenderPixels(pct, charge, glyph, px);
            var bytes = new byte[px * px * 4];
            Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length);
            SavePngAsync(bytes, px, px, outPath).GetAwaiter().GetResult();
            Native.ConsoleHelper.WriteLine($"已保存 {outPath}");
            return 0;
        }
        catch (Exception ex)
        {
            Native.ConsoleHelper.WriteLine($"preview 失败: {ex}");
            return 1;
        }
    }

    private static async Task SavePngAsync(byte[] bgra, int w, int h, string outPath)
    {
        using var dw = new Windows.Storage.Streams.DataWriter();
        dw.WriteBytes(bgra);
        var buf = dw.DetachBuffer();

        using var sb = new Windows.Graphics.Imaging.SoftwareBitmap(
            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, w, h,
            Windows.Graphics.Imaging.BitmapAlphaMode.Straight);
        sb.CopyFromBuffer(buf);

        using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
            Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, ras);
        enc.SetSoftwareBitmap(sb);
        await enc.FlushAsync();

        // 桌面应用直接写入调用方指定的路径，避免 StorageFolder 对普通工作目录的访问限制。
        ras.Seek(0);
        using var reader = new Windows.Storage.Streams.DataReader(ras);
        uint size = checked((uint)ras.Size);
        if (await reader.LoadAsync(size) != size) throw new EndOfStreamException();
        var png = new byte[size];
        reader.ReadBytes(png);
        await File.WriteAllBytesAsync(outPath, png);
    }

    /// <summary>--list-hid：打印全部 HID 接口（诊断用，随 --debug 语义走控制台）。</summary>
    public static int ListHid()
    {
        try
        {
            Native.ConsoleHelper.Attach();

            // —— 诊断 1：HidD_GetHidGuid 拿到的 GUID ——
            Native.SetupApiNative.HidD_GetHidGuid(out Guid hidGuid);
            Native.ConsoleHelper.WriteLine($"hidGuid = {hidGuid:B}");
            int sz = System.Runtime.InteropServices.Marshal.SizeOf<Native.SetupApiNative.SP_DEVICE_INTERFACE_DATA>();
            Native.ConsoleHelper.WriteLine($"SP_DEVICE_INTERFACE_DATA.SizeOf = {sz}");

            // —— 诊断 2：用取到的 GUID 枚举 ——
            var failures = new Dictionary<(string Stage, int Error), int>();
            var list = Core.HidEnumerator.EnumerateAll(out int total, out int opened, out int lastErr,
                (stage, error) => failures[(stage, error)] = failures.GetValueOrDefault((stage, error)) + 1);
            foreach (var (cause, count) in failures)
                Native.ConsoleHelper.WriteLine($"[HID] {cause.Stage}失败 {count} 次，Win32={cause.Error}");
            Native.ConsoleHelper.WriteLine($"接口枚举={total} 属性读取成功={opened} lastError={lastErr}");

            // —— 诊断 3：硬编码 HID 类 GUID 再试 ——
            Guid knownHid = Guid.Parse("4D1E55B2-F16F-11CF-88CB-001111000030");
            IntPtr devInfo = Native.SetupApiNative.SetupDiGetClassDevsW(ref knownHid, null, IntPtr.Zero,
                Native.SetupApiNative.DIGCF_PRESENT | Native.SetupApiNative.DIGCF_DEVICEINTERFACE);
            Native.ConsoleHelper.WriteLine($"devInfo(硬编码) = 0x{devInfo.ToInt64():X} lastError={System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
            if (devInfo != IntPtr.Zero && devInfo != new IntPtr(-1))
            {
                var ifData = new Native.SetupApiNative.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.SetupApiNative.SP_DEVICE_INTERFACE_DATA>()
                };
                bool en = Native.SetupApiNative.SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref knownHid, 0, ref ifData);
                Native.ConsoleHelper.WriteLine($"Enum[0] = {en} lastError={System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
                Native.SetupApiNative.SetupDiDestroyDeviceInfoList(devInfo);
            }

            // —— 诊断 4：第一次用取到的 hidGuid 时的 Enum 结果 ——
            Guid g2 = hidGuid;
            IntPtr di2 = Native.SetupApiNative.SetupDiGetClassDevsW(ref g2, null, IntPtr.Zero,
                Native.SetupApiNative.DIGCF_PRESENT | Native.SetupApiNative.DIGCF_DEVICEINTERFACE);
            if (di2 != IntPtr.Zero && di2 != new IntPtr(-1))
            {
                var ifData2 = new Native.SetupApiNative.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.SetupApiNative.SP_DEVICE_INTERFACE_DATA>()
                };
                bool en2 = Native.SetupApiNative.SetupDiEnumDeviceInterfaces(di2, IntPtr.Zero, ref g2, 0, ref ifData2);
                Native.ConsoleHelper.WriteLine($"Enum(hidGuid)[0] = {en2} lastError={System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
                Native.SetupApiNative.SetupDiDestroyDeviceInfoList(di2);
            }

            Native.ConsoleHelper.WriteLine($"HID 接口数: {list.Count}");
            foreach (var i in list)
                Native.ConsoleHelper.WriteLine(
                    $"  {i.VidPid}  usage={i.UsagePage:X4}/{i.Usage:X4}  in={i.InputReportByteLength} out={i.OutputReportByteLength} feat={i.FeatureReportByteLength}  {i.Product ?? "?"}");
            return 0;
        }
        catch (Exception ex)
        {
            Native.ConsoleHelper.WriteLine($"异常: {ex}");
            return 2;
        }
    }
}
