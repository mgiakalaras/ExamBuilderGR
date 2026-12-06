using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using ExamBuilderGR.Models;
using Microsoft.Toolkit.Uwp.Notifications;
using Microsoft.Win32;

namespace ExamBuilderGR.Services;

/// <summary>
/// Ο «φύλακας» υπενθυμίσεων: το ίδιο ExamBuilderGR.exe με την παράμετρο --reminders, χωρίς παράθυρο.
/// Ξεκινά με τα Windows, ελέγχει κάθε λεπτό το ημερολόγιο και βγάζει ειδοποίηση Windows όταν έρθει η ώρα.
/// Αν ο υπολογιστής ήταν κλειστός, οι υπενθυμίσεις που χάθηκαν εμφανίζονται μόλις ανοίξει (όσο έχουν ακόμη νόημα).
/// </summary>
public static class ReminderAgent
{
    public const string Argument = "--reminders";
    public const string CalendarArgument = "--calendar";
    private const string MutexName = "Local\\ExamBuilderGR-Reminders";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ExamBuilderGR Υπενθυμίσεις";

    private static readonly string StateFile = Path.Combine(AppPaths.DataRoot, "reminders-state.json");
    private static Mutex? _mutex;
    private static DispatcherTimer? _timer;

    private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ExamBuilderGR.exe");

    // ------------------------------------------------------------------ από την κύρια εφαρμογή

    public static bool IsRunning => Mutex.TryOpenExisting(MutexName, out var existing) && Dispose(existing);

    private static bool Dispose(Mutex mutex)
    {
        mutex.Dispose();
        return true;
    }

    /// <summary>
    /// Ενεργοποιεί ή απενεργοποιεί τις ειδοποιήσεις: εκκίνηση με τα Windows (όχι σε φορητή λειτουργία,
    /// γιατί το γράμμα του φλασακιού αλλάζει) και άμεσο ξεκίνημα του φύλακα.
    /// </summary>
    public static void Apply(ScheduleSettings settings)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
            if (settings.WindowsNotifications && !AppPaths.IsOnRemovableDrive)
                key.SetValue(RunValueName, $"\"{ExePath}\" {Argument}");
            else
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch
        {
            // Χωρίς δικαίωμα στο μητρώο: ο φύλακας θα τρέχει όσο τρέχει η εφαρμογή.
        }

        if (settings.WindowsNotifications && !IsRunning)
        {
            try
            {
                Process.Start(new ProcessStartInfo(ExePath, Argument) { UseShellExecute = false });
            }
            catch
            {
                // Αν δεν ξεκινήσει, θα ξεκινήσει στην επόμενη σύνδεση στα Windows.
            }
        }
    }

    // ------------------------------------------------------------------ λειτουργία φύλακα

    public static void Run(Application app)
    {
        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            app.Shutdown();
            return;
        }

        ToastNotificationManagerCompat.OnActivated += _ =>
        {
            try { Process.Start(new ProcessStartInfo(ExePath, CalendarArgument) { UseShellExecute = false }); }
            catch { /* ο χρήστης θα ανοίξει την εφαρμογή μόνος του */ }
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += (_, _) => Check(app);
        _timer.Start();
        Check(app);
    }

    private static void Check(Application app)
    {
        var data = ScheduleService.Load();
        if (!data.Settings.WindowsNotifications)
        {
            _timer?.Stop();
            app.Shutdown();
            return;
        }

        var now = DateTime.Now;
        var shown = LoadState();
        var changed = false;

        foreach (var entry in data.Entries.Where(e => e.Date >= now.Date.AddDays(-1)))
        {
            foreach (var reminder in ScheduleService.GetReminders(entry, data.Settings))
            {
                if (reminder.Due > now || reminder.Expires <= now || !shown.Add(reminder.Key)) continue;
                changed = true;
                try
                {
                    new ToastContentBuilder()
                        .AddArgument("entry", entry.Id.ToString("N"))
                        .AddText(reminder.Title)
                        .AddText(reminder.Body)
                        .AddAttributionText("ExamBuilder GR · Ημερολόγιο")
                        .Show();
                }
                catch
                {
                    // Ειδοποιήσεις απενεργοποιημένες στα Windows: τίποτα να κάνουμε.
                }
            }
        }

        if (changed) SaveState(shown);
    }

    private static HashSet<string> LoadState()
    {
        try
        {
            if (File.Exists(StateFile))
                return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(StateFile)) ?? new HashSet<string>();
        }
        catch
        {
            // κατεστραμμένο αρχείο: ξεκινάμε από την αρχή
        }
        return new HashSet<string>();
    }

    private static void SaveState(HashSet<string> shown)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            // Κρατάμε μόνο τις πρόσφατες, για να μη μεγαλώνει το αρχείο.
            var cutoff = DateTime.Now.AddDays(-90).ToString("yyyyMMdd");
            var kept = shown.Where(k => k.Length >= 12 && string.CompareOrdinal(k[^12..^4], cutoff) >= 0).ToHashSet();
            File.WriteAllText(StateFile, JsonSerializer.Serialize(kept));
        }
        catch
        {
            // Στη χειρότερη περίπτωση μια υπενθύμιση θα ξαναεμφανιστεί.
        }
    }
}
