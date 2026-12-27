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
    internal static byte[]? ReadIcon(string? location,string? target,string? knownIcon=null,bool recipeWrapper=false){
        foreach(var (path,index) in IconCandidates(location,target,knownIcon,recipeWrapper)){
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

    /// <summary>Проверяет штатное чтение LNK и разных ICO на Windows без запуска или изменений рабочего стола.</summary>
    static void IconNativeSelfTest(){
        var temp=Directory.CreateTempSubdirectory("f5-shortcut-icons-");
        try{
            var discord=Directory.CreateDirectory(Path.Combine(temp.FullName,"Discord")).FullName;
            var wrapper=Path.Combine(discord,"Update.exe");
            // A harmless copy of our own current executable supplies a different real icon resource.
            File.Copy(Environment.ProcessPath!,wrapper);
            string FixtureIcon(string name,Color color){
                var path=Path.Combine(temp.FullName,name+".ico");
                using var bitmap=new Bitmap(32,32,PixelFormat.Format32bppArgb);
                using(var graphics=Graphics.FromImage(bitmap))graphics.Clear(color);
                var handle=bitmap.GetHicon();
                try{
                    using var icon=Icon.FromHandle(handle);
                    using var output=File.Create(path);icon.Save(output);
                }finally{DestroyIcon(handle);}
                return path;
            }
            var client=FixtureIcon("application",Color.Magenta);
            var custom=FixtureIcon("custom",Color.Lime);
            int Pixel(byte[]? png){
                if(!DesktopAppearance.ValidIcon(png))throw new Exception("Synthetic shortcut icon extraction failed");
                using var stream=new MemoryStream(png!);using var bitmap=new Bitmap(stream);
                return bitmap.GetPixel(bitmap.Width/2,bitmap.Height/2).ToArgb();
            }
            var appPixel=Pixel(ReadIcon(null,client));
            var customPixel=Pixel(ReadIcon(null,custom));
            var wrapperPixel=Pixel(ReadIcon(null,wrapper));
            if(appPixel==customPixel||appPixel==wrapperPixel)throw new Exception("Synthetic shortcut icon fixture is not distinct");
            var file=Path.Combine(temp.FullName,"fixture.lnk");
            var shell=Shell();
            try{
                byte[]? CaptureFixture(string location,string? known){
                    object item=((dynamic)shell).CreateShortcut(file);
                    try{
                        dynamic link=item;link.TargetPath=wrapper;link.Arguments="--processStart Discord.exe";link.IconLocation=location;link.Save();
                    }finally{Release(item);}
                    item=((dynamic)shell).CreateShortcut(file);
                    try{
                        dynamic link=item;
                        string target=(string)link.TargetPath,args=(string)link.Arguments;
                        var recipe=DesktopLocalLaunch.Recognize(target,args,Environment.SystemDirectory,discord);
                        if(recipe!=DesktopShortcutRecipe.Discord)throw new Exception("Synthetic wrapper recipe not recognized");
                        return ReadIcon((string?)link.IconLocation,target,known,!string.IsNullOrWhiteSpace(args));
                    }finally{Release(item);}
                }
                if(Pixel(CaptureFixture(wrapper+",0",client))!=appPixel||
                   Pixel(CaptureFixture(custom+",0",client))!=customPixel||
                   CaptureFixture(wrapper+",0",Path.Combine(temp.FullName,"missing.ico"))!=null)
                    throw new Exception("Recognized wrapper used the launcher glyph instead of the application or explicit icon");
            }finally{Release(shell);}
        }finally{temp.Delete(true);}
        Console.WriteLine("PASS: shortcut icon metadata, wrapper default, distinct explicit ICO and missing application fallback");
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
