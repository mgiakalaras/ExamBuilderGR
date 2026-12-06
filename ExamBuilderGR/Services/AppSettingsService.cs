using System.IO;
using System.Text.Json;

namespace ExamBuilderGR.Services;

public sealed class AppSettings
{
    public List<string> RecentFiles { get; set; } = new();

    /// <summary>
    /// Από την 1.1.0 το προεπιλεγμένο θέμα είναι σκούρο. Η μετάβαση γίνεται μία φορά.
    /// </summary>
    public bool DarkThemeMigrationDone { get; set; }

    /// <summary>Τελευταία επιλογή στην Τράπεζα Θεμάτων (τύπος σχολείου, τάξη, μάθημα).</summary>
    public int? TrapezaTypeId { get; set; }
    public int? TrapezaClassId { get; set; }
    public int? TrapezaLessonId { get; set; }

    /// <summary>Διαδρομή της βάσης του GradeBook GR, αν δεν είναι η προεπιλεγμένη (π.χ. φορητό GradeBook).</summary>
    public string? GradebookDbPath { get; set; }
}

/// <summary>
/// Ρυθμίσεις εφαρμογής που δεν αφορούν το σχολείο (πρόσφατα αρχεία κ.λπ.).
/// Αποθηκεύονται στο app-settings.json δίπλα στις ρυθμίσεις σχολείου.
/// </summary>
public sealed class AppSettingsService
{
    private const int MaxRecentFiles = 10;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly string _settingsFile;

    public AppSettingsService(string rootFolder)
    {
        _settingsFile = Path.Combine(rootFolder, "app-settings.json");
    }


    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsFile)) return new AppSettings();
            var json = File.ReadAllText(_settingsFile);
            return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsFile)!);
            File.WriteAllText(_settingsFile, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // Οι ρυθμίσεις εφαρμογής δεν πρέπει ποτέ να διακόπτουν την εργασία του χρήστη.
        }
    }

    public static void PushRecent(AppSettings settings, string path)
    {
        settings.RecentFiles.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        settings.RecentFiles.Insert(0, path);
        if (settings.RecentFiles.Count > MaxRecentFiles)
            settings.RecentFiles.RemoveRange(MaxRecentFiles, settings.RecentFiles.Count - MaxRecentFiles);
    }
}
