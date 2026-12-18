namespace MediaWorkbench.Core;

/// <summary>Called under the media engine cache lock on a worker thread. Reconcile periodically
/// with the directory for external changes, and maintain an incremental LRU between scans.</summary>
internal sealed class DiskCacheBudget(string directory, long limit)
{
    private readonly LinkedList<string> recent = [];
    private readonly Dictionary<string, (LinkedListNode<string> Node, long Length)> files = new(StringComparer.OrdinalIgnoreCase);
    private long size;
    private DateTime nextScan;

    public void Touch(string path)
    {
        if (!files.TryGetValue(Path.GetFullPath(path), out var item)) return;
        recent.Remove(item.Node);
        recent.AddFirst(item.Node);
    }

    private void Add(FileInfo file)
    {
        if (files.Remove(file.FullName, out var old))
        {
            recent.Remove(old.Node);
            size -= old.Length;
        }
        files.Add(file.FullName, (recent.AddFirst(file.FullName), file.Length));
        size += file.Length;
    }

    public void Record(string path, string keep)
    {
        if (DateTime.UtcNow >= nextScan)
        {
            recent.Clear();
            files.Clear();
            size = 0;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles()
                .Where(file => !file.Name.Contains(".tmp", StringComparison.Ordinal)
                    && (file.Name.EndsWith(".png", StringComparison.Ordinal)
                        || file.Name.EndsWith(".index.json", StringComparison.Ordinal)
                        || file.Name.EndsWith(".wave.bin", StringComparison.Ordinal)
                        || file.Name.EndsWith(".strip.bin", StringComparison.Ordinal)))
                .OrderBy(file => file.LastWriteTimeUtc))
                Add(file);
            nextScan = DateTime.UtcNow.AddMinutes(5);
        }
        else Add(new FileInfo(path));

        if (size <= limit) return;
        var protectedPath = Path.GetFullPath(keep);
        var node = recent.Last;
        while (node is not null && size > limit * 85 / 100)
        {
            var victim = node;
            node = victim.Previous;
            if (victim.Value.Equals(protectedPath, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(victim.Value); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            size -= files[victim.Value].Length;
            files.Remove(victim.Value);
            recent.Remove(victim);
        }
    }
}
