using iText.Kernel.Pdf;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>All tools for the open PDF, as a list of buttons. Each change can be undone in the viewer.</summary>
public sealed class ToolsPage : ContentPage
{
    private readonly Doc _doc;
    private readonly int _pages;
    private readonly VerticalStackLayout _list = new() { Padding = 16, Spacing = 8 };
    public bool Changed { get; private set; }

    public ToolsPage(Doc doc, int pageCount)
    {
        _doc = doc;
        _pages = pageCount;
        Title = "Tools";
        BackgroundColor = Colors.Black;
        Content = new ScrollView { Content = _list };

        Section("Organize Pages");
        Tool("Rotate pages", Rotate);
        Tool("Delete pages", Delete);
        Tool("Move pages (new order)", Reorder);
        Tool("Insert a blank page", InsertBlank);
        Tool("Extract pages to a new PDF", Extract);
        Tool("Split into several PDFs", Split);
        Section("Combine");
        Tool("Add another PDF at the end", AddPdf);
        Section("Edit");
        Tool("Watermark", Watermark);
        Tool("Header, footer and page numbers", HeaderFooter);
        Tool("Add text on a page", AddText);
        Section("Comment");
        Tool("Add a note to a page", AddNote);
        Tool("List comments", ListComments);
        Tool("Flatten comments", () => Apply("Comments flattened.", (i, o, p) => PdfAnnotationOps.Flatten(i, o, p)));
        Section("Fill Forms");
        Tool("Fill form fields", FillForms);
        Tool("Flatten form", () => Apply("Form flattened: fields are now plain text.", (i, o, p) => PdfFormOps.Flatten(i, o, p)));
        Section("Redact");
        Tool("Redact words (search and remove)", RedactWords);
        Section("Protect");
        Tool("Add a password", AddPassword);
        Tool("Remove the password", RemovePassword);
        Tool("Remove hidden information", HiddenInfo);
        Section("Export");
        Tool("Pages as pictures (JPG)", ExportImages);
        Tool("Text only (TXT)", ExportText);
        Tool("Smaller file (optimise)", () => Apply("Optimised. Use Info to see the new size.", (i, o, p) => PdfExportOps.Optimize(i, o, p)));
        Section("Sign");
        var dsc = new Button { Text = "Multi-Sign (DSC)", Opacity = 0.4, CornerRadius = 0, BackgroundColor = Colors.Black, TextColor = Colors.White, BorderColor = Colors.White, BorderWidth = 1 };
        dsc.Clicked += async (_, _) => await HomePage.ShowDscMessage(this);
        _list.Children.Add(dsc);
    }

