using KcsPdfSigner.Core;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>
/// The open PDF: tools panel on the left, pages in the middle, the chosen tool's buttons along the bottom.
/// Tap pages to select them; every change is redrawn at once (Undo / Redo on the bottom bar).
/// </summary>
public sealed class ViewerPage : ContentPage
{
    private static readonly Color Dim = Color.FromRgba(255, 255, 255, 60);

    private readonly Doc _doc;
    private readonly ToolActions _act;
    private readonly VerticalStackLayout _pages = new() { Spacing = 10, Padding = new Thickness(8) };
    private readonly ScrollView _scroll;
    private readonly Label _status = new() { TextColor = Colors.White, FontSize = 13, Margin = new Thickness(10, 4), LineBreakMode = LineBreakMode.TailTruncation };
    private readonly HorizontalStackLayout _bar = new() { Spacing = 6, Padding = new Thickness(6) };
    private readonly VerticalStackLayout _rail = new() { Spacing = 4, Padding = new Thickness(4) };
    private readonly List<Border> _pageViews = [];
    private readonly SortedSet<int> _selected = [];
    private string _tool = "View";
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
            ColumnDefinitions = [new ColumnDefinition(new GridLength(72)), new ColumnDefinition(GridLength.Star)],
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto)],
            BackgroundColor = Colors.Black,
        };
        var railScroll = new ScrollView { Content = _rail };
        grid.Add(railScroll, 0, 0); Grid.SetRowSpan(railScroll, 3);
        grid.Add(_status, 1, 0);
        grid.Add(_scroll, 1, 1);
        var barScroll = new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _bar, BackgroundColor = Color.FromRgb(0x14, 0x14, 0x14) };
        grid.Add(barScroll, 1, 2);
        Content = grid;

        ToolbarItems.Add(new ToolbarItem("Search", null, async () => await SearchAsync()));
        ToolbarItems.Add(new ToolbarItem("Share", null, async () => await ShareAsync()));
        ToolbarItems.Add(new ToolbarItem("Info", null, async () => await InfoAsync()) { Order = ToolbarItemOrder.Secondary });
        ShowTool("View");
    }

    // ---------- left panel ----------

    private View RailButton(string name)
    {
        var icon = new Microsoft.Maui.Controls.Shapes.Path
        {
            Data = (Microsoft.Maui.Controls.Shapes.Geometry)new Microsoft.Maui.Controls.Shapes.PathGeometryConverter().ConvertFromInvariantString(Icons.Tool[name])!,
            Stroke = Colors.White, StrokeThickness = 1.3, Aspect = Stretch.Uniform, WidthRequest = 26, HeightRequest = 26,
            HorizontalOptions = LayoutOptions.Center, StrokeLineJoin = Microsoft.Maui.Controls.Shapes.PenLineJoin.Round, StrokeLineCap = Microsoft.Maui.Controls.Shapes.PenLineCap.Round,
        };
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
        UpdateSelectionLook();
        _bar.Children.Clear();
        switch (tool)
        {
            case "View":
                Bar("Undo", Undo); Bar("Redo", Redo); Bar("Search", SearchAsync); Bar("Share", ShareAsync); Bar("Info", InfoAsync);
                Say("Tap a tool on the left.");
                break;
            case "Organize":
                Bar("Select all", () => { for (var p = 1; p <= _pageCount; p++) _selected.Add(p); UpdateSelectionLook(); return Task.CompletedTask; });
                Bar("Clear", () => { _selected.Clear(); UpdateSelectionLook(); return Task.CompletedTask; });
                Bar("Right 90°", () => OnSelected(p => _act.RotateSelected(p, 90)));
                Bar("Left 90°", () => OnSelected(p => _act.RotateSelected(p, 270)));
                Bar("180°", () => OnSelected(p => _act.RotateSelected(p, 180)));
                Bar("Move up", () => Move(-1));
                Bar("Move down", () => Move(+1));
                Bar("Delete", () => OnSelected(async p => { await _act.DeleteSelected(p); _selected.Clear(); UpdateSelectionLook(); }));
                Bar("Blank page after", () => OnSelected(p => _act.InsertBlankAfter(p.Max())));
                Bar("Extract", () => OnSelected(p => _act.ExtractSelected(p)));
                Bar("Split", _act.Split);
                Bar("Add PDF", _act.AddPdf);
                Bar("Undo", Undo);
                Say("Tap pages to select them, then use the buttons below.");
                break;
            case "Edit":
                Bar("Watermark", _act.Watermark); Bar("Header / footer / page no.", _act.HeaderFooter); Bar("Add text", _act.AddText); Bar("Undo", Undo);
                Say("Edit: pick an action below.");
                break;
            case "Comment":
                Bar("Add note", _act.AddNote); Bar("List comments", _act.ListComments);
                Bar("Flatten", () => _act.Apply("Comments flattened.", (i, o, p) => PdfAnnotationOps.Flatten(i, o, p))); Bar("Undo", Undo);
                Say("Comment: pick an action below.");
                break;
            case "Forms":
                Bar("Fill fields", _act.FillForms);
                Bar("Flatten form", () => _act.Apply("Form flattened.", (i, o, p) => PdfFormOps.Flatten(i, o, p))); Bar("Undo", Undo);
                Say("Forms: pick an action below.");
                break;
            case "Redact":
                Bar("Redact words", _act.RedactWords); Bar("Undo", Undo);
                Say("Redact removes text for good, not just covers it.");
                break;
            case "Protect":
                Bar("Add password", _act.AddPassword); Bar("Remove password", _act.RemovePassword); Bar("Hidden info", _act.HiddenInfo); Bar("Undo", Undo);
                Say("Protect: pick an action below.");
                break;
            case "Export":
                Bar("Pictures (JPG)", _act.ExportImages); Bar("Text (TXT)", _act.ExportText);
                Bar("Smaller file", () => _act.Apply("Optimised.", (i, o, p) => PdfExportOps.Optimize(i, o, p))); Bar("Share PDF", ShareAsync);
                Say("Export: pick an action below.");
                break;
        }
    }

    private void Bar(string text, Func<Task> action)
    {
        var b = new Button { Text = text, FontSize = 13, CornerRadius = 0, Padding = new Thickness(12, 6), BackgroundColor = Colors.White, TextColor = Colors.Black };
        b.Clicked += async (_, _) =>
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
        if (_loaded) return;
        _loaded = true;
        if (PdfInfoReader.NeedsPassword(_doc.Path))
        {
            _doc.Password = await Ask.TextAsync(this, "Password", "This PDF is protected. Type its password.", "Open", password: true);
            if (_doc.Password is null) { await Navigation.PopAsync(); return; }
        }
        await RenderAsync();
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
                images.Add(await Task.Run(() => PdfPageRasterizer.RenderPng(bytes, n, 96, _doc.Password)));
                if (_pageViews.Count == 0) _status.Text = $"Loading page {n} of {_pageCount}";
            }
            _pages.Children.Clear();
            _pageViews.Clear();
            for (var i = 0; i < images.Count; i++)
            {
                var png = images[i];
                var number = i + 1;
                var image = new Image { Source = ImageSource.FromStream(() => new MemoryStream(png)), Aspect = Aspect.AspectFit, BackgroundColor = Colors.White };
                var label = new Label { Text = $"Page {number}", TextColor = Colors.White, FontSize = 12, HorizontalOptions = LayoutOptions.Center };
                var border = new Border { Content = new VerticalStackLayout { Spacing = 2, Children = { image, label } }, Stroke = Dim, StrokeThickness = 1, Padding = 3, BackgroundColor = Colors.Black };
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) => TogglePage(number);
                border.GestureRecognizers.Add(tap);
                _pages.Children.Add(border);
                _pageViews.Add(border);
            }
            UpdateSelectionLook();
            Say(_tool == "Organize" ? "Tap pages to select them." : "Ready.");
            await Task.Delay(50);
            await _scroll.ScrollToAsync(0, keepY, false);
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Could not show the PDF", ex.Message, "OK");
        }
    }

    private void TogglePage(int page)
    {
        if (_tool != "Organize") { ShowTool("Organize"); }
        if (!_selected.Remove(page)) _selected.Add(page);
        UpdateSelectionLook();
    }

    private void UpdateSelectionLook()
    {
        for (var i = 0; i < _pageViews.Count; i++)
        {
            var on = _selected.Contains(i + 1);
            _pageViews[i].Stroke = on ? Colors.White : Dim;
            _pageViews[i].StrokeThickness = on ? 5 : 1;
            if (_pageViews[i].Content is VerticalStackLayout v && v.Children[1] is Label l)
                l.Text = on ? $"✓ Page {i + 1} selected" : $"Page {i + 1}";
        }
        if (_tool == "Organize") Say(_selected.Count == 0 ? "Tap pages to select them." : $"{_selected.Count} selected: {string.Join(", ", _selected)}");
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
