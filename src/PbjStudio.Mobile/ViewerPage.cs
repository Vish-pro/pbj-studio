using KcsPdfSigner.Core;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>
/// The open PDF: tools panel on the left, pages in the middle, the chosen tool's buttons along the bottom.
/// Tap pages to select them; every change is redrawn at once (Undo / Redo on the bottom bar).
/// </summary>
public sealed class ViewerPage : ContentPage, IInlineAsk
{
    private static readonly Color Dim = Color.FromRgba(255, 255, 255, 60);

    private readonly Doc _doc;
    private readonly ToolActions _act;
    private readonly VerticalStackLayout _pages = new() { Spacing = 10, Padding = new Thickness(8) };
    private readonly ScrollView _scroll;
    private readonly Label _status = new() { TextColor = Colors.White, FontSize = 14, Padding = new Thickness(10, 6), BackgroundColor = Color.FromRgb(0x14, 0x14, 0x14), LineBreakMode = LineBreakMode.TailTruncation };
    private readonly HorizontalStackLayout _bar = new() { Spacing = 6, Padding = new Thickness(6) };
    private ScrollView _railScroll = null!;
    private ScrollView _barScroll = null!;
    private readonly VerticalStackLayout _rail = new() { Spacing = 4, Padding = new Thickness(4) };
    private readonly List<Border> _pageViews = [];
    private readonly SortedSet<int> _selected = [];
    private string _tool = "View";
    private readonly List<PdfPageInfo> _pageInfo = [];
    private readonly List<Image> _images = [];
    private readonly List<AbsoluteLayout> _overlays = [];
    private bool _selectMode;
    private (int Page, double X, double Y)? _dragStart;
    private BoxView? _dragBox;
    private (int Page, float Left, float Bottom, float Width, float Height, TextSelection? Text)? _sel;
    // inline question box
    private readonly Border _askBox = new() { IsVisible = false, BackgroundColor = Color.FromRgb(0x22, 0x22, 0x22), Stroke = Colors.White, StrokeThickness = 1, Padding = 10 };
    private int _pageCount;
    private bool _loaded, _busy;

