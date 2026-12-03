using System.Text;

using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Element;
using KcsPdfSigner.Core;
using KcsPdfSigner.Core.Documents;

namespace PbjStudio.Mobile;

/// <summary>Test APK 1: proves iText, BouncyCastle (AES-256), pdfSweep (redact) and PDFium (render) run on Android.</summary>
public partial class EngineTestPage : ContentPage
{
    public EngineTestPage() => InitializeComponent();

    private async void OnRun(object? sender, EventArgs e)
    {
        RunButton.IsEnabled = false;
        Output.Text = "Running...";
        byte[]? png = null;
        var report = await Task.Run(() => RunChecks(out png));
        Output.Text = report;
        if (png is not null)
        {
            Preview.Source = ImageSource.FromStream(() => new MemoryStream(png));
            Preview.IsVisible = true;
        }
        RunButton.IsEnabled = true;
    }

    private static string RunChecks(out byte[]? png)
    {
        png = null;
        var sb = new StringBuilder();
        var dir = Path.Combine(FileSystem.CacheDirectory, "enginetest");
        Directory.CreateDirectory(dir);
        var plain = Path.Combine(dir, "plain.pdf");
        var locked = Path.Combine(dir, "locked.pdf");
        var redacted = Path.Combine(dir, "redacted.pdf");

        void Step(string name, Action action)
        {
            try { action(); sb.AppendLine("PASS " + name); }
            catch (Exception ex) { sb.AppendLine("FAIL " + name + ": " + ex.GetType().Name + ": " + ex.Message); }
        }

        Step("1 iText makes a PDF", () =>
        {
            using var pdf = new PdfDocument(new PdfWriter(plain));
            using var doc = new Document(pdf);
            doc.Add(new Paragraph("PB&J Studio on Android").SetFontSize(28));
            doc.Add(new Paragraph("SECRET 12345 should be removed by redaction.").SetFontSize(18));
        });
        Step("2 read back (pages)", () =>
        {
            var info = PdfInfoReader.Read(plain);
            if (info.PageCount != 1) throw new Exception("pages = " + info.PageCount);
        });
        Step("3 password AES-256 (BouncyCastle)", () =>
        {
            PdfSecurityOps.Encrypt(plain, locked, "test", "owner", true, true, true);
            if (!PdfInfoReader.IsEncrypted(locked)) throw new Exception("not encrypted");
            PdfInfoReader.Read(locked, "test");
        });
        Step("4 redact (pdfSweep)", () =>
        {
            PdfContentOps.Redact(plain, redacted, [new RedactArea(1, 30, 700, 550, 60)]);
            var text = PdfTextSearch.ExtractText(redacted);
            if (text.Contains("SECRET")) throw new Exception("text still there");
        });
        byte[]? image = null;
        Step("5 render page (PDFium)", () =>
        {
            image = PdfPageRasterizer.RenderPng(File.ReadAllBytes(redacted), 1, 72);
            if (image.Length < 100) throw new Exception("empty image");
        });
        png = image;
        sb.AppendLine();
        sb.AppendLine(sb.ToString().Contains("FAIL") ? "Some checks failed." : "All checks passed.");
        return sb.ToString();
    }
}
