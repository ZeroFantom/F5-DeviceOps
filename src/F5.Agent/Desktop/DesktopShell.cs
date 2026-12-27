using System.Runtime.InteropServices;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;
// Explorer's documented COM folder-view API; no injection or remote process memory.
internal sealed partial class DesktopShell:IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct Point {public int X,Y;public Point(int x,int y){X=x;Y=y;}}
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h,ref Point p);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action,uint param,out Rect rect,uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("shell32.dll",ExactSpelling=true)] static extern int SHCreateItemWithParent(IntPtr parent,IntPtr folder,IntPtr child,ref Guid iid,out IntPtr item);
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ShellItem {
        [PreserveSig]int BindToHandler(IntPtr context,ref Guid handler,ref Guid iid,out IntPtr result);
        [PreserveSig]int GetParent(out IntPtr parent);
        [PreserveSig]int GetDisplayName(uint sigdn,out IntPtr name);
        [PreserveSig]int GetAttributes(uint flags,out uint result);
    }
    // IFolderView.Item supplies a PIDL relative to the view's shell folder.
    static string ItemKey(IntPtr folder,IntPtr child,bool includeFolders){
        var iid=typeof(ShellItem).GUID;
        Check(SHCreateItemWithParent(IntPtr.Zero,folder,child,ref iid,out var ptr));
        var item=(ShellItem)Obj(ptr);
        try{
            const uint Folder=0x20000000,Link=0x10000,FilePath=0x80058000;
            // A link to a folder can expose SFGAO_FOLDER as well as SFGAO_LINK.
            if(item.GetAttributes(Folder|Link,out var attributes)<0)return "";
            if((attributes&Link)==0&&SystemKey(item) is {} system)return DesktopLayout.SystemPrefix+system;
            bool directory=(attributes&(Folder|Link))==Folder;
            if(directory&&!includeFolders)return "";
            if(item.GetDisplayName(FilePath,out var name)<0)return "";
            try{
                var raw=Marshal.PtrToStringUni(name)??"";
                if(directory){
                    var key=Path.GetFileName(raw);
                    if(!DesktopShortcutRepair.Local(raw)||!DesktopFolderArchive.FolderName(key)||
                        !DesktopShortcutRepair.NoLinks(raw)||(File.GetAttributes(raw)&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Directory))!=FileAttributes.Directory)
                        return "";
                    return DesktopLayout.FolderPrefix+key;
                }
                return Path.IsPathRooted(raw)?Path.GetFileName(raw):raw;
            }finally{Marshal.FreeCoTaskMem(name);}
        }finally{Marshal.ReleaseComObject(item);}
    }
    [ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Provider {[PreserveSig]int QueryService(ref Guid service,ref Guid iid,out IntPtr result);}
    [ComImport,Guid("000214E2-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Browser {
        [PreserveSig]int GetWindow(out IntPtr h); [PreserveSig]int ContextSensitiveHelp(int enter);
        [PreserveSig]int InsertMenusSB(IntPtr a,IntPtr b);[PreserveSig]int SetMenuSB(IntPtr a,IntPtr b,IntPtr c);[PreserveSig]int RemoveMenusSB(IntPtr a);
        [PreserveSig]int SetStatusTextSB(IntPtr a);[PreserveSig]int EnableModelessSB(int a);[PreserveSig]int TranslateAcceleratorSB(IntPtr a,ushort b);
        [PreserveSig]int BrowseObject(IntPtr a,uint b);[PreserveSig]int GetViewStateStream(uint a,out IntPtr b);
        [PreserveSig]int GetControlWindow(uint a,out IntPtr b);[PreserveSig]int SendControlMsg(uint a,uint b,IntPtr c,IntPtr d,out IntPtr e);
        [PreserveSig]int QueryActiveShellView(out IntPtr view);
    }
    [ComImport,Guid("000214E3-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ShellView {[PreserveSig]int GetWindow(out IntPtr h);}
    [ComImport,Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface FolderView {
        [PreserveSig]int GetCurrentViewMode(out uint mode);[PreserveSig]int SetCurrentViewMode(uint mode);
        [PreserveSig]int GetFolder(ref Guid iid,out IntPtr folder);[PreserveSig]int Item(int index,out IntPtr item);[PreserveSig]int ItemCount(uint flags,out int count);
        [PreserveSig]int Items(uint flags,ref Guid iid,out IntPtr items);[PreserveSig]int GetSelectionMarkedItem(out int index);[PreserveSig]int GetFocusedItem(out int index);
        [PreserveSig]int GetItemPosition(IntPtr item,out Point position);[PreserveSig]int GetSpacing(out Point spacing);[PreserveSig]int GetDefaultSpacing(out Point spacing);
        [PreserveSig]int GetAutoArrange();[PreserveSig]int SelectItem(int index,uint flags);
        [PreserveSig]int SelectAndPositionItems(uint count,[MarshalAs(UnmanagedType.LPArray,SizeParamIndex=0)]IntPtr[] items,[MarshalAs(UnmanagedType.LPArray,SizeParamIndex=0)]Point[] positions,uint flags);
    }
    // IFolderView2 extends the fourteen IFolderView methods. Slots through
    // GetCurrentFolderFlags follow Microsoft Windows SDK ShObjIdl_core.h.
    // The setter slots are never called; Explorer's persistent settings stay untouched.
    [ComImport,Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface FolderView2 {
        [PreserveSig]int GetCurrentViewMode(out uint mode);[PreserveSig]int SetCurrentViewMode(uint mode);
        [PreserveSig]int GetFolder(ref Guid iid,out IntPtr folder);[PreserveSig]int Item(int index,out IntPtr item);[PreserveSig]int ItemCount(uint flags,out int count);
        [PreserveSig]int Items(uint flags,ref Guid iid,out IntPtr items);[PreserveSig]int GetSelectionMarkedItem(out int index);[PreserveSig]int GetFocusedItem(out int index);
        [PreserveSig]int GetItemPosition(IntPtr item,out Point position);[PreserveSig]int GetSpacing(out Point spacing);[PreserveSig]int GetDefaultSpacing(out Point spacing);
        [PreserveSig]int GetAutoArrange();[PreserveSig]int SelectItem(int index,uint flags);
        [PreserveSig]int SelectAndPositionItems(uint count,IntPtr items,IntPtr positions,uint flags);
        [PreserveSig]int SetGroupBy(IntPtr key,int ascending);
        [PreserveSig]int GetGroupBy(IntPtr key,IntPtr ascending);
        [PreserveSig]int SetViewProperty(IntPtr item,IntPtr key,IntPtr value);
        [PreserveSig]int GetViewProperty(IntPtr item,IntPtr key,IntPtr value);
        [PreserveSig]int SetTileViewProperties(IntPtr item,IntPtr properties);
        [PreserveSig]int SetExtendedTileViewProperties(IntPtr item,IntPtr properties);
        [PreserveSig]int SetText(int type,IntPtr text);
        [PreserveSig]int SetCurrentFolderFlags(uint mask,uint flags);
        [PreserveSig]int GetCurrentFolderFlags(out uint flags);
    }
    const uint AutoArrangeFlag=0x1,SnapToGridFlag=0x4;
    internal static bool ManualFolderFlags(int hr,uint flags)=>hr==0&&(flags&(AutoArrangeFlag|SnapToGridFlag))==0;
    void RequireFreeLayout(){
        if(view.GetAutoArrange()!=1||grid.RawCoordinates!=true)
            throw new DesktopReadError("Свободное размещение требует отключённого автоматического упорядочивания и точной рабочей области без обрезанных координат.");
        try{
            if(view is FolderView2 extended&&ManualFolderFlags(extended.GetCurrentFolderFlags(out var flags),flags))return;
        }catch(Exception e)when(e is COMException or InvalidCastException){ }
        throw new DesktopReadError("Для свободного размещения отключите привязку значков к сетке Explorer. Не удалось подтвердить, что она отключена; настройки не менялись.");
    }
    readonly List<object> com=[];readonly List<IntPtr> pidls=[];readonly Dictionary<string,IntPtr> itemIds=new(StringComparer.OrdinalIgnoreCase);
    FolderView view=null!;Point origin;DesktopGrid grid=null!;
    static void Check(int hr)=>Marshal.ThrowExceptionForHR(hr);
    T Own<T>(T obj) where T:class {com.Add(obj);return obj;}
    static object Obj(IntPtr p){if(p==IntPtr.Zero)throw new IOException("Explorer interface missing.");try{return Marshal.GetObjectForIUnknown(p);}finally{Marshal.Release(p);}}
    internal static bool CommandReady()=>Automation.Program.DesktopReady();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    internal static bool Available=>GetShellWindow()!=IntPtr.Zero;

    // Use Explorer's desktop view, not a new elevated Shell.Application instance.
    // Callers supply only a verified executable or a built-in publisher URL.
    internal static bool OpenAsDesktopUser(string target,Func<bool> allowed,bool ghubTray=false,bool openRgbTray=false){
        if(!Available||!allowed())return false;
        if(openRgbTray&&(ghubTray||!string.Equals(target,OpenRgbMachine.Exe,StringComparison.OrdinalIgnoreCase)))return false;
        if(ghubTray&&!string.Equals(target,LightingSetup.InstalledExecutable(hub:true),StringComparison.OrdinalIgnoreCase))return false;
        object? windows=null,desktop=null,document=null,shell=null;
        try{
            var cls=Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"),true)!;
            windows=Activator.CreateInstance(cls)!;
            object location=0,root=Type.Missing;
            int hwnd;
            desktop=((dynamic)windows).FindWindowSW(ref location,ref root,8,out hwnd,1);
            document=((dynamic)desktop).Document;
            shell=((dynamic)document).Application;
            if(!allowed()||!Automation.Program.DesktopReady())return false;
            ((dynamic)shell).ShellExecute(target,ghubTray?GHubMouse.BackgroundArgument:openRgbTray?OpenRgbProfile.Arguments:"",
                Path.IsPathFullyQualified(target)?Path.GetDirectoryName(target):Environment.SystemDirectory,"open",ghubTray||openRgbTray?0:1);
            return true;
        }catch{return false;}
        finally{
            foreach(var value in new[]{shell,document,desktop,windows})
                if(value!=null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);
        }
    }

    int skipped;
    DesktopShell(bool capture=false,bool includeFolders=false){
        try{
            if(GetSystemMetrics(80)!=1)throw new DesktopReadError("Для чтения сетки нужен рабочий стол с одним монитором.");
            var cls=Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"),true)!;
            dynamic windows=Own(Activator.CreateInstance(cls)!);object location=0,root=Type.Missing;int hwnd;
            object dispatch=Own((object)windows.FindWindowSW(ref location,ref root,8,out hwnd,1));
            var sid=new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");var iid=typeof(Browser).GUID;
            Check(((Provider)dispatch).QueryService(ref sid,ref iid,out var ptr));var browser=(Browser)Own(Obj(ptr));
            Check(browser.QueryActiveShellView(out ptr));var shell=Own(Obj(ptr));view=(FolderView)shell;
            Check(((ShellView)shell).GetWindow(out var h));
            bool spacingMeasured=view.GetSpacing(out var spacing)==0&&DesktopRead.Step(spacing.X,spacing.Y);
            if(!spacingMeasured){
                if(view.GetDefaultSpacing(out spacing)!=0||!DesktopRead.Step(spacing.X,spacing.Y))
                    throw new DesktopReadError("Проводник не сообщил шаг сетки. Включите отображение значков и обновите рабочий стол.");
            }
            if(!GetClientRect(h,out var client)||!SystemParametersInfo(0x30,0,out var work,0))throw new DesktopReadError("Не удалось определить рабочую область. Проверьте сеанс Windows.");
            var top=new Point(work.Left,work.Top);var bottom=new Point(work.Right,work.Bottom);
            if(!ScreenToClient(h,ref top)||!ScreenToClient(h,ref bottom))throw new DesktopReadError("Не удалось преобразовать координаты. Обновите рабочий стол.");
            origin=new(Math.Max(client.Left,top.X),Math.Max(client.Top,top.Y));
            var width=Math.Min(client.Right,bottom.X)-origin.X;var height=Math.Min(client.Bottom,bottom.Y)-origin.Y;
            if(width is <100 or >32768||height is <100 or >32768)throw new DesktopReadError("Проводник сообщил неверный размер рабочей области. Проверьте разрешение и масштаб.");
            Check(view.ItemCount(2,out var count));
            if(count is <0 or >500)throw new DesktopReadError("На рабочем столе должно быть не более 500 значков.");
            var folderId=new Guid("000214E6-0000-0000-C000-000000000046"); // IShellFolder
            Check(view.GetFolder(ref folderId,out var folder));
            if(folder==IntPtr.Zero)throw new DesktopReadError("Папка рабочего стола пока недоступна. Дождитесь запуска Проводника.");
            var rows=new List<(DesktopIcon Icon,IntPtr Id)>();
            bool rawCoordinates=true;
            try{
                for(int i=0;i<count;i++){
                    try{
                        Check(view.Item(i,out var pidl));if(pidl==IntPtr.Zero)continue;
                        pidls.Add(pidl);
                        var key=ItemKey(folder,pidl,includeFolders);
                        // Keep occupied cells locally and never retain the names of non-shortcuts.
                        if(!DesktopLayout.Shortcut(key)&&!key.StartsWith(DesktopLayout.FolderPrefix,StringComparison.Ordinal)&&
                           !key.StartsWith(DesktopLayout.SystemPrefix,StringComparison.Ordinal))key="#"+i;
                        if(view.GetItemPosition(pidl,out var p)!=0)continue;
                        var x=DesktopRead.Coordinate(p.X,origin.X,width,spacing.X);
                        var y=DesktopRead.Coordinate(p.Y,origin.Y,height,spacing.Y);
                        if(x!=null&&y!=null){
                            rawCoordinates&=DesktopRead.Unclamped(p.X,origin.X,width)&&DesktopRead.Unclamped(p.Y,origin.Y,height);
                            rows.Add((new(key,x.Value,y.Value),pidl));
                        }
                    }catch(Exception e) when(capture&&e is COMException or IOException or UnauthorizedAccessException){ }
                }
            }finally{Marshal.Release(folder);}
            var unique=DesktopRead.Unique(rows);
            skipped=count-unique.Length;
            if(skipped>0&&(!capture||unique.Length==0))
                throw new DesktopReadError("Не удалось однозначно определить значки. Проверьте одинаковые имена на общем и личном рабочих столах и положение значков на экране.");
            foreach(var row in unique)itemIds.Add(row.Icon.Key,row.Id);
            // The raw marker additionally requires a second, matching real work area and actual spacing.
            // A monitor/DPI/taskbar transition or default-spacing fallback is not raw-coordinate evidence.
            bool AreaStable(){
                if(!spacingMeasured||GetSystemMetrics(80)!=1||view.GetSpacing(out var current)!=0||
                   current.X!=spacing.X||current.Y!=spacing.Y||
                   !GetClientRect(h,out var clientNow)||!SystemParametersInfo(0x30,0,out var workNow,0))return false;
                var topNow=new Point(workNow.Left,workNow.Top);var bottomNow=new Point(workNow.Right,workNow.Bottom);
                if(!ScreenToClient(h,ref topNow)||!ScreenToClient(h,ref bottomNow))return false;
                var left=Math.Max(clientNow.Left,topNow.X);var topEdge=Math.Max(clientNow.Top,topNow.Y);
                return left==origin.X&&topEdge==origin.Y&&Math.Min(clientNow.Right,bottomNow.X)-left==width&&
                    Math.Min(clientNow.Bottom,bottomNow.Y)-topEdge==height;
            }
            grid=new(width,height,spacing.X,spacing.Y,unique.Select(x=>x.Icon).ToArray(),RawCoordinates:rawCoordinates&&skipped==0&&AreaStable());
            if(!DesktopLayout.Valid(grid))throw new DesktopReadError("Сетка Проводника не соответствует ограничениям эталона.");
        }catch{Dispose();throw;}
    }
    internal static DesktopGrid Capture(out int skipped){
        using var shell=new DesktopShell(capture:true);
        skipped=shell.skipped;
        if(!CommandReady())throw new DesktopReadError("Нужен доступный рабочий стол Windows.");
        return shell.Reference(includeImages:true);
    }

    /// <summary>Сохраняет в эталоне и резерве координаты ярлыков и встроенных значков без имён посторонних файлов.</summary>
    DesktopGrid Reference(bool includeImages){
        var system=grid.Icons.Where(i=>i.Key.StartsWith(DesktopLayout.SystemPrefix,StringComparison.Ordinal))
            .Select(i=>includeImages?SystemIcon(i):new DesktopIcon(i.Key[DesktopLayout.SystemPrefix.Length..],i.X,i.Y))
            .ToArray();
        return grid with{Icons=grid.Icons.Where(i=>DesktopLayout.Shortcut(i.Key)).ToArray(),
            SystemIcons=system.Length==0?null:system};
    }
    internal static DesktopIcon[] CaptureFolders(DesktopGrid shortcuts){
        using var shell=new DesktopShell(includeFolders:true);
        if(!CommandReady()||shortcuts.RawCoordinates==true&&shell.grid.RawCoordinates!=true||!DesktopLayout.Verified(shortcuts,shell.grid,true,inventoryOnly:true))
            throw new DesktopReadError("Пока снимался эталон, состав или позиции рабочего стола изменились.");
        return shell.grid.Icons.Where(i=>i.Key.StartsWith(DesktopLayout.FolderPrefix,StringComparison.Ordinal))
            .Select(i=>i with{Key=i.Key[DesktopLayout.FolderPrefix.Length..]}).ToArray();
    }
    void Position(DesktopIcon[] items){
        if(items.Length==0)return;
        var ids=items.Select(i=>itemIds[i.Key]).ToArray();var points=items.Select(i=>new Point(i.X+origin.X,i.Y+origin.Y)).ToArray();
        Check(view.SelectAndPositionItems((uint)ids.Length,ids,points,0x80));
    }
    internal static void RequireManualLayout(bool? alignToGrid=null){
        using var s=new DesktopShell();
        int auto=s.view.GetAutoArrange();Check(auto);
        if(auto==0)throw new InvalidOperationException("Отключите автоматическое упорядочивание значков Explorer.");
        if(alignToGrid==false)s.RequireFreeLayout();
    }
    static void CheckPlacement(DesktopGrid expected,bool exact,bool? alignToGrid=null){
        // Windows may accept a move and subsequently snap items back. Read from
        // a newly acquired view twice instead of trusting the setter or a half-cell tolerance.
        foreach(int delay in new[]{300,650}){
            Thread.Sleep(delay);
            if(!CommandReady())throw new DesktopReadError("Сеанс изменился во время проверки позиций.");
            using var again=new DesktopShell(includeFolders:expected.Icons.Any(i=>i.Key.StartsWith(DesktopLayout.FolderPrefix,StringComparison.Ordinal)));
            if(alignToGrid==false)again.RequireFreeLayout();
            if(!DesktopLayout.Verified(expected,again.grid,exact))
                throw new DesktopReadError("Проводник изменил позиции или состав ярлыков. Проверьте привязку к сетке и автоматическое упорядочивание.");
        }
    }
    internal static void Restore(DesktopGrid original,DesktopIcon[]? folders=null){
        if(!DesktopLayout.ShortcutsOnly(original)||!CommandReady())throw new DesktopReadError("Исходный рабочий стол недоступен.");
        using var s=new DesktopShell(includeFolders:folders!=null);
        int auto=s.view.GetAutoArrange();Check(auto);
        if(auto==0||!DesktopLayout.SameGeometry(original,s.grid)||
           original.Icons.Length!=s.grid.Icons.Count(i=>DesktopLayout.Shortcut(i.Key))||original.Icons.Any(i=>!s.itemIds.ContainsKey(i.Key)))
            throw new DesktopReadError("Изменился состав или размер рабочего стола. Сохранена резервная схема.");
        if(folders!=null)original=original with{Icons=[..original.Icons,..folders.Select(i=>i with{Key=DesktopLayout.FolderPrefix+i.Key})]};
        original=DesktopLayout.WithSystemIcons(original);
        if(original.Icons.Length==0)return;
        s.Position(original.Icons);
        CheckPlacement(original,true);
    }
    /// <summary>Отдельно считает ярлыки, папки и системные значки после повторной проверки Проводника.</summary>
    internal static DesktopTransferResult Arrange(DesktopGrid source,string folder,string jobId,bool exact=false,DesktopIcon[]? folders=null,bool? alignToGrid=null){
        using var s=new DesktopShell(includeFolders:folders!=null);
        int auto=s.view.GetAutoArrange();Check(auto);if(auto==0)throw new InvalidOperationException("Отключите автоматическое упорядочивание значков Explorer; настройки не менялись.");
        if(alignToGrid==false)s.RequireFreeLayout();
        DesktopIcon[] planned;
        try{planned=DesktopLayout.Plan(source,s.grid,exact,folders,alignToGrid);}
        catch(InvalidOperationException e){throw new DesktopReadError(e.Message);}
        if(planned.Length==0)throw new DesktopReadError("Нет совпадающих значков.");
        var backup=Path.Combine(folder,"desktop-backups");Directory.CreateDirectory(backup);var file=Path.Combine(backup,jobId+".json");
        if(File.Exists(file))throw new IOException("Обнаружена предыдущая попытка. Повторное изменение заблокировано.");
        using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,s.Reference(includeImages:false));stream.Flush(true);}
        var old=s.grid.Icons.Where(i=>planned.Any(p=>string.Equals(i.Key,p.Key,StringComparison.OrdinalIgnoreCase))).ToArray();
        try{
            if(!CommandReady())throw new DesktopReadError("Сеанс изменился.");
            s.Position(planned);
            CheckPlacement(s.grid with{Icons=planned},exact,alignToGrid);
        }catch{
            try{
                if(!CommandReady())throw new IOException();
                s.Position(old);
                CheckPlacement(s.grid with{Icons=old},false);
            }catch{throw new DesktopReadError("Не удалось подтвердить или восстановить позиции. Сохранена резервная схема.");}
            throw;
        }
        var links=planned.Count(i=>DesktopLayout.Shortcut(i.Key));
        var extras=s.grid.Icons.Count(i=>DesktopLayout.Shortcut(i.Key))-links;
        var native=planned.Count(i=>i.Key.StartsWith(DesktopLayout.SystemPrefix,StringComparison.Ordinal));
        var report=$"Позиции ярлыков подтверждены · {links} из {source.Icons.Length}. ";
        if(!exact&&extras>0)report+=$"Лишних ярлыков оставлено · {extras}. Для переноса в резерв выберите точную синхронизацию. ";
        if(source.SystemIcons is {Length:>0} system)report+=$"Системные значки · {native} из {system.Length}. ";
        report+=$"Рабочая область {s.grid.Width}×{s.grid.Height}, шаг {s.grid.StepX}×{s.grid.StepY}.";
        return new(report,links!=source.Icons.Length||native!=(source.SystemIcons?.Length??0));
    }
    public void Dispose(){foreach(var p in pidls)Marshal.FreeCoTaskMem(p);pidls.Clear();for(int i=com.Count-1;i>=0;i--)try{if(Marshal.IsComObject(com[i]))Marshal.ReleaseComObject(com[i]);}catch{}com.Clear();}
}