    public ViewerPage(string path)
    {
        _doc = new Doc(path);
        _act = new ToolActions(this, _doc, () => _pageCount, async msg => { await RenderAsync(); Say(msg); });
        Title = Path.GetFileName(path);
        BackgroundColor = Colors.Black;
        _scroll = new ScrollView { Content = _pages };

        foreach (var name in new[] { "View", "Organize", "Edit", "Comment", "Forms", "Redact", "Protect", "Export", "Sign" })
        {
            var b = RailButton(name);
            _rail.Children.Add(b);
        }

        var grid = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
            RowDefinitions = [new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)],
            BackgroundColor = Colors.Black,
        };
        _railScroll = new ScrollView { Content = _rail, WidthRequest = 76, IsVisible = false, BackgroundColor = Color.FromRgb(0x14, 0x14, 0x14) };
        grid.Add(_railScroll, 1, 0); Grid.SetRowSpan(_railScroll, 4);
        grid.Add(_scroll, 0, 0);
        grid.Add(_askBox, 0, 1);
        grid.Add(_status, 0, 2);
        var barScroll = _barScroll = new ScrollView { IsVisible = false, Orientation = ScrollOrientation.Horizontal, Content = _bar, BackgroundColor = Color.FromRgb(0x14, 0x14, 0x14) };
        grid.Add(barScroll, 0, 3);
        Content = grid;

        Shell.SetTitleView(this, BuildTitleBar());
        _scroll.Scrolled += (_, _) => UpdatePageBox();
        ShowTool("View");
    }

    // ---------- left panel ----------

    private View RailButton(string name)
    {
        var icon = Icons.Make(Icons.ToolIcon[name], Colors.White, 26);
        var label = new Label { Text = name == "Sign" ? "Sign (DSC)" : name, TextColor = Colors.White, FontSize = 11, HorizontalTextAlignment = TextAlignment.Center };
        var box = new Border
        {
            Content = new VerticalStackLayout { Spacing = 3, Children = { icon, label } },
            Padding = new Thickness(2, 8), Stroke = Colors.Transparent, BackgroundColor = Colors.Black,
            Opacity = name == "Sign" ? 0.4 : 1, ClassId = name,
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (name == "Sign") { await HomePage.ShowDscMessage(this); return; }
            ShowTool(name);
            _railScroll.IsVisible = false;
            _barScroll.IsVisible = true;
        };
        box.GestureRecognizers.Add(tap);
        return box;
    }

    private void ShowTool(string tool)
    {
        _tool = tool;
        foreach (var box in _rail.Children.OfType<Border>())
        {
            var on = box.ClassId == tool;
            box.BackgroundColor = on ? Colors.White : Colors.Black;
            var stack = (VerticalStackLayout)box.Content!;
            ((Microsoft.Maui.Controls.Shapes.Path)stack.Children[0]).Stroke = on ? Colors.Black : Colors.White;
            ((Label)stack.Children[1]).TextColor = on ? Colors.Black : Colors.White;
        }
        if (tool != "Organize") _selected.Clear();
        SetSelectMode(false);
        ClearTextSelection();
        UpdateSelectionLook();
        _bar.Children.Clear();
        switch (tool)
        {
            case "View":
                Bar("Undo", "Undo", Undo); Bar("Redo", "Redo", Redo); Bar("Search", "Search", SearchAsync); Bar("Share", "Share", ShareAsync); Bar("Info", "Info", InfoAsync);
                Say("Tap Tools at the top for the tools panel.");
                break;
            case "Organize":
                Bar("All", "SelectAll", () => { for (var p = 1; p <= _pageCount; p++) _selected.Add(p); UpdateSelectionLook(); return Task.CompletedTask; });
                Bar("Clear", "Close", () => { _selected.Clear(); UpdateSelectionLook(); return Task.CompletedTask; });
                Bar("90°", "RotateCw", () => OnSelected(p => _act.RotateSelected(p, 90)));
                Bar("90°", "RotateCcw", () => OnSelected(p => _act.RotateSelected(p, 270)));
                Bar("180°", "Rotate180", () => OnSelected(p => _act.RotateSelected(p, 180)));
                Bar("Up", "PageUp", () => Move(-1));
                Bar("Down", "PageDown", () => Move(+1));
                Bar("Delete", "Trash", () => OnSelected(async p => { await _act.DeleteSelected(p); _selected.Clear(); UpdateSelectionLook(); }));
                Bar("Blank", "Blank", () => OnSelected(p => _act.InsertBlankAfter(p.Max())));
                Bar("Extract", "Export", () => OnSelected(p => _act.ExtractSelected(p)));
                Bar("Split", "Split", _act.Split);
                Bar("Add PDF", "Combine", _act.AddPdf);
                Bar("Undo", "Undo", Undo);
                Say("Tap pages to select them, then use the buttons below.");
                break;
            case "Edit":
                Bar("Watermark", "Watermark", _act.Watermark); Bar("Header", "Header", _act.Header); Bar("Footer", "Footer", _act.Footer); Bar("Page no.", "PageNo", _act.PageNumbers); Bar("Text", "Text", () => _act.AddText(_selected.FirstOrDefault())); Bar("Undo", "Undo", Undo);
                Say("Tap a page, then Text to write on it. Watermark and Header apply to all pages.");
                break;
            case "Comment":
                Bar("Select", "Select", () => { SetSelectMode(!_selectMode); return Task.CompletedTask; });
                Bar("Highlight", "Highlight", () => Mark(KcsPdfSigner.Core.Documents.AnnotationKind.Highlight, "Highlighted."));
                Bar("Underline", "Underline", () => Mark(KcsPdfSigner.Core.Documents.AnnotationKind.Underline, "Underlined."));
                Bar("Strike", "Strike", () => Mark(KcsPdfSigner.Core.Documents.AnnotationKind.StrikeOut, "Struck out."));
                Bar("Note", "Comment", () => NoteOrBox(KcsPdfSigner.Core.Documents.AnnotationKind.Note));
                Bar("Box", "Box", () => NoteOrBox(KcsPdfSigner.Core.Documents.AnnotationKind.Rectangle));
                Bar("List", "Thumbnails", _act.ListComments);
                Bar("Flatten", "Flatten", () => _act.Apply("Comments flattened.", (i, o, p) => PdfAnnotationOps.Flatten(i, o, p)));
                Bar("Undo", "Undo", Undo);
                SetSelectMode(true);
                break;
            case "Forms":
                Bar("Fill", "Form", _act.FillForms);
                Bar("Flatten", "Flatten", () => _act.Apply("Form flattened.", (i, o, p) => PdfFormOps.Flatten(i, o, p))); Bar("Undo", "Undo", Undo);
                Say("Forms: pick an action below.");
                break;
            case "Redact":
                Bar("Select", "Select", () => { SetSelectMode(!_selectMode); return Task.CompletedTask; });
                Bar("Redact area", "Redact", RedactSelection);
                Bar("Redact words", "Search", _act.RedactWords); Bar("Undo", "Undo", Undo);
                SetSelectMode(true);
                break;
            case "Protect":
                Bar("Lock", "Lock", _act.AddPassword); Bar("Unlock", "Shield", _act.RemovePassword); Bar("Hidden", "Info", _act.HiddenInfo); Bar("Undo", "Undo", Undo);
                Say("Protect: pick an action below.");
                break;
            case "Export":
                Bar("JPG", "Image", _act.ExportImages); Bar("TXT", "Text", _act.ExportText);
                Bar("Smaller", "Save", () => _act.Apply("Optimised.", (i, o, p) => PdfExportOps.Optimize(i, o, p))); Bar("Share", "Share", ShareAsync);
                Say("Export: pick an action below.");
                break;
        }
    }

    private void Bar(string text, string icon, Func<Task> action)
    {
        var b = new Border
        {
            Content = new VerticalStackLayout { Spacing = 2, Children = { Icons.Make(icon, Colors.White, 24), new Label { Text = text, TextColor = Colors.White, FontSize = 10, HorizontalTextAlignment = TextAlignment.Center } } },
            Padding = new Thickness(8, 6), MinimumWidthRequest = 52, Stroke = Colors.Transparent, BackgroundColor = Colors.Transparent,
        };
        var tap = new TapGestureRecognizer();
        b.GestureRecognizers.Add(tap);
        tap.Tapped += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            try { await action(); }
            catch (Exception ex) { await DisplayAlertAsync(text, ex.Message, "OK"); }
            finally { _busy = false; }
        };
        _bar.Children.Add(b);
    }

    private async Task OnSelected(Func<IReadOnlyList<int>, Task> action)
    {
        if (_selected.Count == 0) { Say("Select pages first: tap them."); return; }
        await action(_selected.ToList());
    }

    private async Task Move(int delta)
    {
        if (_selected.Count == 0) { Say("Select pages first: tap them."); return; }
        var moved = await _act.MoveSelected(_selected.ToList(), delta);
        _selected.Clear();
        foreach (var p in moved) _selected.Add(p);
        UpdateSelectionLook();
    }

    private Task Undo()
    {
        if (!_doc.CanUndo) { Say("Nothing to undo."); return Task.CompletedTask; }
        _doc.Undo(); _selected.Clear();
        return RenderAsync().ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => Say("Undone.")));
    }

    private Task Redo()
    {
        if (!_doc.CanRedo) { Say("Nothing to redo."); return Task.CompletedTask; }
        _doc.Redo(); _selected.Clear();
        return RenderAsync().ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => Say("Redone.")));
    }

    private void Say(string text) => _status.Text = $"{_pageCount} page(s) · {text}";

    // ---------- pages ----------

    protected override async void OnAppearing()
    {
        base.OnAppearing();
#if ANDROID
        MainActivity.PinchHook = FeedPinch;
#endif
        if (_loaded) return;
        _loaded = true;
        if (PdfInfoReader.NeedsPassword(_doc.Path))
        {
            _doc.Password = await Ask.TextAsync(this, "Password", "This PDF is protected. Type its password.", "Open", password: true);
            if (_doc.Password is null) { await Navigation.PopAsync(); return; }
        }
        await RenderAsync();
    }

    // ---------- pinch to zoom ----------
    private double _zoom = 1, _pinchStart = 1;
    private int _dpi = 96;

    private async void OnPinch(object? sender, PinchGestureUpdatedEventArgs e)
    {
        if (_selectMode) return;
        switch (e.Status)
        {
            case GestureStatus.Started:
                _pinchStart = _zoom;
                break;
            case GestureStatus.Running:
                _zoom = Math.Clamp(_zoom * e.Scale, 1, 4);
                ApplyZoom();
                break;
            case GestureStatus.Completed:
                ApplyZoom();
                ClearTextSelection();
                var want = _zoom > 2.2 ? 240 : _zoom > 1.3 ? 160 : 96;
                if (want != _dpi) { _dpi = want; await RenderAsync(); }
                Say(_zoom > 1.01 ? $"Zoom {_zoom * 100:0}% (pinch in to go back)" : "Ready.");
                break;
        }
    }

