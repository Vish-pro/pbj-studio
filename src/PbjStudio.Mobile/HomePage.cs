using KcsPdfSigner.Core;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>Start screen: open a PDF, the tools that make a new one, and the recent PDFs with a small picture of each.</summary>
public sealed class HomePage : ContentPage
{
    public const string StoreUrl = "https://apps.microsoft.com/detail/9mxwrfsnvq4x";

    public static readonly FilePickerFileType PdfType = new(new Dictionary<DevicePlatform, IEnumerable<string>>
        { [DevicePlatform.Android] = ["application/pdf"] });

    private readonly VerticalStackLayout _recent = new() { Spacing = 4 };
    private bool _busy;

    public HomePage()
    {
        BackgroundColor = Colors.Black;
        SafeAreaEdges = SafeAreaEdges.All;
        Title = "PB&J Studio";

        var open = Ui.Solid("Open a PDF");
        open.HeightRequest = 56; open.FontSize = 17; open.FontAttributes = FontAttributes.Bold;
        open.Clicked += async (_, _) => await Guard("Open a PDF", OpenAsync);

        var tools = new Grid { ColumnDefinitions = [new(), new(), new()], RowDefinitions = [new(), new()], ColumnSpacing = 10, RowSpacing = 10 };
        tools.Add(Card("Scan pages", "ScanClean", () => Guard("Scan pages", () => Navigation.PushAsync(new ScanPage()))), 0);
        tools.Add(Card("Multiple PDFs", "Pages", () => Guard("Multiple PDFs", () => Navigation.PushAsync(new PickPagesPage()))), 1);
        tools.Add(Card("Combine", "Combine", () => Guard("Combine PDFs", CombineAsync)), 2);
        tools.Add(Card("Pictures to PDF", "Image", () => Guard("Pictures to PDF", PicturesAsync)), 0, 1);
        var sign = Card("Sign (DSC)", "MultiSign", () => ShowDscMessage(this));
        sign.Opacity = .4;
        tools.Add(sign, 1, 1);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 16, 20, 32), Spacing = 16,
                Children =
                {
                    new HorizontalStackLayout
                    {
                        Spacing = 12,
                        Children =
                        {
                            new Image { Source = "seal.png", WidthRequest = 46, HeightRequest = 46 },
                            new VerticalStackLayout
                            {
                                VerticalOptions = LayoutOptions.Center,
                                Children =
                                {
                                    new Label { Text = "PB&J Studio", TextColor = Colors.White, FontSize = 23, FontAttributes = FontAttributes.Bold },
                                    new Label { Text = "Paper, Binder and Jurat", TextColor = Ui.Soft, FontSize = 13 },
                                },
                            },
                        },
                    },
                    open, tools,
                    new Label { Text = "Recent", TextColor = Colors.White, FontSize = 17, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8, 0, 0) },
                    _recent,
                },
            },
        };
    }

    private static Border Card(string text, string icon, Func<Task> action)
    {
        var card = Ui.Tile(text, icon, action);
        card.WidthRequest = -1; card.HeightRequest = 84; card.BackgroundColor = Ui.Panel;
        return card;
    }

    public static Task ShowDscMessage(Page page) => ShowPcOnly(page, "Multi-Sign (DSC)", "Signing with a USB DSC token");

    /// <summary>For the things only the Windows app does: says so and offers the Store page.</summary>
    public static async Task ShowPcOnly(Page page, string title, string what)
    {
        var go = await page.DisplayAlertAsync(title,
            what + " is available only in the PC version of PB&J Studio for Windows, free on the Microsoft Store.",
            "Open Microsoft Store", "Close");
        if (go) await Launcher.OpenAsync(StoreUrl);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        FillRecent();
        await Incoming.ReadyAsync();
    }

    // ------------------------------------------------------------------ recent PDFs

    private void FillRecent()
    {
        _recent.Children.Clear();
        var all = Recent.Load();
        if (all.Count == 0)
        {
            _recent.Children.Add(new Label { Text = "PDFs you open appear here. You can also open one straight from WhatsApp, Drive or your files: choose PB&J Studio when Android asks.", TextColor = Ui.Soft, FontSize = 14 });
            return;
        }
        foreach (var path in all) _recent.Children.Add(Row(path));
    }

    private Grid Row(string path)
    {
        var file = new FileInfo(path);
        var picture = new Image { Aspect = Aspect.AspectFill };
        var frame = new Border { Content = picture, WidthRequest = 42, HeightRequest = 54, BackgroundColor = Ui.Raised, StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 4 } };
        var names = new VerticalStackLayout
        {
            VerticalOptions = LayoutOptions.Center, Spacing = 2,
            Children =
            {
                new Label { Text = Path.GetFileNameWithoutExtension(path), TextColor = Colors.White, FontSize = 15, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation },
                new Label { Text = $"{When(file.LastWriteTime)} · {ViewerPage.Size(file.Length)}", TextColor = Ui.Soft, FontSize = 12 },
            },
        };
        var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 14, Padding = new Thickness(0, 7), BackgroundColor = Colors.Transparent };
        row.Add(frame, 0); row.Add(names, 1); row.Add(Ui.IconButton("More", "More", () => Guard("PDF", () => RowMenuAsync(path))), 2);
        row.OnTap(() => Guard("Open", () => Navigation.PushAsync(new ViewerPage(path))));
        _ = LoadPictureAsync(file, picture);
        return row;
    }

    private static string When(DateTime t) =>
        t.Date == DateTime.Today ? $"Today, {t:h:mm tt}" : t.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : t.ToString(t.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy");

    private static async Task LoadPictureAsync(FileInfo file, Image into)
    {
        try
        {
            var folder = Path.Combine(FileSystem.CacheDirectory, "thumbs");
            var name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{file.FullName}|{file.LastWriteTimeUtc.Ticks}")))[..24] + ".png";
            var png = Path.Combine(folder, name);
            if (!File.Exists(png))
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);
                    File.WriteAllBytes(png, PdfPageRasterizer.RenderPng(File.ReadAllBytes(file.FullName), 1, 30, null));
                });
            into.Source = ImageSource.FromFile(png);
        }
        catch { /* password-protected or damaged: the plain card stays */ }
    }

    private async Task RowMenuAsync(string path)
    {
        const string share = "Share", save = "Save a copy to my phone", remove = "Remove from PB&J Studio";
        switch (await DisplayActionSheetAsync(Path.GetFileName(path), "Cancel", remove, share, save))
        {
            case share: await Share.Default.RequestAsync(new ShareFileRequest { Title = Path.GetFileName(path), File = new ShareFile(path, "application/pdf") }); break;
#if ANDROID
            case save: await MainActivity.SaveCopyAsync(path); break;
#endif
            case remove:
                if (await DisplayAlertAsync("Remove", "This deletes the app's copy, with any changes you made in it. The original file on your phone is not touched.", "Remove", "Cancel")) { Recent.Remove(path); FillRecent(); }
                break;
        }
    }

    // ------------------------------------------------------------------ open and make

    private async Task Guard(string what, Func<Task> job)
    {
        if (_busy) return;
        _busy = true;
        try { await job(); }
        catch (Exception ex) { await DisplayAlertAsync(what, ex.Message, "OK"); }
        finally { _busy = false; }
    }

    private async Task OpenAsync()
    {
        var picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a PDF", FileTypes = PdfType });
        if (picked is not null) await Navigation.PushAsync(new ViewerPage(await Recent.CopyIn(picked)));
    }

    private async Task CombineAsync()
    {
        var picked = (await FilePicker.Default.PickMultipleAsync(new PickOptions { PickerTitle = "Choose the PDFs to combine", FileTypes = PdfType }))?.OfType<FileResult>().ToList();
        if (picked is null || picked.Count == 0) return;
        if (picked.Count < 2) { await DisplayAlertAsync("Combine PDFs", "Choose two or more PDFs: hold the first one, then tap the others.", "OK"); return; }
        var inputs = new List<string>();
        foreach (var f in picked) inputs.Add(await Recent.CopyIn(f, remember: false));
        var name = string.Join("+", picked.Select(f => Path.GetFileNameWithoutExtension(f.FileName)));
        if (name.Length > 80) name = name[..80];
        await MakeAsync(name + ".pdf", o => PdfPageOps.Merge(inputs, o));
    }

    private async Task PicturesAsync()
    {
        var picked = (await FilePicker.Default.PickMultipleAsync(new PickOptions { PickerTitle = "Choose pictures", FileTypes = FilePickerFileType.Images }))?.OfType<FileResult>().ToList();
        if (picked is null || picked.Count == 0) return;
        var inputs = new List<string>();
        foreach (var f in picked) inputs.Add(await Recent.CopyIn(f, remember: false));
        await MakeAsync($"Pictures {DateTime.Now:d MMM yyyy}.pdf", o => PdfPageOps.ImagesToPdf(inputs, o));
    }

    private async Task MakeAsync(string name, Action<string> make)
    {
        var output = await Recent.NewFile(name, add: false);
        await Task.Run(() => make(output));
        Recent.Add(output);
        await Navigation.PushAsync(new ViewerPage(output));
    }
}
