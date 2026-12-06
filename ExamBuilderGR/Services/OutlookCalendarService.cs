using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ExamBuilderGR.Models;

namespace ExamBuilderGR.Services;

/// <summary>
/// Πέρασμα του προγραμματισμού στο ημερολόγιο του Outlook (και από εκεί στο κινητό, αν ο λογαριασμός συγχρονίζεται).
/// • Κλασικό Outlook εγκατεστημένο: ραντεβού απευθείας, με υπενθύμιση· σε μετάθεση μετακινούνται τα ίδια ραντεβού.
/// • Αλλιώς: αρχείο .ics που ανοίγει στο νέο Outlook / Ημερολόγιο των Windows.
/// </summary>
public static class OutlookCalendarService
{
    private const int OlAppointmentItem = 1;
    private const int OlFolderDeletedItems = 3;
    private const int OlFree = 0;
    private const int OlBusy = 2;
    private const string Category = "ExamBuilder GR";

    public static bool IsClassicOutlookInstalled => Type.GetTypeFromProgID("Outlook.Application") is not null;

    private sealed record Item(string Key, string Subject, DateTime Start, int Minutes, int ReminderMinutes, bool Busy, string Body);

    /// <summary>Τα ραντεβού ενός διαγωνίσματος: οι υπενθυμίσεις (15΄) και το ίδιο το διαγώνισμα με πρωινή υπενθύμιση.</summary>
    private static List<Item> BuildItems(ScheduledExam entry, ScheduleSettings settings)
    {
        var body = ScheduleService.Announcement(entry);
        if (!string.IsNullOrWhiteSpace(entry.Notes)) body += "\n\nΣημειώσεις: " + entry.Notes.Trim();

        var items = ScheduleService.GetReminders(entry, settings)
            .Where(r => r.Kind != ReminderKind.ExamDay)
            .Select(r => new Item(r.Kind.ToString(), $"{r.Title}", r.Due, 15, 0, false, r.Body + "\n\n" + body))
            .ToList();

        var start = ScheduleService.ExamStart(entry);
        var morning = entry.Date.Date + settings.ReminderTimeOfDay;
        var reminderMinutes = start > morning ? (int)(start - morning).TotalMinutes : 15;
        items.Add(new Item("Exam", $"{entry.Kind}: {entry.Display}", start, 45, reminderMinutes, true, body));
        return items;
    }

    /// <summary>Δημιουργεί ή ενημερώνει τα ραντεβού στο Outlook και σβήνει όσα δεν χρειάζονται πια.</summary>
    public static void Sync(ScheduledExam entry, ScheduleSettings settings)
    {
        Run((app, session) =>
        {
            var deletedFolderId = (string)session.GetDefaultFolder(OlFolderDeletedItems).EntryID;
            var wanted = BuildItems(entry, settings);

            foreach (var item in wanted)
            {
                dynamic? appointment = Find(session, entry, item.Key, deletedFolderId);
                appointment ??= app.CreateItem(OlAppointmentItem);
                appointment.Subject = item.Subject;
                appointment.Start = item.Start;
                appointment.Duration = item.Minutes;
                appointment.Body = item.Body;
                appointment.Location = entry.Section;
                appointment.BusyStatus = item.Busy ? OlBusy : OlFree;
                appointment.ReminderSet = true;
                appointment.ReminderMinutesBeforeStart = item.ReminderMinutes;
                appointment.Categories = Category;
                appointment.Save();
                entry.OutlookIds[item.Key] = (string)appointment.EntryID;
                Marshal.FinalReleaseComObject(appointment);
            }

            foreach (var key in entry.OutlookIds.Keys.Except(wanted.Select(w => w.Key)).ToList())
            {
                dynamic? stale = Find(session, entry, key, deletedFolderId);
                if (stale is not null)
                {
                    stale.Delete();
                    Marshal.FinalReleaseComObject(stale);
                }
                entry.OutlookIds.Remove(key);
            }
        });
    }

    public static void Delete(ScheduledExam entry)
    {
        if (entry.OutlookIds.Count == 0) return;
        Run((_, session) =>
        {
            var deletedFolderId = (string)session.GetDefaultFolder(OlFolderDeletedItems).EntryID;
            foreach (var key in entry.OutlookIds.Keys.ToList())
            {
                dynamic? appointment = Find(session, entry, key, deletedFolderId);
                appointment?.Delete();
            }
            entry.OutlookIds.Clear();
        });
    }