#if ANDROID
    private Android.Views.ScaleGestureDetector? _detector;
    private bool FeedPinch(Android.Views.MotionEvent ev)
    {
        if (_selectMode) return false;
        _detector ??= new Android.Views.ScaleGestureDetector(Platform.CurrentActivity!, new PinchListener(this));
        _detector.OnTouchEvent(ev);
        return ev.PointerCount > 1 || _detector.IsInProgress;
    }

    protected override void OnDisappearing() { base.OnDisappearing(); MainActivity.PinchHook = null; }

    private double _live = 1, _fx, _fy;

    private sealed class PinchListener(ViewerPage page) : Android.Views.ScaleGestureDetector.SimpleOnScaleGestureListener
    {
        public override bool OnScaleBegin(Android.Views.ScaleGestureDetector? d)
        {
            if (d is null || page._selectMode) return false;
            var density = page.Handler?.MauiContext?.Context?.Resources?.DisplayMetrics?.Density ?? 1f;
            var loc = new int[2];
            (page._scroll.Handler?.PlatformView as Android.Views.View)?.GetLocationOnScreen(loc);
            page._fx = (d.FocusX - loc[0]) / density;
            page._fy = (d.FocusY - loc[1]) / density;
            page._live = 1;
            var w = Math.Max(1, page._pages.Width); var h = Math.Max(1, page._pages.Height);
            page._pages.AnchorX = Math.Clamp((page._scroll.ScrollX + page._fx) / w, 0, 1);
            page._pages.AnchorY = Math.Clamp((page._scroll.ScrollY + page._fy) / h, 0, 1);
            return true;
        }
        public override bool OnScale(Android.Views.ScaleGestureDetector? d)
        {
            if (d is null) return false;
            page._live = Math.Clamp(page._live * d.ScaleFactor, 1 / page._zoom, 4 / page._zoom);
            page._pages.Scale = page._live; // cheap visual zoom while fingers move
            return true;
        }
        public override async void OnScaleEnd(Android.Views.ScaleGestureDetector? d)
        {
            var old = page._zoom;
            page._zoom = Math.Clamp(old * page._live, 1, 4);
            var k = page._zoom / old;
            var tx = (page._scroll.ScrollX + page._fx) * k - page._fx;
            var ty = (page._scroll.ScrollY + page._fy) * k - page._fy;
            page._pages.Scale = 1;
            page.ApplyZoom();
            await Task.Delay(30);
            await page._scroll.ScrollToAsync(Math.Max(0, tx), Math.Max(0, ty), false);
            page.OnPinch(null, new PinchGestureUpdatedEventArgs(GestureStatus.Completed));
        }
    }
