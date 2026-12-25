using System.Collections.ObjectModel;
using System.ComponentModel;
using KcsPdfSigner.Core;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>
/// Multiple PDFs: pick pages from several PDFs, put them in the order you want (move, rotate, remove)
/// and save them as one new PDF.
/// </summary>
public sealed class PickPagesPage : ContentPage
{
    private const int ThumbDpi = 30;

    public abstract class Item : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class Source
    {
        public required string File { get; init; }
        public required string Name { get; init; }
        public string? Password { get; init; }
        public byte[]? Bytes { get; set; }
        public ObservableCollection<PageItem> Pages { get; } = [];
    }

    public sealed class PageItem : Item
    {
        private ImageSource? _picture;
        private int _added;

        public required Source Source { get; init; }
        public required int Number { get; init; }
        public bool Loading { get; set; }

        public ImageSource? Picture { get => _picture; set { _picture = value; Changed(nameof(Picture)); } }
        public int Added { get => _added; set { _added = value; Changed(nameof(Caption)); Changed(nameof(Back)); } }
        public string Caption => _added == 0 ? $"Page {Number}" : _added == 1 ? $"Page {Number} - added" : $"Page {Number} - added {_added}x";
        public Color Back => _added > 0 ? Ui.Raised : Colors.Black;
    }

    public sealed class Pick : Item
    {
        private double _turn;
        private bool _selected;
        private int _place;

        public required PageItem Page { get; init; }

        public double Turn { get => _turn; set { _turn = value; Changed(nameof(Turn)); } }
        public bool Selected { get => _selected; set { _selected = value; Changed(nameof(Back)); } }
        public int Place { get => _place; set { _place = value; Changed(nameof(Caption)); } }
        public string Caption => $"{_place}.  {Path.GetFileNameWithoutExtension(Page.Source.Name)}, page {Page.Number}";
        public Color Back => _selected ? Color.FromRgb(0x70, 0x70, 0x70) : Colors.Black;
    }

    private readonly List<string> _firstFiles;
    private readonly List<Source> _sources = [];
    private readonly ObservableCollection<Pick> _picks = [];
    private Source? _current;
    private bool _busy, _loaded, _saved = true;
    private readonly SemaphoreSlim _render = new(1);

