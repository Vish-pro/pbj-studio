namespace PbjStudio.Mobile;

/// <summary>The app works on its own copy of each PDF (like the desktop app's private copy) and remembers the last ten.</summary>
public static class Recent
{
    private static string Folder => Path.Combine(FileSystem.AppDataDirectory, "documents");
    private const string Key = "recent";

    public static async Task<string> CopyIn(FileResult picked)
    {
        Directory.CreateDirectory(Folder);
        var target = Path.Combine(Folder, picked.FileName);
        await using (var source = await picked.OpenReadAsync())
        await using (var dest = File.Create(target))
            await source.CopyToAsync(dest);
        Add(target);
        return target;
    }

    public static List<string> Load() =>
        Preferences.Get(Key, "").Split('|', StringSplitOptions.RemoveEmptyEntries).Where(File.Exists).ToList();

    public static void Add(string path)
    {
        var list = Load();
        list.Remove(path);
        list.Insert(0, path);
        Preferences.Set(Key, string.Join('|', list.Take(10)));
    }
}
