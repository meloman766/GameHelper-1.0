// PatternProbe — offline/live validator for GameHelper's AOB pattern table.
//
// Answers one question before a game patch lands: do the 6 static-offset patterns in
// GameOffsets/StaticOffsetsPatterns.cs still match the running client? If they do not, GameHelper's
// PatternFinder throws ("Couldn't find N/6 patterns") and the overlay refuses to start at all — so
// this is the first thing to check after any patch.
//
// Modes:
//   PatternProbe [--file <exe>] [--process <name>] [--patterns <StaticOffsetsPatterns.cs>]
//                 [--out <report.txt>] [--max-matches N]
//
// Default: scan every known PoE2 process name, fall back to the exe on disk.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace PatternProbe;

internal static class Program
{
    private static readonly string[] DefaultProcessNames =
    {
        "PathOfExileSteam", "PathOfExile_x64", "PathOfExile", "PathOfExileEGS", "PathOfExile_KG",
    };

    private static int Main(string[] args)
    {
        if (args.Contains("--find-counter")) return CounterFinder.Run(args);
        if (args.Contains("--dump")) return ByteDump.Run(args);

        var patternFile = Arg(args, "--patterns") ?? FindPatternFile();
        var outFile = Arg(args, "--out") ?? Path.Combine(Directory.GetCurrentDirectory(), "pattern_report.txt");
        var fileMode = Arg(args, "--file");
        var processName = Arg(args, "--process");
        var maxMatches = int.TryParse(Arg(args, "--max-matches"), out var mm) ? mm : 8;

        if (!File.Exists(patternFile))
        {
            Console.Error.WriteLine($"pattern file not found: {patternFile}");
            return 2;
        }

        var patterns = ParsePatterns(File.ReadAllText(patternFile));
        Console.WriteLine($"patterns parsed: {patterns.Count}");
        if (patterns.Count == 0) return 2;

        string source;
        IntPtr baseAddress;
        byte[] image;

        if (fileMode != null)
        {
            if (!File.Exists(fileMode)) { Console.Error.WriteLine($"exe not found: {fileMode}"); return 2; }
            image = File.ReadAllBytes(fileMode);
            baseAddress = IntPtr.Zero;
            source = $"file {fileMode} ({image.Length / (1024 * 1024)} MB)";
        }
        else
        {
            var (proc, name) = FindGameProcess(processName);
            if (proc == null)
            {
                Console.Error.WriteLine("no running PoE2 process found; pass --file <exe> to scan the image on disk");
                return 3;
            }

            ProcessModule? module;
            try { module = proc.MainModule; }
            catch (Exception ex) { Console.Error.WriteLine($"cannot read main module: {ex.Message}"); return 3; }
            if (module == null) { Console.Error.WriteLine("main module unavailable"); return 3; }

            baseAddress = module.BaseAddress;
            source = $"process {name} pid={proc.Id} module={module.ModuleName} size={module.ModuleMemorySize / (1024 * 1024)} MB";
            image = ReadProcessImage(proc.Id, baseAddress, module.ModuleMemorySize);
            if (image.Length == 0) { Console.Error.WriteLine("ReadProcessMemory failed (run elevated)"); return 3; }
            proc.Dispose();
        }

        Console.WriteLine($"source: {source}");
        Console.WriteLine($"base:   0x{baseAddress.ToInt64():X}");
        Console.WriteLine();

        var report = new StringBuilder();
        report.AppendLine($"# PatternProbe report {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"# source: {source}");
        report.AppendLine($"# base:   0x{baseAddress.ToInt64():X}");
        report.AppendLine($"# {"pattern",-30} {"matches",8} {"rva",12} {"target",18} note");
        report.AppendLine($"# {new string('-', 88)}");

        var broken = new List<string>();
        foreach (var pattern in patterns)
        {
            var hits = Scan(image, pattern, maxMatches);
            var status = hits.Count == 0 ? "MISSING" : hits.Count == 1 ? "ok" : "AMBIGUOUS";
            if (hits.Count != 1) broken.Add($"{pattern.Name} ({status})");

            if (hits.Count == 0)
            {
                var line = string.Format("  {0,-30} {1,8} {2,12} {3,18} {4}", pattern.Name, 0, "-", "-", status);
                Console.WriteLine(line);
                report.AppendLine(line);
                continue;
            }

            foreach (var hit in hits)
            {
                var target = TargetAddress(image, baseAddress, hit, pattern.CaretIndex);
                var line = string.Format(
                    "  {0,-30} {1,8} {2,12} {3,18} {4}",
                    pattern.Name,
                    hits.Count,
                    $"0x{hit:X}",
                    target == IntPtr.Zero ? "-" : $"0x{target.ToInt64():X}",
                    status);
                Console.WriteLine(line);
                report.AppendLine(line);
            }
        }

        Console.WriteLine();
        Console.WriteLine(broken.Count == 0
            ? "RESULT: all patterns still match — static offsets survive this patch."
            : $"RESULT: {broken.Count} pattern(s) need attention: {string.Join(", ", broken)}");
        report.AppendLine();
        report.AppendLine(broken.Count == 0
            ? "RESULT: all patterns still match."
            : $"RESULT: {broken.Count} pattern(s) need attention: {string.Join(", ", broken)}");

        var outDir = Path.GetDirectoryName(Path.GetFullPath(outFile));
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        File.WriteAllText(outFile, report.ToString());
        Console.WriteLine($"report: {outFile}");

        return broken.Count == 0 ? 0 : 1;
    }

    /// <summary>
    ///     Locates GameOffsets/StaticOffsetsPatterns.cs by walking up from the working directory and the
    ///     tool binary, so the probe works from the repo root as well as from tools/PatternProbe.
    /// </summary>
    private static string FindPatternFile()
    {
        var relative = Path.Combine("GameOffsets", "StaticOffsetsPatterns.cs");
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            for (var i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, relative);
                if (File.Exists(candidate)) return candidate;
            }
        }

