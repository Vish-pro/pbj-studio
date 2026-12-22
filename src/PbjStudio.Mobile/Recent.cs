namespace PbjStudio.Mobile;

/// <summary>The app works on its own copy of each PDF (like the desktop app's private copy) and remembers the last fifty.</summary>
public static class Recent
{
    private static string Folder => Path.Combine(FileSystem.AppDataDirectory, "documents");
    private const string Key = "recent";

    public static async Task<string> CopyIn(FileResult picked, bool remember = true)
    {
        await using var source = await picked.OpenReadAsync();
        return await CopyIn(source, picked.FileName, remember);
    }

    /// <summary>
    /// Copies a file into the app. A different file with the same name gets its own copy ("name (2).pdf"),
    /// so an earlier PDF and the changes made to it are never overwritten.
    /// </summary>
    public static async Task<string> CopyIn(Stream source, string name, bool remember = true)
    {
        name = string.Join("_", name.Split([.. Path.GetInvalidFileNameChars(), '|']));
        var temp = Doc.TempFile(Path.GetExtension(name));
        await using (var dest = File.Create(temp)) await source.CopyToAsync(dest);
        if (!remember) return temp;
        Directory.CreateDirectory(Folder);
        var target = Path.Combine(Folder, name);
        if (File.Exists(target) && await Task.Run(() => SameFile(target, temp))) { File.Delete(temp); Add(target); return target; }
        target = await NewFile(name, add: false);
        File.Move(temp, target);
        Add(target);
        return target;
    }

    private static bool SameFile(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var x = File.OpenRead(a); using var y = File.OpenRead(b);
        return System.Security.Cryptography.SHA256.HashData(x).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(y));
    }

    public static void Remove(string path)
    {
        Preferences.Set(Key, string.Join('|', Load().Where(p => p != path)));
        File.Delete(path);
    }

    /// <summary>A new file name in the documents folder (Combined.pdf, Combined (2).pdf, ...), remembered as recent.</summary>
    public static Task<string> NewFile(string name, bool add = true)
    {
        Directory.CreateDirectory(Folder);
        var target = Path.Combine(Folder, name);
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(Folder, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        if (add) Add(target);
        return Task.FromResult(target);
    }

    public static List<string> Load() =>
        Preferences.Get(Key, "").Split('|', StringSplitOptions.RemoveEmptyEntries).Where(File.Exists).ToList();

    public static void Add(string path)
    {
        var list = Load();
        list.Remove(path);
        list.Insert(0, path);
        Preferences.Set(Key, string.Join('|', list.Take(50)));
    }
}
