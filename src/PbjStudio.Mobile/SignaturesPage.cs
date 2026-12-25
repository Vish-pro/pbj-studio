using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>Runs Core's signature check on the phone and corrects what Android gets wrong.</summary>
internal static class PhoneSignatureCheck
{
    /// <summary>Call off the UI thread.</summary>
    public static DocumentVerification Run(string path, string? password, bool online)
    {
        try
        {
            var result = SignatureVerifier.Verify(path, password, new VerificationOptions { CheckRevocationOnline = online });
            Correct(result, online);
            return result;
        }
        catch (Exception ex)
        {
            return new DocumentVerification
            {
                DocumentError = "The signatures could not be checked on this phone: " + ex.Message,
                Overall = SignatureValidity.Unknown,
                BannerText = "The signatures in this file could not be checked."
            };
        }
    }

    public static string Words(string text) => text
        .Replace("Windows certificate store or your trusted certificates", "the phone's trusted certificates")
        .Replace("Windows certificate store", "the phone's certificate store")
        .Replace("not trusted in Windows", "not trusted on this phone")
        .Replace("a certificate you trust", "a certificate this phone trusts");

    private static void Correct(DocumentVerification result, bool online)
    {
        var changed = false;
        foreach (var s in result.Signatures)
        {
            // Android returns no chain when it cannot reach a trusted root. Core then skips some checks
            // and can even report "not revoked" without having asked anyone.
            var noChain = s.Chain.Count < 2;
            // Revocation is asked as of today, so a certificate that has since expired gives Android no chain either.
            var now = DateTime.Now;
            var unreliable = noChain || s.Chain.Any(x => now < x.NotBefore || now > x.NotAfter);
            var checks = new List<SignatureCheck>();
            foreach (var check in s.Checks)
            {
                if (online && unreliable && check.Outcome == CheckOutcome.Pass && check.Text.StartsWith("Revocation", StringComparison.Ordinal))
                {
                    s.RevocationText = "Revocation could not be checked on this phone.";
                    checks.Add(new SignatureCheck { Outcome = CheckOutcome.Warning, Text = s.RevocationText });
                    s.IdentityTrusted = false;
                    if (s.Status == SignatureValidity.Valid)
                    {
                        s.Status = SignatureValidity.Unknown;
                        s.Summary = "Signature validity is unknown. " + s.RevocationText;
                        changed = true;
                    }
                }
                else checks.Add(new SignatureCheck { Outcome = check.Outcome, Text = Words(check.Text) });
            }

            if (s.IdentityTrusted && noChain && s.Certificate is { IsSelfSigned: false })
            {
                s.IdentityTrusted = false;
                s.TrustSource = "";
                checks.RemoveAll(c => c.Text.StartsWith("The signer's identity is valid", StringComparison.Ordinal));
                checks.Add(new SignatureCheck { Outcome = CheckOutcome.Warning, Text = "The signer's identity could not be confirmed on this phone." });
                if (s.Status == SignatureValidity.Valid)
                {
                    s.Status = SignatureValidity.Unknown;
                    s.Summary = "Signature validity is unknown. The signer's identity could not be confirmed on this phone.";
                    changed = true;
                }
            }

            s.TrustSource = Words(s.TrustSource);
            s.Summary = Words(s.Summary);

            // The certificate dates, checked here because Core reads them from the chain Android may not return.
            if (s.Certificate is { } cert && s.ValidationTime is { } time)
            {
                var at = time.Kind == DateTimeKind.Utc ? time.ToLocalTime() : time;
                if ((at < cert.NotBefore || at > cert.NotAfter) && !checks.Any(x => x.Outcome == CheckOutcome.Fail && x.Text.Contains("was not valid at the signing time")))
                {
                    var text = $"The signer's certificate was not valid at the signing time ({at:dd MMM yyyy HH:mm}); it is valid from {cert.NotBefore:dd MMM yyyy} to {cert.NotAfter:dd MMM yyyy}.";
                    checks.Add(new SignatureCheck { Outcome = CheckOutcome.Fail, Text = text });
                    if (s.Status != SignatureValidity.Invalid) // keep "altered" as the headline when both apply
                    {
                        s.Status = SignatureValidity.Invalid;
                        s.Summary = "Signature is INVALID. " + text;
                        changed = true;
                    }
                }
            }

            s.Checks = checks;
        }

        if (!changed || result.Signatures.Count == 0) return;
        var bad = result.Signatures.Count(s => s.Status == SignatureValidity.Invalid);
        var unknown = result.Signatures.Count(s => s.Status == SignatureValidity.Unknown);
        result.Overall = bad > 0 ? SignatureValidity.Invalid : unknown > 0 ? SignatureValidity.Unknown : SignatureValidity.Valid;
        result.BannerText = bad > 0 ? "At least one signature has problems." : unknown > 0 ? "Signature validity is unknown." : "Signed and all signatures are valid.";
        result.BannerDetail = $"{result.Signatures.Count} signature(s): {result.Signatures.Count - bad - unknown} valid, {unknown} unknown, {bad} with problems.";
    }
}

