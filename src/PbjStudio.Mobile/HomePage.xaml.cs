namespace PbjStudio.Mobile;

public partial class HomePage : ContentPage
{
    public const string StoreUrl = "https://apps.microsoft.com/detail/9mxwrfsnvq4x";

    public static readonly FilePickerFileType PdfType = new(new Dictionary<DevicePlatform, IEnumerable<string>>
        { [DevicePlatform.Android] = ["application/pdf"] });

    private static readonly (string Name, bool Ready)[] Tools =
    [
        ("Multi-Sign (DSC)", false), ("Combine PDFs", true), ("Pictures to PDF", true),
        ("OCR", false), ("Scan Cleaner", false),
    ];

    public HomePage()
    {
        InitializeComponent();
        foreach (var (name, ready) in Tools)
        {
            var dsc = name.StartsWith("Multi-Sign");
            var button = new Button
            {
                Text = name, CornerRadius = 0, BackgroundColor = Colors.Black, TextColor = Colors.White,
                BorderColor = Colors.White, BorderWidth = 1, Opacity = dsc ? 0.4 : 1.0,
            };
            button.Clicked += async (_, _) =>
            {
                if (dsc) await ShowDscMessage(this);
                else if (name == "Combine PDFs") await CombineAsync();
                else if (name == "Pictures to PDF") await PicturesAsync();
                else await DisplayAlertAsync(name, "Coming in the next test version.", "OK");
            };
            ToolList.Children.Add(button);
        }
    }

    public static async Task ShowDscMessage(Page page)
    {
        var go = await page.DisplayAlertAsync("Multi-Sign (DSC)",
            "Signing with a USB DSC token needs the desktop version of PB&J Studio for Windows, free on the Microsoft Store.",
            "Open Microsoft Store", "Close");
        if (go) await Launcher.OpenAsync(StoreUrl);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RecentList.Children.Clear();
        var recent = Recent.Load();
        RecentTitle.IsVisible = recent.Count > 0;
        foreach (var path in recent)
        {
            var b = new Button { Text = Path.GetFileName(path), CornerRadius = 0, BackgroundColor = Colors.Black, TextColor = Colors.White, BorderColor = Colors.White, BorderWidth = 1 };
            b.Clicked += async (_, _) => await Navigation.PushAsync(new ViewerPage(path));
            RecentList.Children.Add(b);
        }
    }

    private async void OnOpen(object? sender, EventArgs e)
    {
        try
        {
            var picked = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Choose a PDF",
                FileTypes = PdfType,
            });
            if (picked is null) return;
            var path = await Recent.CopyIn(picked);
            await Navigation.PushAsync(new ViewerPage(path));
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Could not open", ex.Message, "OK");
        }
    }

    private async Task CombineAsync()
    {
        try
        {
            var picked = (await FilePicker.Default.PickMultipleAsync(new PickOptions { PickerTitle = "Choose the PDFs to combine", FileTypes = PdfType }))?.ToList();
            if (picked is null || picked.Count < 2) { if (picked?.Count == 1) await DisplayAlertAsync("Combine PDFs", "Choose two or more PDFs.", "OK"); return; }
            var inputs = new List<string>();
            foreach (var f in picked) inputs.Add(await Recent.CopyIn(f, remember: false));
            var name = string.Join("+", picked.Select(f => Path.GetFileNameWithoutExtension(f.FileName)));
            if (name.Length > 120) name = name[..120];
            var output = await Recent.NewFile(name + ".pdf");
            await Task.Run(() => KcsPdfSigner.Core.Documents.PdfPageOps.Merge(inputs, output));
            await Navigation.PushAsync(new ViewerPage(output));
        }
        catch (Exception ex) { await DisplayAlertAsync("Combine PDFs", ex.Message, "OK"); }
    }

    private async Task PicturesAsync()
    {
        try
        {
            var picked = (await FilePicker.Default.PickMultipleAsync(new PickOptions { PickerTitle = "Choose pictures", FileTypes = FilePickerFileType.Images }))?.ToList();
            if (picked is null || picked.Count == 0) return;
            var inputs = new List<string>();
            foreach (var f in picked) inputs.Add(await Recent.CopyIn(f, remember: false));
            var output = await Recent.NewFile("Pictures.pdf");
            await Task.Run(() => KcsPdfSigner.Core.Documents.PdfPageOps.ImagesToPdf(inputs, output));
            await Navigation.PushAsync(new ViewerPage(output));
        }
        catch (Exception ex) { await DisplayAlertAsync("Pictures to PDF", ex.Message, "OK"); }
    }

    private async void OnEngineTest(object? sender, EventArgs e) => await Navigation.PushAsync(new EngineTestPage());
}
