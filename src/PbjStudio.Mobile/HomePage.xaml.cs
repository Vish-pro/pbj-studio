namespace PbjStudio.Mobile;

public partial class HomePage : ContentPage
{
    public const string StoreUrl = "https://apps.microsoft.com/detail/9mxwrfsnvq4x";

    // Tools of the desktop app. Ready ones open; others say they are coming in a later test version.
    private static readonly (string Name, bool Ready)[] Tools =
    [
        ("Multi-Sign (DSC)", false), ("View and search", true), ("Comment", false), ("Fill Forms", false),
        ("Organize Pages", false), ("Multiple PDFs", false), ("Combine Files", false), ("Edit", false),
        ("Redact", false), ("Protect", false), ("Export", false), ("OCR", false), ("Scan Cleaner", false),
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
                else if (ready) OnOpen(null, EventArgs.Empty);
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
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                    { [DevicePlatform.Android] = ["application/pdf"] }),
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

    private async void OnEngineTest(object? sender, EventArgs e) => await Navigation.PushAsync(new EngineTestPage());
}
