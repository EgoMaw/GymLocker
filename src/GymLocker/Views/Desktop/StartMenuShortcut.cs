#if WINDOWS
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace GymLocker.Views.Desktop;

/// <summary>
/// Writes a .lnk that carries an AppUserModelID, the documented way to let an unpackaged app show
/// toasts: https://learn.microsoft.com/windows/win32/shell/enable-desktop-toast-with-appusermodelid
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class StartMenuShortcut
{
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid AppUserModelIdKey = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private const uint InProcServer = 1;
    private const ushort VtLpwstr = 31;

    public static void Write(string path, string target, string appId)
    {
        Marshal.ThrowExceptionForHR(
            CoCreateInstance(
                ShellLinkClass,
                0,
                InProcServer,
                typeof(IShellLinkW).GUID,
                out var unknown
            )
        );
        IShellLinkW link;
        try
        {
            link = (IShellLinkW)
                new StrategyBasedComWrappers().GetOrCreateObjectForComInstance(
                    unknown,
                    CreateObjectFlags.None
                );
        }
        finally
        {
            Marshal.Release(unknown);
        }
        link.SetPath(target);
        var value = new PropVariant
        {
            Type = VtLpwstr,
            Value = Marshal.StringToCoTaskMemUni(appId),
        };
        try
        {
            var store = (IPropertyStore)link;
            store.SetValue(new PropertyKey(AppUserModelIdKey, 5), value);
            store.Commit();
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.Value);
        }
        ((IPersistFile)link).Save(path, true);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(
        in Guid clsid,
        nint outer,
        uint context,
        in Guid iid,
        out nint unknown
    );

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct PropertyKey(Guid FormatId, uint PropertyId);

    // PROPVARIANT holding a string: vt, three reserved words, the pointer, padding to full size.
    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant
    {
        public ushort Type;
        private readonly ushort _reserved1;
        private readonly ushort _reserved2;
        private readonly ushort _reserved3;
        public nint Value;
        private readonly nint _padding;
    }

    // Every method up to SetPath is declared: COM calls go by vtable slot.
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkW
    {
        void GetPath(nint file, int max, nint findData, uint flags);
        void GetIDList(nint idList);
        void SetIDList(nint idList);
        void GetDescription(nint name, int max);
        void SetDescription(string name);
        void GetWorkingDirectory(nint dir, int max);
        void SetWorkingDirectory(string dir);
        void GetArguments(nint args, int max);
        void SetArguments(string args);
        void GetHotkey(nint hotkey);
        void SetHotkey(ushort hotkey);
        void GetShowCmd(nint showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation(nint path, int max, nint index);
        void SetIconLocation(string path, int index);
        void SetRelativePath(string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath(string file);
    }

    [GeneratedComInterface]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    internal partial interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(in PropertyKey key, out PropVariant value);
        void SetValue(in PropertyKey key, in PropVariant value);
        void Commit();
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        void GetClassID(out Guid classId);

        [PreserveSig]
        int IsDirty();
        void Load(string path, uint mode);
        void Save(string path, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted(string path);
        void GetCurFile(out nint path);
    }
}
#endif
