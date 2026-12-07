namespace Precue;

internal enum ScanStatus
{
    NoIndicator,
    OverflowIndicator,
    Incomplete,
    NoSupportedEntries,
    BitmapInconsistency,
}

internal readonly record struct ScanResult(ScanStatus Status, string Detail, bool Partial = false)
{
    public string Title => Status switch
    {
        ScanStatus.OverflowIndicator => "Known bitmap overflow indicator",
        ScanStatus.BitmapInconsistency => "Bitmap header inconsistency",
        ScanStatus.NoIndicator => "No matching indicator found",
        ScanStatus.NoSupportedEntries => "No supported files in this ZIP",
        _ => "Scan incomplete",
    };

    public int ExitCode => Status switch
    {
        ScanStatus.NoIndicator => 0,
        ScanStatus.OverflowIndicator or ScanStatus.BitmapInconsistency => 1,
        ScanStatus.NoSupportedEntries => 3,
        _ => 2,
    };

    internal bool HasIncompleteCoverage => Partial || Status == ScanStatus.Incomplete;

    internal ScanResult WithIncompleteCoverage(string reason) => Status switch
    {
        ScanStatus.OverflowIndicator or ScanStatus.BitmapInconsistency =>
            this with { Detail = $"{Detail}\nScan incomplete. {reason}", Partial = true },
        ScanStatus.Incomplete => Incomplete($"{Detail}\n{reason}"),
        _ => Incomplete(reason),
    };

    internal static ScanResult NoIndicator() => new(ScanStatus.NoIndicator,
        "This check covers bitmap headers related to the known FL Studio issue.");

    internal static ScanResult Incomplete(string detail) => new(ScanStatus.Incomplete, detail);
}

internal enum InputKind
{
    Unsupported,
    Project,
    Preset,
    Bitmap,
    Dib,
    Archive,
}

internal static class InputScanner
{
    internal const long MaxInputBytes = 4L * 1024 * 1024 * 1024;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private static readonly Dictionary<string, InputKind> KnownExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".flp"] = InputKind.Project,
        [".fst"] = InputKind.Preset,
        [".bmp"] = InputKind.Bitmap,
        [".dib"] = InputKind.Dib,
        [".zip"] = InputKind.Archive,
    };

    internal static IEnumerable<string> Extensions => KnownExtensions.Keys;

    internal static InputKind KindOf(string path) => KnownExtensions.GetValueOrDefault(Path.GetExtension(path));

    internal static ScanResult Scan(string path)
    {
        InputKind kind = KindOf(path);
        if (kind == InputKind.Unsupported)
            return ScanResult.Incomplete("Select an .flp, .fst, .bmp, .dib, or .zip file.");

        try
        {
            var attributes = File.GetAttributes(path);
            // Skip cloud placeholders to avoid fetching content during an on-demand scan.
            const FileAttributes recallFlags = FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess;
            if ((attributes & recallFlags) != 0)
                return ScanResult.Incomplete("The file is offline. Make it available locally before scanning.");
            if ((attributes & FileAttributes.Directory) != 0)
                return ScanResult.Incomplete("Select a file.");

            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024);
            return kind == InputKind.Archive ? ZipScanner.Scan(file) : ScanContent(file, file.Length, kind);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return ScanResult.Incomplete($"The file could not be read. {exception.Message}");
        }
    }

    internal static ScanResult ScanContent(Stream input, long length, InputKind kind, uint? expectedCrc = null)
    {
        if (length < 0 || length > MaxInputBytes)
            return ScanResult.Incomplete("The file size is invalid or exceeds the 4 GiB scan limit.");

        using var reader = new ScanReader(input, length, expectedCrc);
        var result = kind switch
        {
            InputKind.Project or InputKind.Preset => FlpScanner.Scan(reader, kind),
            InputKind.Bitmap or InputKind.Dib => BitmapScanner.ScanFile(reader, kind),
            _ => ScanResult.Incomplete("This file type cannot be scanned here."),
        };
        if (result.HasIncompleteCoverage)
            return result;
        try
        {
            return reader.Finish(result);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return result.WithIncompleteCoverage("The remaining file data could not be read.");
        }
    }
}
