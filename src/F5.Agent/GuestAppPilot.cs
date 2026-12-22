using F5.Shared;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace F5.AgentInternal;

// Application identities for the local assistant. A chat message never supplies a PID,
// path, title, handle or selector. The user brings the requested application to the front.
internal static partial class GuestAppPilot
{
    static readonly Regex Names=new(
        @"\b(?:(?<ghub>(?:l|logitech[ -]?)?g[ -]?hub|джи[ -]?хаб)|(?<msi>msi[ -]?cent(?:er|re)|mystic[ -]?light|мси[ -]?центр(?:е|а)?)|(?<steam>steam|стим(?:е|а)?))\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(80));

    internal static string? Kind(string q)
    {
        if(q.Length>512||GuestPrompt.IsInternal(q))return null;
        string? found=null;
        try{
            foreach(Match match in Names.Matches(q)){
                var kind=match.Groups["ghub"].Success?"ghub":match.Groups["msi"].Success?"msi":"steam";
                if(found!=null&&kind!=found)return null;
                found=kind;
            }
        }catch(RegexMatchTimeoutException){return null;}
        return found;
    }
    internal static bool Supports(string? kind)=>kind is "ghub" or "msi" or "steam";
    internal static string Label(string kind)=>kind switch{"ghub"=>"G HUB","msi"=>"MSI Center","steam"=>"Steam",_=>""};
    static bool Same(string? a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    static bool Title(string kind,string title)=>Supports(kind)&&(Same(title,Label(kind))||
        kind=="ghub"&&Same(title.Replace('\u00a0',' '),"Logitech G HUB")||kind=="steam"&&(Same(title,"Steam Settings")||Same(title,"Настройки Steam")));

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle,out int pid);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr handle,int command);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr handle,StringBuilder text,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr handle,StringBuilder text,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string? className,string? title);
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int id);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackageFamilyName(SafeProcessHandle process,ref uint length,StringBuilder name);

    // Packaged MSI Center can have an ApplicationFrameHost parent. Bind only the
    // foreground frame's one visible CoreWindow, never the shared host or its siblings.
    static IntPtr MsiContent(IntPtr frame)
    {
        var name=new StringBuilder(80);
        if(GetClassName(frame,name,name.Capacity)==0||name.ToString()!="ApplicationFrameWindow")return IntPtr.Zero;
        const string view="Windows.UI.Core.CoreWindow";
        var child=FindWindowEx(frame,IntPtr.Zero,view,null);
        return child!=IntPtr.Zero&&IsWindowVisible(child)&&FindWindowEx(frame,child,view,null)==IntPtr.Zero?child:IntPtr.Zero;
    }
    internal static bool ForegroundMatches(int pid)
    {
        if(pid<=0||!OperatingSystem.IsWindows())return false;
        var child=MsiContent(GetForegroundWindow());
        return child!=IntPtr.Zero&&GetWindowThreadProcessId(child,out var owner)!=0&&owner==pid;
    }

    internal static IntPtr Active(string kind,out int pid)
    {
        pid=0;
        var frame=GetForegroundWindow();
        if(frame==IntPtr.Zero||GetWindow(frame,4)!=IntPtr.Zero||!IsWindowVisible(frame)||!IsWindowEnabled(frame)||IsIconic(frame))return IntPtr.Zero;
        var text=new StringBuilder(100);
        if(GetWindowText(frame,text,text.Capacity)==0||!Title(kind,text.ToString()))return IntPtr.Zero;
        var view=kind=="msi"?MsiContent(frame):IntPtr.Zero;
        var handle=view==IntPtr.Zero?frame:view;
        return GetWindowThreadProcessId(handle,out pid)!=0&&pid>0&&IsWindowEnabled(handle)&&GetForegroundWindow()==frame?handle:IntPtr.Zero;
    }

    internal static bool MsiWindow(IntPtr hwnd,int pid){
        var title=new StringBuilder(100);
        return hwnd!=IntPtr.Zero&&GetWindowThreadProcessId(hwnd,out var owner)!=0&&owner==pid&&
            IsWindowEnabled(hwnd)&&GetWindow(hwnd,4)==IntPtr.Zero&&GetWindowText(hwnd,title,title.Capacity)>0&&Title("msi",title.ToString());
    }
    internal static IntPtr FindMsi(out int pid){
        var active=Active("msi",out pid);
        if(active!=IntPtr.Zero)return active;
        var found=IntPtr.Zero;
        var seen=new HashSet<IntPtr>();
        for(var h=FindWindowEx(IntPtr.Zero,IntPtr.Zero,null,"MSI Center");h!=IntPtr.Zero;h=FindWindowEx(IntPtr.Zero,h,null,"MSI Center")){
            if(!seen.Add(h)||seen.Count>32)throw new InvalidOperationException("Список окон MSI Center изменился.");
            if(GetWindowThreadProcessId(h,out var id)==0||!MsiWindow(h,id))continue;
            using var p=Process.GetProcessById(id);
            if(!Trusted(p,"msi",true))continue;
            // DCv2 may also own an empty tool window with the same title.
            if(found!=IntPtr.Zero){
                static bool MainSize(IntPtr handle)=>MsiSettings.WorkingSize(handle) is {Width:>=600,Height:>=360};
                if(MainSize(found)&&MainSize(h))throw new InvalidOperationException("Открыто несколько окон MSI Center.");
                if(!MainSize(h))continue;
            }
            found=h;pid=id;
        }
        return found;
    }

    static bool Standard(string kind,string path,string root)=>root.Length!=0&&kind switch{
        "ghub"=>Same(path,Path.Combine(root,"LGHUB","lghub.exe")),
        "msi"=>Same(path,Path.Combine(root,"MSI","MSI Center","MSI Center.exe")),
        "steam"=>Same(path,Path.Combine(root,"Steam","steam.exe"))||
            Same(path,Path.Combine(root,"Steam","bin","cef","cef.win7x64","steamwebhelper.exe"))||
            Same(path,Path.Combine(root,"Steam","bin","cef","cef.win7","steamwebhelper.exe")),
        _=>false};

    internal static bool Trusted(Process target,string kind,bool verifySignature)
    {
        if(!Supports(kind)||!Automation.FreeWindowPolicy.Allowed(target))return false;
        using var handle=OpenProcess(0x1000,false,target.Id);
        if(handle.IsInvalid||!OpenProcessToken(handle,8,out var token))return false;
        using(token)
        using(var user=new WindowsIdentity(token.DangerousGetHandle()))
        using(var me=WindowsIdentity.GetCurrent())
            if(me.User==null||me.User!=user.User)return false;
        if(kind=="msi"){
            uint size=128;
            var family=new StringBuilder((int)size);
            if(GetPackageFamilyName(handle,ref size,family)==0&&Same(family.ToString(),"9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p"))
                return !target.HasExited;
        }
        var path=target.MainModule?.FileName;
        if(path==null||!Standard(kind,path,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))&&
            !Standard(kind,path,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)))return false;
        if(verifySignature){
            LauncherWorkflow.RequireOrdinaryFile(path);
            if(!Signed(path,kind))return false;
        }
        return !target.HasExited;
    }

    internal static async Task<Process?> WaitForTarget(string kind,CancellationToken ct)
    {
        if(!Supports(kind)||!OperatingSystem.IsWindows())return null;
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed<TimeSpan.FromSeconds(10)){
            ct.ThrowIfCancellationRequested();
            var hwnd=Active(kind,out var pid);
            if(hwnd!=IntPtr.Zero){
                Process? process=null;
                try{
                    process=Process.GetProcessById(pid);
                    if(Trusted(process,kind,false)&&Active(kind,out var active)==hwnd&&pid==active){
                        var result=process;process=null;return result;
                    }
                    return null;
                }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){return null;}
                finally{process?.Dispose();}
            }
            await Task.Delay(100,ct).ConfigureAwait(false);
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct TrustFile { public int Size; public string Path; public IntPtr File,KnownSubject; }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData {
        public int Size; public IntPtr Policy,Sip; public int Ui,Revocation,Choice;
        public IntPtr File; public int StateAction; public IntPtr State,Url;
        public int Flags,Context; public IntPtr SignatureSettings;
    }
    [DllImport("wintrust.dll",ExactSpelling=true)]
    static extern int WinVerifyTrust(IntPtr hwnd,ref Guid action,ref TrustData data);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data,int index,bool counterSigner,int counterIndex);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,int index);
    [StructLayout(LayoutKind.Sequential)] struct ProviderCertHeader { public int Size; public IntPtr Certificate; }

    // Offline trust checks run only in the time-limited UIA worker.
    internal static bool Signed(string path,string kind)
    {
        using var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var verify=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file=new TrustFile{Size=Marshal.SizeOf<TrustFile>(),Path=path,File=locked.SafeFileHandle.DangerousGetHandle()};
        var data=new TrustData{Size=Marshal.SizeOf<TrustData>(),Ui=2,Choice=1,Flags=0x1000,StateAction=1,File=Marshal.AllocHGlobal(file.Size)};
        bool initialized=false;
        try{
            Marshal.StructureToPtr(file,data.File,false);
            initialized=true;
            if(WinVerifyTrust(new IntPtr(-1),ref verify,ref data)!=0||data.State==IntPtr.Zero)return false;
            // Use the leaf of the chain Windows actually validated, even for dual-signed files.
            var provider=WTHelperProvDataFromStateData(data.State);
            if(provider==IntPtr.Zero)return false;
            var chain=WTHelperGetProvSignerFromChain(provider,0,false,0);
            if(chain==IntPtr.Zero)return false;
            var cert=WTHelperGetProvCertFromChain(chain,0);
            if(cert==IntPtr.Zero)return false;
            var header=Marshal.PtrToStructure<ProviderCertHeader>(cert);
            if(header.Size<Marshal.SizeOf<ProviderCertHeader>()||header.Certificate==IntPtr.Zero)return false;
            using var signer=new X509Certificate2(header.Certificate);
            var name=signer.GetNameInfo(X509NameType.SimpleName,false);
            string[] known=kind switch{
                "ghub"=>["Logitech Inc","Logitech Inc.","Logitech, Inc.","Logitech Europe S.A."],
                "msi"=>["MICRO-STAR INTERNATIONAL CO., LTD.","MICRO-STAR INTERNATIONAL CO., LTD"],
                "steam"=>LauncherWorkflow.Find("steam")!.Publishers,
                _=>[]};
            return known.Contains(name,StringComparer.OrdinalIgnoreCase);
        }finally{
            if(data.State!=IntPtr.Zero){
                data.StateAction=2;
                WinVerifyTrust(new IntPtr(-1),ref verify,ref data);
            }
            if(initialized)Marshal.DestroyStructure<TrustFile>(data.File);
            Marshal.FreeHGlobal(data.File);
        }
    }
}
