using F5.Shared;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace F5.AgentInternal;

internal static class OpenRgbProfile {
    static string DirectoryPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","OpenRGB");
    internal static string Arguments=>$"--config \"{DirectoryPath}\" --noautoconnect --startminimized --server --server-host 127.0.0.1 --server-port 6742";
    // Device detector names from LogitechControllerDetect.cpp in the pinned 1.1 release.
    static readonly string[] Logitech=[
        "Logitech G Lightspeed Receiver","Logitech G Powerplay Mousepad",
        "Logitech G Pro Gaming Mouse","Logitech G Pro HERO Gaming Mouse",
        "Logitech G Pro Wireless Gaming Mouse","Logitech G Pro Wireless Gaming Mouse (wired)",
        "Logitech G203 Lightsync","Logitech G203 Prodigy",
        "Logitech G213","Logitech G303 Daedalus Apex",
        "Logitech G403 HERO","Logitech G403 Prodigy Gaming Mouse",
        "Logitech G403 Wireless Gaming Mouse","Logitech G403 Wireless Gaming Mouse (wired)",
        "Logitech G502 HERO Gaming Mouse","Logitech G502 Proteus Spectrum Gaming Mouse",
        "Logitech G502 Wireless Gaming Mouse","Logitech G502 Wireless Gaming Mouse (wired)",
        "Logitech G560 Lightsync Speaker","Logitech G600 Gaming Mouse",
        "Logitech G633 Gaming Headset","Logitech G635 Gaming Headset",
        "Logitech G703 HERO Wireless Gaming Mouse","Logitech G703 HERO Wireless Gaming Mouse (wired)",
        "Logitech G703 Wireless Gaming Mouse","Logitech G703 Wireless Gaming Mouse (wired)",
        "Logitech G733 Gaming Headset","Logitech G813 RGB Mechanical Gaming Keyboard",
        "Logitech G815 RGB Mechanical Gaming Keyboard","Logitech G900 Wireless Gaming Mouse",
        "Logitech G900 Wireless Gaming Mouse (wired)","Logitech G903 HERO Wireless Gaming Mouse",
        "Logitech G903 HERO Wireless Gaming Mouse (wired)","Logitech G903 Wireless Gaming Mouse",
        "Logitech G903 Wireless Gaming Mouse (wired)","Logitech G915 Wireless RGB Mechanical Gaming Keyboard",
        "Logitech G915 Wireless RGB Mechanical Gaming Keyboard (Receiver 2)","Logitech G915 Wireless RGB Mechanical Gaming Keyboard (Wired)",
        "Logitech G915TKL Wireless RGB Mechanical Gaming Keyboard","Logitech G915TKL Wireless RGB Mechanical Gaming Keyboard (Wired)",
        "Logitech G933 Lightsync Headset","Logitech G935 Gaming Headset",
        "Logitech HID++ 2.0","Logitech Lightspeed Receiver",
        "Logitech Powerplay Mat","Logitech Powerplay Mat Receiver",
        "Logitech X56 Rhino Hotas Joystick","Logitech X56 Rhino Hotas Throttle",
    ];
    internal static void Configure(JsonObject root){
        JsonObject Part(JsonObject obj,string name){
            if(obj[name] is not JsonObject node)obj[name]=node=new JsonObject();
            return node;
        }
        var detectors=Part(Part(root,"Detectors"),"detectors");
        foreach(var name in Logitech)detectors[name]=false;
        // The managed PC profile must not probe the keyboard's feature interface.
        detectors["Sinowealth Keyboard"]=false;
        detectors["FL ESPORTS F11"]=false;
        Part(root,"UserInterface")["run_zone_checks"]=false;
        Part(root,"UserInterface")["minimize_on_close"]=true;
        var server=Part(root,"Server");
        server["default_host"]="127.0.0.1";server["default_port"]=6742;server["all_controllers"]=false;
        // Never start remote clients or execute a user profile from another installation.
        root.Remove("Client");
    }
    static void WriteProfile(){
        Directory.CreateDirectory(DirectoryPath);
        var path=Path.Combine(DirectoryPath,"OpenRGB.json");
        var root=new JsonObject();
        if(File.Exists(path)){
            LauncherWorkflow.RequireOrdinaryFile(path);
            if(new FileInfo(path).Length>4*1024*1024)throw new IOException("Слишком большой профиль OpenRGB.");
            root=JsonNode.Parse(File.ReadAllText(path))?.AsObject()??new JsonObject();
        }
        Configure(root);
        var tmp=path+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp,root.ToJsonString());File.Move(tmp,path,true);
    }
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr table,ref int length,bool sort,int family,int tableClass,uint reserved);
    // MIB_TCPTABLE_OWNER_PID, AF_INET listeners. Refuse a different process or
    // an externally bound SDK, even if it happens to speak the same protocol.
    static int Listener(){
        int size=0;
        if(GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,3,0)!=122||size is <4 or >4194304)return -1;
        var ptr=Marshal.AllocHGlobal(size);
        try{
            if(GetExtendedTcpTable(ptr,ref size,false,2,3,0)!=0)return -1;
            int count=Marshal.ReadInt32(ptr),owner=0;
            if(count<0||count>(size-4)/24)return -1;
            for(int i=0;i<count;i++){
                var row=ptr+4+24*i;
                if((ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row,8))!=6742)continue;
                if(owner!=0||Marshal.ReadInt32(row,4)!=0x0100007f)return -1;
                owner=Marshal.ReadInt32(row,20);
            }
            return owner;
        }finally{Marshal.FreeHGlobal(ptr);}
    }
    static int managedPid;
    internal static bool Owned(){
        var pid=Volatile.Read(ref managedPid);
        if(pid<=0||Listener()!=pid)return false;
        try{
            using var proc=Process.GetProcessById(pid);
            using var me=Process.GetCurrentProcess();
            return !proc.HasExited&&proc.SessionId==me.SessionId&&string.Equals(proc.MainModule?.FileName,OpenRgbMachine.Exe,StringComparison.OrdinalIgnoreCase);
        }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
    }
    internal static async Task Start(Func<bool> allowed,CancellationToken ct){
        if(Owned())return;
        if(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x=>x.Port==6742))
            throw new InvalidOperationException("Порт 6742 уже занят. Проверьте другой экземпляр OpenRGB.");
        if(!OpenRgbMachine.Installed())throw new InvalidOperationException("Пакет OpenRGB ещё не готов или повреждён.");
        WriteProfile();
        using var locked=File.OpenRead(OpenRgbMachine.Exe);
        ct.ThrowIfCancellationRequested();
        if(!allowed())throw new OperationCanceledException();
        int expected=0;
        // On a single-token console the tray agent is deliberately restricted.
        // Start the pinned controller on the verified interactive desktop, just
        // as at native startup. Never request elevation or change PawnIO's ACL.
        bool native=UnsplitConsole.Agent();
        if(!native&&GuestUiAutomation.GuestDesktop()){
            using var child=Process.Start(new ProcessStartInfo(OpenRgbMachine.Exe,Arguments){
                WorkingDirectory=OpenRgbMachine.Folder,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
            })??throw new IOException("Не удалось запустить OpenRGB.");
            expected=child.Id;
        }else if(!DesktopShell.OpenAsDesktopUser(OpenRgbMachine.Exe,()=>allowed()&&(!native||UnsplitConsole.Agent()),openRgbTray:true))
            throw new IOException("Не удалось запустить OpenRGB в сеансе пользователя.");
        for(int i=0;i<60;i++){
            await Task.Delay(500,ct);
            if(!allowed())throw new OperationCanceledException();
            var pid=Listener();
            if(pid<=0||expected!=0&&pid!=expected)continue;
            Volatile.Write(ref managedPid,pid);
            if(Owned())return;
        }
        throw new IOException("Сервер OpenRGB не подтвердил запуск на 127.0.0.1:6742.");
    }
}
