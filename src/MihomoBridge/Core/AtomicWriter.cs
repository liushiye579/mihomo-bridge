namespace MihomoBridge.Core;

public sealed class AtomicWriter
{
    public void WriteAtomic(string targetPath, string content, string? backupPath)
    {
        var dir = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException($"target path has no directory: {targetPath}");
        Directory.CreateDirectory(dir);

        if (backupPath is not null && File.Exists(targetPath))
            File.Copy(targetPath, backupPath, overwrite: true);

        var tmp = Path.Combine(dir, $".{Path.GetFileName(targetPath)}.bridge.tmp.{Environment.ProcessId}");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(fs))
            {
                writer.Write(content);
                writer.Flush();
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch (IOException) { }
            }
        }
    }

    public bool Rollback(string targetPath, string? backupPath)
    {
        if (backupPath is null || !File.Exists(backupPath))
            return false;
        WriteAtomic(targetPath, File.ReadAllText(backupPath), null);
        return true;
    }
}
