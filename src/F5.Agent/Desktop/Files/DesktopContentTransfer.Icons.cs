using F5.Shared;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace F5.AgentInternal;

internal static partial class DesktopContentTransfer {
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern uint ExtractIconEx(string file,int index,out IntPtr large,IntPtr small,uint count);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

    [ComImport,Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory {
        [PreserveSig]int GetImage(Size size,uint flags,out IntPtr image);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IShellItemImageFactory factory);

    /// <summary>Разбирает ссылку на локальный ресурс, сохраняя запятые в пути и отрицательные индексы.</summary>
    static (string Path,int Index) IconSource(string? location){
        var path=(location??"").Trim();
        int index=0;
        var comma=path.LastIndexOf(',');
        if(comma>=0&&int.TryParse(path[(comma+1)..],out index))path=path[..comma];
        path=Environment.ExpandEnvironmentVariables(path.Trim().TrimStart('@').Trim('"'));
        if(path.ToLowerInvariant() is "shell32.dll" or "imageres.dll" or "main.cpl" or "mmsys.cpl")
            path=Path.Combine(Environment.SystemDirectory,path);
        return (path,index);
    }

    /// <summary>Разрешает обычные файлы значков и локальные системные ресурсы без перехода по ссылкам.</summary>
    static bool IconResource(string path){
        if(path.Length is 0 or >1024||!DesktopShortcutRepair.Local(path))return false;
        var ext=Path.GetExtension(path).ToLowerInvariant();
        if(ext is not (".ico" or ".exe" or ".dll" or ".cpl"))return false;
        if(!LinkNames.Equals(Path.GetDirectoryName(path),Environment.SystemDirectory))
            return ext!=".cpl"&&Safe(path);
        return DesktopShortcutRepair.NoLinks(path)&&
            (File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.Offline))==0;
    }

    /// <summary>Оставляет только пиксели и проверяет размер значка перед передачей.</summary>
    static byte[]? EncodeIcon(Bitmap bitmap){
        using var stream=new MemoryStream();
        bitmap.Save(stream,ImageFormat.Png);
        var png=stream.ToArray();
        return DesktopAppearance.ValidIcon(png)?png:null;
    }

    /// <summary>Копирует пиксели HICON в проверенный PNG. Дескриптор остаётся во владении вызывающего кода.</summary>
    internal static byte[]? IconPng(IntPtr handle){
        if(handle==IntPtr.Zero)return null;
        try{
            using var icon=Icon.FromHandle(handle);
            using var bitmap=icon.ToBitmap();
            if(bitmap.Width<=128&&bitmap.Height<=128)return EncodeIcon(bitmap);
            using var small=new Bitmap(bitmap,64,64);
            return EncodeIcon(small);
        }catch(Exception e)when(e is ExternalException or ArgumentException){
            return null;
        }
    }

    /// <summary>Извлекает изображение из локального ресурса без запуска программы и обработчиков ярлыков.</summary>
    internal static byte[]? ReadIcon(string? location,string? target,string? knownIcon=null){
        var custom=IconSource(location);
        foreach(var (path,index) in new[]{custom,(custom.Path,0),(knownIcon??"",0),(target??"",0)}.Distinct()){
            IntPtr h=IntPtr.Zero;
            try{
                if(!IconResource(path)||ExtractIconEx(path,index,out h,IntPtr.Zero,1)!=1||h==IntPtr.Zero)continue;
                if(IconPng(h) is {} png)return png;
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ExternalException or ArgumentException){
                // A moving launcher resource must not suppress the other candidates.
            }finally{if(h!=IntPtr.Zero)DestroyIcon(h);}
        }
        return null;
    }

    /// <summary>Для ярлыков без файла-источника, например элементов панели управления, берёт только готовый значок из кэша Проводника.</summary>
    static byte[]? CachedShellIcon(string file){
        const uint IconOnly=0x4,InCacheOnly=0x10;
        IShellItemImageFactory? factory=null;
        IntPtr image=IntPtr.Zero;
        try{
            if(!file.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)||!Safe(file))return null;
            var iid=typeof(IShellItemImageFactory).GUID;
            if(SHCreateItemFromParsingName(file,IntPtr.Zero,ref iid,out factory)<0||factory==null||
               factory.GetImage(new(48,48),IconOnly|InCacheOnly,out image)<0||image==IntPtr.Zero)return null;
            using var bitmap=Image.FromHbitmap(image);
            return EncodeIcon(bitmap);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ExternalException or ArgumentException){
            return null;
        }finally{
            if(image!=IntPtr.Zero)DeleteObject(image);
            Release(factory);
        }
    }

    /// <summary>Для системного ярлыка без пути подбирает резервное изображение, не назначая команду по одному лишь имени.</summary>
    static string? ControlIcon(string key)=>Path.GetFileNameWithoutExtension(key).ToLowerInvariant() switch{
        "звук" or "sound"=>DesktopLocalLaunch.IconSource(DesktopShortcutRecipe.Sound),
        "мышь" or "mouse"=>DesktopLocalLaunch.IconSource(DesktopShortcutRecipe.Mouse),
        _=>null
    };
}