        return relative;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    // ---- pattern model -------------------------------------------------------------------

    private sealed class AobPattern
    {
        public required string Name { get; init; }
        public required byte[] Bytes { get; init; }
        public required bool[] Fixed { get; init; }
        public int CaretIndex { get; init; } = -1;
        public int FixedRunStart { get; init; }
        public int FixedRunLength { get; init; }
    }

    private static List<AobPattern> ParsePatterns(string source)
    {
        var list = new List<AobPattern>();
        // new ( "Name", <optional // comments> "48 8D 0D ?? ^ ..." )
        var rx = new Regex(
            "new\\s*\\(\\s*\"(?<name>[^\"]+)\"\\s*,\\s*(?://[^\\n]*\\n\\s*)*\"(?<pat>[^\"]+)\"",
            RegexOptions.Compiled);

        foreach (Match m in rx.Matches(source))
        {
            var tokens = m.Groups["pat"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var bytes = new List<byte>();
            var fixedFlags = new List<bool>();
            var caret = -1;

            foreach (var token in tokens)
            {
                if (token == "^") { caret = bytes.Count; continue; }
                if (token == "??") { bytes.Add(0); fixedFlags.Add(false); continue; }
                bytes.Add(Convert.ToByte(token, 16));
                fixedFlags.Add(true);
            }

            if (bytes.Count == 0) continue;

            // Longest run of fixed bytes — the anchor used to enumerate candidates quickly.
            int bestStart = 0, bestLen = 0, runStart = -1, runLen = 0;
            for (var i = 0; i < bytes.Count; i++)
            {
                if (fixedFlags[i]) { if (runStart < 0) { runStart = i; runLen = 0; } runLen++; }
                else { runStart = -1; runLen = 0; }
                if (runLen > bestLen) { bestLen = runLen; bestStart = runStart; }
            }

            if (bestLen < 2)
            {
                Console.Error.WriteLine($"[warn] pattern '{m.Groups["name"].Value}' has no usable fixed anchor; skipped");
                continue;
            }

            list.Add(new AobPattern
            {
                Name = m.Groups["name"].Value,
                Bytes = bytes.ToArray(),
                Fixed = fixedFlags.ToArray(),
                CaretIndex = caret,
                FixedRunStart = bestStart,
                FixedRunLength = bestLen,
            });
        }

        return list;
    }

    private static List<int> Scan(byte[] image, AobPattern p, int maxMatches)
    {
        var hits = new List<int>();
        var span = image.AsSpan();
        var needle = p.Bytes.AsSpan(p.FixedRunStart, p.FixedRunLength);
        var offset = 0;

        while (hits.Count < maxMatches)
        {
            var idx = span.Slice(offset).IndexOf(needle);
            if (idx < 0) break;
            var runPos = offset + idx;
            var start = runPos - p.FixedRunStart;
            offset = runPos + 1;

            if (start < 0 || start + p.Bytes.Length > image.Length) continue;
            var ok = true;
            for (var i = 0; i < p.Bytes.Length; i++)
            {
                if (!p.Fixed[i]) continue;
                if (image[start + i] != p.Bytes[i]) { ok = false; break; }
            }

            if (ok) hits.Add(start);
        }

        return hits;
    }

    private static IntPtr TargetAddress(byte[] image, IntPtr baseAddress, int matchStart, int caret)
    {
        if (caret < 0 || matchStart + caret + 4 > image.Length) return IntPtr.Zero;
        var disp = BitConverter.ToInt32(image, matchStart + caret);
        var v = baseAddress.ToInt64() + matchStart + caret + 4 + disp;
        return (IntPtr)v;
    }

    // ---- process access ------------------------------------------------------------------

    private const int PROCESS_VM_READ = 0x0010;
    private const int PROCESS_QUERY_INFORMATION = 0x0400;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr handle, IntPtr address, byte[] buffer, int size, out int read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private static (Process? proc, string name) FindGameProcess(string? requested)
    {
        var names = requested != null ? new[] { requested } : DefaultProcessNames;
        foreach (var name in names)
        {
            var procs = Process.GetProcessesByName(name);
            if (procs.Length == 0) continue;
            var proc = procs.OrderByDescending(p => p.WorkingSet64).First();
            foreach (var extra in procs.Where(p => p.Id != proc.Id)) extra.Dispose();
            return (proc, name);
        }

        return (null, string.Empty);
    }

    private static byte[] ReadProcessImage(int pid, IntPtr baseAddress, int size)
    {
        var handle = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return Array.Empty<byte>();

        try
        {
            var buffer = new byte[size];
            const int chunk = 1 << 20;
            var temp = new byte[chunk];
            var unreadable = 0;

            for (var offset = 0; offset < size; offset += chunk)
            {
                var len = Math.Min(chunk, size - offset);
                if (!ReadProcessMemory(handle, baseAddress + offset, temp, len, out var read) || read <= 0)
                {
                    unreadable++;
                    continue;
                }

                Buffer.BlockCopy(temp, 0, buffer, offset, read);
            }

            if (unreadable > 0)
            {
                Console.WriteLine($"[warn] {unreadable} chunk(s) of the module were unreadable (left zeroed)");
            }

            return buffer;
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}
