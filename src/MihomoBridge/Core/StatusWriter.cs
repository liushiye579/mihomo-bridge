using System.Text.Json;
using MihomoBridge.Models;

namespace MihomoBridge.Core;

public sealed class StatusWriter
{
    private readonly AtomicWriter _writer = new();

    public void Write(string path, RunStatus status)
    {
        var json = JsonSerializer.Serialize(status, StatusJsonContext.Default.RunStatus);
        _writer.WriteAtomic(path, json + "\n", null);
    }

    public static void Log(string level, string message)
    {
        var ts = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
        Console.WriteLine($"{ts} [{level}] {message}");
        Console.Out.Flush();
    }
}
