using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Samesum.App;

/// <summary>Opens the app in a window of its own, without tabs or an address bar, using a browser that is already there.</summary>
internal static partial class Window
{
    /// <returns>A task that ends when the window is closed, or null when there is none to wait for.</returns>
    public static Task? Open(string address)
    {
        foreach (string browser in Browsers().Where(File.Exists))
        {
            try
            {
                // A profile of its own keeps the process ours to wait for. Otherwise it hands the address to a browser already open and ends.
                string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "samesum", "window");
                // Small enough for a laptop screen at 150%, and wide enough that no screen folds up.
                var start = new ProcessStartInfo(browser) { ArgumentList = { $"--app={address}", $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--window-size=1040,680" } };
                if (Process.Start(start) is not { } process) continue;
                // A browser that ends at once has failed, or passed the address on. Either way there is no window to wait for.
                if (process.WaitForExit(TimeSpan.FromSeconds(3))) { if (process.ExitCode == 0) return null; continue; }
                HideConsole();
                return process.WaitForExitAsync();
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { /* try the next one */ }
        }
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or PlatformNotSupportedException) { /* the address is printed */ }
        return null;
    }

    private static IEnumerable<string> Browsers()
    {
        if (OperatingSystem.IsWindows())
        {
            string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)];
            return new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" }.SelectMany(b => roots.Select(r => Path.Combine(r, b)));
        }
        return OperatingSystem.IsMacOS()
            ? ["/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge"]
            : ["/usr/bin/microsoft-edge", "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser"];
    }

    private static void HideConsole()
    {
        // Only a console opened for this program by a double click, not one the person is typing in.
        if (OperatingSystem.IsWindows() && GetConsoleProcessList(new uint[2], 2) == 1) ShowWindow(GetConsoleWindow(), 0);
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleProcessList([Out] uint[] processes, uint count);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetConsoleWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr window, int command);
}
