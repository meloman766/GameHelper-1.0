// CounterFinder — locates the AreaChangeCounter global in a PoE2 image without a disassembler.
//
// Why: StaticOffsetsPatterns.cs documents how the offset was found by hand — find the string
// "Got Instance Details from login server", jump to the code that references it, and inside that
// function you see `DAT_xxx = DAT_xxx + 1` (the area-change counter). This tool automates exactly
// that: string -> rip-relative lea xrefs -> inc/add dword ptr [rip+disp] candidates inside those
// functions, then reads each candidate's current value from the live process so a real counter
// (small monotonic int in .data) stands out from decoys.
//
// Usage: CounterFinder [--file <exe>] [--string <text>] [--window N]

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PatternProbe;

internal static class CounterFinder
{
    private const int PROCESS_VM_READ = 0x0010;
    private const int PROCESS_QUERY_INFORMATION = 0x0400;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr handle, IntPtr address, byte[] buffer, int size, out int read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    public static int Run(string[] args)
    {
        var file = Arg(args, "--file");
        var needle = Arg(args, "--string") ?? "Got Instance Details from login server";
        var window = int.TryParse(Arg(args, "--window"), out var w) ? w : 0x300;

        string source;
        byte[] image;
        IntPtr baseAddress;
        int? pid = null;

        if (file != null)
        {
            image = File.ReadAllBytes(file);
            baseAddress = IntPtr.Zero;
            source = file;
        }
        else
        {
            var proc = new[] { "PathOfExileSteam", "PathOfExile_x64", "PathOfExile", "PathOfExileEGS" }
                .SelectMany(Process.GetProcessesByName)
                .OrderByDescending(p => p.WorkingSet64)
                .FirstOrDefault();
            if (proc == null) { Console.Error.WriteLine("no game process; pass --file"); return 3; }

            var module = proc.MainModule!;
            baseAddress = module.BaseAddress;
            pid = proc.Id;
            source = $"{proc.ProcessName} pid={proc.Id}";
            image = new byte[module.ModuleMemorySize];
            var handle = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, proc.Id);
            if (handle == IntPtr.Zero) { Console.Error.WriteLine("OpenProcess failed"); return 3; }
            var temp = new byte[1 << 20];
            for (var off = 0; off < image.Length; off += temp.Length)
            {
                var len = Math.Min(temp.Length, image.Length - off);
                if (ReadProcessMemory(handle, baseAddress + off, temp, len, out var read) && read > 0)
                    Buffer.BlockCopy(temp, 0, image, off, read);
            }

            CloseHandle(handle);
            proc.Dispose();
        }

        Console.WriteLine($"source: {source}  size={image.Length / (1024 * 1024)} MB  base=0x{baseAddress.ToInt64():X}");

        // 1) the log string (ASCII) and its UTF-16 variant
        var ascii = Encoding.ASCII.GetBytes(needle);
        var utf16 = Encoding.Unicode.GetBytes(needle);
        var stringSites = new List<(int Offset, string Kind)>();
        foreach (var (bytes, kind) in new[] { (ascii, "ascii"), (utf16, "utf16") })
        {
            var start = 0;
            while (true)
            {
                var idx = image.AsSpan(start).IndexOf(bytes);
                if (idx < 0) break;
                stringSites.Add((start + idx, kind));
                start = start + idx + 1;
            }
        }

        Console.WriteLine($"string '{needle}' found at {stringSites.Count} site(s)");
        foreach (var site in stringSites)
            Console.WriteLine($"  0x{site.Offset:X} ({site.Kind})  va=0x{(baseAddress.ToInt64() + site.Offset):X}");

        if (stringSites.Count == 0) return 4;

        // 2) rip-relative lea xrefs pointing at those string VAs
        var stringVas = stringSites.Select(s => baseAddress.ToInt64() + s.Offset).ToHashSet();
        var xrefs = new List<int>();
        for (var i = 0; i + 7 < image.Length; i++)
        {
            if (image[i] != 0x48 && image[i] != 0x4C) continue;
            if (image[i + 1] != 0x8D) continue;
            var modrm = image[i + 2];
            if ((modrm & 0xC7) != 0x05) continue;

            var disp = BitConverter.ToInt32(image, i + 3);
            var target = baseAddress.ToInt64() + i + 7 + disp;
            if (stringVas.Contains(target)) xrefs.Add(i);
        }

        Console.WriteLine($"xrefs (lea r64, [rip+disp] -> string): {xrefs.Count}");
        foreach (var x in xrefs) Console.WriteLine($"  code 0x{x:X} (va 0x{(baseAddress.ToInt64() + x):X})");

        // 3) counter instructions around each xref: FF 05 (inc dword [rip+disp]) / 83 05 .. 01 (add dword,1)
        var candidates = new List<(int CodeOffset, string Form, int DataOffset, long Target, int? Value)>();
        var seenTargets = new HashSet<long>();

        foreach (var xref in xrefs)
        {
            var from = Math.Max(0, xref - window);
            var to = Math.Min(image.Length - 8, xref + window);
            for (var i = from; i < to; i++)
            {
                var isInc = image[i] == 0xFF && image[i + 1] == 0x05;
                var isAdd = image[i] == 0x83 && image[i + 1] == 0x05 && image[i + 6] == 0x01;
                if (!isInc && !isAdd) continue;

                var disp = BitConverter.ToInt32(image, i + 2);
                var target = baseAddress.ToInt64() + i + 6 + disp;
                if (!seenTargets.Add(target)) continue;
                candidates.Add((i, isInc ? "FF 05 (inc)" : "83 05 ... 01 (add 1)", i, target, null));
            }
        }

        Console.WriteLine($"counter candidates: {candidates.Count}");

        // 4) read each candidate's live value (small int in data = plausible counter)
        IntPtr handle2 = IntPtr.Zero;
        if (pid is int p2) handle2 = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, p2);

        var rows = new List<(long Target, string Form, int CodeVa, int? Value)>();
        foreach (var c in candidates)
        {
            int? value = null;
            if (handle2 != IntPtr.Zero)
            {
                var buf = new byte[4];
                if (ReadProcessMemory(handle2, (IntPtr)c.Target, buf, 4, out var read) && read == 4)
                    value = BitConverter.ToInt32(buf, 0);
            }

            rows.Add((c.Target, c.Form, c.CodeOffset, value));
        }

        if (handle2 != IntPtr.Zero) CloseHandle(handle2);

        foreach (var row in rows.OrderBy(r => r.Value is > 0 and < 1_000_000 ? 0 : 1).ThenBy(r => r.Value))
        {
            var verdict = row.Value is > 0 and < 1_000_000 ? "plausible counter" : "";
            Console.WriteLine(
                $"  data=0x{row.Target:X} (rva 0x{(row.Target - baseAddress.ToInt64()):X}) code=0x{row.CodeVa:X} " +
                $"{row.Form,-24} value={(row.Value?.ToString() ?? "?")} {verdict}");
        }

        return 0;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
