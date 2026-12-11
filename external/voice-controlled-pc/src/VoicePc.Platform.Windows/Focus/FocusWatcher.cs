using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using VoicePc.Routing;

namespace VoicePc.Platform.Windows.Focus;

/// <summary>
/// Tells Layer 4 whether a text field has keyboard focus, so the mode can follow focus (architecture
/// doc, Layer 4: Dictation "focus inside a text field", Command "focus outside a text field"). A
/// stop-gap until Layer 6's snapshot service: it asks UI Automation for the focused element a few
/// times a second, on its own multithreaded-apartment thread as the doc prescribes for UIA calls.
/// </summary>
/// <remarks>
/// A focused element counts as a text field when its control type is Edit or Document, its Value
/// pattern (if any) is writable, and for a Document the Text pattern is available — which keeps a
/// web page's read-only document out. Password fields are reported as such and nothing of their
/// content is read.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class FocusWatcher : IDisposable
{
    private const int UIA_ProcessIdPropertyId = 30002;
    private const int UIA_ControlTypePropertyId = 30003;
    private const int UIA_IsPasswordPropertyId = 30019;
    private const int UIA_IsTextPatternAvailablePropertyId = 30040;
    private const int UIA_IsValuePatternAvailablePropertyId = 30043;
    private const int UIA_ValueIsReadOnlyPropertyId = 30046;
    private const int ControlTypeComboBox = 50003;
    private const int ControlTypeEdit = 50004;
    private const int ControlTypeDocument = 50030;

    private static readonly Guid CLSID_CUIAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");

    private readonly TimeSpan interval;
    private readonly Thread thread;
    private readonly ManualResetEventSlim stop = new(false);
    private readonly Dictionary<int, string> processNames = [];
    private FocusInfo? last;

    /// <param name="interval">How often to look; 250 ms keeps a mode switch well ahead of the next utterance.</param>
    public FocusWatcher(TimeSpan? interval = null)
    {
        this.interval = interval ?? TimeSpan.FromMilliseconds(250);
        thread = new Thread(Run) { IsBackground = true, Name = "VoicePc focus watcher" };
        thread.SetApartmentState(ApartmentState.MTA);
    }

    /// <summary>Raised on the watcher's thread when the focused element's kind changes.</summary>
    public event Action<FocusInfo>? Changed;

    /// <summary>Raised once if UI Automation cannot be used; the mode then stays where it is.</summary>
    public event Action<string>? Failed;

    public void Start() => thread.Start();

    public void Dispose()
    {
        stop.Set();
        if (thread.IsAlive)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }
        stop.Dispose();
    }

    private void Run()
    {
        IUIAutomation automation;
        try
        {
            var type = Type.GetTypeFromCLSID(CLSID_CUIAutomation, throwOnError: true)!;
            automation = (IUIAutomation)Activator.CreateInstance(type)!;
        }
        catch (Exception ex)
        {
            Failed?.Invoke($"UI Automation unavailable: {ex.Message}");
            return;
        }
        while (!stop.Wait(interval))
        {
            FocusInfo? info = null;
            try
            {
                info = Describe(automation);
            }
            catch (COMException)
            {
                // The element went away between calls; look again next time.
            }
            catch (InvalidCastException)
            {
            }
            if (info is not null && (last is null || info.IsTextInput != last.IsTextInput || info.IsPassword != last.IsPassword
                || info.Application != last.Application || info.ControlType != last.ControlType))
            {
                last = info;
                Changed?.Invoke(info);
            }
        }
        Marshal.ReleaseComObject(automation);
    }

    private FocusInfo? Describe(IUIAutomation automation)
    {
        IUIAutomationElement? element = null;
        try
        {
            element = automation.GetFocusedElement();
            if (element is null)
            {
                return null;
            }
            int pid = Int(element, UIA_ProcessIdPropertyId);
            if (pid == Environment.ProcessId)
            {
                // Our own status bar or panels (Layer 9): never a reason to change mode.
                return null;
            }
            int controlType = Int(element, UIA_ControlTypePropertyId);
            bool password = Bool(element, UIA_IsPasswordPropertyId);
            bool valuePattern = Bool(element, UIA_IsValuePatternAvailablePropertyId);
            bool readOnly = valuePattern && Bool(element, UIA_ValueIsReadOnlyPropertyId);
            bool textPattern = Bool(element, UIA_IsTextPatternAvailablePropertyId);
            bool textInput = controlType switch
            {
                ControlTypeEdit => !readOnly,
                ControlTypeComboBox => valuePattern && !readOnly,
                ControlTypeDocument => textPattern && !readOnly,
                _ => false,
            };
            return new FocusInfo(textInput, password, ProcessName(pid), ControlTypeName(controlType), null);
        }
        finally
        {
            if (element is not null)
            {
                Marshal.ReleaseComObject(element);
            }
        }
    }

    private string? ProcessName(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }
        if (!processNames.TryGetValue(pid, out var name))
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                name = p.ProcessName;
            }
            catch (ArgumentException)
            {
                name = null;
            }
            catch (InvalidOperationException)
            {
                name = null;
            }
            if (processNames.Count > 256)
            {
                processNames.Clear();
            }
            processNames[pid] = name ?? "";
        }
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private static string ControlTypeName(int id) => id switch
    {
        ControlTypeEdit => "Edit",
        ControlTypeDocument => "Document",
        ControlTypeComboBox => "ComboBox",
        50000 => "Button",
        50033 => "Pane",
        50032 => "Window",
        50025 => "Custom",
        50020 => "Text",
        50007 => "ListItem",
        50008 => "List",
        50011 => "MenuItem",
        50023 => "Tree",
        50024 => "TreeItem",
        50019 => "TabItem",
        50005 => "Hyperlink",
        _ => id.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static int Int(IUIAutomationElement e, int property) => e.GetCurrentPropertyValue(property) switch
    {
        int i => i,
        _ => 0,
    };

    private static bool Bool(IUIAutomationElement e, int property) => e.GetCurrentPropertyValue(property) is true;

    // Only the vtable slots up to the ones used are declared; the Reserved methods hold their places
    // (UIAutomationClient.h order) and are never called.
    [ComImport]
    [Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void Reserved0CompareElements();

        void Reserved1CompareRuntimeIds();

        void Reserved2GetRootElement();

        void Reserved3ElementFromHandle();

        void Reserved4ElementFromPoint();

        [return: MarshalAs(UnmanagedType.Interface)]
        IUIAutomationElement GetFocusedElement();
    }

    [ComImport]
    [Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void Reserved0SetFocus();

        void Reserved1GetRuntimeId();

        void Reserved2FindFirst();

        void Reserved3FindAll();

        void Reserved4FindFirstBuildCache();

        void Reserved5FindAllBuildCache();

        void Reserved6BuildUpdatedCache();

        [return: MarshalAs(UnmanagedType.Struct)]
        object GetCurrentPropertyValue(int propertyId);
    }
}
