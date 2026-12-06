using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using PdfDocument = global::Windows.Data.Pdf.PdfDocument;
using PdfPageRenderOptions = global::Windows.Data.Pdf.PdfPageRenderOptions;
using InMemoryRandomAccessStream = global::Windows.Storage.Streams.InMemoryRandomAccessStream;
using DataReader = global::Windows.Storage.Streams.DataReader;
using DataWriter = global::Windows.Storage.Streams.DataWriter;

namespace ExamBuilderGR.Services;

/// <summary>Ένα κομμάτι από αρχείο Word της Τράπεζας: παράγραφος, πίνακας ή εικόνα.</summary>
public abstract record DocBlock;
public sealed record DocParagraph(string Text) : DocBlock;
public sealed record DocTable(IReadOnlyList<IReadOnlyList<string>> Rows) : DocBlock;
public sealed record DocImage(byte[] Png, int PixelWidth, int PixelHeight, double WidthCm) : DocBlock;

/// <summary>
/// Διαβάζει τα αρχεία της Τράπεζας Θεμάτων:
/// • Word (.docx): κείμενο, πίνακες και εικόνες με τη σειρά που εμφανίζονται. Τα ενσωματωμένα
///   αντικείμενα (π.χ. κώδικας ως ενσωματωμένο έγγραφο) έχουν προεπισκόπηση EMF/WMF, η οποία
///   μετατρέπεται σε PNG.
/// • PDF: κάθε σελίδα αποδίδεται ως εικόνα (Windows.Data.Pdf) και κόβονται τα λευκά περιθώρια.
/// </summary>
public static class TrapezaDocumentService
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Pkg = "http://schemas.openxmlformats.org/package/2006/relationships";

    private const double PdfRenderWidthPx = 1700d;           // πλάτος απόδοσης σελίδας Α4
    private const double PdfPixelsPerCm = PdfRenderWidthPx / 21d;

    // ------------------------------------------------------------------ Word

    public static List<DocBlock> ParseDocx(byte[] docx)
    {
        using var zip = new ZipArchive(new MemoryStream(docx), ZipArchiveMode.Read);
        var documentEntry = zip.GetEntry("word/document.xml")
                            ?? throw new InvalidDataException("Το αρχείο Word δεν έχει περιεχόμενο.");

        XDocument document;
        using (var stream = documentEntry.Open()) document = XDocument.Load(stream);

        var relationships = new Dictionary<string, string>();
        var relsEntry = zip.GetEntry("word/_rels/document.xml.rels");
        if (relsEntry is not null)
        {
            using var stream = relsEntry.Open();
            foreach (var rel in XDocument.Load(stream).Root!.Elements(Pkg + "Relationship"))
            {
                var id = (string?)rel.Attribute("Id");
                var target = (string?)rel.Attribute("Target");
                if (id is not null && target is not null) relationships[id] = target;
            }
        }

        var blocks = new List<DocBlock>();
        var body = document.Root?.Element(W + "body");
        if (body is null) return blocks;

        foreach (var element in ExpandContainers(body.Elements()))
        {
            if (element.Name == W + "p")
            {
                var (text, imageIds) = ReadParagraph(element);
                if (!string.IsNullOrWhiteSpace(text)) blocks.Add(new DocParagraph(text.TrimEnd()));
                AddImages(blocks, imageIds, zip, relationships);
            }
            else if (element.Name == W + "tbl")
            {
                var rows = new List<IReadOnlyList<string>>();
                var tableImages = new List<string>();
                foreach (var row in element.Elements(W + "tr"))
                {
                    var cells = new List<string>();
                    foreach (var cell in row.Elements(W + "tc"))
                    {
                        var lines = new List<string>();
                        foreach (var paragraph in cell.Descendants(W + "p"))
                        {
                            var (text, imageIds) = ReadParagraph(paragraph);
                            if (!string.IsNullOrWhiteSpace(text)) lines.Add(text.TrimEnd());
                            tableImages.AddRange(imageIds);
                        }
                        cells.Add(string.Join("\n", lines));
                    }
                    if (cells.Any(c => !string.IsNullOrWhiteSpace(c))) rows.Add(cells);
                }
                if (rows.Count > 0) blocks.Add(new DocTable(rows));
                AddImages(blocks, tableImages.Distinct().ToList(), zip, relationships);
            }
        }

        return blocks;
    }

    private static IEnumerable<XElement> ExpandContainers(IEnumerable<XElement> elements)
    {
        foreach (var element in elements)
        {
            if (element.Name == W + "sdt")
            {
                var content = element.Element(W + "sdtContent");
                if (content is null) continue;
                foreach (var inner in ExpandContainers(content.Elements())) yield return inner;
            }
            else
            {
                yield return element;
            }
        }
    }

    private static (string Text, List<string> ImageIds) ReadParagraph(XElement paragraph)
    {
        var text = new System.Text.StringBuilder();
        var images = new List<string>();

        foreach (var node in paragraph.Descendants())
        {
            // Το mc:Fallback επαναλαμβάνει το ίδιο περιεχόμενο για παλιό Word: παραλείπεται.
            if (node.Ancestors(Mc + "Fallback").Any()) continue;

            if (node.Name == W + "t") text.Append(node.Value);
            else if (node.Name == W + "tab") text.Append('\t');
            else if (node.Name == W + "br" || node.Name == W + "cr") text.Append('\n');
            else if (node.Name == A + "blip")
            {
                var id = (string?)node.Attribute(R + "embed");
                if (id is not null && !images.Contains(id)) images.Add(id);
            }
            else if (node.Name == V + "imagedata")
            {
                var id = (string?)node.Attribute(R + "id");
                if (id is not null && !images.Contains(id)) images.Add(id);
            }
        }

        return (text.ToString(), images);
    }

    private static void AddImages(List<DocBlock> blocks, List<string> imageIds, ZipArchive zip,
        Dictionary<string, string> relationships)
    {
        foreach (var id in imageIds)
        {
            if (!relationships.TryGetValue(id, out var target)) continue;
            var path = target.StartsWith('/') ? target.TrimStart('/') : "word/" + target;
            path = path.Replace("word/../", string.Empty);
            var entry = zip.GetEntry(path);
            if (entry is null) continue;

            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);

            var image = ConvertImage(buffer.ToArray(), Path.GetExtension(path));
            if (image is not null) blocks.Add(image);
        }
    }

    private static DocImage? ConvertImage(byte[] bytes, string extension)
    {
        try
        {
            extension = extension.ToLowerInvariant();
            if (extension is ".emf" or ".wmf")
                return RenderMetafile(bytes);

            if (extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff")
            {
                var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames[0];
                var png = EncodePng(frame);
                var dpi = frame.DpiX > 1 ? frame.DpiX : 96d;
                var widthCm = frame.PixelWidth / dpi * 2.54d;
                return Trim(png, Math.Clamp(widthCm, 2d, 17.5d));
            }
        }
        catch
        {
            // Μια εικόνα που δεν αναγνωρίζεται απλώς παραλείπεται.
        }

        return null;
    }

    /// <summary>Αποδίδει EMF/WMF σε PNG με λευκό φόντο (μέσω GDI+).</summary>
    private static DocImage? RenderMetafile(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var metafile = new System.Drawing.Imaging.Metafile(input);
        if (metafile.Width <= 0 || metafile.Height <= 0) return null;

        var widthInches = metafile.Width / Math.Max(1f, metafile.HorizontalResolution);
        var heightInches = metafile.Height / Math.Max(1f, metafile.VerticalResolution);
        if (widthInches <= 0 || heightInches <= 0) return null;

        const int renderDpi = 200;
        var targetWidth = (int)Math.Clamp(widthInches * renderDpi, 40, 2400);
        var targetHeight = (int)Math.Clamp(targetWidth * (heightInches / widthInches), 20, 3200);

        using var bitmap = new System.Drawing.Bitmap(targetWidth, targetHeight);
        bitmap.SetResolution(renderDpi, renderDpi);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(System.Drawing.Color.White);
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.DrawImage(metafile, 0, 0, targetWidth, targetHeight);
        }

        using var output = new MemoryStream();
        bitmap.Save(output, System.Drawing.Imaging.ImageFormat.Png);
        return Trim(output.ToArray(), Math.Clamp(widthInches * 2.54d, 2d, 17.5d));
    }

    // ------------------------------------------------------------------ PDF

    /// <summary>Κάθε σελίδα του PDF ως εικόνα PNG, χωρίς τα λευκά περιθώρια.</summary>
    public static async Task<List<DocImage>> RenderPdfAsync(byte[] pdf)
    {
        var pages = new List<DocImage>();

        using var source = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(source.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(pdf);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }

        var document = await PdfDocument.LoadFromStreamAsync(source);
        for (uint index = 0; index < document.PageCount; index++)
        {
            using var page = document.GetPage(index);
            using var output = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(output, new PdfPageRenderOptions { DestinationWidth = (uint)PdfRenderWidthPx });

            var size = (uint)output.Size;
            var bytes = new byte[size];
            using (var reader = new DataReader(output.GetInputStreamAt(0)))
            {
                await reader.LoadAsync(size);
                reader.ReadBytes(bytes);
            }

            var trimmed = Trim(bytes, widthCm: null);
            if (trimmed is not null) pages.Add(trimmed);
        }

        return pages;
    }

    // ------------------------------------------------------------------ εικόνες

    /// <summary>
    /// Κόβει τα λευκά περιθώρια. Αν δεν δοθεί πλάτος, υπολογίζεται από την απόδοση PDF (Α4 = 21 cm).
    /// Επιστρέφει null για εντελώς λευκές εικόνες.
    /// </summary>
    private static DocImage? Trim(byte[] png, double? widthCm, int padding = 12)
    {
        var decoder = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource source = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);

        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        source.CopyPixels(pixels, stride, 0);

        int minX = width, minY = height, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                var i = row + x * 4;
                var isInk = pixels[i + 3] > 16 && (pixels[i] < 235 || pixels[i + 1] < 235 || pixels[i + 2] < 235);
                if (!isInk) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < 0) return null;

        minX = Math.Max(0, minX - padding);
        minY = Math.Max(0, minY - padding);
        maxX = Math.Min(width - 1, maxX + padding);
        maxY = Math.Min(height - 1, maxY + padding);

        var cropped = new CroppedBitmap(source, new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1));
        var finalWidthCm = widthCm is null
            ? cropped.PixelWidth / PdfPixelsPerCm
            : widthCm.Value * cropped.PixelWidth / width;

        return new DocImage(EncodePng(cropped), cropped.PixelWidth, cropped.PixelHeight,
            Math.Clamp(finalWidthCm, 2d, 17.5d));
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