#endif

    private readonly Label _pageBox = new() { Text = "1/1", TextColor = Colors.White, FontSize = 14, VerticalOptions = LayoutOptions.Center };

    private View BuildTitleBar()
    {
        var title = new Label { Text = Title, TextColor = Colors.White, FontSize = 16, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center };
        var box = new Border { Content = _pageBox, Stroke = Colors.White, StrokeThickness = 1, Padding = new Thickness(8, 3), VerticalOptions = LayoutOptions.Center, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 4 } };
        var boxTap = new TapGestureRecognizer();
        boxTap.Tapped += async (_, _) => await GoToPageAsync();
        box.GestureRecognizers.Add(boxTap);
        var search = new ContentView { Content = Icons.Make("Search", Colors.White, 22), Padding = new Thickness(10, 0), VerticalOptions = LayoutOptions.Center };
        var searchTap = new TapGestureRecognizer();
        searchTap.Tapped += async (_, _) => await SearchAsync();
        search.GestureRecognizers.Add(searchTap);
        var dots = new Label { Text = "⋮", TextColor = Colors.White, FontSize = 26, Padding = new Thickness(12, 0, 8, 0), VerticalOptions = LayoutOptions.Center };
        var dotsTap = new TapGestureRecognizer();
        dotsTap.Tapped += (_, _) =>
        {
            _railScroll.IsVisible = !_railScroll.IsVisible;
            if (_railScroll.IsVisible) _barScroll.IsVisible = false;
        };
        dots.GestureRecognizers.Add(dotsTap);
        var g = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)], ColumnSpacing = 4 };
        g.Add(title, 0); g.Add(box, 1); g.Add(search, 2); g.Add(dots, 3);
        return g;
    }

    private void UpdatePageBox()
    {
        if (_pageViews.Count == 0) { _pageBox.Text = $"1/{Math.Max(1, _pageCount)}"; return; }
        var mid = _scroll.ScrollY + _scroll.Height / 3;
        var current = 1;
        for (var i = 0; i < _pageViews.Count; i++) if (_pageViews[i].Y <= mid) current = i + 1;
        _pageBox.Text = $"{current}/{_pageCount}";
    }

    private async Task GoToPageAsync()
    {
        var text = await Ask.TextAsync(this, "Go to page", $"Page number (1 to {_pageCount})", "Go");
        if (int.TryParse(text, out var n) && n >= 1 && n <= _pageViews.Count)
            await _scroll.ScrollToAsync(_pageViews[n - 1], ScrollToPosition.Start, true);
    }

    private void ApplyZoom()
    {
        var w = _scroll.Width;
        if (w <= 0) return;
        _pages.WidthRequest = _zoom > 1.01 ? w * _zoom : -1;
        if (!_selectMode) _scroll.Orientation = _zoom > 1.01 ? ScrollOrientation.Both : ScrollOrientation.Vertical;
    }

    private async Task RenderAsync()
    {
        var keepY = _scroll.ScrollY;
        try
        {
            var info = await Task.Run(() => PdfInfoReader.Read(_doc.Path, _doc.Password));
            var bytes = await File.ReadAllBytesAsync(_doc.Path);
            _pageCount = info.PageCount;
            _selected.RemoveWhere(p => p > _pageCount);
            var images = new List<byte[]>();
            for (var page = 1; page <= _pageCount; page++)
            {
                var n = page;
                images.Add(await Task.Run(() => PdfPageRasterizer.RenderPng(bytes, n, _dpi, _doc.Password)));
                if (_pageViews.Count == 0) _status.Text = $"Loading page {n} of {_pageCount}";
            }
            _pages.Children.Clear();
            _pageViews.Clear();
            _images.Clear();
            _overlays.Clear();
            _sel = null;
            _pageInfo.Clear();
            await Task.Run(() =>
            {
                var props = new iText.Kernel.Pdf.ReaderProperties();
                if (_doc.Password is not null) props.SetPassword(System.Text.Encoding.UTF8.GetBytes(_doc.Password));
                using var pdf = new iText.Kernel.Pdf.PdfDocument(new iText.Kernel.Pdf.PdfReader(_doc.Path, props));
                for (var n = 1; n <= pdf.GetNumberOfPages(); n++) _pageInfo.Add(PageGeometry.Describe(pdf.GetPage(n), n));
            });
            for (var i = 0; i < images.Count; i++)
            {
                var png = images[i];
                var number = i + 1;
                var image = new Image { Source = ImageSource.FromStream(() => new MemoryStream(png)), Aspect = Aspect.AspectFit, BackgroundColor = Colors.White };
                var overlay = new AbsoluteLayout { InputTransparent = true };
                var holder = new Grid { Children = { image, overlay } };
                var pointer = new PointerGestureRecognizer();
                pointer.PointerPressed += (_, e) => DragStart(number, e.GetPosition(image));
                pointer.PointerMoved += (_, e) => DragMove(number, e.GetPosition(image));
                pointer.PointerReleased += async (_, e) => await DragEnd(number, e.GetPosition(image));
                holder.GestureRecognizers.Add(pointer);
                _images.Add(image);
                _overlays.Add(overlay);
                var label = new Label { Text = $"Page {number}", TextColor = Colors.White, FontSize = 12, HorizontalOptions = LayoutOptions.Center };
                var border = new Border { Content = new VerticalStackLayout { Spacing = 2, Children = { holder, label } }, Stroke = Colors.Transparent, StrokeThickness = 0, Padding = 3, BackgroundColor = Colors.Black };
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) => TogglePage(number);
                border.GestureRecognizers.Add(tap);

                _pages.Children.Add(border);
                _pageViews.Add(border);
            }
            UpdateSelectionLook();
            UpdatePageBox();
            Say(_tool == "Organize" ? "Tap pages to select them." : "Ready.");
            await Task.Delay(50);
            await _scroll.ScrollToAsync(_scroll.ScrollX, keepY, false);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Could not show the PDF", ex.Message, "OK");
        }
    }

    private void TogglePage(int page)
    {
        if (_selectMode) return;
        if (_tool == "View") { ShowTool("Organize"); _railScroll.IsVisible = false; _barScroll.IsVisible = true; }
        if (!_selected.Remove(page)) _selected.Add(page);
        UpdateSelectionLook();
    }

    private void UpdateSelectionLook()
    {
        for (var i = 0; i < _pageViews.Count; i++)
        {
            var on = _selected.Contains(i + 1);
            _pageViews[i].Stroke = on ? Colors.White : Colors.Transparent;
            _pageViews[i].StrokeThickness = on ? 5 : 0;
            if (_pageViews[i].Content is VerticalStackLayout v && v.Children[1] is Label l)
                l.Text = on ? $"✓ Page {i + 1} selected" : $"Page {i + 1}";
        }
        if (_tool != "View") Say(_selected.Count == 0 ? "Tap pages to select them." : $"{_selected.Count} selected: {string.Join(", ", _selected)}");
    }

    // ---------- drag to select text (Comment, Redact) ----------

    private void SetSelectMode(bool on)
    {
        _selectMode = on;
        _scroll.Orientation = on ? ScrollOrientation.Neither : (_zoom > 1.01 ? ScrollOrientation.Both : ScrollOrientation.Vertical);
        if (_tool is "Comment" or "Redact")
            Say(on ? "Drag over text to select it (scrolling is paused; tap Select to scroll)." : "Scrolling. Tap Select to select text.");
    }

    private void ClearTextSelection()
    {
        _sel = null;
        foreach (var o in _overlays) o.Children.Clear();
    }

    private void DragStart(int page, Point? at)
    {
        if (!_selectMode || at is null) return;
        ClearTextSelection();
        _dragStart = (page, at.Value.X, at.Value.Y);
        _dragBox = new BoxView { Color = Color.FromRgba(255, 255, 255, 0), Opacity = 1 };
        _dragBox.Background = new SolidColorBrush(Color.FromRgba(0, 0, 0, 40));
        _overlays[page - 1].Children.Add(_dragBox);
    }

    private void DragMove(int page, Point? at)
    {
        if (_dragStart is not { } s || s.Page != page || at is null || _dragBox is null) return;
        var x = Math.Min(s.X, at.Value.X); var y = Math.Min(s.Y, at.Value.Y);
        AbsoluteLayout.SetLayoutBounds(_dragBox, new Rect(x, y, Math.Abs(at.Value.X - s.X), Math.Abs(at.Value.Y - s.Y)));
    }

    private async Task DragEnd(int page, Point? at)
    {
        if (_dragStart is not { } s || s.Page != page || at is null) { _dragStart = null; return; }
        _dragStart = null;
        var image = _images[page - 1];
        var info = _pageInfo[page - 1];
        var (x0, y0) = PreviewGeometry.FromPreview(s.X, s.Y, info, image.Width, image.Height);
        var (x1, y1) = PreviewGeometry.FromPreview(at.Value.X, at.Value.Y, info, image.Width, image.Height);
        float left = Math.Min(x0, x1), bottom = Math.Min(y0, y1), width = Math.Abs(x1 - x0), height = Math.Abs(y1 - y0);
        if (width < 3 && height < 3) { width = 24; height = 24; } // a tap: a small spot for a note
        TextSelection? text = null;
        try { text = await Task.Run(() => PdfTextRegions.SelectText(_doc.Path, page, left, bottom, width, height, _doc.Password)); }
        catch { /* no text */ }
        _sel = (page, left, bottom, width, height, text);
        _overlays[page - 1].Children.Clear();
        var boxes = text is { Text.Length: > 0 } ? text.LineBoxes.Select(b => (b.Left, b.Bottom, b.Width, b.Height)).ToList() : [(left, bottom, width, height)];
        foreach (var b in boxes)
        {
            var r = PreviewGeometry.ToPreview(new SignaturePlacement { PageNumber = page, Left = b.Left, Bottom = b.Bottom, Width = b.Width, Height = b.Height, PageWidth = info.Width, PageHeight = info.Height, Source = default }, info, image.Width, image.Height);
            var mark = new BoxView { Color = Color.FromRgba(0, 0, 0, 60) };
            _overlays[page - 1].Children.Add(mark);
            AbsoluteLayout.SetLayoutBounds(mark, new Rect(r.Left, r.Top, r.Width, r.Height));
        }
        Say(text is { Text.Length: > 0 } ? $"Selected: \"{Short(text.Text)}\". Pick Highlight, Underline, Strike or Note." : "Area selected (no text there). Note or Box can go here.");
    }

    private static string Short(string t) { t = t.Replace('\n', ' ').Trim(); return t.Length > 40 ? t[..40] + "..." : t; }

    private async Task Mark(KcsPdfSigner.Core.Documents.AnnotationKind kind, string done)
    {
        if (_sel is not { Text: { Text.Length: > 0 } text } sel) { Say("First drag over some text."); return; }
        await _act.MarkText(sel.Page, text.LineBoxes, kind, done);
    }

    private async Task NoteOrBox(KcsPdfSigner.Core.Documents.AnnotationKind kind)
    {
        if (_sel is not { } sel) { Say("First tap or drag where the comment goes."); return; }
        if (kind == KcsPdfSigner.Core.Documents.AnnotationKind.Note)
            await _act.NoteAt(sel.Page, sel.Left, sel.Bottom + sel.Height - 24, 24, 24);
        else await _act.NoteAt(sel.Page, sel.Left, sel.Bottom, sel.Width, sel.Height, kind);
    }

    private async Task RedactSelection()
    {
        if (_sel is not { } sel) { Say("First drag over what to remove."); return; }
        if (!await DisplayAlertAsync("Redact", "Remove everything in the selected area for good?", "Remove", "Cancel")) return;
        var areas = sel.Text is { Text.Length: > 0 } t
            ? t.LineBoxes.Select(b => new RedactArea(sel.Page, b.Left - 1, b.Bottom - 1, b.Width + 2, b.Height + 2)).ToList()
            : [new RedactArea(sel.Page, sel.Left, sel.Bottom, sel.Width, sel.Height)];
        await _act.Apply("Redacted.", (i, o, p) => PdfContentOps.Redact(i, o, areas, p));
    }

    // ---------- inline question box ----------

    public Task<string?> AskInlineAsync(string title, string message, string accept, bool password)
    {
        var done = new TaskCompletionSource<string?>();
        var entry = new Entry
        {
            IsPassword = password, TextColor = Colors.White, BackgroundColor = Colors.Black, FontSize = 17,
            Placeholder = password ? "Password" : "Type here", PlaceholderColor = Color.FromRgba(255, 255, 255, 120),
        };
        void Finish(string? value)
        {
            if (done.Task.IsCompleted) return;
            _askBox.IsVisible = false;
            entry.Unfocus();
            done.TrySetResult(value);
        }
        var ok = new Button { Text = accept, BackgroundColor = Colors.White, TextColor = Colors.Black, CornerRadius = 0, HeightRequest = 44 };
        var cancel = new Button { Text = "Cancel", BackgroundColor = Colors.Black, TextColor = Colors.White, BorderColor = Colors.White, BorderWidth = 1, CornerRadius = 0, HeightRequest = 44 };
        ok.Clicked += (_, _) => Finish(entry.Text ?? "");
        cancel.Clicked += (_, _) => Finish(null);
        entry.Completed += (_, _) => Finish(entry.Text ?? "");
        var buttons = new Grid { ColumnDefinitions = [new ColumnDefinition(), new ColumnDefinition()], ColumnSpacing = 8 };
        buttons.Add(cancel, 0, 0); buttons.Add(ok, 1, 0);
        _askBox.Content = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                new Label { Text = title, TextColor = Colors.White, FontSize = 16, FontAttributes = FontAttributes.Bold },
                new Label { Text = message, TextColor = Colors.White, FontSize = 13 },
                entry, buttons,
            },
        };
        _askBox.IsVisible = true;
        Dispatcher.Dispatch(() => entry.Focus());
        return done.Task;
    }

    // ---------- toolbar ----------

    private async Task SearchAsync()
    {
        var text = await Ask.TextAsync(this, "Search", "Find text in this PDF", "Find");
        if (string.IsNullOrWhiteSpace(text)) return;
        var hits = await Task.Run(() => PdfTextSearch.Search(_doc.Path, text, password: _doc.Password));
        var pages = hits.Select(h => h.PageNumber).Distinct().ToList();
        if (pages.Count == 0) { Say($"\"{text}\" not found."); return; }
        Say($"\"{text}\": {hits.Count} time(s), page(s) {string.Join(", ", pages)}");
        if (_pageViews.Count >= pages[0]) await _scroll.ScrollToAsync(_pageViews[pages[0] - 1], ScrollToPosition.Start, true);
    }

    private async Task InfoAsync()
    {
        var i = await Task.Run(() => PdfInfoReader.Read(_doc.Path, _doc.Password));
        await DisplayAlertAsync("Properties", $"Pages: {i.PageCount}\nTitle: {i.Title}\nAuthor: {i.Author}\nSize: {new FileInfo(_doc.Path).Length / 1024} KB\nPassword: {(i.IsEncrypted ? "yes" : "no")}", "OK");
    }

    private Task ShareAsync() => Share.Default.RequestAsync(new ShareFileRequest { Title = Title, File = new ShareFile(_doc.Path, "application/pdf") });
}
