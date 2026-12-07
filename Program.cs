using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Precue;

internal static partial class Program
{
    private const string MenuLabel = "Scan with Precue";
    private const string AppName = "Precue";
    private const int AssociationChanged = 0x08000000;
    private const uint SetForeground = 0x00010000;
    private const uint WarningIcon = 0x30;
    private const uint InfoIcon = 0x40;
    private const uint YesNo = 0x04;
    private const uint DefaultNo = 0x0100;
    private const int Yes = 6;

    private static int Main(string[] args)
    {
        if (args is ["--scan", var selectedPath])
        {
            var result = InputScanner.Scan(selectedPath);
            uint icon = result.ExitCode is 1 or 2 ? WarningIcon : InfoIcon;
            _ = MessageBox(0, $"{Path.GetFileName(selectedPath)}\n\n{result.Title}\n{result.Detail}",
                AppName, SetForeground | icon);
            return result.ExitCode;
        }

        if (args.Length == 0)
            return ConfigureMenuInteractively();

        _ = AttachConsole(uint.MaxValue);
        if (args is ["--check", var path])
        {
            var result = InputScanner.Scan(path);
            Console.WriteLine($"{result.Title}. {result.Detail}");
            return result.ExitCode;
        }

        if (args is ["--install"] or ["--uninstall"])
        {
            try
            {
                SetExplorerMenu(install: args[0] == "--install");
                return 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                Console.Error.WriteLine($"Could not update the Explorer menu. {exception.Message}");
                return 2;
            }
        }

        Console.Error.WriteLine("Use --install, --uninstall, or --check <file>.");
        return 2;
    }

    private static int ConfigureMenuInteractively()
    {
        try
        {
            bool installedHere = HasExplorerMenu();
            string prompt = installedHere
                ? $"Remove the {MenuLabel} menu action for this Windows account?"
                : $"Add {MenuLabel} to the File Explorer menu for FLP, FST, BMP, DIB, and ZIP files?\n\n"
                  + "Keep this executable in a permanent folder. The menu uses its current location.";
            if (MessageBox(0, prompt, AppName, SetForeground | InfoIcon | YesNo | DefaultNo) != Yes)
                return 0;

            SetExplorerMenu(install: !installedHere);
            string message = installedHere
                ? "Explorer menu action removed."
                : $"Explorer menu action added. Right-click a supported file and select {MenuLabel}. "
                  + "If Explorer shows the compact menu, choose Show more options.";
            _ = MessageBox(0, message, AppName, SetForeground | InfoIcon);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            _ = MessageBox(0, $"Could not update the Explorer menu. {exception.Message}", AppName,
                SetForeground | WarningIcon);
            return 2;
        }
    }

    private static bool HasExplorerMenu()
    {
        string expected = ExplorerCommand();
        foreach (string extension in InputScanner.Extensions)
        {
            using var key = Registry.CurrentUser.OpenSubKey($"{VerbPath(extension)}\\command");
            if (key?.GetValue(string.Empty) as string != expected)
                return false;
        }
        return true;
    }

    private static void SetExplorerMenu(bool install)
    {
        string? commandLine = install ? ExplorerCommand() : null;
        foreach (string extension in InputScanner.Extensions)
        {
            string path = VerbPath(extension);
            if (commandLine is null)
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
                continue;
            }

            using var verb = Registry.CurrentUser.CreateSubKey(path);
            verb.SetValue("MUIVerb", MenuLabel);
            verb.SetValue("MultiSelectModel", "Single");
            verb.SetValue("NeverDefault", string.Empty);
            using var command = verb.CreateSubKey("command");
            command.SetValue(string.Empty, commandLine);
        }
        SHChangeNotify(AssociationChanged, 0, 0, 0);
    }

    // Reuse the original per-user verb so upgrading replaces its menu entry.
    private static string VerbPath(string extension) =>
        $@"Software\Classes\SystemFileAssociations\{extension}\shell\FlpDetector.Scan";

    private static string ExplorerCommand()
    {
        string executable = Environment.ProcessPath
            ?? throw new IOException("Could not determine the executable location.");
        return $"\"{executable}\" --scan \"%1\"";
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint firstItem, nint secondItem);

    [LibraryImport("kernel32.dll", EntryPoint = "AttachConsole")]
    private static partial int AttachConsole(uint processId);
}
