using KcsPdfSigner.Core.Documents;
using KcsPdfSigner.Core.Scanning;

namespace PbjStudio.Mobile;

/// <summary>
/// Scan with camera: photograph pages one after another (or add them from the gallery), put them in order,
/// check the clean-up of each, and make one PDF of clean A4 pages with the desktop app's Scan Cleaner.
/// </summary>
public sealed class ScanPage : ContentPage
{
    /// <summary>True when the OCR engine can run on this phone, so the PDF can be made searchable.</summary>
    public static bool CanMakeSearchable => PdfOcrOps.CheckEngine().Length == 0;

    // More than a 300 dpi A4 page needs, and a 48 megapixel photo never fills the memory. Keep it under 4100:
    // then the preview and the PDF read the picture at the same size, so the crop chosen is the crop used.
    private const int MaxSide = 4000;

    private sealed class Shot
    {
        public required string File;
        public required string Thumb;
        public PageQuad? Crop; // corners set by hand, as shares of the picture; null: found automatically
    }

    private readonly List<Shot> _shots = [];
    private int _selected = -1, _previewVersion;
    private bool _busy, _saved = true;
    private ScanColorMode _mode = ScanColorMode.Colour;
    private CancellationTokenSource? _cancel;
    private readonly SemaphoreSlim _previewGate = new(1);

    private readonly Image _preview = new() { Aspect = Aspect.AspectFit };
    private readonly Label _empty = new()
    {
        Text = "Tap \"Take photo\" and photograph the first page.\nKeep the whole page in the picture, on a darker table.",
        TextColor = Ui.Soft, FontSize = 16, HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center, Margin = 24,
    };
    private readonly ActivityIndicator _previewing = new() { Color = Colors.White, WidthRequest = 36, HeightRequest = 36, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, InputTransparent = true };
    private readonly Label _note = new() { TextColor = Ui.Soft, FontSize = 13, HorizontalTextAlignment = TextAlignment.Center };
    private readonly HorizontalStackLayout _strip = new() { Spacing = 8, Padding = new Thickness(12, 4) };
    private readonly Grid _editRow = new() { ColumnDefinitions = [new(), new(), new()], ColumnSpacing = 8, Padding = new Thickness(12, 0), IsVisible = false };
    private readonly Grid _orderRow = new() { ColumnDefinitions = [new(), new()], ColumnSpacing = 8, Padding = new Thickness(12, 0), IsVisible = false };
    private readonly Button[] _modes = [ModeButton("Colour"), ModeButton("Grey"), ModeButton("Black & white")];
    private readonly Switch _ocr = new() { OnColor = Colors.Gray, ThumbColor = Colors.White };
    private readonly Button _take = Ui.Solid("Take photo");
    private readonly Button _gallery = Ui.Outline("Add from gallery");
    private readonly Button _make = Ui.Solid("Make PDF");
    private readonly Grid _overlay = new() { BackgroundColor = Color.FromRgba(0, 0, 0, 230), IsVisible = false };
    private readonly Label _overlayText = new() { TextColor = Colors.White, FontSize = 16, HorizontalTextAlignment = TextAlignment.Center };
    private readonly ProgressBar _progress = new() { ProgressColor = Colors.White };
    private readonly Button _stop = Ui.Outline("Cancel");

    public ScanPage()
    {
        BackgroundColor = Colors.Black;
        SafeAreaEdges = SafeAreaEdges.All;
        Title = "Scan with camera";
        Shell.SetNavBarIsVisible(this, false);

        var top = new Grid { HeightRequest = 56, BackgroundColor = Ui.Panel, Padding = new Thickness(2, 4), ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        top.Add(Ui.IconButton("Back", "Back", LeaveAsync), 0);
        top.Add(new Label { Text = "Scan with camera", TextColor = Colors.White, FontSize = 18, VerticalOptions = LayoutOptions.Center }, 1);

        _editRow.Add(SmallButton("Crop", () => _ = Guard(CropAsync)), 0);
        _editRow.Add(SmallButton("Rotate", () => _ = Guard(RotateAsync)), 1);
        _editRow.Add(SmallButton("Delete", Delete), 2);
        _orderRow.Add(SmallButton("Move earlier", () => Move(-1)), 0);
        _orderRow.Add(SmallButton("Move later", () => Move(1)), 1);

        var modes = new Grid { ColumnDefinitions = [new(), new(), new()], ColumnSpacing = 8, Padding = new Thickness(12, 0) };
        for (var i = 0; i < _modes.Length; i++)
        {
            var mode = (ScanColorMode)i;
            _modes[i].Clicked += (_, _) => SetMode(mode);
            modes.Add(_modes[i], i);
        }

        var ocrRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], Padding = new Thickness(14, 0), IsVisible = CanMakeSearchable };
        ocrRow.Add(new Label { Text = "Make searchable (OCR)", TextColor = Colors.White, FontSize = 15, VerticalOptions = LayoutOptions.Center }, 0);
        ocrRow.Add(_ocr, 1);
        SemanticProperties.SetDescription(_ocr, "Make searchable (OCR)");

