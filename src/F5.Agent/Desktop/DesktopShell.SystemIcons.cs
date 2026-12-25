using F5.Shared;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

internal sealed partial class DesktopShell
{
    /// <summary>Распознаёт только встроенные объекты рабочего стола независимо от языка оболочки.</summary>
    static string? SystemKey(ShellItem item)
    {
        const uint DesktopAbsoluteParsing = 0x80028000;
        if (item.GetDisplayName(DesktopAbsoluteParsing, out var address) < 0) return null;
        try
        {
            var name = Marshal.PtrToStringUni(address);
            if (string.IsNullOrEmpty(name)) return null;
            if (string.Equals(name, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                StringComparison.OrdinalIgnoreCase)) return "userFiles";
            if (!name.StartsWith("::{", StringComparison.Ordinal) || name.Length != 40) return null;
            return name.ToUpperInvariant() switch
            {
                "::{645FF040-5081-101B-9F08-00AA002F954E}" => "recycleBin",
                "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" => "computer",
                "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}" => "network",
                "::{26EE0668-A00A-44D7-9371-BEB064C98683}" or
                "::{21EC2020-3AEA-1069-A2DD-08002B30309D}" => "controlPanel",
                "::{59031A47-3F72-44A7-89C5-5595FE6B30EE}" => "userFiles",
                _ => null
            };
        }
        finally { Marshal.FreeCoTaskMem(address); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellFileInfo
    {
        internal IntPtr Icon;
        internal int IconIndex;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(IntPtr pidl, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    /// <summary>Берёт значок из корневого представления Проводника по PIDL без чтения содержимого объекта.</summary>
    DesktopIcon SystemIcon(DesktopIcon icon)
    {
        const uint ById = 0x8, GetIcon = 0x100;
        var key = icon.Key[DesktopLayout.SystemPrefix.Length..];
        var result = SHGetFileInfo(itemIds[icon.Key], 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), ById | GetIcon);
        try
        {
            return new(key, icon.X, icon.Y, OriginalIconPng: result == IntPtr.Zero
                ? null : DesktopContentTransfer.IconPng(info.Icon));
        }
        finally { if (info.Icon != IntPtr.Zero) DestroyIcon(info.Icon); }
    }
}
