using System.Drawing;
using PDFtoImage;
using SkiaSharp;

namespace KcsPdfSigner.Core;

/// <summary>Renders a PDF page to a PNG so placements can be checked, and placed, visually.</summary>
public static class PdfPageRasterizer
{
    public const int PreviewDpi = 110;

    /// <summary>Renders one page (1-based), with its signatures, comments and form fields, and returns PNG bytes.</summary>
    public static byte[] RenderPng(
        byte[] pdfBytes, int pageNumber, int dpi = PreviewDpi, string? password = null)
    {
        using var buffer = new MemoryStream();
        lock (PdfiumGate.Sync)
        {
            Conversion.SavePng(buffer, pdfBytes, pageNumber - 1, password,
                options: new RenderOptions(Dpi: dpi, WithAnnotations: true, WithFormFill: true));
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// Renders one page (1-based) to a SkiaSharp bitmap. <paramref name="bounds"/> (pixels at the given dpi,
    /// origin top-left) renders only that part of the page. The caller owns the bitmap.
    /// </summary>
    public static SKBitmap RenderBitmap(
        byte[] pdfBytes, int pageNumber, int dpi, string? password, RectangleF? bounds = null)
    {
        var options = new RenderOptions(Dpi: dpi, WithAnnotations: true, WithFormFill: true,
            Bounds: bounds ?? default);
        lock (PdfiumGate.Sync)
        {
            return Conversion.ToImage(pdfBytes, pageNumber - 1, password, options: options);
        }
    }
}