    private void Section(string name) =>
        _list.Children.Add(new Label { Text = name, TextColor = Colors.White, FontSize = 18, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 14, 0, 2) });

    private void Tool(string name, Func<Task> action)
    {
        var b = new Button { Text = name, CornerRadius = 0, BackgroundColor = Colors.Black, TextColor = Colors.White, BorderColor = Colors.White, BorderWidth = 1 };
        b.Clicked += async (_, _) =>
        {
            try { await action(); }
            catch (Exception ex) { await DisplayAlertAsync(name, ex.Message, "OK"); }
        };
        _list.Children.Add(b);
    }

    private async Task Apply(string done, Action<string, string, string?> change, string? newPassword = null, bool changesPassword = false)
    {
        await _doc.ApplyAsync(change, newPassword, changesPassword);
        Changed = true;
        await DisplayAlertAsync("Done", done + " Undo is in the viewer.", "OK");
    }

    private Task<string?> PagesQuestion(string title, string hint = "Pages, for example 1-3, 5. Leave empty for all pages.") =>
        Ask.TextAsync(this, title, hint, "Next");

    private static async Task SharePdfs(string title, IEnumerable<string> files, string type = "application/pdf")
    {
        var list = files.Select(f => new ShareFile(f, type)).ToList();
        if (list.Count == 1) await Share.Default.RequestAsync(new ShareFileRequest(title, list[0]));
        else await Share.Default.RequestAsync(new ShareMultipleFilesRequest(title, list));
    }

    private async Task Rotate()
    {
        var pages = await PagesQuestion("Rotate pages");
        if (pages is null) return;
        var list = Doc.ParsePages(pages, _pages);
        var turn = await DisplayActionSheetAsync("Turn the pages", "Cancel", null, "Right (90)", "Upside down (180)", "Left (270)");
        var degrees = turn switch { "Right (90)" => 90, "Upside down (180)" => 180, "Left (270)" => 270, _ => 0 };
        if (degrees == 0) return;
        await Apply("Pages turned.", (i, o, p) => PdfPageOps.RotatePages(i, o, list, degrees, p));
    }

    private async Task Delete()
    {
        var pages = await Ask.TextAsync(this, "Delete pages", "Which pages? For example 2, 4-6.", "Delete");
        if (string.IsNullOrWhiteSpace(pages)) return;
        var list = Doc.ParsePages(pages, _pages);
        if (list.Count >= _pages) throw new InvalidOperationException("A PDF needs at least one page.");
        await Apply($"{list.Count} page(s) deleted.", (i, o, p) => PdfPageOps.DeletePages(i, o, list, p));
    }

    private async Task Reorder()
    {
        var order = await Ask.TextAsync(this, "Move pages", $"Type every page in the new order, for example {string.Join(", ", Enumerable.Range(1, _pages).Reverse().Take(6))}.", "Move");
        if (string.IsNullOrWhiteSpace(order)) return;
        var list = Doc.ParsePages(order, _pages);
        if (list.Count != _pages) throw new FormatException($"Type all {_pages} pages once each.");
        await Apply("Pages moved.", (i, o, p) => PdfPageOps.ReorderPages(i, o, list, p));
    }

    private async Task InsertBlank()
    {
        var after = await Ask.TextAsync(this, "Insert a blank page", $"After which page? 0 puts it first, {_pages} puts it last.", "Insert");
        if (!int.TryParse(after, out var n) || n < 0 || n > _pages) return;
        await Apply("Blank page inserted.", (i, o, p) => PdfPageOps.InsertBlankPage(i, o, n, p));
    }

    private async Task Extract()
    {
        var pages = await Ask.TextAsync(this, "Extract pages", "Which pages go into the new PDF? For example 1-3, 5.", "Extract");
        if (string.IsNullOrWhiteSpace(pages)) return;
        var list = Doc.ParsePages(pages, _pages);
        var output = Doc.TempFile();
        await Task.Run(() => PdfPageOps.ExtractPages(_doc.Path, output, list, _doc.Password));
        await SharePdfs("Extracted pages", [output]);
    }

    private async Task Split()
    {
        var n = await Ask.TextAsync(this, "Split", "How many pages in each new PDF?", "Split");
        if (!int.TryParse(n, out var each) || each < 1) return;
        var folder = Path.Combine(FileSystem.CacheDirectory, "split-" + DateTime.Now.ToString("HHmmss"));
        Directory.CreateDirectory(folder);
        var files = await Task.Run(() => PdfPageOps.Split(_doc.Path, folder, each, _doc.Password));
        await SharePdfs($"{files.Count} PDFs", files);
    }

    private async Task AddPdf()
    {
        var picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose the PDF to add", FileTypes = HomePage.PdfType });
        if (picked is null) return;
        var other = Doc.TempFile();
        await using (var s = await picked.OpenReadAsync()) await using (var d = File.Create(other)) await s.CopyToAsync(d);
        string? otherPassword = null;
        if (PdfInfoReader.NeedsPassword(other))
            otherPassword = await Ask.TextAsync(this, "Password", "The added PDF is protected. Type its password.", "OK", password: true);
        await Apply("PDF added at the end.", (i, o, p) => PdfPageOps.InsertPages(i, o, other, _pages, p, otherPassword));
    }

    private async Task Watermark()
    {
        var text = await Ask.TextAsync(this, "Watermark", "Text across every page, for example COPY or DRAFT.", "Add");
        if (string.IsNullOrWhiteSpace(text)) return;
        await Apply("Watermark added.", (i, o, p) => PdfContentOps.AddWatermark(i, o, text, password: p));
    }

    private async Task HeaderFooter()
    {
        var header = await Ask.TextAsync(this, "Header", "Text at the top of every page (leave empty for none).", "Next");
        if (header is null) return;
        var footer = await Ask.TextAsync(this, "Footer", "Text at the bottom of every page (leave empty for none).", "Next");
        if (footer is null) return;
        var numbers = await DisplayAlertAsync("Page numbers", "Add page numbers too?", "Yes", "No");
        await Apply("Added.", (i, o, p) => PdfContentOps.AddHeaderFooter(i, o, NullIfEmpty(header), NullIfEmpty(footer), numbers, p));
    }

    private async Task AddText()
    {
        var page = await Ask.TextAsync(this, "Add text", "On which page?", "Next");
        if (!int.TryParse(page, out var n) || n < 1 || n > _pages) return;
        var text = await Ask.TextAsync(this, "Add text", "The text to add.", "Next");
        if (string.IsNullOrWhiteSpace(text)) return;
        var where = await DisplayActionSheetAsync("Where on the page?", "Cancel", null, "Top", "Middle", "Bottom");
        if (where is null or "Cancel") return;
        var (w, h) = PageSize(n);
        var y = where switch { "Top" => h - 60, "Middle" => h / 2, _ => 40f };
        await Apply("Text added.", (i, o, p) => PdfContentOps.AddText(i, o, n, 40, y, text, 12f, p));
    }

    private async Task AddNote()
    {
        var page = await Ask.TextAsync(this, "Add a note", "On which page?", "Next");
        if (!int.TryParse(page, out var n) || n < 1 || n > _pages) return;
        var text = await Ask.TextAsync(this, "Add a note", "The note text.", "Add");
        if (string.IsNullOrWhiteSpace(text)) return;
        var (w, h) = PageSize(n);
        var spec = new AnnotationSpec { Kind = AnnotationKind.Note, PageNumber = n, Left = w - 60, Bottom = h - 60, Width = 24, Height = 24, Text = text, Author = "PB&J Studio" };
        await Apply("Note added.", (i, o, p) => PdfAnnotationOps.Add(i, o, [spec], p));
    }

    private async Task ListComments()
    {
        var all = await Task.Run(() => PdfAnnotationOps.List(_doc.Path, _doc.Password));
        await DisplayAlertAsync("Comments", all.Count == 0 ? "No comments." :
            string.Join("\n", all.Take(30).Select(a => $"Page {a.PageNumber}: {a.Kind} {a.Author} {a.Text}".Trim())), "OK");
    }

    private async Task FillForms()
    {
        var fields = await Task.Run(() => PdfFormOps.ReadFields(_doc.Path, _doc.Password));
        var editable = fields.Where(f => !f.IsReadOnly && !string.IsNullOrEmpty(f.Name)).ToList();
        if (editable.Count == 0) { await DisplayAlertAsync("Fill Forms", "This PDF has no form fields.", "OK"); return; }
        var values = new Dictionary<string, string>();
        foreach (var f in editable)
        {
            var hint = f.Options.Count > 0 ? $"Choices: {string.Join(", ", f.Options)}" : $"{f.FieldType} on page {f.PageNumber}";
            var v = await Ask.TextAsync(this, f.Name, $"{hint}\nNow: {f.Value}\n(Cancel stops; Next keeps typing.)", "Next");
            if (v is null) break;
            if (v.Length > 0) values[f.Name] = v;
        }
        if (values.Count == 0) return;
        await Apply($"{values.Count} field(s) filled.", (i, o, p) => PdfFormOps.Fill(i, o, values, p));
    }

    private async Task RedactWords()
    {
        var text = await Ask.TextAsync(this, "Redact", "Word or number to remove everywhere (for example a PAN or account number).", "Find");
        if (string.IsNullOrWhiteSpace(text)) return;
        var hits = await Task.Run(() => PdfTextSearch.Search(_doc.Path, text, password: _doc.Password));
        if (hits.Count == 0) { await DisplayAlertAsync("Redact", $"\"{text}\" was not found.", "OK"); return; }
        var ok = await DisplayAlertAsync("Redact", $"Found {hits.Count} time(s). Remove them for good? The text is deleted, not just covered.", "Remove", "Cancel");
        if (!ok) return;
        var areas = hits.Select(h => new RedactArea(h.PageNumber, h.Left - 1, h.Bottom - 1, h.Width + 2, h.Height + 2)).ToList();
        await Apply($"{hits.Count} place(s) redacted.", (i, o, p) => PdfContentOps.Redact(i, o, areas, p));
    }

    private async Task AddPassword()
    {
        var pw = await Ask.TextAsync(this, "Add a password", "Password needed to open the PDF (AES-256).", "Next", password: true);
        if (string.IsNullOrEmpty(pw)) return;
        var again = await Ask.TextAsync(this, "Add a password", "Type the same password again.", "Protect", password: true);
        if (again != pw) { await DisplayAlertAsync("Add a password", "The two passwords are not the same.", "OK"); return; }
        await Apply("Password added. Share or save the PDF to keep it.", (i, o, p) => PdfSecurityOps.Encrypt(i, o, pw, null, true, true, true, p), pw, true);
    }

    private async Task RemovePassword()
    {
        if (!PdfInfoReader.IsEncrypted(_doc.Path)) { await DisplayAlertAsync("Remove the password", "This PDF has no password.", "OK"); return; }
        var confirm = await Ask.TextAsync(this, "Remove the password", "Only for a PDF you own. Type REMOVE PASSWORD to confirm.", "Remove");
        if (confirm?.Trim() != "REMOVE PASSWORD") return;
        var pw = _doc.Password ?? await Ask.TextAsync(this, "Owner password", "Type the PDF's password.", "OK", password: true);
        if (string.IsNullOrEmpty(pw)) return;
        await Apply("Password removed.", (i, o, _) => PdfSecurityOps.Decrypt(i, o, pw), null, true);
    }

    private async Task HiddenInfo()
    {
        var r = await Task.Run(() => PdfSanitizeOps.FindHiddenInfo(_doc.Path, _doc.Password));
        var lines = r.InfoFields.Select(kv => $"{kv.Key}: {kv.Value}").Concat(r.CommentAuthors.Select(kv => $"Comments by {kv.Key}: {kv.Value}"))
            .Concat(r.Attachments.Select(a => "Attachment: " + a)).ToList();
        if (r.HasXmpMetadata) lines.Add("Extra properties (XMP)");
        if (lines.Count == 0) { await DisplayAlertAsync("Hidden information", "Nothing found.", "OK"); return; }
        var go = await DisplayAlertAsync("Hidden information", string.Join("\n", lines.Take(20)) + "\n\nRemove it?", "Remove", "Keep");
        if (go) await Apply("Hidden information removed.", (i, o, p) => PdfSanitizeOps.RemoveHiddenInfo(i, o, p));
    }

    private async Task ExportImages()
    {
        var pages = await PagesQuestion("Pages as pictures");
        if (pages is null) return;
        var list = Doc.ParsePages(pages, _pages);
        var folder = Path.Combine(FileSystem.CacheDirectory, "images-" + DateTime.Now.ToString("HHmmss"));
        Directory.CreateDirectory(folder);
        var files = await Task.Run(() => PdfExportOps.ExportImages(_doc.Path, folder, "jpg", 150, list, _doc.Password));
        await SharePdfs("Pages", files, "image/jpeg");
    }

    private async Task ExportText()
    {
        var output = Doc.TempFile(".txt");
        await Task.Run(() => PdfExportOps.ExportText(_doc.Path, output, _doc.Password));
        await SharePdfs("Text", [output], "text/plain");
    }

    private (float Width, float Height) PageSize(int page)
    {
        var props = new ReaderProperties();
        if (_doc.Password is not null) props.SetPassword(System.Text.Encoding.UTF8.GetBytes(_doc.Password));
        using var pdf = new PdfDocument(new PdfReader(_doc.Path, props));
        var r = pdf.GetPage(page).GetPageSize();
        return (r.GetWidth(), r.GetHeight());
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