/// <summary>Small building blocks shared by the signature and send check screens.</summary>
internal static class ReportUi
{
    public static Label Text(string text, double size = 14, bool bold = false, Color? color = null) => new()
    {
        Text = text, FontSize = size, TextColor = color ?? Colors.White,
        FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None
    };

    public static Border Card(VerticalStackLayout content, Color? back = null) => new()
    {
        Content = content, BackgroundColor = back ?? Ui.Panel, StrokeThickness = 0, Padding = 14,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 }
    };

    public static Grid Row(string icon, View content, Color? ink = null)
    {
        var grid = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 10 };
        var mark = Icons.Make(icon, ink ?? Colors.White, 18);
        mark.VerticalOptions = LayoutOptions.Start;
        grid.Add(mark, 0, 0);
        grid.Add(content, 1, 0);
        return grid;
    }

    public static Grid TopBar(Page page, string title)
    {
        var bar = new Grid { HeightRequest = 56, BackgroundColor = Ui.Panel, Padding = new Thickness(2, 4), ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        bar.Add(Ui.IconButton("Back", "Back", async () =>
        {
            try { await page.Navigation.PopAsync(); }
            catch { /* already closed */ }
        }), 0, 0);
        var label = Text(title, 16);
        label.VerticalOptions = LayoutOptions.Center;
        label.LineBreakMode = LineBreakMode.TailTruncation;
        bar.Add(label, 1, 0);
        return bar;
    }
}

/// <summary>The signature check, like the Signatures pane of the Windows app.</summary>
public sealed class SignaturesPage : ContentPage
{
    private readonly string _path;
    private readonly string? _password;
    private readonly VerticalStackLayout _list = new() { Padding = new Thickness(14, 14, 14, 32), Spacing = 12 };
    private readonly ActivityIndicator _working = new() { Color = Colors.White, WidthRequest = 36, HeightRequest = 36, HorizontalOptions = LayoutOptions.Center };
    private readonly Button _online = Ui.Outline("Check online");
    private bool _loaded, _busy;

    public SignaturesPage(string path, string? password)
    {
        _path = path;
        _password = password;
        Title = "Signatures";
        BackgroundColor = Colors.Black;
        SafeAreaEdges = SafeAreaEdges.All;
        Shell.SetNavBarIsVisible(this, false);
        _online.Clicked += async (_, _) => await CheckAsync(true);

        var root = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        root.Add(ReportUi.TopBar(this, "Signatures"), 0, 0);
        root.Add(new ScrollView { Content = _list }, 0, 1);
        Content = root;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;
        await CheckAsync(false);
    }

