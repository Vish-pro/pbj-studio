using System.Drawing;
using KcsPdfSigner.Core.Documents;
using PbjStudio.Mobile.Controls;
using Color = Microsoft.Maui.Graphics.Color;
using PointF = System.Drawing.PointF;

namespace PbjStudio.Mobile;

/// <summary>
/// The open PDF. The pages fill the screen; a tap hides or shows the bars. The three dots open the tools
/// panel on the right; picking a tool closes it and shows that tool's buttons along the bottom.
/// Holding a word selects it, in any reading mode.
/// </summary>
public sealed class ViewerPage : ContentPage, IInlineAsk
{
    private static readonly (string Name, Color Color)[] Colours =
    [
        ("Yellow", Color.FromRgb(255, 221, 0)), ("Green", Color.FromRgb(110, 230, 110)), ("Blue", Color.FromRgb(110, 190, 255)),
        ("Pink", Color.FromRgb(255, 140, 190)), ("Red", Color.FromRgb(225, 30, 30)),
    ];
    private static readonly Color InkBlue = Color.FromRgb(20, 60, 200);

    private readonly Doc _doc;
    private readonly ToolActions _act;
    private readonly PdfCanvas _canvas = new() { TopInset = 56 };

    // top
    private readonly Grid _top = new() { HeightRequest = 56, VerticalOptions = LayoutOptions.Start, BackgroundColor = Ui.Panel, Padding = new Thickness(2, 4) };
    private readonly Label _pageBox = new() { Text = "–", TextColor = Colors.White, FontSize = 13 };
    private readonly ContentView _undo, _redo;
    private readonly Grid _searchBar = new() { HeightRequest = 56, VerticalOptions = LayoutOptions.Start, BackgroundColor = Ui.Panel, Padding = new Thickness(2, 4), IsVisible = false };
    private readonly Entry _searchText = new() { TextColor = Colors.White, PlaceholderColor = Ui.Soft, Placeholder = "Find in this PDF", FontSize = 16, ReturnType = ReturnType.Search, BackgroundColor = Colors.Transparent };
    private readonly Label _searchCount = new() { TextColor = Ui.Soft, FontSize = 13, VerticalOptions = LayoutOptions.Center };

    // right
    private readonly BoxView _shade = new() { Color = Colors.Black, Opacity = 0, IsVisible = false };
    private readonly ScrollView _panel;
    private readonly Dictionary<string, Border> _toolTiles = [];
    private Border _nightTile = null!;

