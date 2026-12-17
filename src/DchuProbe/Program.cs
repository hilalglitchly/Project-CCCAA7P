using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;

namespace DchuProbe;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        string dllPath = NativeDchu.DefaultDllPath;
        var remaining = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dll" && i + 1 < args.Length)
            {
                dllPath = args[++i];
            }
            else
            {
                remaining.Add(args[i]);
            }
        }

        string command = remaining.Count > 0 ? remaining[0].ToLowerInvariant() : "test";
        string[] cmdArgs = remaining.Count > 1 ? [.. remaining.Skip(1)] : [];

        if (command == "self-test")
        {
            return RunSelfTest();
        }

        try
        {
            using var dchu = NativeDchu.Load(dllPath);
            return command switch
            {
                "test" => RunConnectivityTest(dchu),
                "status" => RunDecodedStatus(dchu),
                "int" => RunGetInt(dchu, cmdArgs),
                "buf" => RunGetBuffer(dchu, cmdArgs),
                "app" => RunReadAppSettings(dchu, cmdArgs),
                "watch" => RunWatch(dchu, cmdArgs),
                _ => FailUsage($"Unknown command '{command}'."),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static int RunConnectivityTest(NativeDchu dchu)
    {
        var fi = new FileInfo(dchu.DllPath);
        var ver = FileVersionInfo.GetVersionInfo(dchu.DllPath);
        bool isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent())
            .IsInRole(WindowsBuiltInRole.Administrator);

        Console.WriteLine("=== DchuProbe (Read-Only) ===");
        Console.WriteLine($"Process : {(Environment.Is64BitProcess ? "x64" : "x86")} | Elevated: {isAdmin}");
        Console.WriteLine($"DLL     : {dchu.DllPath}");
        Console.WriteLine($"Info    : {fi.Length:N0} bytes | FileVersion: {ver.FileVersion ?? "n/a"}");
        Console.WriteLine();

        Console.WriteLine("--- Read Exports ---");
        foreach (var (name, found) in dchu.CheckReadExports())
        {
            Console.WriteLine($"  {name,-22}: {(found ? "OK" : "MISSING")}");
        }
        Console.WriteLine();

        // Only call read-only commands confirmed in Control Center 3.0 binaries (COUWP/PCC).
        Console.WriteLine("--- Verified Read-Only Smoke Queries ---");
        PrintIntResult(0x10, dchu.GetInteger(0x10));
        PrintBufferResult(0x11, dchu.GetBuffer(0x11));

        var (appStatus, appBuf) = dchu.ReadAppSettings(page: 0, offset: 0, length: 64);
        Console.WriteLine($"ReadAppSettings(page=0, offset=0, len=64) => status={appStatus} (0x{appStatus:X8})");
        PrintHexDump(appBuf, compactZeroRows: true);

        return 0;
    }

    private static int RunDecodedStatus(NativeDchu dchu)
    {
        var (_, b0c) = dchu.GetBuffer(0x0C);
        var (_, b0d) = dchu.GetBuffer(0x0D);
        var (_, app1) = dchu.ReadAppSettings(page: 1, offset: 0, length: 64);
        var (_, app2) = dchu.ReadAppSettings(page: 2, offset: 0, length: 128);

        int cpuRawRpm = (b0c[0x02] << 8) | b0c[0x03];
        int gpuRawRpm = (b0c[0x04] << 8) | b0c[0x05];

        string powerMode = app1[0x01] switch
        {
            0x00 => "Quiet (0x00)",
            0x01 => "Power Saving (0x01)",
            0x02 => "Performance (0x02)",
            0x03 => "Entertainment (0x03)",
            var v => $"Unknown (0x{v:X2})",
        };

        string flexi = app1[0x2E] switch
        {
            0x00 => "Maximum 100% (0x00)",
            0x01 => "Recommended / 70-80% (0x01)",
            0x02 => "Custom (0x02)",
            var v => $"Unknown (0x{v:X2})",
        };

        Console.WriteLine("=== Aspire A715-59G Decoded DCHU Status (Read-Only) ===");
        Console.WriteLine($"Power Mode  : {powerMode} | EC flag buf[0x0D][0x0E]=0x{b0d[0x0E]:X2}");
        Console.WriteLine($"CPU         : {b0c[0x12]} C | Fan {RawToRpm(cpuRawRpm)} RPM (raw 0x{cpuRawRpm:X4}) | Duty {DutyByteToPercent(b0c[0x10])}% (0x{b0c[0x10]:X2})");
        Console.WriteLine($"GPU         : {b0c[0x15]} C | Fan {RawToRpm(gpuRawRpm)} RPM (raw 0x{gpuRawRpm:X4}) | Duty {DutyByteToPercent(b0c[0x13])}% (0x{b0c[0x13]:X2})");
        Console.WriteLine($"CPU Curve   : {FormatCurve(b0d, 0x10)}");
        Console.WriteLine($"GPU Curve   : {FormatCurve(b0d, 0x18)}");
        Console.WriteLine($"FlexiCharger: {flexi}");
        Console.WriteLine($"KB Backlight: sleep/en=0x{app2[0x08]:X2}, level={app2[0x23]}, flag=0x{app2[0x50]:X2}, GRB=({app2[0x51]:X2},{app2[0x52]:X2},{app2[0x53]:X2})");
        return 0;
    }

    internal static int RawToRpm(int raw) =>
        raw <= 0 ? 0 : (int)Math.Round((60.0 / (5.56521739130435e-5 * raw)) * 2.0);

    internal static int DutyByteToPercent(byte duty) =>
        (int)Math.Round(duty * 100.0 / 255.0);

    private static string FormatCurve(byte[] b0d, int offset)
    {
        var pts = new string[4];
        for (int i = 0; i < 4; i++)
        {
            byte temp = b0d[offset + i * 2];
            byte duty = b0d[offset + i * 2 + 1];
            pts[i] = $"{temp}C->{DutyByteToPercent(duty)}%";
        }
        return string.Join(", ", pts);
    }

    private static int RunGetInt(NativeDchu dchu, string[] args)
    {
        if (args.Length != 1 || !TryParseInt(args[0], out int cmdId))
        {
            return FailUsage("Usage: DchuProbe int <cmdId>");
        }

        PrintIntResult(cmdId, dchu.GetInteger(cmdId));
        return 0;
    }

    private static int RunGetBuffer(NativeDchu dchu, string[] args)
    {
        if (args.Length != 1 || !TryParseInt(args[0], out int cmdId))
        {
            return FailUsage("Usage: DchuProbe buf <cmdId>");
        }

        PrintBufferResult(cmdId, dchu.GetBuffer(cmdId));
        return 0;
    }

    private static int RunReadAppSettings(NativeDchu dchu, string[] args)
    {
        if (args.Length != 3
            || !TryParseInt(args[0], out int page)
            || !TryParseInt(args[1], out int offset)
            || !TryParseInt(args[2], out int length))
        {
            return FailUsage("Usage: DchuProbe app <page> <offset> <length>");
        }

        var (status, buf) = dchu.ReadAppSettings(page, offset, length);
        Console.WriteLine($"ReadAppSettings(page={page}, offset={offset}, len={length}) => status={status} (0x{status:X8})");
        PrintHexDump(buf, compactZeroRows: false);
        return 0;
    }

    private static int RunWatch(NativeDchu dchu, string[] args)
    {
        int intervalMs = 1000;
        var targets = new List<(string Kind, int CmdId)>();

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--interval" && i + 1 < args.Length && int.TryParse(args[++i], out int ms) && ms >= 200)
            {
                intervalMs = ms;
                continue;
            }

            if (!TryParseTarget(args[i], out string kind, out int cmdId))
            {
                return FailUsage($"Invalid watch target '{args[i]}'. Use int:<id>, buf:<id>, or app:<page> (e.g. buf:0x0D app:1 app:2).");
            }
            targets.Add((kind, cmdId));
        }

        if (targets.Count == 0)
        {
            targets.Add(("buf", 0x0D));
            targets.Add(("app", 1));
            targets.Add(("app", 2));
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        Console.WriteLine($"Watching {targets.Count} target(s) every {intervalMs} ms (Ctrl+C to stop)...");
        var prevInts = new Dictionary<string, (int Status, int Data)>();
        var prevBufs = new Dictionary<string, (int Status, byte[] Buffer)>();

        while (!cts.IsCancellationRequested)
        {
            string ts = DateTime.Now.ToString("HH:mm:ss.fff");
            foreach (var (kind, cmdId) in targets)
            {
                string key = kind == "app" ? $"app:{cmdId}" : $"{kind}:0x{cmdId:X2}";
                if (kind == "int")
                {
                    var cur = dchu.GetInteger(cmdId);
                    if (!prevInts.TryGetValue(key, out var prev))
                    {
                        Console.WriteLine($"[{ts}] INIT {key} => status={cur.Status}, data={cur.Data} (0x{cur.Data:X8})");
                        prevInts[key] = cur;
                    }
                    else if (prev != cur)
                    {
                        Console.WriteLine($"[{ts}] DIFF {key} => status {prev.Status}->{cur.Status}, data 0x{prev.Data:X8}->0x{cur.Data:X8}");
                        prevInts[key] = cur;
                    }
                }
                else
                {
                    var cur = kind == "app"
                        ? dchu.ReadAppSettings(cmdId, 0, NativeDchu.BufferSize)
                        : dchu.GetBuffer(cmdId);
                    if (!prevBufs.TryGetValue(key, out var prev))
                    {
                        Console.WriteLine($"[{ts}] INIT {key} => status={cur.Status}, nonZero={CountNonZero(cur.Buffer)}/{cur.Buffer.Length}");
                        PrintHexDump(cur.Buffer, compactZeroRows: true);
                        prevBufs[key] = cur;
                    }
                    else
                    {
                        var diffs = DiffBuffers(prev.Buffer, cur.Buffer);
                        if (prev.Status != cur.Status || diffs.Count > 0)
                        {
                            Console.WriteLine($"[{ts}] DIFF {key} (status {prev.Status}->{cur.Status}): {string.Join(", ", diffs)}");
                            prevBufs[key] = cur;
                        }
                    }
                }
            }

            try
            {
                Task.Delay(intervalMs, cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return 0;
    }

    internal static bool TryParseInt(string text, out int value)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    internal static bool TryParseTarget(string spec, out string kind, out int cmdId)
    {
        kind = "";
        cmdId = 0;
        int colon = spec.IndexOf(':');
        if (colon <= 0 || colon == spec.Length - 1) return false;
        string prefix = spec[..colon].ToLowerInvariant();
        if (prefix is not ("int" or "buf" or "app")) return false;
        if (!TryParseInt(spec[(colon + 1)..], out cmdId)) return false;
        if (prefix == "app" && cmdId < 0) return false;
        kind = prefix;
        return true;
    }

    internal static List<string> DiffBuffers(byte[] before, byte[] after)
    {
        int len = Math.Min(before.Length, after.Length);
        var diffs = new List<string>();
        for (int i = 0; i < len; i++)
        {
            if (before[i] != after[i])
            {
                diffs.Add($"[0x{i:X2}] {before[i]:X2}->{after[i]:X2}");
            }
        }
        return diffs;
    }

    private static int CountNonZero(byte[] buf)
    {
        int n = 0;
        foreach (byte b in buf)
        {
            if (b != 0) n++;
        }
        return n;
    }

    private static void PrintIntResult(int cmdId, (int Status, int Data) res)
    {
        Console.WriteLine($"GetDCHU_Data_Integer(0x{cmdId:X2}) => status={res.Status} (0x{res.Status:X8}), data={res.Data} (0x{res.Data:X8})");
    }

    private static void PrintBufferResult(int cmdId, (int Status, byte[] Buffer) res)
    {
        Console.WriteLine($"GetDCHU_Data_Buffer(0x{cmdId:X2}) => status={res.Status} (0x{res.Status:X8}), nonZero={CountNonZero(res.Buffer)}/{res.Buffer.Length}");
        PrintHexDump(res.Buffer, compactZeroRows: true);
    }

    private static void PrintHexDump(byte[] data, bool compactZeroRows)
    {
        bool anyPrinted = false;
        for (int row = 0; row < data.Length; row += 16)
        {
            int count = Math.Min(16, data.Length - row);
            bool allZero = true;
            for (int i = 0; i < count; i++)
            {
                if (data[row + i] != 0) { allZero = false; break; }
            }

            if (compactZeroRows && allZero) continue;
            anyPrinted = true;

            Console.Write($"  {row:X4}: ");
            for (int i = 0; i < 16; i++)
            {
                Console.Write(i < count ? $"{data[row + i]:X2} " : "   ");
            }
            Console.Write(" |");
            for (int i = 0; i < count; i++)
            {
                byte b = data[row + i];
                Console.Write(b is >= 32 and <= 126 ? (char)b : '.');
            }
            Console.WriteLine("|");
        }

        if (!anyPrinted)
        {
            Console.WriteLine("  (all zeros)");
        }
    }

    private static int RunSelfTest()
    {
        bool ok = TryParseInt("16", out int d) && d == 16
            && TryParseInt("0x10", out int h) && h == 16
            && !TryParseInt("0xZZ", out _)
            && TryParseTarget("buf:0x11", out string k, out int id) && k == "buf" && id == 0x11
            && TryParseTarget("app:1", out string ak, out int page) && ak == "app" && page == 1
            && !TryParseTarget("app:-1", out _, out _)
            && !TryParseTarget("set:0x11", out _, out _);

        var diffs = DiffBuffers([0x00, 0x01, 0x02], [0x00, 0xFF, 0x02]);
        ok &= diffs.Count == 1 && diffs[0] == "[0x01] 01->FF";
        ok &= RawToRpm(0) == 0 && RawToRpm(0x03DB) == 2185;
        ok &= DutyByteToPercent(0) == 0 && DutyByteToPercent(0x47) == 28 && DutyByteToPercent(0xFF) == 100;

        if (!ok)
        {
            Console.Error.WriteLine("Self-test failed.");
            return 1;
        }

        Console.WriteLine("Self-test passed.");
        return 0;
    }

    private static int FailUsage(string message)
    {
        Console.Error.WriteLine(message);
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            DchuProbe - Phase 0 Read-Only CLI for InsydeDCHU.dll (x64)

            Usage:
              DchuProbe [--dll <path>] test
              DchuProbe [--dll <path>] status
              DchuProbe [--dll <path>] int <cmdId>
              DchuProbe [--dll <path>] buf <cmdId>
              DchuProbe [--dll <path>] app <page> <offset> <length>
              DchuProbe [--dll <path>] watch [--interval <ms>] [int:<id>|buf:<id>|app:<page> ...]
              DchuProbe self-test

            Default watch targets: buf:0x0D app:1 app:2
            Command IDs accept decimal (16) or hex (0x10).
            """);
    }
}
