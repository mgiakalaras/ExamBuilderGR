using System.IO;
using System.IO.Pipes;

namespace ExamBuilderGR.Services;

/// <summary>
/// «Ένας κωδικός» του Teachdock: όταν το ExamBuilder ανοίγει από το Teachdock με ξεκλειδωμένη τη βάση του GradeBook,
/// το Teachdock του δίνει το κλειδί από ένα named pipe μίας χρήσης (όνομα στη μεταβλητή TEACHDOCK_KEY_PIPE),
/// ώστε η σύνδεση με το GradeBook να μη ζητήσει ξανά κωδικό. Αλλιώς ο κωδικός ζητείται όπως πριν.
/// </summary>
public static class TeachdockKeyHandoff
{
    public const string EnvironmentVariable = "TEACHDOCK_KEY_PIPE";
    private static readonly byte[] Magic = "TDK1"u8.ToArray();

    public static byte[]? Receive()
    {
        var pipeName = Environment.GetEnvironmentVariable(EnvironmentVariable);
        // Δεν περνά στον φύλακα υπενθυμίσεων ή σε άλλη διεργασία που θα ανοίξει το ExamBuilder.
        Environment.SetEnvironmentVariable(EnvironmentVariable, null);
        if (string.IsNullOrWhiteSpace(pipeName)) return null;
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.In, PipeOptions.CurrentUserOnly);
            client.Connect(5000);
            var buffer = new byte[Magic.Length + 32];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = client.Read(buffer, read, buffer.Length - read);
                if (n == 0) return null;
                read += n;
            }
            if (!buffer.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return null;
            var key = buffer[Magic.Length..];
            Array.Clear(buffer);
            return key;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
