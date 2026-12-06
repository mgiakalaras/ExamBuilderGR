using System.IO;

namespace ExamBuilderGR.Services;

/// <summary>
/// Πού αποθηκεύονται τα δεδομένα της εφαρμογής.
/// Κανονική λειτουργία: Έγγραφα\ExamBuilder GR.
/// Φορητή λειτουργία (USB): αν δίπλα στο ExamBuilderGR.exe υπάρχει το αρχείο «portable.txt»,
/// όλα τα δεδομένα (διαγωνίσματα, πρότυπα, βιβλιοθήκη, ρυθμίσεις, λογότυπα) γράφονται στον
/// φάκελο «Data» δίπλα στο exe, ώστε να ταξιδεύουν μαζί με το φλασάκι.
/// </summary>
public static class AppPaths
{
    public const string PortableMarkerFile = "portable.txt";

    public static string AppFolder { get; } = AppContext.BaseDirectory;

    public static bool IsPortable { get; } = File.Exists(Path.Combine(AppFolder, PortableMarkerFile));

    public static string DataRoot { get; } = IsPortable
        ? Path.Combine(AppFolder, "Data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ExamBuilder GR");

    /// <summary>
    /// Στη φορητή λειτουργία τα αρχεία μέσα στο φλασάκι κρατιούνται με σχετική διαδρομή,
    /// γιατί το γράμμα του δίσκου (E:, F: …) αλλάζει από υπολογιστή σε υπολογιστή.
    /// </summary>
    public static string ToStoredPath(string path)
    {
        if (!IsPortable) return path;
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(AppFolder);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(root, full)
            : full;
    }

    /// <summary>Το πρόγραμμα τρέχει από φλασάκι (αφαιρούμενο δίσκο): εκεί δεν ξεκινά τίποτα με τα Windows.</summary>
    public static bool IsOnRemovableDrive
    {
        get
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(AppFolder));
                return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Removable;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException)
            {
                return false;
            }
        }
    }

    public static string FromStoredPath(string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(AppFolder, path));
}
