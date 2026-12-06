using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ExamBuilderGR.Services;

public static class ThemeManager
{
    public const string DefaultTheme = "Obsidian";

    private static readonly Dictionary<string, string> Themes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Obsidian"] = "Themes/Obsidian.xaml",
        ["Aurora"] = "Themes/Aurora.xaml",
        ["Nord"] = "Themes/Nord.xaml",
        ["Monokai"] = "Themes/Monokai.xaml",
        ["Classic Light"] = "Themes/ClassicLight.xaml"
    };

    private static bool _windowHookRegistered;

    public static IReadOnlyCollection<string> AvailableThemes => Themes.Keys;

    public static bool IsDark =>
        Application.Current?.TryFindResource("IsDarkTheme") is bool value && value;

    public static void Apply(string themeName)
    {
        if (!Themes.TryGetValue(themeName, out var uri)) return;

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var oldTheme = dictionaries.FirstOrDefault(d => d.Source?.OriginalString.StartsWith("Themes/", StringComparison.OrdinalIgnoreCase) == true);
        if (oldTheme is not null) dictionaries.Remove(oldTheme);

        dictionaries.Insert(0, new ResourceDictionary { Source = new Uri(uri, UriKind.Relative) });

        foreach (Window window in Application.Current.Windows)
            ApplyTitleBar(window);
    }

    /// <summary>
    /// Κάνει τη γραμμή τίτλου των Windows σκούρα στα σκούρα θέματα (Windows 10 20H1+ / Windows 11),
    /// για όλα τα παράθυρα της εφαρμογής, και όσα ανοίξουν αργότερα.
    /// </summary>
    public static void RegisterWindowHook()
    {
        if (_windowHookRegistered) return;
        _windowHookRegistered = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => { if (sender is Window window) ApplyTitleBar(window); }));
    }

    public static void ApplyTitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var useDark = IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref useDark, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, DwmUseImmersiveDarkModeLegacy, ref useDark, sizeof(int));
        }
        catch
        {
            // Σε παλαιότερα Windows η γραμμή τίτλου απλώς μένει όπως είναι.
        }
    }

    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeLegacy = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
