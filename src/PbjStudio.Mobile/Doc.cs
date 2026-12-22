namespace PbjStudio.Mobile;

/// <summary>The open PDF: the app's working copy, its password, and undo/redo (copies of earlier versions).</summary>
public sealed class Doc
{
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private static int _counter;

    public Doc(string path) => Path = path;

    public string Path { get; }
    public string? Password { get; set; }
    /// <summary>Changed since it was opened, saved to the phone or shared.</summary>
    public bool Dirty { get; set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public static string TempFile(string ext = ".pdf")
    {
        var dir = System.IO.Path.Combine(FileSystem.CacheDirectory, "work");
        Directory.CreateDirectory(dir);
        return System.IO.Path.Combine(dir, $"{DateTime.Now:HHmmss}-{Interlocked.Increment(ref _counter)}{ext}");
    }

    /// <summary>Runs one change (input, output, password) and keeps the old version for Undo.</summary>
    public async Task ApplyAsync(Action<string, string, string?> change, string? newPassword = null, bool changesPassword = false)
    {
        var output = TempFile();
        await Task.Run(() => change(Path, output, Password));
        var backup = TempFile();
        File.Copy(Path, backup, true);
        _undo.Push(backup + "|" + (Password ?? ""));
        _redo.Clear();
        File.Copy(output, Path, true);
        File.Delete(output);
        Dirty = true;
        if (changesPassword) Password = string.IsNullOrEmpty(newPassword) ? null : newPassword;
    }

    public void Undo() => Swap(_undo, _redo);
    public void Redo() => Swap(_redo, _undo);

    private void Swap(Stack<string> from, Stack<string> to)
    {
        if (from.Count == 0) return;
        var keep = TempFile();
        File.Copy(Path, keep, true);
        to.Push(keep + "|" + (Password ?? ""));
        var parts = from.Pop().Split('|', 2);
        File.Copy(parts[0], Path, true);
        Dirty = true;
        Password = parts[1].Length == 0 ? null : parts[1];
    }

    /// <summary>Reads "1-3, 5, 8" into page numbers; empty means all pages.</summary>
    public static List<int> ParsePages(string? text, int pageCount)
    {
        var result = new List<int>();
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
            return Enumerable.Range(1, pageCount).ToList();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            if (range.Length == 2 && int.TryParse(range[0], out var a) && int.TryParse(range[1], out var b))
                for (var p = Math.Min(a, b); p <= Math.Max(a, b); p++) result.Add(p);
            else if (int.TryParse(part, out var single)) result.Add(single);
            else throw new FormatException($"\"{part}\" is not a page number. Use for example 1-3, 5.");
        }
        if (result.Any(p => p < 1 || p > pageCount)) throw new FormatException($"This PDF has pages 1 to {pageCount}.");
        return result.Distinct().ToList();
    }
}
