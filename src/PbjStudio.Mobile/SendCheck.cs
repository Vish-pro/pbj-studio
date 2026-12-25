using System.Globalization;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>What the phone can usefully suggest or fix for a PDF.</summary>
public static class SendCheck
{
    /// <summary>Actions that rewrite the file, and so would break an existing signature.</summary>
    internal static bool Rewrites(string actionId) => actionId is SuggestionActions.RemovePasswordCopy or SuggestionActions.ReduceSize
        or SuggestionActions.RemoveHiddenInfo or SuggestionActions.StraightenPages or SuggestionActions.SaveCleanCopy
        or SuggestionActions.FillForm or SuggestionActions.AddPageNumbers;

    /// <summary>Findings for a suggestion bar on the phone, highest priority first. Never throws.</summary>
    public static Task<List<DocumentFinding>> Suggestions(string path, string? password) => Task.Run(() =>
    {
        try
        {
            var analysis = DocumentAdvisor.Inspect(path, password);
            return DocumentAdvisor.BuildFindings(analysis, new AdvisorOptions())
                .Where(f => f.ActionId is not (SuggestionActions.SignAtSpots or SuggestionActions.SendCheck))
                .Where(f => analysis.SignatureCount == 0 || !Rewrites(f.ActionId))
                .ToList();
        }
        catch
        {
            return new List<DocumentFinding>();
        }
    });
}

/// <summary>"Send check": what to look at before a PDF is emailed or uploaded.</summary>
public sealed class SendCheckPage : ContentPage
{
    private enum Mark { Ok, Info, Warning, Problem }

    private sealed record Line(Mark Mark, string Text, string ActionId = "", string ActionLabel = "", bool ShowSignatures = false);

    private readonly string _path;
    private readonly string? _password;
    private readonly Func<string, Task> _fix;
    private readonly VerticalStackLayout _list = new() { Padding = new Thickness(14, 14, 14, 32), Spacing = 10 };
    private bool _loaded, _leaving;

    /// <summary><paramref name="fix"/> gets a <see cref="SuggestionActions"/> id, after this page has closed.</summary>
    public SendCheckPage(string path, string? password, Func<string, Task> fix)
    {
        _path = path;
        _password = password;
        _fix = fix;
        Title = "Send check";
        BackgroundColor = Colors.Black;
        SafeAreaEdges = SafeAreaEdges.All;
        Shell.SetNavBarIsVisible(this, false);

        var root = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        root.Add(ReportUi.TopBar(this, "Send check"), 0, 0);
        root.Add(new ScrollView { Content = _list }, 0, 1);
        Content = root;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _leaving = false;
        if (_loaded) return;
        _loaded = true;
        try
        {
            _list.Children.Add(new ActivityIndicator { Color = Colors.White, IsRunning = true, WidthRequest = 36, HeightRequest = 36, HorizontalOptions = LayoutOptions.Center });
            _list.Children.Add(ReportUi.Text("Checking the file...", color: Ui.Soft));
            var lines = await Task.Run(Build);
            Show(lines);
        }
        catch (Exception ex)
        {
            _list.Children.Clear();
            _list.Children.Add(ReportUi.Text("The file could not be checked: " + ex.Message));
        }
    }

