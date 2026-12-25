using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>
/// "Make a scanned PDF searchable": choose the languages, download any that are missing, read the pages.
/// On success the screen closes itself and <c>done</c> gets the new PDF's path; the input is not changed.
/// </summary>
public sealed class OcrPage : ContentPage
{
    private readonly string _path;
    private readonly string? _password;
    private readonly Func<string, Task> _done;

    private readonly VerticalStackLayout _languages = new() { Spacing = 4 };
    private readonly ProgressBar _bar = new() { ProgressColor = Colors.White, IsVisible = false };
    private readonly Label _status = new() { TextColor = Colors.White, FontSize = 15, IsVisible = false };
    private readonly Button _start = Ui.Solid("Make searchable");
    private readonly Button _cancel = Ui.Outline("Close");
    private readonly HashSet<string> _ticked = [OcrLanguages.EnglishCode];
    private CancellationTokenSource? _work;

    public OcrPage(string path, string? password, Func<string, Task> done)
    {
        _path = path; _password = password; _done = done;
        BackgroundColor = Colors.Black;
        SafeAreaEdges = SafeAreaEdges.All;
        Title = "Make searchable";

        _start.IsEnabled = false;
        _start.Clicked += async (_, _) => await ReadAsync();
        _cancel.Clicked += async (_, _) =>
        {
            if (_work is null) { await CloseAsync(); return; }
            _work.Cancel();
            _cancel.IsEnabled = false;
            _status.Text = "Stopping...";
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 16, 20, 32), Spacing = 16,
                Children =
                {
                    new Label { Text = "Make a scanned PDF searchable", TextColor = Colors.White, FontSize = 22, FontAttributes = FontAttributes.Bold },
                    Note("The text on scanned pages is read on this phone, so you can find and copy it. The pages look the same. Your PDF is not sent anywhere."),
                    Note("Clear printed text reads well. Handwriting and faint or tilted photos read poorly."),
                    new Label { Text = "Languages in the document", TextColor = Colors.White, FontSize = 17, FontAttributes = FontAttributes.Bold },
                    _languages, _bar, _status, _start, _cancel,
                },
            },
        };

        Loaded += async (_, _) => await PrepareAsync();
    }

    private static Label Note(string text) => new() { Text = text, TextColor = Ui.Soft, FontSize = 14 };

    protected override bool OnBackButtonPressed()
    {
        _work?.Cancel();
        return base.OnBackButtonPressed();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        // Left the screen for good (the back arrow too): stop reading.
        if (!Navigation.NavigationStack.Contains(this) && !Navigation.ModalStack.Contains(this)) _work?.Cancel();
    }

    private async Task CloseAsync()
    {
        if (Navigation.ModalStack.Contains(this)) await Navigation.PopModalAsync();
        else if (Navigation.NavigationStack.Contains(this)) await Navigation.PopAsync();
    }

    private void Say(string text)
    {
        _status.Text = text;
        _status.IsVisible = true;
    }

    private static readonly object CopyLock = new();
    private static Task? _copy;

    /// <summary>
    /// Tesseract needs real files: copies English and orientation detection out of the app, once. Started with
    /// the app, so that other screens that read text (scanning) find them too.
    /// </summary>
    public static Task PrepareLanguagesAsync()
    {
        lock (CopyLock)
        {
            if (_copy is null || _copy.IsFaulted) _copy = Task.Run(CopyBundledAsync);
            return _copy;
        }
    }

    private static async Task CopyBundledAsync()
    {
        var folder = OcrLanguages.UserFolder;
        Directory.CreateDirectory(folder);
        foreach (var language in OcrLanguages.Catalog.Where(l => l.Bundled))
        {
            var target = Path.Combine(folder, language.FileName);
            if (File.Exists(target) && new FileInfo(target).Length == language.SizeBytes) continue;
            var temp = target + ".part";
            await using (var input = await FileSystem.OpenAppPackageFileAsync("tessdata/" + language.FileName))
            await using (var output = File.Create(temp))
                await input.CopyToAsync(output);
            var problem = OcrLanguages.Verify(temp, language);
            if (problem.Length > 0) throw new InvalidOperationException(language.Name + ": " + problem);
            File.Move(temp, target, overwrite: true);
        }
    }

    private async Task PrepareAsync()
    {
        try
        {
            var problem = PdfOcrOps.CheckEngine();
            if (problem.Length > 0) { Say(problem); return; }
            await PrepareLanguagesAsync();
            FillLanguages();
        }
        catch (Exception ex) { Say("Text reading could not be set up: " + ex.Message); }
    }

    private void FillLanguages()
    {
        var installed = OcrLanguages.FindInstalled([OcrLanguages.UserFolder]);
        _languages.Children.Clear();
        foreach (var language in OcrLanguages.ReadingLanguages)
        {
            var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8, MinimumHeightRequest = 52 };
            var there = installed.ContainsKey(language.Code);
            var box = new CheckBox { Color = Colors.White, IsChecked = there && _ticked.Contains(language.Code), IsEnabled = there, VerticalOptions = LayoutOptions.Center };
            box.CheckedChanged += (_, e) =>
            {
                if (e.Value) _ticked.Add(language.Code); else _ticked.Remove(language.Code);
                Ready();
            };
            SemanticProperties.SetDescription(box, language.Name);
            row.Add(box, 0);
            row.Add(new Label { Text = language.Name, TextColor = there ? Colors.White : Ui.Soft, FontSize = 16, VerticalOptions = LayoutOptions.Center }, 1);
            if (!there)
            {
                var get = Ui.Outline("Download " + Size(language.SizeBytes));
                get.FontSize = 13;
                get.Clicked += async (_, _) => await DownloadAsync(language);
                row.Add(get, 2);
            }

            _languages.Children.Add(row);
        }

        Ready();
    }

    private void Ready() => _start.IsEnabled = _work is null && _ticked.Count > 0;

    private static string Size(long bytes) => bytes >= 1_000_000 ? $"{bytes / 1_000_000d:0.0} MB" : $"{bytes / 1000} KB";

    private void Busy(bool on)
    {
        _bar.IsVisible = on;
        _bar.Progress = 0;
        _languages.IsEnabled = !on;
        _cancel.Text = on ? "Cancel" : "Close";
        _cancel.IsEnabled = true;
        DeviceDisplay.Current.KeepScreenOn = on;
        Ready();
    }

    private async Task DownloadAsync(OcrLanguage language)
    {
        if (_work is not null) return;
        if (!await DisplayAlertAsync("Download " + language.Name,
                $"This downloads {Size(language.SizeBytes)} from github.com. You need internet only for this; after that {language.Name} works offline.",
                "Download", "Cancel")) return;

        using var work = new CancellationTokenSource();
        _work = work;
        Busy(true);
        Say($"Downloading {language.Name}...");
        try
        {
            var progress = new Progress<long>(n => _bar.Progress = (double)n / language.SizeBytes);
            await Task.Run(() => OcrLanguages.DownloadAsync(language, progress: progress, cancellationToken: work.Token));
            _ticked.Add(language.Code);
            Say(language.Name + " is ready.");
        }
        catch (OperationCanceledException) { Say("Download stopped."); }
        catch (InvalidOperationException ex) when (ex.InnerException is HttpRequestException or TaskCanceledException)
        {
            Say("The download did not work. Check the internet connection and try again.");
        }
        catch (Exception ex) { Say(ex.Message); }
        finally
        {
            _work = null;
            Busy(false);
            FillLanguages();
        }
    }

    private async Task ReadAsync()
    {
        if (_work is not null || _ticked.Count == 0) return;
        using var work = new CancellationTokenSource();
        _work = work;
        Busy(true);
        Say("Starting...");
        string? output = null;
        try
        {
            var options = new OcrOptions
            {
                Languages = OcrLanguages.ReadingLanguages.Select(l => l.Code).Where(_ticked.Contains).ToList(),
                LanguageFolders = [OcrLanguages.UserFolder],
            };
            var progress = new Progress<OcrProgress>(p =>
            {
                if (work.IsCancellationRequested || p.Total == 0) return;
                _bar.Progress = (double)p.Done / p.Total;
                if (p.Done < p.Total) Say($"Reading page {p.PageNumber} ({p.Done + 1} of {p.Total}). This can take a while.");
            });
            var target = Doc.TempFile();
            var result = await Task.Run(() => PdfOcrOps.MakeSearchable(_path, target, options, progress, work.Token, _password));
            if (work.IsCancellationRequested) { Say("Stopped. Nothing was changed."); return; }

            if (result.PagesRead.Count == 0)
                Say(result.PagesWithoutText.Count == 0
                    ? "Every page already has text, so there is nothing to do."
                    : "No text could be read on these pages. Check the languages, or try a clearer scan.");
            else
                output = target;
        }
        catch (OperationCanceledException) { Say("Stopped. Nothing was changed."); }
        catch (Exception ex) { Say("That did not work: " + ex.Message); }
        finally
        {
            _work = null;
            Busy(false);
        }

        if (output is null) return;
        try
        {
            await CloseAsync();
            await _done(output);
        }
        catch (Exception ex) { await (Application.Current?.Windows[0].Page ?? this).DisplayAlertAsync("Make searchable", ex.Message, "OK"); }
    }
}
