namespace FolioEdit;

/// <summary>Optional measurement output (FOLIOEDIT_TRACE=file). Costs one null check when off.</summary>
internal static class Diagnostics
{
    public static readonly string? TraceFile = Environment.GetEnvironmentVariable("FOLIOEDIT_TRACE") is { Length: > 0 } f ? f : null;

    public static bool Enabled => TraceFile is not null;

    public static void Write(string line)
    {
        if (TraceFile is null) return;
        try { File.AppendAllText(TraceFile, line + "\n"); } catch (IOException) { }
    }
}