    private readonly Button _pickTab = Ui.Outline("1. Pick pages");
    private readonly Button _newTab = Ui.Outline("2. Your new PDF");
    private readonly Grid _pickView = new() { RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)], RowSpacing = 8 };
    private readonly Grid _newView = new() { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], RowSpacing = 8, IsVisible = false };
    private readonly HorizontalStackLayout _files = new() { Spacing = 8 };
    private readonly Grid _rangeRow = new() { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)], ColumnSpacing = 8, IsVisible = false };
    private readonly Entry _range = new() { Placeholder = "Or type pages: 3-5, 9", TextColor = Colors.White, PlaceholderColor = Ui.Soft, BackgroundColor = Ui.Panel, FontSize = 16, Keyboard = Keyboard.Plain };
    private readonly CollectionView _pages;
    private readonly Label _newHint = new() { TextColor = Ui.Soft, FontSize = 14 };
    private readonly Button _save = Ui.Solid("Save new PDF");
    private readonly ActivityIndicator _working = new() { Color = Colors.White, WidthRequest = 40, HeightRequest = 40, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, InputTransparent = true };

    public PickPagesPage(IEnumerable<string>? firstFiles = null)
    {
        _firstFiles = firstFiles?.ToList() ?? [];
        BackgroundColor = Colors.Black;
        SafeAreaEdges = SafeAreaEdges.All;
        Title = "Multiple PDFs";
        Shell.SetNavBarIsVisible(this, false);

        var top = new Grid { HeightRequest = 56, BackgroundColor = Ui.Panel, Padding = new Thickness(2, 4), ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        top.Add(Ui.IconButton("Back", "Back", LeaveAsync), 0);
        top.Add(new Label { Text = "Multiple PDFs", TextColor = Colors.White, FontSize = 18, VerticalOptions = LayoutOptions.Center }, 1);

        var tabs = new Grid { ColumnDefinitions = [new(), new()], ColumnSpacing = 8, Padding = new Thickness(12, 8, 12, 0) };
        tabs.Add(_pickTab, 0); tabs.Add(_newTab, 1);
        _pickTab.Clicked += (_, _) => ShowTab(false);
        _newTab.Clicked += (_, _) => ShowTab(true);

        // 1. pick pages
        var add = Ui.Solid("Add PDFs");
        add.Clicked += async (_, _) => await Guard(AddFilesAsync);
        var filesRow = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 8 };
        filesRow.Add(add, 0);
        filesRow.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _files }, 1);
        var addRange = Ui.Outline("Add");
        var drop = Ui.Outline("Remove file");
        drop.FontSize = 13;
        addRange.Clicked += async (_, _) => await Guard(AddRangeAsync);
        drop.Clicked += async (_, _) => await Guard(RemoveFileAsync);
        _range.Completed += async (_, _) => await Guard(AddRangeAsync);
        _rangeRow.Add(_range, 0); _rangeRow.Add(addRange, 1); _rangeRow.Add(drop, 2);
        _pages = Thumbs(PageCell);
        _pages.EmptyView = new Label { Text = "Tap \"Add PDFs\" and choose your files. Then tap the pages you want, in the order you want them.", TextColor = Ui.Soft, FontSize = 16, HorizontalTextAlignment = TextAlignment.Center, Margin = 24 };
        _pickView.Padding = new Thickness(12, 8, 12, 0);
        _pickView.Add(filesRow, 0, 0); _pickView.Add(_rangeRow, 0, 1); _pickView.Add(_pages, 0, 2);

        // 2. the new PDF
        var picked = Thumbs(PickCell);
        picked.ItemsSource = _picks;
        var actions = new Grid { ColumnDefinitions = [new(), new(), new(), new()], ColumnSpacing = 6 };
        var labels = new (string Text, Action Do)[] { ("Earlier", () => Move(-1)), ("Later", () => Move(1)), ("Rotate", Rotate), ("Remove", Remove) };
        for (var i = 0; i < labels.Length; i++)
        {
            var (text, action) = labels[i];
            var button = Ui.Outline(text);
            button.FontSize = 13;
            button.Padding = new Thickness(2, 0);
            button.Clicked += (_, _) => { if (!_busy) action(); };
            actions.Add(button, i);
        }
        _newView.Padding = new Thickness(12, 8, 12, 0);
        _newView.Add(_newHint, 0, 0); _newView.Add(picked, 0, 1); _newView.Add(actions, 0, 2);

        _save.HeightRequest = 54;
        _save.FontAttributes = FontAttributes.Bold;
        _save.Margin = new Thickness(12, 8);
        _save.Clicked += async (_, _) => await Guard(SaveAsync);

        var page = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
        page.Add(top, 0, 0); page.Add(tabs, 0, 1); page.Add(_pickView, 0, 2); page.Add(_newView, 0, 2); page.Add(_save, 0, 3);
        page.Add(_working, 0, 2);
        Content = page;

        ShowTab(false);
        Refresh();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;
        await Guard(async () =>
        {
            foreach (var file in _firstFiles) await AddSourceAsync(file, Path.GetFileName(file));
        });
    }

    private static CollectionView Thumbs(Func<View> cell) => new()
    {
        ItemsLayout = new GridItemsLayout(3, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 8, VerticalItemSpacing = 8 },
        SelectionMode = SelectionMode.None,
        ItemTemplate = new DataTemplate(cell),
    };

    private static (Border Cell, Image Picture, Label Caption) Cell()
    {
        var picture = new Image { Aspect = Aspect.AspectFit, WidthRequest = 92, HeightRequest = 92, HorizontalOptions = LayoutOptions.Center };
        var caption = new Label { TextColor = Colors.White, FontSize = 12, HorizontalTextAlignment = TextAlignment.Center, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation };
        var cell = new Border
        {
            Content = new VerticalStackLayout { Spacing = 4, Children = { picture, caption } },
            HeightRequest = 140, Padding = 4, Stroke = Color.FromRgb(0x50, 0x50, 0x50), StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
        };
        cell.SetBinding(BackgroundColorProperty, "Back");
        caption.SetBinding(Label.TextProperty, "Caption");
        return (cell, picture, caption);
    }

    private View PageCell()
    {
        var (cell, picture, _) = Cell();
        picture.SetBinding(Image.SourceProperty, "Picture");
        cell.BindingContextChanged += (_, _) => { if (cell.BindingContext is PageItem p) _ = LoadPictureAsync(p); };
        cell.OnTap(() =>
        {
            if (!_busy && cell.BindingContext is PageItem p) AddPage(p);
            return Task.CompletedTask;
        });
        return cell;
    }

    private View PickCell()
    {
        var (cell, picture, _) = Cell();
        picture.SetBinding(Image.SourceProperty, "Page.Picture");
        picture.SetBinding(RotationProperty, "Turn");
        cell.BindingContextChanged += (_, _) => { if (cell.BindingContext is Pick p) _ = LoadPictureAsync(p.Page); };
        cell.OnTap(() =>
        {
            if (cell.BindingContext is Pick p) p.Selected = !p.Selected;
            return Task.CompletedTask;
        });
        return cell;
    }

    /// <summary>Draws a page's small picture once, off the screen's thread, and keeps it in the cache folder.</summary>
    private async Task LoadPictureAsync(PageItem page)
    {
        if (page.Picture is not null || page.Loading) return;
        page.Loading = true;
        await _render.WaitAsync();
        try
        {
            var source = page.Source;
            if (!_sources.Contains(source)) return;
            var png = Doc.TempFile(".png");
            await Task.Run(() =>
            {
                source.Bytes ??= File.ReadAllBytes(source.File);
                File.WriteAllBytes(png, PdfPageRasterizer.RenderPng(source.Bytes, page.Number, ThumbDpi, source.Password));
            });
            page.Picture = ImageSource.FromFile(png);
        }
        catch { /* a page that will not draw keeps its empty box */ }
        finally { _render.Release(); page.Loading = false; }
    }

    private void ShowTab(bool newPdf)
    {
        _pickView.IsVisible = !newPdf;
        _newView.IsVisible = newPdf;
        foreach (var (tab, on) in new[] { (_pickTab, !newPdf), (_newTab, newPdf) })
        {
            tab.BackgroundColor = on ? Colors.White : Colors.Transparent;
            tab.TextColor = on ? Colors.Black : Colors.White;
        }
    }

    private void Refresh()
    {
        for (var i = 0; i < _picks.Count; i++) _picks[i].Place = i + 1;
        foreach (var page in _sources.SelectMany(s => s.Pages))
        {
            var added = _picks.Count(p => p.Page == page);
            if (page.Added != added) page.Added = added;
        }
        _newTab.Text = $"2. Your new PDF ({_picks.Count})";
        _newHint.Text = _picks.Count == 0 ? "No pages yet. Go to \"Pick pages\" and tap the ones you want." : "Tap pages to select them, then move, rotate or remove.";
        _save.Text = _picks.Count == 0 ? "Save new PDF" : $"Save new PDF ({_picks.Count} page{(_picks.Count == 1 ? "" : "s")})";
        _save.IsEnabled = _picks.Count > 0;
        _save.Opacity = _picks.Count > 0 ? 1 : .4;
    }

    private async Task Guard(Func<Task> job)
    {
        if (_busy) return;
        _busy = true;
        try { await job(); }
        catch (Exception ex) { await DisplayAlertAsync("Multiple PDFs", ex.Message, "OK"); }
        finally { _busy = false; _working.IsRunning = false; }
    }

    // ------------------------------------------------------------------ files

    private async Task AddFilesAsync()
    {
        var picked = (await FilePicker.Default.PickMultipleAsync(new PickOptions { PickerTitle = "Choose PDFs", FileTypes = HomePage.PdfType }))?.OfType<FileResult>().ToList();
        if (picked is null) return;
        foreach (var file in picked)
        {
            _working.IsRunning = true;
            await AddSourceAsync(await Recent.CopyIn(file, remember: false), file.FileName);
        }
    }

    private async Task AddSourceAsync(string path, string name)
    {
        try
        {
            string? password = null;
            var count = 0;
            _working.IsRunning = true;
            if (await Task.Run(() => PdfInfoReader.NeedsPassword(path)))
            {
                var ask = $"\"{name}\" is protected. Type its owner password (the one that also lets you change the file) so its pages can be copied.";
                while (true)
                {
                    _working.IsRunning = false;
                    password = await Ask.TextAsync(this, "Protected PDF", ask, "Open", password: true);
                    if (password is null) return;
                    _working.IsRunning = true;
                    try { count = await Task.Run(() => PdfInfoReader.Read(path, password).PageCount); break; }
                    catch { ask = $"That password is not right for \"{name}\". Try again."; }
                }
            }
            else count = await Task.Run(() => PdfInfoReader.Read(path).PageCount);

            var source = new Source { File = path, Name = name, Password = password };
            for (var n = 1; n <= count; n++) source.Pages.Add(new PageItem { Source = source, Number = n });
            _sources.Add(source);
            Show(source);
        }
        catch (Exception ex) { await DisplayAlertAsync("Multiple PDFs", $"\"{name}\": {ex.Message}", "OK"); }
        finally { _working.IsRunning = false; }
    }

    private void Show(Source? source)
    {
        _current = source;
        _files.Children.Clear();
        foreach (var file in _sources)
        {
            var on = file == source;
            var chip = Ui.Outline($"{Path.GetFileNameWithoutExtension(file.Name)} ({file.Pages.Count})");
            chip.MaximumWidthRequest = 220;
            chip.FontSize = 13;
            chip.LineBreakMode = LineBreakMode.MiddleTruncation;
            if (on) { chip.BackgroundColor = Colors.White; chip.TextColor = Colors.Black; }
            chip.Clicked += (_, _) => Show(file);
            _files.Children.Add(chip);
        }
        _rangeRow.IsVisible = source is not null;
        if (_pages.ItemsSource != source?.Pages) _pages.ItemsSource = source?.Pages;
        Refresh();
    }

    private async Task RemoveFileAsync()
    {
        if (_current is not { } source) return;
        var used = _picks.Count(p => p.Page.Source == source);
        if (used > 0 && !await DisplayAlertAsync("Remove file", $"{used} page(s) from \"{source.Name}\" will also be taken out of your new PDF.", "Remove", "Cancel")) return;
        foreach (var pick in _picks.Where(p => p.Page.Source == source).ToList()) _picks.Remove(pick);
        _sources.Remove(source);
        Show(_sources.LastOrDefault());
    }

    // ------------------------------------------------------------------ pages

    private void AddPage(PageItem page)
    {
        _picks.Add(new Pick { Page = page });
        _saved = false;
        Refresh();
    }

    private async Task AddRangeAsync()
    {
        if (_current is not { } source) return;
        if (string.IsNullOrWhiteSpace(_range.Text))
        {
            await DisplayAlertAsync("Multiple PDFs", "Type the page numbers first, for example 3-5, 9.", "OK");
            return;
        }
        var numbers = Doc.ParsePages(_range.Text, source.Pages.Count);
        foreach (var n in numbers) _picks.Add(new Pick { Page = source.Pages[n - 1] });
        _saved = _picks.Count == 0;
        _range.Text = "";
        Ui.HideKeyboard();
        Refresh();
    }

    private bool AnySelected()
    {
        if (_picks.Any(p => p.Selected)) return true;
        _newHint.Text = "Tap a page first to select it.";
        return false;
    }

    private void Move(int by)
    {
        if (!AnySelected()) return;
        var chosen = _picks.Where(p => p.Selected).ToList();
        if (by > 0) chosen.Reverse();
        foreach (var pick in chosen)
        {
            var from = _picks.IndexOf(pick);
            var to = from + by;
            if (to < 0 || to >= _picks.Count || _picks[to].Selected) continue;
            _picks.Move(from, to);
        }
        _saved = false;
        Refresh();
    }

    private void Rotate()
    {
        if (!AnySelected()) return;
        foreach (var pick in _picks.Where(p => p.Selected)) pick.Turn = (pick.Turn + 90) % 360;
        _saved = false;
    }

    private void Remove()
    {
        if (!AnySelected()) return;
        foreach (var pick in _picks.Where(p => p.Selected).ToList()) _picks.Remove(pick);
        _saved = _picks.Count == 0;
        Refresh();
    }

    // ------------------------------------------------------------------ save

    private async Task SaveAsync()
    {
        if (_picks.Count == 0) return;
        var items = _picks.Select(p => new PageSelection(p.Page.Source.File, p.Page.Number, (int)p.Turn, p.Page.Source.Password)).ToList();
        var name = string.Join("+", _picks.Select(p => p.Page.Source).Distinct().Select(s => Path.GetFileNameWithoutExtension(s.Name)));
        name = string.Join("_", name.Split([.. Path.GetInvalidFileNameChars(), '|']));
        if (name.Length > 80) name = name[..80];
        var output = await Recent.NewFile(name + ".pdf", add: false);
        _working.IsRunning = true;
        await Task.Run(() => PdfPageOps.BuildFromSelection(items, output));
        _working.IsRunning = false;
        _saved = true;
        Recent.Add(output);
        await Navigation.PushAsync(new ViewerPage(output));
    }

    // ------------------------------------------------------------------ leaving

    private async Task LeaveAsync()
    {
        if (_busy) return;
        if (!_saved && !await DisplayAlertAsync("Leave?", "Your new PDF has not been saved.", "Leave", "Stay")) return;
        await Navigation.PopAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = LeaveAsync();
        return true;
    }
}
