// ByteDump — prints the bytes around an RVA in the running client and checks how unique a
// candidate AOB pattern built from that window is across the whole module.
//
// Usage: ByteDump --at 0x11D1C83 [--len 48] [--from 16]

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PatternProbe;

internal static class ByteDump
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
        var at = Convert.ToInt64(Arg(args, "--at") ?? "0", 16);
        var len = int.TryParse(Arg(args, "--len"), out var l) ? l : 48;
        var from = int.TryParse(Arg(args, "--from"), out var f) ? f : 16;

        var proc = new[] { "PathOfExileSteam", "PathOfExile_x64", "PathOfExile", "PathOfExileEGS" }
            .SelectMany(Process.GetProcessesByName)
            .OrderByDescending(p => p.WorkingSet64)
            .FirstOrDefault();
        if (proc == null) { Console.Error.WriteLine("no game process"); return 3; }

        var module = proc.MainModule!;
        var baseAddress = module.BaseAddress;
        var size = module.ModuleMemorySize;
        var image = new byte[size];
        var handle = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, proc.Id);
        if (handle == IntPtr.Zero) { Console.Error.WriteLine("OpenProcess failed"); return 3; }
        var temp = new byte[1 << 20];
        for (var off = 0; off < size; off += temp.Length)
        {
            var n = Math.Min(temp.Length, size - off);
            if (ReadProcessMemory(handle, baseAddress + off, temp, n, out var read) && read > 0)
                Buffer.BlockCopy(temp, 0, image, off, read);
        }

        CloseHandle(handle);
        proc.Dispose();

        var start = (int)at - from;
        if (start < 0 || start + len > image.Length) { Console.Error.WriteLine("range out of image"); return 4; }

        Console.WriteLine($"base=0x{baseAddress.ToInt64():X}  window rva=0x{at:X} ({from} bytes before)");
        for (var i = 0; i < len; i += 16)
        {
            var line = new System.Text.StringBuilder();
            line.Append($"  {at - from + i:X8}  ");
            for (var j = 0; j < 16 && i + j < len; j++)
            {
                var abs = start + i + j;
                var marker = (at - from + i + j) == at ? "<" : " ";
                line.Append($"{image[abs]:X2}{marker}");
            }

            Console.WriteLine(line.ToString());
        }

        // uniqueness of the 16-byte window starting at --at (and of a few widths)
        foreach (var width in new[] { 12, 16, 20, 24 })
        {
            var needle = new byte[width];
            Array.Copy(image, (int)at, needle, 0, width);
            var count = 0;
            var offset = 0;
            var span = image.AsSpan();
            while (true)
            {
                var idx = span.Slice(offset).IndexOf(needle);
                if (idx < 0) break;
                count++;
                offset += idx + 1;
            }

            Console.WriteLine($"  window@0x{at:X} width={width,-3} matches in module: {count}");
        }

        return 0;
    }

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
