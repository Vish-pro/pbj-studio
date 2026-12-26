using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>What each tool button does. Changes go through Doc (undo) and the viewer redraws at once.</summary>
public sealed class ToolActions
{
    private readonly Page _owner;
    private readonly Doc _doc;
    private readonly Func<int> _pageCountOf;
    private readonly Func<string, Task> _changed;
    private int _pages => _pageCountOf();

    public ToolActions(Page owner, Doc doc, Func<int> pageCount, Func<string, Task> changed)
    {
        _owner = owner; _doc = doc; _pageCountOf = pageCount; _changed = changed;
    }

    public async Task Apply(string done, Action<string, string, string?> change, string? newPassword = null, bool changesPassword = false)
    {
        await _doc.ApplyAsync(change, newPassword, changesPassword);
        await _changed(done);
    }

    private Task<string?> PagesQuestion(string title, string hint = "Pages, for example 1-3, 5. Leave empty for all pages.") =>
        Ask.TextAsync(_owner, title, hint, "Next");

    private static async Task SharePdfs(string title, IEnumerable<string> files, string type = "application/pdf")
    {
        var list = files.Select(f => new ShareFile(f, type)).ToList();
        if (list.Count == 1) await Share.Default.RequestAsync(new ShareFileRequest(title, list[0]));
        else await Share.Default.RequestAsync(new ShareMultipleFilesRequest(title, list));
    }

    // ---- Organize on the selected pages (bottom bar) ----

    public Task RotateSelected(IReadOnlyList<int> pages, int degrees) =>
        Apply("Turned.", (i, o, p) => PdfPageOps.RotatePages(i, o, pages, degrees, p));

    public async Task DeleteSelected(IReadOnlyList<int> pages)
    {
        if (pages.Count >= _pages) throw new InvalidOperationException("A PDF needs at least one page. Keep one page unselected.");
        if (!await _owner.DisplayAlertAsync("Delete", $"Delete {pages.Count} page(s)?", "Delete", "Cancel")) return;
        await Apply($"{pages.Count} page(s) deleted.", (i, o, p) => PdfPageOps.DeletePages(i, o, pages, p));
    }

    public async Task ExtractSelected(IReadOnlyList<int> pages)
    {
        var output = Doc.TempFile();
        await Task.Run(() => PdfPageOps.ExtractPages(_doc.Path, output, pages, _doc.Password));
        await SharePdfs("Extracted pages", [output]);
    }

    /// <summary>Moves one page so it comes before another (page count + 1 = last).</summary>
    public Task MovePage(int page, int before)
    {
        var order = Enumerable.Range(1, _pages).ToList();
        order.Remove(page);
        order.Insert(before > page ? before - 2 : before - 1, page);
        return Apply($"Page {page} moved.", (i, o, p) => PdfPageOps.ReorderPages(i, o, order, p));
    }

    public Task InsertBlankAfter(int page) =>
        Apply("Blank page added.", (i, o, p) => PdfPageOps.InsertBlankPage(i, o, page, p));

    public async Task Split()
    {
        var n = await Ask.TextAsync(_owner, "Split", "How many pages in each new PDF?", "Split");
        if (!int.TryParse(n, out var each) || each < 1) return;
        var folder = Path.Combine(FileSystem.CacheDirectory, "split-" + DateTime.Now.ToString("HHmmss"));
        Directory.CreateDirectory(folder);
        var files = await Task.Run(() => PdfPageOps.Split(_doc.Path, folder, each, _doc.Password));
        await SharePdfs($"{files.Count} PDFs", files);
    }

    public async Task AddPdf()
    {
        var picked = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose the PDF to add", FileTypes = HomePage.PdfType });
        if (picked is null) return;
        var other = Doc.TempFile();
        await using (var s = await picked.OpenReadAsync()) await using (var d = File.Create(other)) await s.CopyToAsync(d);
        string? otherPassword = null;
        if (PdfInfoReader.NeedsPassword(other))
            otherPassword = await Ask.TextAsync(_owner, "Password", "The added PDF is protected. Type its password.", "OK", password: true);
        await Apply("PDF added at the end.", (i, o, p) => PdfPageOps.InsertPages(i, o, other, _pages, p, otherPassword));
    }

    public async Task Watermark()
    {
        var text = await Ask.TextAsync(_owner, "Watermark", "Text across every page, for example COPY or DRAFT.", "Add");
        if (string.IsNullOrWhiteSpace(text)) return;
        await Apply("Watermark added.", (i, o, p) => PdfContentOps.AddWatermark(i, o, text, password: p));
    }

    public async Task Header()
    {
        var text = await Ask.TextAsync(_owner, "Header", "Text at the top of every page.", "Add");
        if (string.IsNullOrWhiteSpace(text)) return;
        await Apply("Header added.", (i, o, p) => PdfContentOps.AddHeaderFooter(i, o, text, null, false, p));
    }

