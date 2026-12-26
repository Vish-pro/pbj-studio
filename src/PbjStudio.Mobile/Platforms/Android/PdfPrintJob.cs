using Android.OS;
using Android.Print;

namespace PbjStudio.Mobile;

/// <summary>Hands a ready PDF to Android's print screen.</summary>
public sealed class PdfPrintJob(string name, byte[] pdf) : PrintDocumentAdapter
{
    public override void OnLayout(PrintAttributes? oldAttributes, PrintAttributes? newAttributes, CancellationSignal? cancellationSignal,
        LayoutResultCallback? callback, Bundle? extras)
    {
        if (cancellationSignal?.IsCanceled == true) { callback?.OnLayoutCancelled(); return; }
        var info = new PrintDocumentInfo.Builder(name).SetContentType(PrintContentType.Document).Build();
        callback?.OnLayoutFinished(info, true);
    }

    public override void OnWrite(PageRange[]? pages, ParcelFileDescriptor? destination, CancellationSignal? cancellationSignal,
        WriteResultCallback? callback)
    {
        try
        {
            using var stream = new ParcelFileDescriptor.AutoCloseOutputStream(destination);
            stream.Write(pdf, 0, pdf.Length);
            callback?.OnWriteFinished([PageRange.AllPages!]);
        }
        catch (Java.IO.IOException ex) { callback?.OnWriteFailed(ex.Message); }
    }
}
