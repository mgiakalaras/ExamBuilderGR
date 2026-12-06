using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using ExamBuilderGR.Models;

namespace ExamBuilderGR.Services;

/// <summary>
/// Ημερολόγιο διαγωνισμάτων: αποθήκευση στο schedule.json του φακέλου δεδομένων και υπολογισμός υπενθυμίσεων.
/// Το διαβάζουν και η εφαρμογή και ο μικρός «φύλακας» υπενθυμίσεων που τρέχει με τα Windows.
/// </summary>
public static class ScheduleService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public static readonly CultureInfo Greek = CultureInfo.GetCultureInfo("el-GR");

    public static string FilePath { get; } = Path.Combine(AppPaths.DataRoot, "schedule.json");

    public static ScheduleData Load()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(FilePath)) return new ScheduleData();
                return JsonSerializer.Deserialize<ScheduleData>(File.ReadAllText(FilePath), Options) ?? new ScheduleData();
            }
            catch (IOException)
            {
                Thread.Sleep(150); // το γράφει εκείνη τη στιγμή η άλλη διεργασία
            }
            catch (JsonException)
            {
                return new ScheduleData();
            }
        }
        return new ScheduleData();
    }

    public static void Save(ScheduleData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, Options));
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>Προεπιλεγμένη προθεσμία ειδοποίησης: π.χ. διαγώνισμα 14/1 → ειδοποίηση έως 14/12.</summary>
    public static DateTime DefaultNotifyBy(DateTime examDate, ScheduleSettings settings) =>
        examDate.Date.AddMonths(-Math.Max(0, settings.NotifyMonthsBefore)).AddDays(-Math.Max(0, settings.NotifyDaysBefore));

    public static DateTime ExamStart(ScheduledExam entry) => entry.Date.Date + (entry.StartTime ?? new TimeSpan(8, 15, 0));

    /// <summary>Οι υπενθυμίσεις ενός διαγωνίσματος, σύμφωνα με τις ρυθμίσεις και τα «έγινε» του χρήστη.</summary>
    public static IReadOnlyList<Reminder> GetReminders(ScheduledExam entry, ScheduleSettings settings)
    {
        var at = settings.ReminderTimeOfDay;
        var date = entry.Date.Date;
        var notifyBy = entry.NotifyBy.Date;
        var when = date.ToString("dddd d/M", Greek);
        var list = new List<Reminder>();

        if (!entry.StudentsNotified)
        {
            var prep = notifyBy.AddDays(-Math.Max(0, settings.PrepDaysBeforeNotify));
            list.Add(new Reminder(entry.Id, ReminderKind.Prep, prep + at, notifyBy.AddDays(1),
                $"Ετοίμασε ύλη · {entry.Display}",
                $"Ως {notifyBy.ToString("d/M", Greek)} πρέπει να ειδοποιήσεις τους μαθητές ({entry.Kind}: {when}). Ετοίμασε την ύλη και τις φωτοτυπίες της."));
            list.Add(new Reminder(entry.Id, ReminderKind.Notify, notifyBy + at, date,
                $"Ειδοποίησε τους μαθητές · {entry.Display}",
                $"Σήμερα είναι η προθεσμία ({entry.Kind}: {when}). Ανακοίνωσε ημερομηνία και ύλη."));
        }

        if (!entry.CopiesReady)
        {
            var print = date.AddDays(-Math.Max(0, settings.PrintDaysBefore));
            list.Add(new Reminder(entry.Id, ReminderKind.Print, print + at, ExamStart(entry),
                $"Φωτοτυπίες θεμάτων · {entry.Display}",
                $"{entry.Kind}: {when}. Τύπωσε και φωτοτύπησε τα θέματα."));
        }

        var start = entry.StartTime is { } t ? $" στις {t:hh\\:mm}" : string.Empty;
        list.Add(new Reminder(entry.Id, ReminderKind.ExamDay, date + at, date.AddDays(1),
            $"Σήμερα γράφει · {entry.Display}",
            $"{entry.Kind}{start}.{(entry.CopiesReady ? string.Empty : " Έχεις έτοιμες τις φωτοτυπίες;")}"));

        return list.OrderBy(r => r.Due).ToList();
    }

    /// <summary>Κείμενο ανακοίνωσης για τους μαθητές (ημερομηνία + ύλη), έτοιμο για επικόλληση.</summary>
    public static string Announcement(ScheduledExam entry)
    {
        var text = new StringBuilder();
        text.AppendLine($"{entry.Kind} {entry.Course} — {entry.Section}".Trim(' ', '—'));
        text.Append($"Ημερομηνία: {entry.Date.ToString("dddd d MMMM yyyy", Greek)}");
        if (entry.StartTime is { } t) text.Append($", ώρα {t:hh\\:mm}");
        text.AppendLine();
        if (!string.IsNullOrWhiteSpace(entry.Syllabus))
        {
            text.AppendLine();
            text.AppendLine("Ύλη:");
            text.AppendLine(entry.Syllabus.Trim());
        }
        return text.ToString().TrimEnd();
    }

    public static string KindLabel(ReminderKind kind) => kind switch
    {
        ReminderKind.Prep => "Ετοιμασία ύλης",
        ReminderKind.Notify => "Ειδοποίηση μαθητών",
        ReminderKind.Print => "Φωτοτυπίες θεμάτων",
        _ => "Ημέρα διαγωνίσματος"
    };
}