    public async Task Footer()
    {
        var text = await Ask.TextAsync(_owner, "Footer", "Text at the bottom of every page.", "Add");
        if (string.IsNullOrWhiteSpace(text)) return;
        await Apply("Footer added.", (i, o, p) => PdfContentOps.AddHeaderFooter(i, o, null, text, false, p));
    }

    public async Task PageNumbers()
    {
        if (!await _owner.DisplayAlertAsync("Page numbers", "Add page numbers at the bottom of every page?", "Add", "Cancel")) return;
        await Apply("Page numbers added.", (i, o, p) => PdfContentOps.AddHeaderFooter(i, o, null, null, true, p));
    }

    /// <summary>Highlight, underline or strike out the selected lines of text (one comment per line).</summary>
    public Task MarkText(int page, IReadOnlyList<System.Drawing.RectangleF> lines, AnnotationKind kind, Color color, string label)
    {
        var specs = lines.Select(l => new AnnotationSpec { Kind = kind, PageNumber = page, Left = l.X, Bottom = l.Y, Width = l.Width, Height = l.Height, Author = "PB&J Studio", ColorR = color.Red, ColorG = color.Green, ColorB = color.Blue }).ToList();
        return Apply(label, (i, o, p) => PdfAnnotationOps.Add(i, o, specs, p));
    }

    public Task AddInk(int page, IReadOnlyList<System.Drawing.PointF> points, Color color, float width)
    {
        var spec = new AnnotationSpec { Kind = AnnotationKind.Ink, PageNumber = page, InkPoints = [points.Select(q => new AnnotationPoint(q.X, q.Y)).ToList()], LineWidth = width, Author = "PB&J Studio", ColorR = color.Red, ColorG = color.Green, ColorB = color.Blue };
        return Apply("", (i, o, p) => PdfAnnotationOps.Add(i, o, [spec], p));
    }

    public Task RemoveComment(AnnotationInfo c) =>
        Apply("Comment deleted.", (i, o, p) => PdfAnnotationOps.Remove(i, o, c.PageNumber, c.IndexOnPage, p));

    public Task Redact(IReadOnlyList<RedactArea> areas) =>
        Apply("Redacted. The text underneath is gone.", (i, o, p) => PdfContentOps.Redact(i, o, areas, p));

    public async Task NoteAt(int page, float left, float bottom, float width, float height, AnnotationKind kind = AnnotationKind.Note)
    {
        var text = await Ask.TextAsync(_owner, kind == AnnotationKind.Note ? $"Note on page {page}" : $"Box on page {page}", "Comment text.", "Add");
        if (text is null || (kind == AnnotationKind.Note && text.Length == 0)) return;
        var spec = new AnnotationSpec { Kind = kind, PageNumber = page, Left = left, Bottom = bottom, Width = Math.Max(width, 20), Height = Math.Max(height, 20), Text = text, Author = "PB&J Studio" };
        await Apply(kind == AnnotationKind.Note ? "Note added." : "Box added.", (i, o, p) => PdfAnnotationOps.Add(i, o, [spec], p));
    }

    /// <summary>Writes text where the user tapped (the tap is the top-left of the text).</summary>
    public async Task AddTextAt(int page, float x, float y)
    {
        var text = await Ask.TextAsync(_owner, "Add text", "Type the text to put here.", "Add");
        if (string.IsNullOrWhiteSpace(text)) return;
        await Apply("Text added.", (i, o, p) => PdfContentOps.AddText(i, o, page, x, y - 10, text, 12f, p));
    }

    public async Task FillForms()
    {
        var fields = await Task.Run(() => PdfFormOps.ReadFields(_doc.Path, _doc.Password));
        var editable = fields.Where(f => !f.IsReadOnly && !string.IsNullOrEmpty(f.Name)).ToList();
        if (editable.Count == 0) { await _owner.DisplayAlertAsync("Fill Forms", "This PDF has no form fields.", "OK"); return; }
        var values = new Dictionary<string, string>();
        foreach (var f in editable)
        {
            var hint = f.Options.Count > 0 ? $"Choices: {string.Join(", ", f.Options)}" : $"{f.FieldType} on page {f.PageNumber}";
            var v = await Ask.TextAsync(_owner, f.Name, $"{hint}\nNow: {f.Value}\n(Cancel stops; Next keeps typing.)", "Next");
            if (v is null) break;
            if (v.Length > 0) values[f.Name] = v;
        }
        if (values.Count == 0) return;
        await Apply($"{values.Count} field(s) filled.", (i, o, p) => PdfFormOps.Fill(i, o, values, p));
    }

