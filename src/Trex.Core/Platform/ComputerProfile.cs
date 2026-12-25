using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Trex.Core.Downloads;

namespace Trex.Core.Platform;

/// <summary>A graphics card and its own memory. Memory is 0 when the system does not say.</summary>
public sealed record GraphicsCard(string Name, long Memory)
{
    /// <summary>The speech and picture models T-Rex's tools run are written for NVIDIA cards first.</summary>
    public bool Nvidia => Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// What this computer can do: processor, memory, graphics card and free disk space. Read from the system, never sent anywhere by T-Rex itself.
/// T-Rex looks at it before it offers a tool, and an agent gets it when it chooses one, so a weak computer is offered something that works on it.
/// </summary>
public sealed record ComputerProfile(string Processor, int Threads, long Memory, IReadOnlyList<GraphicsCard> Graphics, long? FreeDisk, bool Arm)
{
    private static readonly Lazy<ComputerProfile> Fixed = new(() => new(ReadProcessor(), Environment.ProcessorCount,
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, ReadGraphics(), null, RuntimeInformation.OSArchitecture == Architecture.Arm64));

    /// <summary>This computer. The hardware is read once; the free space, which changes, each time. May take a moment the first time.</summary>
    public static ComputerProfile Read(string dataRoot) => Fixed.Value with { FreeDisk = Runtime.StorageCapacity.AvailableBytes(dataRoot) };

    /// <summary>The graphics card with the most memory of its own.</summary>
    public GraphicsCard? BestCard => Graphics.OrderByDescending(card => card.Memory).FirstOrDefault();
    public bool Weak => Memory < 7_500_000_000 || Threads <= 4;

    /// <summary>"AMD Ryzen 5 5600, 12 threads · 16 GB memory · NVIDIA GeForce RTX 3060, 12 GB · 210 GB free"</summary>
    public string Describe() => string.Join(" · ", new[]
    {
        (Processor.Length > 0 ? Processor + ", " : "") + Threads + " threads",
        Gigabytes(Memory) + " memory",
        BestCard is { } card ? card.Name + (card.Memory > 0 ? ", " + Gigabytes(card.Memory) : "") : "no separate graphics card found",
        FreeDisk is { } free ? PackageSize.Text(free) + " free" : "",
    }.Where(part => part.Length > 0));

    /// <summary>Memory is sold in units of 1024: 16 GB of it reads "16 GB", not "17".</summary>
    internal static string Gigabytes(long bytes) => Math.Max(1, Math.Round(bytes / 1024d / 1024 / 1024)).ToString("0", CultureInfo.InvariantCulture) + " GB";

    private static string ReadProcessor()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsProcessor();
            if (OperatingSystem.IsMacOS()) return Output("/usr/sbin/sysctl", "-n", "machdep.cpu.brand_string").Trim();
            return File.ReadLines("/proc/cpuinfo").FirstOrDefault(line => line.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[1].Trim() ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return ""; }
    }

    [SupportedOSPlatform("windows")]
    private static string WindowsProcessor()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return string.Join(' ', ((key?.GetValue("ProcessorNameString") as string) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static IReadOnlyList<GraphicsCard> ReadGraphics()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsGraphics();
            if (OperatingSystem.IsMacOS()) // Apple's chips share the computer's memory with the graphics part.
                return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? [new("Apple graphics", GC.GetGCMemoryInfo().TotalAvailableMemoryBytes * 2 / 3)] : [];
            return Output("nvidia-smi", "--query-gpu=name,memory.total", "--format=csv,noheader,nounits").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(',')).Where(parts => parts.Length == 2 && long.TryParse(parts[1].Trim(), out _))
                .Select(parts => new GraphicsCard("NVIDIA " + parts[0].Trim().Replace("NVIDIA ", ""), long.Parse(parts[1].Trim(), CultureInfo.InvariantCulture) * 1024 * 1024)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    /// <summary>Each display adapter's own entry holds its name and memory; the older 32-bit number stops at 4 GB, so the 64-bit one is read first.</summary>
    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<GraphicsCard> WindowsGraphics()
    {
        var cards = new List<GraphicsCard>();
        using var adapters = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var name in adapters?.GetSubKeyNames().Where(name => name.Length == 4 && name.All(char.IsAsciiDigit)) ?? [])
        {
            using var adapter = adapters!.OpenSubKey(name);
            if (adapter?.GetValue("DriverDesc") is not string description || description.StartsWith("Microsoft ", StringComparison.Ordinal)) continue;
            long memory = adapter.GetValue("HardwareInformation.qwMemorySize") switch
            {
                long exact => exact,
                _ => adapter.GetValue("HardwareInformation.MemorySize") switch { int small => (uint)small, byte[] { Length: >= 4 } bytes => BitConverter.ToUInt32(bytes), _ => 0 },
            };
            // The graphics inside an Intel processor reports the memory it borrows from the computer.
            if (description.Contains("Intel", StringComparison.OrdinalIgnoreCase) && !description.Contains("Arc", StringComparison.OrdinalIgnoreCase)) memory = 0;
            if (cards.All(card => card.Name != description)) cards.Add(new(description, memory));
        }
        return cards;
    }

    private static string Output(string program, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return "";
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(4000)) { process.Kill(); return ""; }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : "";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return ""; }
    }
}