    private async Task CheckAsync(bool online)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _online.IsEnabled = false;
            _list.Children.Clear();
            _working.IsRunning = true;
            _list.Children.Add(_working);
            _list.Children.Add(ReportUi.Text(online ? "Checking online..." : "Checking the signatures...", color: Ui.Soft));
            var result = await Task.Run(() => PhoneSignatureCheck.Run(_path, _password, online));
            Show(result, online);
        }
        catch (Exception ex)
        {
            _list.Children.Clear();
            _list.Children.Add(ReportUi.Text("Could not check the signatures: " + ex.Message));
        }
        finally
        {
            _working.IsRunning = false;
            _online.IsEnabled = true;
            _busy = false;
        }
    }

    private static string Icon(SignatureValidity? status) => status switch
    {
        SignatureValidity.Valid => "SigValid",
        SignatureValidity.Invalid => "Error",
        SignatureValidity.Unknown => "Question",
        _ => "Info"
    };

    private void Show(DocumentVerification result, bool online)
    {
        _list.Children.Clear();

        // Banner: a problem is shown inverted (white) so it cannot be missed.
        var problem = result.Overall == SignatureValidity.Invalid;
        var ink = problem ? Colors.Black : Colors.White;
        var headline = string.IsNullOrEmpty(result.BannerText) ? "This document is not signed." : result.BannerText;
        var words = new VerticalStackLayout { Spacing = 4, Children = { ReportUi.Text(headline, 17, true, ink) } };
        var detail = string.IsNullOrEmpty(result.DocumentError) ? result.BannerDetail : result.DocumentError;
        if (!string.IsNullOrEmpty(detail)) words.Children.Add(ReportUi.Text(detail, 13, color: ink));
        _list.Children.Add(ReportUi.Card(new VerticalStackLayout { Children = { ReportUi.Row(Icon(result.Overall), words, ink) } }, problem ? Colors.White : null));

        if (result.IsSigned)
        {
            _list.Children.Add(ReportUi.Text(
                "On this phone the signer's identity is checked only against the certificates Android already trusts. " +
                "Many Indian DSC certificates are not among them, so a good signature can show as unknown. " +
                "For a full check with your own trusted certificates, use PB&J Studio on your computer.", 12, color: Ui.Soft));
            _list.Children.Add(ReportUi.Text(online
                ? "Online check tried. See the revocation line under each signature for the result."
                : "Not checked online yet, so cancelled (revoked) certificates are not detected.", 12, color: Ui.Soft));
            _list.Children.Add(_online);
        }

        var number = 0;
        foreach (var signature in result.Signatures) _list.Children.Add(SignatureCard(signature, ++number));

        foreach (var field in result.UnsignedFields)
        {
            var where = field.PageNumber > 0 ? $"Empty signature box on page {field.PageNumber}" : "Empty signature box (not on a page)";
            _list.Children.Add(ReportUi.Card(new VerticalStackLayout
            {
                Children = { ReportUi.Row("SigField", new VerticalStackLayout { Spacing = 2, Children = { ReportUi.Text("Not signed yet: " + field.FieldName, 15, true), ReportUi.Text(where, 13, color: Ui.Soft) } }) }
            }));
        }
    }

    private Border SignatureCard(SignatureVerification s, int number)
    {
        var card = new VerticalStackLayout { Spacing = 8 };
        var signer = string.IsNullOrWhiteSpace(s.SignerName) ? "(unknown signer)" : s.SignerName;
        card.Children.Add(ReportUi.Row(Icon(s.Status), new VerticalStackLayout
        {
            Spacing = 2,
            Children = { ReportUi.Text($"{number}. {signer}", 16, true), ReportUi.Text(s.Summary, 13) }
        }));

        void Heading(string text) { var label = ReportUi.Text(text, 13, true, Ui.Soft); label.Margin = new Thickness(0, 8, 0, 0); card.Children.Add(label); }
        void Line(string name, string value) => card.Children.Add(new VerticalStackLayout { Children = { ReportUi.Text(name, 11, color: Ui.Soft), ReportUi.Text(value) } });

        if (s.IsDocumentTimestamp) Line("Type", "Document timestamp");
        if (s.ClaimedSigningTime is { } claimed) Line("Signing time (from the signer's computer)", $"{claimed:dd MMM yyyy HH:mm:ss zzz}");
        if (s.TimestampTime is { } stamp)
            Line("Timestamp", $"{stamp:dd MMM yyyy HH:mm:ss zzz} by {s.TimestampAuthority}" +
                (s.TimestampVerified ? s.TimestampTrusted ? " (verified and trusted)" : " (verified; authority not trusted)" : " (NOT verified)"));
        if (!string.IsNullOrWhiteSpace(s.Reason)) Line("Reason", s.Reason);
        if (!string.IsNullOrWhiteSpace(s.Location)) Line("Location", s.Location);
        if (!string.IsNullOrWhiteSpace(s.ContactInfo)) Line("Contact", s.ContactInfo);
        Line("Where", s.PageNumber > 0 ? $"Page {s.PageNumber}" : "Invisible signature (not shown on a page)");
        if (s.CertificationLevel > 0) Line("Certification", "Certified: " + DocumentVerification.CertificationDescription(s.CertificationLevel));

        Heading("Checks");
        foreach (var check in s.Checks)
        {
            var text = check.Text.Trim();
            if (check.Outcome == CheckOutcome.Fail) text = "FAILED: " + text;
            else if (check.Outcome == CheckOutcome.Warning) text = "Warning: " + text;
            var icon = check.Outcome switch { CheckOutcome.Pass => "Check", CheckOutcome.Fail => "Error", CheckOutcome.Warning => "Warning", _ => "Info" };
            var row = ReportUi.Row(icon, ReportUi.Text(text, 13));
            if (check.Text.StartsWith("  ", StringComparison.Ordinal)) row.Margin = new Thickness(20, 0, 0, 0);
            card.Children.Add(row);
        }

        Heading("Changes after signing");
        card.Children.Add(ReportUi.Text(!s.IntegrityOk ? "Changed or damaged since signing." : s.Changes switch
        {
            ChangesAfterSigning.None => "Not changed since signing.",
            ChangesAfterSigning.AllowedOnly => "Changed later, only in allowed ways (signatures, filling in forms, comments).",
            ChangesAfterSigning.NotAllowed => "Changed after signing in a way that is not allowed.",
            _ => "Changed after signing; the changes could not be classified."
        }));
        foreach (var change in s.ChangeDescriptions) card.Children.Add(ReportUi.Text("- " + change, 13, color: Ui.Soft));

        if (s.Certificate is { } c)
        {
            Heading("Certificate");
            Line("Issued to", c.Subject);
            Line("Issued by", c.Issuer);
            Line("Valid", $"{c.NotBefore:dd MMM yyyy} to {c.NotAfter:dd MMM yyyy}");
            Line("Serial number", c.SerialNumber);
        }

        var copy = Ui.Outline("Copy details");
        copy.Clicked += async (_, _) =>
        {
            try
            {
                await Clipboard.Default.SetTextAsync(PhoneSignatureCheck.Words(SignatureVerifier.Describe(s)));
                copy.Text = "Copied";
            }
            catch { copy.Text = "Could not copy"; }
        };
        card.Children.Add(copy);
        return ReportUi.Card(card);
    }
}
