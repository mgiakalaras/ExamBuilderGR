using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ExamBuilderGR.Services;

/// <summary>
/// Διαχειρίζεται το λογότυπο του σχολείου. Το επιλεγμένο αρχείο αντιγράφεται
/// σε σταθερό φάκελο της εφαρμογής ώστε να μη χαθεί όταν μετακινηθεί το αρχικό.
/// </summary>
public sealed class SchoolLogoService
{
    private static readonly string[] SupportedExtensions = [".png", ".jpg", ".jpeg", ".bmp"];

    public string AssetsFolder { get; }

    public SchoolLogoService()
    {
        var root = AppPaths.DataRoot;
        AssetsFolder = Path.Combine(root, "Στοιχεία εφαρμογής");
        Directory.CreateDirectory(AssetsFolder);
    }

    public string Import(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            throw new FileNotFoundException("Το αρχείο λογοτύπου δεν βρέθηκε.", sourcePath);

        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!SupportedExtensions.Contains(extension))
            throw new InvalidDataException("Υποστηρίζονται αρχεία PNG, JPG, JPEG και BMP.");

        Directory.CreateDirectory(AssetsFolder);
        var destination = Path.Combine(AssetsFolder, $"school-logo{extension}");

        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destination),
                StringComparison.OrdinalIgnoreCase))
            return AppPaths.ToStoredPath(destination);

        foreach (var oldLogo in Directory.EnumerateFiles(AssetsFolder, "school-logo.*"))
        {
            if (!string.Equals(oldLogo, destination, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(oldLogo); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        File.Copy(sourcePath, destination, overwrite: true);
        try
        {
            Decode(File.ReadAllBytes(destination));
        }
        catch (Exception ex)
        {
            try { File.Delete(destination); } catch { }
            throw new InvalidDataException($"Η εικόνα δεν διαβάστηκε: {ex.Message}", ex);
        }

        // Στη φορητή λειτουργία κρατιέται σχετική διαδρομή, ώστε το λογότυπο να βρίσκεται
        // ακόμη κι όταν το φλασάκι πάρει άλλο γράμμα δίσκου.
        return AppPaths.ToStoredPath(destination);
    }

    public static ImageSource? LoadImage(string? path, bool grayscale = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = AppPaths.FromStoredPath(path);
        if (!File.Exists(path)) return null;

        try
        {
            // Διάβασμα από bytes και όχι από διαδρομή: το WPF κρατά στη μνήμη εικόνες ανά διαδρομή,
            // οπότε νέο λογότυπο με το ίδιο όνομα αρχείου εμφάνιζε το παλιό.
            BitmapSource bitmap = Decode(File.ReadAllBytes(path));
            if (!grayscale) return bitmap;

            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Gray32Float, null, 0);
            converted.Freeze();
            return converted;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Αποκωδικοποίηση εικόνας: πρώτα με το WPF (ίδιος τρόπος με τις εικόνες ερωτήσεων) και,
    /// αν αποτύχει, μέσω GDI+ με μετατροπή σε PNG.
    /// </summary>
    private static BitmapSource Decode(byte[] bytes)
    {
        try
        {
            return FromStream(new MemoryStream(bytes, writable: false));
        }
        catch (Exception wpfError)
        {
            try
            {
                using var input = new MemoryStream(bytes, writable: false);
                using var image = System.Drawing.Image.FromStream(input);
                using var png = new MemoryStream();
                image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                png.Position = 0;
                return FromStream(png);
            }
            catch
            {
                throw wpfError;
            }
        }
    }

    private static BitmapSource FromStream(Stream stream)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