    private List<Line> Build()
    {
        var analysis = DocumentAdvisor.Inspect(_path, _password);
        if (!string.IsNullOrEmpty(analysis.Error))
            return [new Line(Mark.Problem, "The file could not be checked: " + analysis.Error)];

        var verification = PhoneSignatureCheck.Run(_path, _password, online: false);
        var signatures = verification.Signatures;
        var count = signatures.Count;
        var signed = count > 0 || analysis.SignatureCount > 0;
        var canChange = !signed && analysis.Permissions?.IsRestricted != true;
        var lines = new List<Line>();

        // A button only where changing the file is safe.
        Line Fixable(Mark mark, string text, string id, string label) =>
            canChange ? new Line(mark, text, id, label) : new Line(mark, text);

        // 1. Signatures.
        if (!string.IsNullOrEmpty(verification.DocumentError) || (signed && count == 0))
            lines.Add(new Line(Mark.Warning, "The signatures could not be checked. " + verification.DocumentError, ShowSignatures: true));
        else if (count == 0)
            lines.Add(new Line(Mark.Info, "No digital signature in this file."));
        else if (signatures.Any(s => s.Status == SignatureValidity.Invalid))
        {
            var bad = signatures.Count(s => s.Status == SignatureValidity.Invalid);
            lines.Add(new Line(Mark.Problem, $"{bad} of {count} signature(s) have problems (INVALID).", ShowSignatures: true));
        }
        else if (signatures.All(s => s.Status == SignatureValidity.Valid))
            lines.Add(new Line(Mark.Ok, count == 1 ? "The signature is valid." : $"All {count} signatures are valid.", ShowSignatures: true));
        else if (!verification.StructureRepaired && signatures.All(s => s.IntegrityOk && s.Changes is ChangesAfterSigning.None or ChangesAfterSigning.AllowedOnly))
            lines.Add(new Line(Mark.Ok, (count == 1 ? "The signature is intact" : $"All {count} signatures are intact") +
                " (no disallowed change since signing). This phone could not confirm who the signer is.", ShowSignatures: true));
        else
            lines.Add(new Line(Mark.Warning, "Some signatures could not be confirmed.", ShowSignatures: true));

        var signers = signatures.Select(s => s.SignerName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        if (count > 0 && signers.Count > 0) lines.Add(new Line(Mark.Info, $"{count} signature(s) by {string.Join(", ", signers)}."));
        if (verification.UnsignedFields.Count > 0)
            lines.Add(new Line(Mark.Warning, $"{verification.UnsignedFields.Count} signature box(es) are still not signed.", ShowSignatures: true));

        // 2. Signature boxes show on screen and on paper.
        var visible = analysis.SignatureBoxes.Where(b => b.IsVisible).ToList();
        var notPrinting = visible.Count(b => !b.IsPrintable);
        var notDrawn = visible.Count(b => !b.HasAppearance);
        if (notPrinting > 0) lines.Add(new Line(Mark.Problem, $"{notPrinting} signature box(es) will not appear when printed."));
        else if (notDrawn > 0) lines.Add(new Line(Mark.Warning, $"{notDrawn} signature box(es) have no picture, so they may look blank."));

        // 3. File size.
        var limit = new AdvisorOptions().LargeFileBytes;
        var mb = analysis.FileSizeBytes / (1024.0 * 1024.0);
        var size = mb.ToString(mb < 10 ? "0.0#" : "0.0", CultureInfo.InvariantCulture);
        lines.Add(analysis.FileSizeBytes > limit
            ? Fixable(Mark.Warning, $"The file is {size} MB. Many bank and portal uploads refuse large files.", SuggestionActions.ReduceSize, "Make it smaller")
            : new Line(Mark.Ok, $"File size {size} MB."));

        // 4. Password.
        var needsPassword = analysis.OpenedWithPassword;
        try { needsPassword = PdfInfoReader.NeedsPassword(_path); }
        catch { /* keep what the inspection found */ }
        if (needsPassword)
        {
            const string text = "The file needs a password to open. Most bank portals cannot read protected files.";
            lines.Add(signed
                ? new Line(Mark.Warning, text)
                : new Line(Mark.Warning, text, SuggestionActions.RemovePasswordCopy, "Remove the password"));
        }
        else if (analysis.Permissions?.IsEncrypted == true)
            lines.Add(new Line(Mark.Warning, "The file opens freely but its owner has restricted it (for example printing or copying)."));
        else
            lines.Add(new Line(Mark.Ok, "Opens without a password."));

        // 5. Damage.
        if (analysis.StructureRepaired || verification.StructureRepaired)
            lines.Add(Fixable(Mark.Problem, signed
                ? "The file is damaged (it had to be repaired to open). Get it signed again from a clean copy."
                : "The file is damaged (it had to be repaired to open).", SuggestionActions.SaveCleanCopy, "Save a clean copy"));
        else
            lines.Add(new Line(Mark.Ok, "The file is not damaged."));

        // 6. Hidden information.
        var hidden = analysis.HiddenInfo;
        if (hidden.HasPersonalInfo)
            lines.Add(Fixable(Mark.Warning, "Hidden information: " + hidden.Summary() + "." +
                (hidden.Attachments.Count > 0 ? " Attached files are not removed on the phone." : ""),
                SuggestionActions.RemoveHiddenInfo, "Remove hidden information"));
        else
            lines.Add(new Line(Mark.Ok, "No names or attached files hidden in the file."));

        // 7. Scanned pages (no OCR on the phone).
        if (analysis.Scan.ScannedPages.Count > 0)
            lines.Add(new Line(Mark.Info, $"{analysis.Scan.ScannedPages.Count} of {analysis.PageCount} page(s) are scanned pictures, " +
                "so their words cannot be searched or copied. PB&J Studio on your computer can make them searchable."));

        // 8. Sideways pages.
        if (analysis.SidewaysPages.Count > 0)
            lines.Add(Fixable(Mark.Warning, "Sideways or upside down: page " +
                string.Join(", ", analysis.SidewaysPages.Select(p => p.PageNumber)) + ".",
                SuggestionActions.StraightenPages, "Straighten"));

        if (signed)
            lines.Add(new Line(Mark.Info, "This PDF is signed. Changing it would break the signature, so no fix buttons are offered."));

        return lines;
    }

    private void Show(List<Line> lines)
    {
        _list.Children.Clear();
        var good = lines.All(l => l.Mark is Mark.Ok or Mark.Info);
        var ink = good ? Colors.White : Colors.Black;
        _list.Children.Add(ReportUi.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                ReportUi.Text(good ? "Looks good to send." : "Check the marked items before sending.", 17, true, ink),
                ReportUi.Text(Path.GetFileName(_path), 13, color: ink)
            }
        }, good ? Ui.Raised : Colors.White));

        foreach (var line in lines)
        {
            var body = new VerticalStackLayout { Spacing = 8 };
            var prefix = line.Mark == Mark.Problem ? "Problem: " : line.Mark == Mark.Warning ? "Warning: " : "";
            body.Children.Add(ReportUi.Text(prefix + line.Text, 14, line.Mark == Mark.Problem));
            if (line.ActionId.Length > 0)
            {
                var button = Ui.Solid(line.ActionLabel);
                button.Clicked += async (_, _) => await FixAsync(line.ActionId);
                body.Children.Add(button);
            }
            if (line.ShowSignatures)
            {
                var button = Ui.Outline("See signatures");
                button.Clicked += async (_, _) => await OpenSignaturesAsync();
                body.Children.Add(button);
            }
            var icon = line.Mark switch { Mark.Ok => "Check", Mark.Problem => "Error", Mark.Warning => "Warning", _ => "Info" };
            _list.Children.Add(ReportUi.Card(new VerticalStackLayout { Children = { ReportUi.Row(icon, body) } }));
        }
    }

    private async Task OpenSignaturesAsync()
    {
        if (_leaving) return;
        _leaving = true;
        try { await Navigation.PushAsync(new SignaturesPage(_path, _password)); }
        catch (Exception ex) { _leaving = false; await DisplayAlertAsync("That did not work", ex.Message, "OK"); }
    }

    private async Task FixAsync(string actionId)
    {
        if (_leaving) return;
        _leaving = true;
        var under = Navigation.NavigationStack.Count > 1 ? Navigation.NavigationStack[^2] : null;
        try
        {
            await Navigation.PopAsync(); // the viewer must be on screen: its questions appear inside it
            await _fix(actionId);
        }
        catch (Exception ex)
        {
            await (under ?? this).DisplayAlertAsync("That did not work", ex.Message, "OK");
        }
    }
}