    public async Task RedactWords()
    {
        var text = await Ask.TextAsync(_owner, "Redact", "Word or number to remove everywhere (for example a PAN or account number).", "Find");
        if (string.IsNullOrWhiteSpace(text)) return;
        var hits = await Task.Run(() => PdfTextSearch.Search(_doc.Path, text, password: _doc.Password));
        if (hits.Count == 0) { await _owner.DisplayAlertAsync("Redact", $"\"{text}\" was not found.", "OK"); return; }
        var ok = await _owner.DisplayAlertAsync("Redact", $"Found {hits.Count} time(s). Remove them for good? The text is deleted, not just covered.", "Remove", "Cancel");
        if (!ok) return;
        var areas = hits.Select(h => new RedactArea(h.PageNumber, h.Left - 1, h.Bottom - 1, h.Width + 2, h.Height + 2)).ToList();
        await Apply($"{hits.Count} place(s) redacted.", (i, o, p) => PdfContentOps.Redact(i, o, areas, p));
    }

    public async Task AddPassword()
    {
        var pw = await Ask.TextAsync(_owner, "Add a password", "Password needed to open the PDF (AES-256).", "Next", password: true);
        if (string.IsNullOrEmpty(pw)) return;
        var again = await Ask.TextAsync(_owner, "Add a password", "Type the same password again.", "Protect", password: true);
        if (again != pw) { await _owner.DisplayAlertAsync("Add a password", "The two passwords are not the same.", "OK"); return; }
        await Apply("Password added. Share or save the PDF to keep it.", (i, o, p) => PdfSecurityOps.Encrypt(i, o, pw, null, true, true, true, p), pw, true);
    }

    public async Task RemovePassword()
    {
        if (!PdfInfoReader.IsEncrypted(_doc.Path)) { await _owner.DisplayAlertAsync("Remove the password", "This PDF has no password.", "OK"); return; }
        var confirm = await Ask.TextAsync(_owner, "Remove the password", "Only for a PDF you own. Type REMOVE PASSWORD to confirm.", "Remove");
        if (confirm?.Trim() != "REMOVE PASSWORD") return;
        var pw = _doc.Password ?? await Ask.TextAsync(_owner, "Owner password", "Type the PDF's password.", "OK", password: true);
        if (string.IsNullOrEmpty(pw)) return;
        await Apply("Password removed.", (i, o, _) => PdfSecurityOps.Decrypt(i, o, pw), null, true);
    }

    public async Task LimitUse()
    {
        if (PdfInfoReader.IsEncrypted(_doc.Path)) { await _owner.DisplayAlertAsync("Limit use", "This PDF already has a password. Remove it first (Unlock).", "OK"); return; }
        const string print = "Block printing", copy = "Block copying text", edit = "Block editing", all = "Block all three";
        var choice = await _owner.DisplayActionSheetAsync("The PDF still opens without a password", "Cancel", null, print, copy, edit, all);
        if (choice is not (print or copy or edit or all)) return;
        var pw = await Ask.TextAsync(_owner, "Owner password", "Needed later to lift the limit. Keep it safe.", "Next", password: true);
        if (string.IsNullOrEmpty(pw)) return;
        var again = await Ask.TextAsync(_owner, "Owner password", "Type the same password again.", "OK", password: true);
        if (again != pw) { await _owner.DisplayAlertAsync("Limit use", "The two passwords are not the same.", "OK"); return; }
        await Apply("Limit added. Share or save the PDF to keep it.", (i, o, p) =>
            PdfSecurityOps.Encrypt(i, o, null, pw, choice != print && choice != all, choice != copy && choice != all, choice != edit && choice != all, p), pw, true);
    }

    public async Task HiddenInfo()
    {
        var r = await Task.Run(() => PdfSanitizeOps.FindHiddenInfo(_doc.Path, _doc.Password));
        var lines = r.InfoFields.Select(kv => $"{kv.Key}: {kv.Value}").Concat(r.CommentAuthors.Select(kv => $"Comments by {kv.Key}: {kv.Value}"))
            .Concat(r.Attachments.Select(a => "Attachment: " + a)).ToList();
        if (r.HasXmpMetadata) lines.Add("Extra properties (XMP)");
        if (lines.Count == 0) { await _owner.DisplayAlertAsync("Hidden information", "Nothing found.", "OK"); return; }
        var go = await _owner.DisplayAlertAsync("Hidden information", string.Join("\n", lines.Take(20)) + "\n\nRemove it?", "Remove", "Keep");
        if (go) await Apply("Hidden information removed.", (i, o, p) => PdfSanitizeOps.RemoveHiddenInfo(i, o, p));
    }

    public async Task ExportImages()
    {
        var pages = await PagesQuestion("Pages as pictures");
        if (pages is null) return;
        var list = Doc.ParsePages(pages, _pages);
        var folder = Path.Combine(FileSystem.CacheDirectory, "images-" + DateTime.Now.ToString("HHmmss"));
        Directory.CreateDirectory(folder);
        var files = await Task.Run(() => PdfExportOps.ExportImages(_doc.Path, folder, "jpg", 150, list, _doc.Password));
        await SharePdfs("Pages", files, "image/jpeg");
    }

    public async Task ExportText()
    {
        var output = Doc.TempFile(".txt");
        await Task.Run(() => PdfExportOps.ExportText(_doc.Path, output, _doc.Password));
        await SharePdfs("Text", [output], "text/plain");
    }
}