    private static dynamic? Find(dynamic session, ScheduledExam entry, string key, string deletedFolderId)
    {
        if (!entry.OutlookIds.TryGetValue(key, out var id)) return null;
        try
        {
            dynamic appointment = session.GetItemFromID(id);
            // Ραντεβού που ο χρήστης έσβησε στο Outlook: δεν το «αναστήνουμε» από τα Διαγραμμένα, φτιάχνουμε νέο.
            return (string)appointment.Parent.EntryID == deletedFolderId ? null : appointment;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static void Run(Action<dynamic, dynamic> action)
    {
        var type = Type.GetTypeFromProgID("Outlook.Application")
                   ?? throw new InvalidOperationException("Δεν βρέθηκε το κλασικό Outlook σε αυτόν τον υπολογιστή.");
        dynamic app = Activator.CreateInstance(type)!;
        dynamic session = app.GetNamespace("MAPI");
        try
        {
            action(app, session);
        }
        catch (COMException ex)
        {
            throw new InvalidOperationException($"Το Outlook δεν δέχτηκε την αλλαγή: {ex.Message}", ex);
        }
        finally
        {
            Marshal.FinalReleaseComObject(session);
            Marshal.FinalReleaseComObject(app);
        }
    }

    // ------------------------------------------------------------------ .ics

    /// <summary>Γράφει αρχείο .ics με τα ραντεβού των διαγωνισμάτων (ίδια UID, ώστε η επανεισαγωγή να ενημερώνει).</summary>
    public static string ExportIcs(IEnumerable<ScheduledExam> entries, ScheduleSettings settings, string fileName)
    {
        var ics = new StringBuilder();
        ics.Append("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Nyx Systems//ExamBuilder GR//EL\r\nCALSCALE:GREGORIAN\r\nMETHOD:PUBLISH\r\n");
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

        foreach (var entry in entries)
        {
            foreach (var item in BuildItems(entry, settings))
            {
                ics.Append("BEGIN:VEVENT\r\n");
                ics.Append($"UID:{entry.Id:N}-{item.Key}@exambuilder.gr\r\n");
                ics.Append($"SEQUENCE:{entry.Revision}\r\n");
                ics.Append($"DTSTAMP:{stamp}\r\n");
                ics.Append($"DTSTART:{Utc(item.Start)}\r\n");
                ics.Append($"DTEND:{Utc(item.Start.AddMinutes(item.Minutes))}\r\n");
                ics.Append(Fold($"SUMMARY:{Escape(item.Subject)}"));
                ics.Append(Fold($"LOCATION:{Escape(entry.Section)}"));
                ics.Append(Fold($"DESCRIPTION:{Escape(item.Body)}"));
                ics.Append($"CATEGORIES:{Category}\r\n");
                ics.Append(item.Busy ? "TRANSP:OPAQUE\r\n" : "TRANSP:TRANSPARENT\r\n");
                ics.Append($"BEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:{Escape(item.Subject)}\r\nTRIGGER:-PT{item.ReminderMinutes}M\r\nEND:VALARM\r\n");
                ics.Append("END:VEVENT\r\n");
            }
        }
        ics.Append("END:VCALENDAR\r\n");

        var folder = Path.Combine(AppPaths.DataRoot, "Ημερολόγιο");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName);
        File.WriteAllText(path, ics.ToString(), new UTF8Encoding(false));
        return path;
    }

    private static string Utc(DateTime local) =>
        local.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n");

    /// <summary>Γραμμές έως 75 bytes (RFC 5545), χωρίς να κόβεται ελληνικός χαρακτήρας στη μέση.</summary>
    private static string Fold(string line)
    {
        var result = new StringBuilder();
        var bytes = 0;
        foreach (var ch in line)
        {
            var size = Encoding.UTF8.GetByteCount(ch.ToString());
            if (bytes + size > 73)
            {
                result.Append("\r\n ");
                bytes = 1;
            }
            result.Append(ch);
            bytes += size;
        }
        return result.Append("\r\n").ToString();
    }
}