        var picture = new Grid { MinimumHeightRequest = 220, HeightRequest = 320, Margin = new Thickness(12, 0), Children = { _preview, _empty, _previewing } };

        var body = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 10, Padding = new Thickness(0, 10),
                Children = { picture, _note, _editRow, new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _strip }, _orderRow, modes, ocrRow },
            },
        };

        _take.HeightRequest = _gallery.HeightRequest = _make.HeightRequest = 54;
        _make.FontAttributes = FontAttributes.Bold;
        _take.Clicked += async (_, _) => await Guard(TakeAsync);
        _gallery.Clicked += async (_, _) => await Guard(PickAsync);
        _make.Clicked += async (_, _) => await Guard(MakeAsync);
        var add = new Grid { ColumnDefinitions = [new(), new()], ColumnSpacing = 10 };
        add.Add(_take, 0); add.Add(_gallery, 1);
        var bottom = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(12, 8), BackgroundColor = Ui.Panel, Children = { add, _make } };

        _stop.Clicked += (_, _) => { _cancel?.Cancel(); _stop.IsEnabled = false; _overlayText.Text = "Stopping..."; };
        _overlay.Children.Add(new VerticalStackLayout { Padding = 32, Spacing = 18, VerticalOptions = LayoutOptions.Center, Children = { _overlayText, _progress, _stop } });

        var page = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
        page.Add(top, 0, 0); page.Add(body, 0, 1); page.Add(bottom, 0, 2); page.Add(_overlay, 0, 0);
        Grid.SetRowSpan(_overlay, 3);
        Content = page;

        SetMode(ScanColorMode.Colour);
        Refresh();
    }

    private static Button ModeButton(string text)
    {
        var button = Ui.Outline(text);
        button.FontSize = 13;
        button.Padding = new Thickness(2, 0);
        return button;
    }

    private static Button SmallButton(string text, Action action)
    {
        var button = Ui.Outline(text);
        button.FontSize = 13;
        button.Padding = new Thickness(2, 0);
        button.Clicked += (_, _) => action();
        return button;
    }

    private void SetMode(ScanColorMode mode)
    {
        _mode = mode;
        for (var i = 0; i < _modes.Length; i++)
        {
            var on = i == (int)mode;
            _modes[i].BackgroundColor = on ? Colors.White : Colors.Transparent;
            _modes[i].TextColor = on ? Colors.Black : Colors.White;
        }
        _saved = _shots.Count == 0;
        _ = ShowPreviewAsync();
    }

    // ------------------------------------------------------------------ adding pictures

    private async Task Guard(Func<Task> job)
    {
        if (_busy) return;
        _busy = true;
        try { await job(); }
        catch (PermissionException)
        {
            if (await DisplayAlertAsync("Permission needed", "PB&J Studio needs permission to use the camera or your pictures. Allow it in the phone's settings.", "Open settings", "Close"))
                AppInfo.Current.ShowSettingsUI();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { await DisplayAlertAsync("Scan", ex.Message, "OK"); }
        finally { _busy = false; _overlay.IsVisible = false; }
    }

    private async Task TakeAsync()
    {
        if (!MediaPicker.Default.IsCaptureSupported)
        {
            await DisplayAlertAsync("Scan", "No camera was found on this phone. Add pictures from the gallery instead.", "OK");
            return;
        }
        var photo = await MediaPicker.Default.CapturePhotoAsync();
        if (photo is not null) await AddAsync([photo]); // null: the camera was closed without a photo
    }

    private async Task PickAsync()
    {
        var picked = await FilePicker.Default.PickMultipleAsync(new PickOptions { PickerTitle = "Choose pictures of pages", FileTypes = FilePickerFileType.Images });
        var files = picked?.OfType<FileResult>().ToList();
        if (files is { Count: > 0 }) await AddAsync(files);
    }

    private async Task AddAsync(List<FileResult> files)
    {
        var failed = 0;
        var first = _shots.Count;
        ShowOverlay("Adding pictures...", cancel: false);
        foreach (var picked in files)
        {
            _overlayText.Text = $"Adding picture {_shots.Count - first + failed + 1} of {files.Count}...";
            try
            {
                var raw = await Recent.CopyIn(picked, remember: false);
                var file = Doc.TempFile(".jpg");
                var thumb = Doc.TempFile(".jpg");
                await Task.Run(() =>
                {
                    Tidy(raw, file, MaxSide, 92);
                    Tidy(file, thumb, 240, 75);
                    File.Delete(raw);
                });
                _shots.Add(new Shot { File = file, Thumb = thumb });
            }
            catch (Exception) { failed++; }
        }
        _overlay.IsVisible = false;
        if (_shots.Count > first)
        {
            _selected = _shots.Count - 1;
            _saved = false;
            Refresh();
            _ = ShowPreviewAsync();
        }
        if (failed > 0) await DisplayAlertAsync("Scan", $"{failed} picture(s) could not be read and were left out.", "OK");
    }

    /// <summary>Writes an upright JPEG, no larger than needed, from any picture the phone can read (HEIC too).</summary>
    private static void Tidy(string source, string target, int maxSide, int quality)
    {
#if ANDROID
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
        {
            using var file = new Java.IO.File(source);
            using var from = Android.Graphics.ImageDecoder.CreateSource(file);
            using var shrink = new Shrink(maxSide);
            using var bitmap = Android.Graphics.ImageDecoder.DecodeBitmap(from, shrink)!;
            using (var stream = File.Create(target))
                bitmap.Compress(Android.Graphics.Bitmap.CompressFormat.Jpeg!, quality, stream);
            bitmap.Recycle();
            return;
        }
#endif
        var picture = ScanImageOps.DownscaleToFit(ScanImageOps.Load(source, maxSide), maxSide, out _);
        File.WriteAllBytes(target, ScanImageOps.ToJpeg(picture, quality));
    }

#if ANDROID
    [System.Runtime.Versioning.SupportedOSPlatform("android28.0")]
    private sealed class Shrink(int maxSide) : Java.Lang.Object, Android.Graphics.ImageDecoder.IOnHeaderDecodedListener
    {
        public void OnHeaderDecoded(Android.Graphics.ImageDecoder decoder, Android.Graphics.ImageDecoder.ImageInfo info, Android.Graphics.ImageDecoder.Source source)
        {
            decoder.Allocator = Android.Graphics.ImageDecoderAllocator.Software;
            var size = info.Size;
            var scale = maxSide / (double)Math.Max(size.Width, size.Height);
            if (scale < 1) decoder.SetTargetSize(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale)));
        }
    }