    // bottom
    private readonly VerticalStackLayout _bottom = new() { VerticalOptions = LayoutOptions.End };
    private readonly Border _toast;
    private readonly Border _suggest;
    private readonly Label _toastText = new() { TextColor = Colors.White, FontSize = 14, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Border _askBox = new() { IsVisible = false, BackgroundColor = Ui.Raised, StrokeThickness = 0, Padding = 16, Margin = 8, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 } };
    private readonly Grid _bar = new() { BackgroundColor = Ui.Panel, IsVisible = false, ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
    private readonly ScrollView _barScroll;
    private readonly HorizontalStackLayout _barItems = new() { Spacing = 2, Padding = new Thickness(4, 4) };
    private readonly ActivityIndicator _working = new() { Color = Colors.White, WidthRequest = 36, HeightRequest = 36, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, InputTransparent = true };

    private string _tool = "View", _armed = "";
    private readonly Dictionary<string, Border> _armTiles = [];
    private int _pageCount, _colour, _toastToken, _jobs;
    private Border _readTile = null!;
    private CancellationTokenSource? _reading;
    private bool _loaded, _barsHidden, _asking;
    private readonly SortedSet<int> _selected = [];
    private (int Page, IReadOnlyList<RectangleF> Boxes, string Text)? _text;
    private readonly List<RedactArea> _redact = [];
    private List<SearchHit> _hits = [];
    private int _hit;
    private int? _savingMark; // drawn on screen already, now being written to the file
    private List<AnnotationInfo> _comments = [];
    private Task _line = Task.CompletedTask; // changes to the PDF run one after another

    public ViewerPage(string path)
    {
        _doc = new Doc(path);
        _act = new ToolActions(this, _doc, () => _pageCount, ChangedAsync);
        Title = Path.GetFileName(path);
        BackgroundColor = Colors.Black;
        SafeAreaEdges = SafeAreaEdges.All;
        Shell.SetNavBarIsVisible(this, false);

        _undo = Ui.IconButton("Undo", "Undo", () => Step(true));
        _redo = Ui.IconButton("Redo", "Redo", () => Step(false));
        BuildTop();
        BuildSearch();
        _panel = BuildPanel();
        _toast = new Border
        {
            Content = _toastText, BackgroundColor = Ui.Raised, StrokeThickness = 0, Padding = new Thickness(16, 9), Margin = new Thickness(16, 8),
            HorizontalOptions = LayoutOptions.Center, IsVisible = false, InputTransparent = true,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
        };
        _barScroll = new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = _barItems };
        _bar.Add(_barScroll, 1);
        _suggest = new Border { IsVisible = false, BackgroundColor = Ui.Raised, StrokeThickness = 0, Padding = new Thickness(14, 10), Margin = 8, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 } };
        _bottom.Children.Add(_suggest); _bottom.Children.Add(_toast); _bottom.Children.Add(_askBox); _bottom.Children.Add(_bar);
        _bar.SizeChanged += (_, _) => SetInsets();
        _bar.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IsVisible)) SetInsets(); };
        _shade.OnTap(() => ShowPanel(false));

        Content = new Grid { Children = { _canvas, _top, _searchBar, _working, _bottom, _shade, _panel } };

        _canvas.CurrentPageChanged += p => _pageBox.Text = $"{p}/{Math.Max(_pageCount, 1)}";
        _canvas.PageTapped += OnTapped;
        _canvas.PageHeld += OnHeld;
        _canvas.TextSelected += OnText;
        _canvas.AreaDrawn += OnArea;
        _canvas.InkDrawn += OnInk;
        _canvas.PageDragged += (from, before) => Do(async () => { _selected.Clear(); await _act.MovePage(from, before); ShowPages(); });
        _canvas.LoadFailed += async m => { _working.IsRunning = false; await DisplayAlertAsync("Could not show the PDF", m, "OK"); };
        UpdateUndo();
    }

    // ------------------------------------------------------------------ opening and changing

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;
        try
        {
            var ask = "Type the password to open it.";
            while (await Task.Run(() => PdfInfoReader.NeedsPassword(_doc.Path)))
            {
                var pw = await Ask.TextAsync(this, "Protected PDF", ask, "Open", password: true);
                if (pw is null) { await Navigation.PopAsync(); return; }
                _doc.Password = pw;
                try { await Task.Run(() => PdfInfoReader.Read(_doc.Path, pw)); break; }
                catch { ask = "That password is not right. Try again."; }
            }
            _working.IsRunning = true;
            await ReadFactsAsync();
            _canvas.Load(_doc.Path, _doc.Password);
            _working.IsRunning = false;
            _ = SuggestAsync();
        }
        catch (Exception ex)
        {
            _working.IsRunning = false;
            await DisplayAlertAsync("Could not open the PDF", ex.Message, "OK");
            await Navigation.PopAsync();
        }
    }

    private async Task ReadFactsAsync()
    {
        _pageCount = await Task.Run(() => PdfInfoReader.Read(_doc.Path, _doc.Password).PageCount);
        _ = Task.Run(() =>
        {
            try { var all = PdfAnnotationOps.List(_doc.Path, _doc.Password); MainThread.BeginInvokeOnMainThread(() => _comments = all); }
            catch { /* the list is only for tapping a comment */ }
        });
    }

    private async Task ChangedAsync(string message)
    {
        await ReadFactsAsync();
        if (_savingMark is { } id) { _canvas.EndPending(id, true); _savingMark = null; }
        _canvas.Reload(_doc.Password);
        _suggest.IsVisible = false;
        CloseSearch();
        UpdateUndo();
        if (message.Length > 0) Say(message);
    }

    /// <summary>Runs one job after the ones before it, with a spinner if it takes a moment.</summary>
    private Task Do(Func<Task> job)
    {
        return _line = Next(_line);
        async Task Next(Task before)
        {
            await before;
            _jobs++;
            _ = SpinAsync(_jobs);
            try { await job(); }
            catch (Exception ex) { await DisplayAlertAsync("That did not work", ex.Message, "OK"); }
            finally { _jobs++; _working.IsRunning = false; }
        }
        async Task SpinAsync(int mine) { await Task.Delay(500); if (_jobs == mine && !_asking) _working.IsRunning = true; }
    }

    /// <summary>Shows a mark at once, saves it, and keeps it on screen until the page is redrawn.</summary>
    private Task DoMark(PdfMark mark, Func<Task> save)
    {
        var id = _canvas.BeginPending(mark);
        return Do(async () =>
        {
            _savingMark = id;
            try { await save(); }
            catch { _savingMark = null; _canvas.EndPending(id, false); throw; }
        });
    }

    private Task Step(bool back)
    {
        if (back ? !_doc.CanUndo : !_doc.CanRedo) return Task.CompletedTask;
        return Do(async () =>
        {
            if (back) _doc.Undo(); else _doc.Redo();
            _selected.Clear(); ShowPages();
            await ChangedAsync(back ? "Undone." : "Done again.");
        });
    }

    private void UpdateUndo() { _undo.IsVisible = _doc.CanUndo; _redo.IsVisible = _doc.CanRedo; }

    private async void Say(string text)
    {
        var mine = ++_toastToken;
        _toastText.Text = text; _toast.Opacity = 1; _toast.IsVisible = text.Length > 0;
        await Task.Delay(1800 + text.Length * 45);
        if (mine != _toastToken) return;
        await _toast.FadeToAsync(0, 250);
        if (mine == _toastToken) _toast.IsVisible = false;
    }

    // ------------------------------------------------------------------ suggestions, send check, OCR

    /// <summary>One quiet hint about the file just opened, with one button that fixes it.</summary>
    private async Task SuggestAsync()
    {
        try
        {
            var first = (await SendCheck.Suggestions(_doc.Path, _doc.Password)).FirstOrDefault();
            if (first is null || _tool != "View" || _asking) return;
            var fix = Ui.Solid(first.ActionLabel.Length > 0 ? first.ActionLabel : "OK");
            fix.HeightRequest = 40; fix.FontSize = 13;
            fix.Clicked += async (_, _) => { _suggest.IsVisible = false; if (first.ActionId.Length > 0) await Fix(first.ActionId); };
            var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)], ColumnSpacing = 8 };
            row.Add(new Label { Text = first.Message, TextColor = Colors.White, FontSize = 13, VerticalOptions = LayoutOptions.Center }, 0);
            if (first.ActionId.Length > 0) row.Add(fix, 1);
            row.Add(Ui.IconButton("Close", "Dismiss", () => { _suggest.IsVisible = false; return Task.CompletedTask; }, 16), 2);
            _suggest.Content = row;
            _suggest.IsVisible = true;
        }
        catch { /* a hint is never worth an error */ }
    }

    private async Task OpenSendCheck()
    {
        await _line;
        await Navigation.PushAsync(new SendCheckPage(_doc.Path, _doc.Password, Fix));
    }

    private async Task Fix(string action)
    {
        _suggest.IsVisible = false;
        switch (action)
        {
            case "reduce-size": await Do(MakeSmallerAsync); break;
            case "remove-password-copy": await Do(_act.RemovePassword); break;
            case "save-clean-copy": await Do(() => _act.Apply("A clean copy was made.", (i, o, p) => DocumentAdvisor.WriteCleanCopy(i, o, p))); break;
            case "remove-hidden-info": await Do(_act.HiddenInfo); break;
            case "straighten-pages":
                await Do(() => _act.Apply("Pages straightened.", (i, o, p) => DocumentAdvisor.StraightenPages(i, o, DocumentAdvisor.DetectSidewaysPages(i, p), p)));
                break;
            case "fill-form": await Do(_act.FillForms); break;
            case "ocr": await OpenOcr(); break;
        }
    }

    private async Task OpenOcr()
    {
        await _line;
        await Navigation.PushAsync(new OcrPage(_doc.Path, _doc.Password, async output =>
        {
            await Do(() => _act.Apply("The text in this PDF can now be searched and copied.", (_, o, _) => File.Copy(output, o, true)));
        }));
    }

    // ------------------------------------------------------------------ top bar and search

    private void BuildTop()
    {
        var box = new Border { Content = _pageBox, Stroke = Color.FromRgb(0x70, 0x70, 0x70), StrokeThickness = 1, Padding = new Thickness(9, 5), VerticalOptions = LayoutOptions.Center, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 } };
        SemanticProperties.SetDescription(box, "Go to page");
        box.OnTap(GoToPageAsync);
        var title = new Label { Text = Path.GetFileNameWithoutExtension(_doc.Path), TextColor = Colors.White, FontSize = 16, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center };
        View[] items = [Ui.IconButton("Back", "Back", LeaveAsync), title, _undo, _redo, box, Ui.IconButton("Search", "Find", OpenSearch), Ui.IconButton("More", "Tools", () => ShowPanel(true))];
        for (var i = 0; i < items.Length; i++)
        {
            _top.ColumnDefinitions.Add(new ColumnDefinition(i == 1 ? GridLength.Star : GridLength.Auto));
            _top.Add(items[i], i);
        }
    }

    private async Task GoToPageAsync()
    {
        if (_pageCount == 0) return;
        var text = await Ask.TextAsync(this, "Go to page", $"1 to {_pageCount}", "Go", numeric: true);
        if (int.TryParse(text, out var n)) _canvas.GoToPage(Math.Clamp(n, 1, _pageCount));
    }

    private void BuildSearch()
    {
        View[] items = [Ui.IconButton("Back", "Close search", () => { CloseSearch(); return Task.CompletedTask; }), _searchText, _searchCount,
            Ui.IconButton("PageUp", "Previous", () => ShowHit(-1)), Ui.IconButton("PageDown", "Next", () => ShowHit(+1))];
        for (var i = 0; i < items.Length; i++)
        {
            _searchBar.ColumnDefinitions.Add(new ColumnDefinition(i == 1 ? GridLength.Star : GridLength.Auto));
            _searchBar.Add(items[i], i);
        }
        _searchText.Completed += async (_, _) => await FindAsync();
    }

    private Task OpenSearch()
    {
        if (_pageCount == 0) return Task.CompletedTask;
        if (_tool == "Organize") ShowTool("View");
        _searchBar.IsVisible = true;
        Dispatcher.Dispatch(() => _searchText.Focus());
        return Task.CompletedTask;
    }

    private void CloseSearch()
    {
        if (!_searchBar.IsVisible) return;
        _searchBar.IsVisible = false;
        _searchText.Unfocus(); Ui.HideKeyboard();
        _hits = []; _searchCount.Text = "";
        _canvas.SearchHits = []; _canvas.CurrentHit = -1;
    }

    private async Task FindAsync()
    {
        var text = _searchText.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        _searchText.Unfocus(); Ui.HideKeyboard();
        _searchCount.Text = "…";
        try { _hits = await Task.Run(() => PdfTextSearch.Search(_doc.Path, text, password: _doc.Password)); }
        catch (Exception ex) { _hits = []; await DisplayAlertAsync("Find", ex.Message, "OK"); }
        _canvas.SearchHits = _hits.Select(h => new PdfHit(h.PageNumber, h.Left, h.Bottom, h.Width, h.Height)).ToList();
        if (_hits.Count == 0) { _searchCount.Text = "0"; Say($"\"{text}\" is not in this PDF."); return; }
        _hit = Math.Max(0, _hits.FindIndex(h => h.PageNumber >= _canvas.CurrentPage));
        await ShowHit(0);
    }

    private Task ShowHit(int step)
    {
        if (_hits.Count == 0) return FindAsync();
        _hit = (_hit + step + _hits.Count) % _hits.Count;
        _searchCount.Text = $"{_hit + 1}/{_hits.Count}";
        _canvas.CurrentHit = _hit;
        _canvas.ShowHit(_canvas.SearchHits[_hit]);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ tools panel (right)

    private ScrollView BuildPanel()
    {
        var grid = new Grid { ColumnDefinitions = [new(), new()], ColumnSpacing = 6, RowSpacing = 6, Padding = new Thickness(12, 16) };
        var n = 0;
        void Add(Border tile) { if (n / 2 >= grid.RowDefinitions.Count) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); grid.Add(tile, n % 2, n / 2); n++; }
        foreach (var name in new[] { "View", "Organize", "Comment", "Edit", "Forms", "Redact", "Protect", "Export" })
        {
            var tile = Ui.Tile(name, Icons.ToolIcon[name], async () => { await ShowPanel(false); ShowTool(name); }, 92);
            _toolTiles[name] = tile;
            Add(tile);
        }
        Add(Ui.Tile("Save copy", "Download", async () => { await ShowPanel(false); await SaveAsync(); }, 92));
        Add(Ui.Tile("Share", "Share", async () => { await ShowPanel(false); await ShareAsync(); }, 92));
        Add(Ui.Tile("Print", "Print", async () => { await ShowPanel(false); await PrintAsync(); }, 92));
        _readTile = Ui.Tile("Read aloud", "Speak", async () => { await ShowPanel(false); await ReadAloudAsync(); }, 92);
        Add(_readTile);
        _nightTile = Ui.Tile("Night", "Moon", async () => { _canvas.Night = !_canvas.Night; Ui.SetOn(_nightTile, _canvas.Night); await ShowPanel(false); }, 92);
        Add(_nightTile);
        Add(Ui.Tile("Signatures", "SigValid", async () => { await ShowPanel(false); await _line; await Navigation.PushAsync(new SignaturesPage(_doc.Path, _doc.Password)); }, 92));
        Add(Ui.Tile("Send check", "Check", async () => { await ShowPanel(false); await OpenSendCheck(); }, 92));
        Add(Ui.Tile("OCR", "Ocr", async () => { await ShowPanel(false); await OpenOcr(); }, 92));
        Add(Ui.Tile("Details", "Info", async () => { await ShowPanel(false); await InfoAsync(); }, 92));
        var sign = Ui.Tile("Sign (DSC)", "MultiSign", () => HomePage.ShowDscMessage(this), 92);
        sign.Opacity = .4;
        Add(sign);
        return new ScrollView { Content = grid, WidthRequest = 222, HorizontalOptions = LayoutOptions.End, BackgroundColor = Ui.Panel, IsVisible = false, TranslationX = 222 };
    }

    private async Task ShowPanel(bool show)
    {
        if (show == _panel.IsVisible || (show && _pageCount == 0)) return;
        if (show)
        {
            foreach (var (name, tile) in _toolTiles) Ui.SetOn(tile, name == _tool);
            _bar.IsVisible = false;
            _panel.IsVisible = _shade.IsVisible = true;
            await Task.WhenAll(_panel.TranslateToAsync(0, 0, 180, Easing.CubicOut), _shade.FadeToAsync(.5, 180));
        }
        else
        {
            await Task.WhenAll(_panel.TranslateToAsync(222, 0, 140, Easing.CubicIn), _shade.FadeToAsync(0, 140));
            _panel.IsVisible = _shade.IsVisible = false;
            _bar.IsVisible = _tool != "View" || _text is not null;
        }
    }

    // ------------------------------------------------------------------ bottom bar

    private void ShowTool(string tool)
    {
        _tool = tool; _text = null;
        _suggest.IsVisible = false;
        _ = _barScroll.ScrollToAsync(0, 0, false);
        _canvas.ClearSelection();
        _selected.Clear(); _redact.Clear(); _canvas.Marks = [];
        if (tool == "Organize") CloseSearch();
        _canvas.GridMode = tool == "Organize";
        ShowPages();
        FillBar();
        switch (tool)
        {
            case "Comment": Arm("Highlight"); break;
            case "Redact": Arm("Text"); break;
            default: Arm(""); break;
        }
        if (tool == "Organize") Say("Tap pages to choose them. Hold and drag one to move it.");
    }

    /// <summary>The buttons of the current tool, or of the selected text.</summary>
    private void FillBar()
    {
        _barItems.Children.Clear(); _armTiles.Clear();
        if (_bar.Children.Count > 1) _bar.Children.RemoveAt(1);
        if (_text is not null) { _bar.Add(Ui.IconButton("Close", "Close", () => { _canvas.ClearSelection(); return Task.CompletedTask; }), 0); FillTextBar(); _bar.IsVisible = true; return; }
        _bar.Add(Ui.IconButton("Close", $"Close {_tool}", () => { ShowTool("View"); return Task.CompletedTask; }), 0);
        switch (_tool)
        {
            case "Organize":
                Bar("All", "SelectAll", () => { if (_selected.Count == _pageCount) _selected.Clear(); else for (var p = 1; p <= _pageCount; p++) _selected.Add(p); ShowPages(); return Task.CompletedTask; });
                Bar("Left", "RotateCcw", () => OnPages(p => _act.RotateSelected(p, 270)));
                Bar("Right", "RotateCw", () => OnPages(p => _act.RotateSelected(p, 90)));
                Bar("Delete", "Trash", () => OnPages(async p => { await _act.DeleteSelected(p); _selected.RemoveWhere(x => x > _pageCount); }));
                Bar("Extract", "Export", () => OnPages(_act.ExtractSelected));
                Bar("Blank", "Blank", () => Do(() => _act.InsertBlankAfter(_selected.Count > 0 ? _selected.Max : _pageCount)));
                Bar("Add PDF", "Combine", () => Do(_act.AddPdf));
                Bar("Split", "Split", () => Do(_act.Split));
                break;
            case "Comment":
                ArmTile("Highlight", "Highlight"); ArmTile("Underline", "Underline"); ArmTile("Strike", "Strike");
                ArmTile("Pen", "Pen"); ArmTile("Note", "Comment"); ArmTile("Box", "Box");
                PcOnly("Stamp", "Check", "Adding stamps"); PcOnly("Shapes", "Box", "Drawing circles, lines and arrows");
                _barItems.Children.Add(ColourTile());
                Bar("List", "Thumbnails", ListCommentsAsync);
                Bar("Flatten", "Flatten", () => Do(() => _act.Apply("Comments are now part of the page.", (i, o, p) => PdfAnnotationOps.Flatten(i, o, p))));
                break;
            case "Edit":
                ArmTile("Text", "Text");
                PcOnly("Picture", "Image", "Adding a picture to a page");
                Bar("Header", "Header", () => Do(_act.Header)); Bar("Footer", "Footer", () => Do(_act.Footer));
                Bar("Page no.", "PageNo", () => Do(_act.PageNumbers)); Bar("Watermark", "Watermark", () => Do(_act.Watermark));
                break;
            case "Forms":
                Bar("Fill", "Form", () => Do(_act.FillForms));
                Bar("Flatten", "Flatten", () => Do(() => _act.Apply("The form is now fixed text.", (i, o, p) => PdfFormOps.Flatten(i, o, p))));
                break;
            case "Redact":
                ArmTile("Text", "Text"); ArmTile("Area", "Select");
                Bar("Words", "Search", () => Do(_act.RedactWords));
                if (_redact.Count > 0)
                {
                    Bar("Clear", "Refresh", () => { _redact.Clear(); ShowRedact(); return Task.CompletedTask; });
                    var apply = Ui.Solid($"Remove {_redact.Count}");
                    apply.VerticalOptions = LayoutOptions.Center; apply.Margin = new Thickness(6, 0);
                    apply.Clicked += async (_, _) => await ApplyRedactAsync();
                    _barItems.Children.Insert(0, apply);
                }
                break;
            case "Protect":
                Bar("Lock", "Lock", () => Do(_act.AddPassword)); Bar("Unlock", "Shield", () => Do(_act.RemovePassword)); Bar("Hidden info", "Info", () => Do(_act.HiddenInfo), 78);
                Bar("Limit", "Lock", () => Do(_act.LimitUse));
                break;
            case "Export":
                Bar("Pictures", "Image", () => Do(_act.ExportImages)); Bar("Text", "Text", () => Do(_act.ExportText));
                Bar("Smaller", "ZoomOut", () => Do(MakeSmallerAsync)); Bar("Save copy", "Download", SaveAsync); Bar("Share", "Share", ShareAsync);
                break;
        }
        foreach (var (name, tile) in _armTiles) Ui.SetOn(tile, name == _armed);
        _bar.IsVisible = _tool != "View" && !_panel.IsVisible;
    }

    private void PcOnly(string name, string icon, string what)
    {
        var tile = Ui.Tile(name, icon, () => HomePage.ShowPcOnly(this, name, what), 66);
        tile.Opacity = .4;
        _barItems.Children.Add(tile);
    }

    private void Bar(string text, string icon, Func<Task> action, double width = 66) => _barItems.Children.Add(Ui.Tile(text, icon, action, width));

    /// <summary>A tool that stays on until another is picked; tapping it again turns it off.</summary>
    private void ArmTile(string name, string icon)
    {
        var tile = Ui.Tile(name, icon, () => { Arm(_armed == name ? "" : name); return Task.CompletedTask; }, name is "Highlight" or "Underline" ? 72 : 66);
        _armTiles[name] = tile;
        _barItems.Children.Add(tile);
    }

    private void Arm(string name)
    {
        _armed = name;
        foreach (var (n, tile) in _armTiles) Ui.SetOn(tile, n == name);
        _canvas.Mode = (_tool, name) switch
        {
            ("Comment", "Highlight" or "Underline" or "Strike") or ("Redact", "Text") => PdfCanvasMode.MarkText,
            ("Comment", "Box") or ("Redact", "Area") => PdfCanvasMode.DrawArea,
            ("Comment", "Pen") => PdfCanvasMode.Ink,
            ("Comment", "Note") or ("Edit", "Text") => PdfCanvasMode.Place,
            _ => PdfCanvasMode.Pan,
        };
        var hint = (_tool, name) switch
        {
            ("Comment", "Highlight" or "Underline" or "Strike") => "Slide a finger over the words. Two fingers scroll and zoom.",
            ("Comment", "Pen") => "Draw with one finger. Two fingers scroll and zoom.",
            ("Comment", "Note") => "Tap where the note should go.",
            ("Comment", "Box") => "Drag to draw a box.",
            ("Edit", "Text") => "Tap where the text should start.",
            ("Redact", "Text") => "Slide over the words to remove. Nothing is removed until you confirm.",
            ("Redact", "Area") => "Drag over the area to remove. Nothing is removed until you confirm.",
            _ => "",
        };
        if (hint.Length > 0) Say(hint);
    }

    private View ColourTile()
    {
        var dot = new Border { WidthRequest = 22, HeightRequest = 22, StrokeThickness = 2, Stroke = Colors.White, BackgroundColor = Colours[_colour].Color, HorizontalOptions = LayoutOptions.Center, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 11 } };
        var v = new VerticalStackLayout { Spacing = 4, WidthRequest = 60, VerticalOptions = LayoutOptions.Center, Children = { dot, new Label { Text = "Colour", TextColor = Colors.White, FontSize = 11, HorizontalTextAlignment = TextAlignment.Center } } };
        SemanticProperties.SetDescription(v, "Colour");
        return v.OnTap(() => { _colour = (_colour + 1) % Colours.Length; dot.BackgroundColor = Colours[_colour].Color; Say(Colours[_colour].Name); return Task.CompletedTask; });
    }

    private void SetInsets() => _canvas.BottomInset = _bar.IsVisible ? Math.Max(0, _bar.Height) : 0;

    // ------------------------------------------------------------------ what fingers did on the page

    private async void OnTapped(int page, PointF at)
    {
        if (_asking) return;
        if (_tool == "Organize")
        {
            if (page == 0) return;
            if (!_selected.Remove(page)) _selected.Add(page);
            ShowPages();
            Say(_selected.Count == 0 ? "No pages chosen." : _selected.Count == 1 ? $"Page {_selected.Min} chosen." : $"{_selected.Count} pages chosen.");
            return;
        }
        if (page > 0 && _tool == "Comment" && _armed == "Note") { await Do(() => _act.NoteAt(page, at.X - 2, at.Y - 20, 22, 22)); return; }
        if (page > 0 && _tool == "Edit" && _armed == "Text") { await Do(() => _act.AddTextAt(page, at.X, at.Y)); return; }
        if (page > 0 && _tool is "View" or "Comment" && _comments.LastOrDefault(c => c.PageNumber == page && at.X >= c.Left - 4 && at.X <= c.Left + c.Width + 4 && at.Y >= c.Bottom - 4 && at.Y <= c.Bottom + c.Height + 4) is { } comment)
        {
            await CommentAsync(comment);
            return;
        }
        if (_tool == "View" && !_searchBar.IsVisible) await HideBars(!_barsHidden);
    }

    private async Task HideBars(bool hide)
    {
        _barsHidden = hide;
        await _top.TranslateToAsync(0, hide ? -60 : 0, 160, hide ? Easing.CubicIn : Easing.CubicOut);
    }

    private async void OnHeld(int page, PointF at)
    {
        if (_asking) return;
        switch (await DisplayActionSheetAsync($"Page {page}", "Cancel", null, "Add a note here", "Add text here"))
        {
            case "Add a note here": await Do(() => _act.NoteAt(page, at.X - 2, at.Y - 20, 22, 22)); break;
            case "Add text here": await Do(() => _act.AddTextAt(page, at.X, at.Y)); break;
        }
    }

    private async void OnText(int page, IReadOnlyList<RectangleF> boxes, string text)
    {
        if (page > 0 && _canvas.Mode == PdfCanvasMode.MarkText)
        {
            // a pen is on: use it straight away
            _canvas.ClearSelection();
            if (_tool == "Redact") { _redact.AddRange(boxes.Select(b => new RedactArea(page, b.X - 1, b.Y - 1, b.Width + 2, b.Height + 2))); ShowRedact(); return; }
            await MarkAsync(page, boxes, _armed switch { "Underline" => AnnotationKind.Underline, "Strike" => AnnotationKind.StrikeOut, _ => AnnotationKind.Highlight });
            return;
        }
        var had = _text is not null;
        _text = page > 0 ? (page, boxes, text) : null;
        if (_text is not null || had)
        {
            if (_barsHidden) await HideBars(false);
            if (had != _text is not null) FillBar();
        }
    }

    private void FillTextBar()
    {
        Bar("Copy", "Copy", async () => { if (_text is { } t) { await Clipboard.Default.SetTextAsync(t.Text); _canvas.ClearSelection(); Say("Copied."); } });
        Bar("Highlight", "Highlight", () => MarkSelection(AnnotationKind.Highlight), 72);
        Bar("Underline", "Underline", () => MarkSelection(AnnotationKind.Underline), 72);
        Bar("Strike", "Strike", () => MarkSelection(AnnotationKind.StrikeOut));
        Bar("Note", "Comment", async () => { if (_text is { } t) { _canvas.ClearSelection(); var b = t.Boxes[0]; await Do(() => _act.NoteAt(t.Page, b.X - 24, b.Y + b.Height - 20, 22, 22)); } });
        Bar("Redact", "Redact", () =>
        {
            if (_text is not { } t) return Task.CompletedTask;
            _canvas.ClearSelection();
            if (_tool != "Redact") ShowTool("Redact");
            _redact.AddRange(t.Boxes.Select(b => new RedactArea(t.Page, b.X - 1, b.Y - 1, b.Width + 2, b.Height + 2)));
            ShowRedact();
            return Task.CompletedTask;
        });
        Bar("Share", "Share", async () => { if (_text is { } t) await Share.Default.RequestAsync(new ShareTextRequest(t.Text)); });
    }

    private Task MarkSelection(AnnotationKind kind)
    {
        if (_text is not { } t) return Task.CompletedTask;
        _canvas.ClearSelection();
        return MarkAsync(t.Page, t.Boxes, kind);
    }

    private Task MarkAsync(int page, IReadOnlyList<RectangleF> boxes, AnnotationKind kind)
    {
        // light colours are for highlighting; lines need a dark one
        var color = kind == AnnotationKind.Highlight || _colour > 0 ? Colours[_colour].Color : Colours[^1].Color;
        var (style, alpha) = kind switch { AnnotationKind.Underline => (PdfMarkStyle.Underline, 1f), AnnotationKind.StrikeOut => (PdfMarkStyle.Strike, 1f), _ => (PdfMarkStyle.Fill, .45f) };
        return DoMark(new PdfMark(page, style, color.WithAlpha(alpha).ToUint(), boxes), () => _act.MarkText(page, boxes, kind, color, ""));
    }

    private async void OnArea(int page, RectangleF r)
    {
        if (_tool == "Redact") { _redact.Add(new RedactArea(page, r.X, r.Y, r.Width, r.Height)); ShowRedact(); return; }
        var spec = new AnnotationSpec { Kind = AnnotationKind.Rectangle, PageNumber = page, Left = r.X, Bottom = r.Y, Width = r.Width, Height = r.Height, Author = "PB&J Studio" };
        var c = _colour > 0 ? Colours[_colour].Color : Colours[^1].Color;
        (spec.ColorR, spec.ColorG, spec.ColorB) = (c.Red, c.Green, c.Blue);
        await DoMark(new PdfMark(page, PdfMarkStyle.Frame, c.ToUint(), [r]), () => _act.Apply("", (i, o, p) => PdfAnnotationOps.Add(i, o, [spec], p)));
    }

    private async void OnInk(int page, IReadOnlyList<PointF> points)
    {
        var c = _colour > 0 ? Colours[_colour].Color : InkBlue;
        await DoMark(new PdfMark(page, PdfMarkStyle.Ink, c.ToUint(), [], points, 2f), () => _act.AddInk(page, points, c, 2f));
    }

    // ------------------------------------------------------------------ redact, comments, pages

    private void ShowRedact()
    {
        _canvas.Marks = _redact.Select(a => new PdfMark(a.PageNumber, PdfMarkStyle.Fill, 0xB0000000, [new RectangleF(a.Left, a.Bottom, a.Width, a.Height)])).ToList();
        FillBar();
    }

    private async Task ApplyRedactAsync()
    {
        if (_redact.Count == 0) return;
        if (!await DisplayAlertAsync("Redact", $"Remove what is under the {_redact.Count} black mark(s)? The text is deleted, not just covered.", "Remove", "Cancel")) return;
        var areas = _redact.ToList();
        await Do(async () => { await _act.Redact(areas); _redact.Clear(); ShowRedact(); });
    }

    private async Task CommentAsync(AnnotationInfo c)
    {
        var text = string.IsNullOrWhiteSpace(c.Text) ? Named(c) : c.Text;
        if (await DisplayActionSheetAsync(text, "Close", "Delete this comment") == "Delete this comment") await Do(() => _act.RemoveComment(c));
    }

    private static string Named(AnnotationInfo c) => c.Kind switch { AnnotationKind.StrikeOut => "Strike", AnnotationKind.Ink => "Pen", AnnotationKind.Rectangle => "Box", _ => c.Kind.ToString() };

    private async Task ListCommentsAsync()
    {
        if (_comments.Count == 0) { Say("No comments in this PDF."); return; }
        var names = _comments.Take(60).Select((c, i) => $"{i + 1}. Page {c.PageNumber}: {Named(c)}{(string.IsNullOrWhiteSpace(c.Text) ? "" : " - " + c.Text)}").ToArray();
        var at = Array.IndexOf(names, await DisplayActionSheetAsync($"Comments ({_comments.Count})", "Close", null, names));
        if (at < 0) return;
        var x = _comments[at];
        _canvas.ShowHit(new PdfHit(x.PageNumber, x.Left, x.Bottom, x.Width, x.Height));
    }

    private void ShowPages() => _canvas.SelectedPages = _selected;

    private Task OnPages(Func<IReadOnlyList<int>, Task> action)
    {
        if (_selected.Count == 0) { Say("First tap the pages you want."); return Task.CompletedTask; }
        return Do(async () => { await action(_selected.ToList()); ShowPages(); });
    }

    // ------------------------------------------------------------------ save, share, leave

    private async Task MakeSmallerAsync()
    {
        var before = new FileInfo(_doc.Path).Length;
        await _act.Apply("", (i, o, p) => PdfExportOps.Optimize(i, o, p));
        var after = new FileInfo(_doc.Path).Length;
        Say(after < before ? $"{Size(before)} is now {Size(after)}." : "This PDF is already as small as it gets.");
    }

    internal static string Size(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} KB" : $"{bytes / 1048576.0:0.0} MB";

    private async Task SaveAsync()
    {
        await _line;
        try
        {
#if ANDROID
            if (!await MainActivity.SaveCopyAsync(_doc.Path)) return;
#endif
            _doc.Dirty = false;
            Say("Saved to your phone.");
        }
        catch (Exception ex) { await DisplayAlertAsync("Could not save", ex.Message, "OK"); }
    }

    private async Task PrintAsync()
    {
        await _line; // the changes being made are part of the print
        try
        {
            var bytes = await Task.Run(() =>
                PdfPermissions.Inspect(_doc.Path, _doc.Password).AllowsPrinting
                    ? PdfPrintPrep.ForPrinting(File.ReadAllBytes(_doc.Path), _doc.Password)
                    : null);
            if (bytes is null) { await DisplayAlertAsync("Print", "The owner of this PDF does not allow printing.", "OK"); return; }
#if ANDROID
            var manager = (Android.Print.PrintManager)Platform.CurrentActivity!.GetSystemService(Android.Content.Context.PrintService)!;
            var name = Path.GetFileName(_doc.Path);
            manager.Print(name, new PdfPrintJob(name, bytes), null);
#endif
        }
        catch (Exception ex) { await DisplayAlertAsync("Print", ex.Message, "OK"); }
    }

    private async Task ReadAloudAsync()
    {
        if (_reading is not null) { _reading.Cancel(); return; }
        using var stop = _reading = new CancellationTokenSource();
        var label = (Label)((VerticalStackLayout)_readTile.Content!).Children[1];
        label.Text = "Stop reading";
        Ui.SetOn(_readTile, true);
        try
        {
            await _line;
            var spoke = false;
            for (var page = Math.Max(1, _canvas.CurrentPage); page <= _pageCount; page++)
            {
                var number = page;
                var text = await Task.Run(() => PdfTextSearch.ExtractText(_doc.Path, number, _doc.Password), stop.Token);
                // The phone's voice takes a limited amount at a time.
                foreach (var part in text.Chunk(3000).Select(c => new string(c)).Where(t => !string.IsNullOrWhiteSpace(t)))
                {
                    stop.Token.ThrowIfCancellationRequested();
                    spoke = true;
                    await TextToSpeech.Default.SpeakAsync(part, cancelToken: stop.Token);
                }
            }
            if (!spoke) await DisplayAlertAsync("Read aloud", "There is no text to read from here on. For a scanned PDF, use OCR first.", "OK");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { await DisplayAlertAsync("Read aloud", ex.Message, "OK"); }
        finally
        {
            _reading = null;
            label.Text = "Read aloud";
            Ui.SetOn(_readTile, false);
        }
    }

    protected override void OnDisappearing()
    {
        _reading?.Cancel();
        base.OnDisappearing();
    }

    private async Task ShareAsync()
    {
        await _line;
        await Share.Default.RequestAsync(new ShareFileRequest { Title = Title, File = new ShareFile(_doc.Path, "application/pdf") });
        _doc.Dirty = false;
    }

    private async Task InfoAsync()
    {
        var i = await Task.Run(() => PdfInfoReader.Read(_doc.Path, _doc.Password));
        await DisplayAlertAsync("Details", $"{Path.GetFileName(_doc.Path)}\n\nPages: {i.PageCount}\nSize: {Size(new FileInfo(_doc.Path).Length)}\nTitle: {i.Title}\nAuthor: {i.Author}\nPassword: {(i.IsEncrypted ? "yes" : "no")}\nComments: {_comments.Count}", "OK");
    }

    private async Task LeaveAsync()
    {
        await _line;
        if (_doc.Dirty)
        {
            const string save = "Save a copy to my phone", share = "Share it", keep = "Keep it in PB&J Studio only";
            const string discard = "Go back without my changes";
            switch (await DisplayActionSheetAsync("You changed this PDF", "Stay here", null, save, share, keep, discard))
            {
                case save: await SaveAsync(); if (_doc.Dirty) return; break;
                case share: await ShareAsync(); return;
                case keep: break;
                case discard: while (_doc.CanUndo) _doc.Undo(); break;
                default: return;
            }
        }
        await Navigation.PopAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        if (_asking) _cancelAsk?.Invoke();
        else if (_panel.IsVisible) _ = ShowPanel(false);
        else if (_text is not null) _canvas.ClearSelection();
        else if (_searchBar.IsVisible) CloseSearch();
        else if (_tool != "View") ShowTool("View");
        else _ = LeaveAsync();
        return true;
    }

    // ------------------------------------------------------------------ question box above the bottom bar

    private Action? _cancelAsk;

    public Task<string?> AskInlineAsync(string title, string message, string accept, bool password, bool numeric)
    {
        _cancelAsk?.Invoke();
        var done = new TaskCompletionSource<string?>();
        var entry = new Entry
        {
            IsPassword = password, TextColor = Colors.White, BackgroundColor = Color.FromRgb(0x10, 0x10, 0x10), FontSize = 17, HeightRequest = 50,
            Placeholder = password ? "Password" : "Type here", PlaceholderColor = Ui.Soft, Keyboard = numeric ? Keyboard.Numeric : Keyboard.Text, ReturnType = ReturnType.Done,
        };
        var spinning = _working.IsRunning;
        _asking = true; _working.IsRunning = false;
        void Finish(string? value)
        {
            if (done.Task.IsCompleted) return;
            _asking = false; _cancelAsk = null;
            entry.Unfocus(); Ui.HideKeyboard();
            _askBox.IsVisible = false;
            _working.IsRunning = spinning;
            done.TrySetResult(value);
        }
        _cancelAsk = () => Finish(null);
        var ok = Ui.Solid(accept); var cancel = Ui.Outline("Cancel");
        ok.Clicked += (_, _) => Finish(entry.Text ?? "");
        cancel.Clicked += (_, _) => Finish(null);
        entry.Completed += (_, _) => Finish(entry.Text ?? "");
        var buttons = new Grid { ColumnDefinitions = [new(), new()], ColumnSpacing = 10 };
        buttons.Add(cancel, 0); buttons.Add(ok, 1);
        _askBox.Content = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                new Label { Text = title, TextColor = Colors.White, FontSize = 17, FontAttributes = FontAttributes.Bold },
                new Label { Text = message, TextColor = Ui.Soft, FontSize = 14 },
                entry, buttons,
            },
        };
        _toast.IsVisible = false;
        _askBox.IsVisible = true;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), () => entry.Focus());
        return done.Task;
    }
}
