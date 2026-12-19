using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// The Windows clipboard, with every memory format copied byte for byte so it can be put back. What
/// cannot be copied that way is refused rather than lost: cells copied in Excel (they would come back
/// as plain values), files that exist only inside another app, and very large or slow contents.
/// </summary>
public sealed unsafe partial class Win32Clipboard : IClipboard
{
    private const uint CF_BITMAP = 2, CF_METAFILEPICT = 3, CF_PALETTE = 9, CF_UNICODETEXT = 13, CF_ENHMETAFILE = 14;
    private const uint CF_OWNERDISPLAY = 0x80, CF_DSPTEXT = 0x81, CF_DSPENHMETAFILE = 0x8E, CF_PRIVATEFIRST = 0x200, CF_GDIOBJLAST = 0x3FF;
    private const uint GMEM_MOVEABLE = 2;
    private const long MaxBytes = 64L * 1024 * 1024;
    private static readonly TimeSpan MaxSaveTime = TimeSpan.FromMilliseconds(300);

    /// <summary>Formats only their own app can give: with one of these, the contents are not saved.</summary>
    private static readonly HashSet<string> NotOurs = new(StringComparer.OrdinalIgnoreCase)
        { "FileContents", "FileGroupDescriptorW", "FileGroupDescriptor", "XML Spreadsheet", "Biff12", "Biff8" };

    /// <summary>OLE bookkeeping of the app that copied: stale once the contents are ours.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        { "DataObject", "Ole Private Data" };

    private sealed record Saved(IReadOnlyList<(uint Format, byte[] Data)> Formats);

    public uint Sequence => GetClipboardSequenceNumber();

    public object? Save()
    {
        if (!Open()) return null;
        try
        {
            var watch = Stopwatch.StartNew();
            var names = new List<(uint Format, string Name)>();
            for (var f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f)) names.Add((f, NameOf(f)));
            if (names.Any(n => NotOurs.Contains(n.Name))) return null;
            var formats = new List<(uint, byte[])>();
            long total = 0;
            foreach (var (format, name) in names)
            {
                if (IsHandleOnly(format) || Skipped.Contains(name)) continue;
                var handle = GetClipboardData(format);
                if (handle == 0) continue;
                var size = (long)GlobalSize(handle);
                total += size;
                if (total > MaxBytes || watch.Elapsed > MaxSaveTime) return null;
                var from = GlobalLock(handle);
                if (from == null) continue;
                try
                {
                    var data = new byte[size];
                    new ReadOnlySpan<byte>(from, data.Length).CopyTo(data);
                    formats.Add((format, data));
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            return names.Count > 0 && formats.Count == 0 ? null : new Saved(formats);
        }
        finally
        {
            CloseClipboard();
        }
    }

    public bool SetText(string text, bool passing)
    {
        var bytes = new byte[(text.Length + 1) * 2];
        MemoryMarshal.AsBytes(text.AsSpan()).CopyTo(bytes);
        var formats = new List<(uint, byte[])> { (CF_UNICODETEXT, bytes) };
        if (passing) formats.AddRange(Private());
        if (!Open()) return false;
        try
        {
            return Put(formats);
        }
        finally
        {
            CloseClipboard();
        }
    }

    public bool Restore(object saved, uint onlyIf)
    {
        if (saved is not Saved contents || !Open()) return false;
        try
        {
            // Checked while it is open: nobody can change it between the check and the write.
            if (GetClipboardSequenceNumber() != onlyIf) return false;
            // Already in the history once: putting it back must not list it again.
            var known = contents.Formats.Select(f => f.Format).ToHashSet();
            return Put([.. contents.Formats, .. contents.Formats.Count == 0 ? [] : Private().Where(p => !known.Contains(p.Item1))]);
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static List<(uint, byte[])> Private() =>
    [
        (RegisterClipboardFormatW("CanIncludeInClipboardHistory"), BitConverter.GetBytes(0)),
        (RegisterClipboardFormatW("CanUploadToCloudClipboard"), BitConverter.GetBytes(0)),
    ];

    /// <summary>The clipboard is open: replaces what it holds.</summary>
    private static bool Put(IReadOnlyList<(uint Format, byte[] Data)> formats)
    {
        if (!EmptyClipboard()) return false;
        var all = true;
        foreach (var (format, data) in formats)
        {
            if (format == 0) continue;
            var handle = GlobalAlloc(GMEM_MOVEABLE, (nuint)Math.Max(1, data.Length));
            if (handle == 0) { all = false; continue; }
            var to = GlobalLock(handle);
            data.CopyTo(new Span<byte>(to, data.Length));
            GlobalUnlock(handle);
            if (SetClipboardData(format, handle) == 0) // taken: Windows owns the memory
            {
                GlobalFree(handle);
                all = false;
            }
        }
        return all;
    }

    /// <summary>Not plain memory: bitmaps and metafiles (Windows makes a bitmap again from the DIB beside it) and an owner's private handles.</summary>
    private static bool IsHandleOnly(uint format) =>
        format is CF_BITMAP or CF_METAFILEPICT or CF_PALETTE or CF_ENHMETAFILE
        || format is >= CF_OWNERDISPLAY and <= CF_DSPENHMETAFILE and not CF_DSPTEXT
        || format is >= CF_PRIVATEFIRST and <= CF_GDIOBJLAST;

    private static string NameOf(uint format)
    {
        if (format < 0xC000) return "";
        var buffer = stackalloc char[128];
        return new string(buffer, 0, Math.Max(0, GetClipboardFormatNameW(format, buffer, 128)));
    }

    /// <summary>Another app may have it open for a moment: tries for about 150 ms.</summary>
    private static bool Open()
    {
        for (var i = 0; i < 15; i++)
        {
            if (OpenClipboard(0)) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetClipboardSequenceNumber();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint owner);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll")]
    private static partial uint EnumClipboardFormats(uint format);

    [LibraryImport("user32.dll")]
    private static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll")]
    private static partial nint SetClipboardData(uint format, nint memory);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormatW(string name);

    [LibraryImport("user32.dll")]
    private static partial int GetClipboardFormatNameW(uint format, char* name, int max);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nuint GlobalSize(nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial void* GlobalLock(nint memory);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint memory);
}