#endif

    // ------------------------------------------------------------------ the pictures taken

    private void Refresh()
    {
        _strip.Children.Clear();
        for (var i = 0; i < _shots.Count; i++)
        {
            var index = i;
            var frame = new Border
            {
                Content = new Grid
                {
                    Children =
                    {
                        new Image { Source = ImageSource.FromFile(_shots[i].Thumb), Aspect = Aspect.AspectFill },
                        new Label { Text = $" {i + 1} ", TextColor = Colors.White, BackgroundColor = Colors.Black, FontSize = 12, HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.End },
                    },
                },
                WidthRequest = 66, HeightRequest = 86, Padding = 3, BackgroundColor = i == _selected ? Colors.White : Ui.Raised, StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
            };
            SemanticProperties.SetDescription(frame, $"Page {i + 1}");
            frame.OnTap(() =>
            {
                _selected = index;
                Refresh();
                return ShowPreviewAsync();
            });
            var shot = _shots[i];
            var drag = new DragGestureRecognizer();
            drag.DragStarting += (_, e) => e.Data.Properties["shot"] = shot;
            var drop = new DropGestureRecognizer();
            drop.Drop += (_, e) =>
            {
                if (e.Data.Properties.TryGetValue("shot", out var moved) && moved is Shot from) Dispatcher.Dispatch(() => MoveTo(from, index));
            };
            frame.GestureRecognizers.Add(drag);
            frame.GestureRecognizers.Add(drop);
            _strip.Children.Add(frame);
        }
        var any = _shots.Count > 0;
        _editRow.IsVisible = any;
        _orderRow.IsVisible = _shots.Count > 1;
        _empty.IsVisible = !any;
        _make.IsEnabled = any;
        _make.Opacity = any ? 1 : .4;
        _make.Text = any ? $"Make PDF ({_shots.Count} page{(_shots.Count == 1 ? "" : "s")})" : "Make PDF";
        _take.Text = any ? "Take next photo" : "Take photo";
    }

    private void Move(int by)
    {
        var to = _selected + by;
        if (_busy || _selected < 0 || to < 0 || to >= _shots.Count) return;
        (_shots[_selected], _shots[to]) = (_shots[to], _shots[_selected]);
        _selected = to;
        _saved = false;
        Refresh();
    }

    private void MoveTo(Shot shot, int to)
    {
        var at = _shots.IndexOf(shot);
        if (_busy || at < 0 || to >= _shots.Count || at == to) return;
        _shots.RemoveAt(at);
        _shots.Insert(to, shot);
        _selected = to;
        _saved = false;
        Refresh();
        _ = ShowPreviewAsync();
    }

    /// <summary>Lets the user drag the four corners of the page on the selected picture.</summary>
    private async Task CropAsync()
    {
        if (_selected < 0 || _selected >= _shots.Count) return;
        var shot = _shots[_selected];
        var start = shot.Crop;
        if (start is null)
        {
            ShowOverlay("Finding the page...", cancel: false);
            start = await Task.Run(() =>
            {
                var picture = ScanImageOps.Load(shot.File, 1600);
                var found = ScanCleaner.CropVariants(picture)[0].Quad;
                PointD Share(PointD p) => new(p.X / picture.Width, p.Y / picture.Height);
                return new PageQuad(Share(found.TopLeft), Share(found.TopRight), Share(found.BottomRight), Share(found.BottomLeft));
            });
            _overlay.IsVisible = false;
        }
        var page = new CropPage(shot.File, start);
        await Navigation.PushModalAsync(page);
        var chosen = await page.Result;
        if (chosen is null) return;
        shot.Crop = chosen;
        _saved = false;
        _ = ShowPreviewAsync();
    }

    private void Delete()
    {
        if (_busy || _selected < 0 || _selected >= _shots.Count) return;
        _shots.RemoveAt(_selected);
        _selected = Math.Min(_selected, _shots.Count - 1);
        _saved = _shots.Count == 0;
        Refresh();
        _ = ShowPreviewAsync();
    }

    /// <summary>Turns the selected picture a quarter turn to the right.</summary>
    private async Task RotateAsync()
    {
        if (_selected < 0 || _selected >= _shots.Count) return;
        var shot = _shots[_selected];
        // New file names, so the old picture is not shown again from the image cache.
        var file = Doc.TempFile(".jpg");
        var thumb = Doc.TempFile(".jpg");
        ShowOverlay("Rotating...", cancel: false);
        _previewVersion++;
        await _previewGate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                Turn(shot.File, file, 92);
                Turn(shot.Thumb, thumb, 75);
            });
            shot.File = file;
            shot.Thumb = thumb;
            if (shot.Crop is { } q) // the hand-set corners turn with the picture
            {
                static PointD Turned(PointD p) => new(1 - p.Y, p.X);
                shot.Crop = new PageQuad(Turned(q.BottomLeft), Turned(q.TopLeft), Turned(q.TopRight), Turned(q.BottomRight));
            }
            _saved = false;
        }
        finally { _previewGate.Release(); }
        _overlay.IsVisible = false;
        Refresh();
        _ = ShowPreviewAsync();
    }

    private static void Turn(string source, string target, int quality)
    {
#if ANDROID
        using var bitmap = Android.Graphics.BitmapFactory.DecodeFile(source) ?? throw new IOException("The picture could not be read.");
        using var matrix = new Android.Graphics.Matrix();
        matrix.PostRotate(90);
        using var turned = Android.Graphics.Bitmap.CreateBitmap(bitmap, 0, 0, bitmap.Width, bitmap.Height, matrix, true)!;
        using (var stream = File.Create(target))
            turned.Compress(Android.Graphics.Bitmap.CompressFormat.Jpeg!, quality, stream);
        turned.Recycle();
        bitmap.Recycle();
#endif
    }

    // ------------------------------------------------------------------ preview

    private async Task ShowPreviewAsync()
    {
        var version = ++_previewVersion;
        if (_selected < 0 || _selected >= _shots.Count)
        {
            _preview.Source = null;
            _note.Text = "";
            _previewing.IsRunning = false;
            return;
        }
        var shot = _shots[_selected];
        _previewing.IsRunning = true;
        var crop = shot.Crop;
        var options = new ScanCleanOptions { Mode = _mode, ManualCropFor = _ => crop };
        await _previewGate.WaitAsync(); // one picture in memory at a time
        try
        {
            if (version != _previewVersion) return;
            var (png, page) = await Task.Run(() =>
            {
                var cleaned = ScanCleaner.CleanFile(shot.File, options, previewDpi: 80);
                return (ScanImageOps.ToPng(cleaned.Image), cleaned);
            });
            if (version != _previewVersion) return;
            _preview.Source = ImageSource.FromStream(() => new MemoryStream(png));
            _note.Text = (page.EdgesFound ? "Edges wrong? Tap Crop." : "No page edge found. Tap Crop to set it.")
                + (_shots.Count > 1 ? " Hold a small page and drag to reorder." : "");
        }
        catch (Exception ex)
        {
            if (version != _previewVersion) return;
            _preview.Source = null;
            _note.Text = "This picture cannot be shown: " + ex.Message;
        }
        finally
        {
            _previewGate.Release();
            if (version == _previewVersion) _previewing.IsRunning = false;
        }
    }

    // ------------------------------------------------------------------ make the PDF

    private void ShowOverlay(string text, bool cancel)
    {
        _overlayText.Text = text;
        _progress.Progress = 0;
        _progress.IsVisible = cancel;
        _stop.IsVisible = cancel;
        _stop.IsEnabled = true;
        _overlay.IsVisible = true;
    }

    private async Task MakeAsync()
    {
        if (_shots.Count == 0) return;
        var files = _shots.Select(s => s.File).ToList();
        var crops = _shots.ToDictionary(s => s.File, s => s.Crop);
        var options = new ScanCleanOptions
        {
            Mode = _mode,
            ManualCropFor = file => crops.GetValueOrDefault(file),
            MakeSearchable = CanMakeSearchable && _ocr.IsToggled,
        };
        var output = await Recent.NewFile($"Scan {DateTime.Now:d MMM yyyy}.pdf", add: false);
        ShowOverlay($"Cleaning page 1 of {files.Count}...", cancel: true);
        using var cancel = _cancel = new CancellationTokenSource();
        var progress = new Progress<ScanProgress>(p =>
        {
            if (cancel.IsCancellationRequested || !_overlay.IsVisible) return;
            var reading = p.Stage == "reading";
            _progress.Progress = p.Total == 0 ? 0 : (double)p.Done / p.Total;
            var at = Math.Min(p.Done + 1, p.Total);
            _overlayText.Text = reading ? $"Reading the text on page {at} of {p.Total}..." : $"Cleaning page {at} of {p.Total}...";
        });
        ScanRunResult result;
        DeviceDisplay.Current.KeepScreenOn = true;
        _previewVersion++;
        await _previewGate.WaitAsync();
        try
        {
            var token = cancel.Token;
            result = await Task.Run(() => ScanCleaner.CreatePdf(files, output, options, progress, token), token);
        }
        finally
        {
            _previewGate.Release();
            _previewing.IsRunning = false;
            DeviceDisplay.Current.KeepScreenOn = false;
            _cancel = null;
            _ = ShowPreviewAsync();
        }
        _overlay.IsVisible = false;
        _saved = true;
        Recent.Add(output);
        if (result.Failed.Count > 0)
            await DisplayAlertAsync("Scan", $"{result.Failed.Count} picture(s) could not be read and were left out of the PDF.", "OK");
        await Navigation.PushAsync(new ViewerPage(output));
    }

    // ------------------------------------------------------------------ leaving

    private async Task LeaveAsync()
    {
        if (_cancel is not null) { _cancel.Cancel(); return; }
        if (_busy) return;
        if (!_saved && !await DisplayAlertAsync("Leave scanning?", "The photos here have not been made into a PDF and will be lost.", "Leave", "Stay")) return;
        await Navigation.PopAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = LeaveAsync();
        return true;
    }
}
