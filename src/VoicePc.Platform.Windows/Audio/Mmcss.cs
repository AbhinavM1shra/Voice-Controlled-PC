using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace VoicePc.Platform.Windows.Audio;

/// <summary>
/// The Multimedia Class Scheduler Service: a thread that joins the "Audio" task is scheduled ahead of
/// ordinary work, as Windows recommends for threads that service audio buffers. Leaving is automatic
/// on dispose. Failure is not fatal (the thread keeps its normal priority).
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class Mmcss
{
    public static IDisposable Join(string task)
    {
        uint index = 0;
        nint handle = AvSetMmThreadCharacteristicsW(task, ref index);
        return new Membership(handle);
    }

    private sealed class Membership(nint handle) : IDisposable
    {
        private nint handle = handle;

        public void Dispose()
        {
            if (handle != 0)
            {
                AvRevertMmThreadCharacteristics(handle);
                handle = 0;
            }
        }
    }

    [LibraryImport("avrt.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

    [LibraryImport("avrt.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AvRevertMmThreadCharacteristics(nint avrtHandle);
}
