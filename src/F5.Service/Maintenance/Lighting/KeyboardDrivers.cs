using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using F5.Shared;
using Microsoft.Win32;

// WUA accepts an automation callback with DISPID 0. Poll the job on the worker
// thread so no progress event or device data ever crosses the COM callback.
/// <summary>Принимает уведомления Windows Update через стандартный интерфейс COM.</summary>
[ComVisible(true),ClassInterface(ClassInterfaceType.AutoDispatch)]
public sealed class KeyboardUpdateCallback {
    /// <summary>Завершает COM-вызов без чтения данных устройства. Состояние опрашивает рабочий поток.</summary>
    [DispId(0)] public void Invoke(object job,object args){}
}

internal static class KeyboardDrivers {
    const string Policy="Политика Windows ограничивает обновление драйверов. Загрузка пропущена.";
    const int UpdateDisabled=unchecked((int)0x8024002E);
    const string Query="IsInstalled=0 and IsHidden=0 and Type='Driver' and DeploymentAction='Installation'";
    const long MaxBytes=128L*1024*1024;
    static readonly SemaphoreSlim Gate=new(1,1);
    static readonly Regex HidId=new(@"\AHID\\(VID_[0-9A-F]{4}&PID_[0-9A-F]{4})(?:&REV_[0-9A-F]{4})?(&MI_[0-9A-F]{2})?\z",RegexOptions.CultureInvariant);
    internal sealed record Device(string Instance,string[] Ids);
    internal enum Status {Skipped,Ready,Failed}
    internal sealed record Outcome(string Message,Status State=Status.Skipped);
    sealed record Offer(string Class,string Id,int Entries,bool SameEntry,bool Single,bool Accepted,long Size,bool Cached);

    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Locate_DevNodeW(out uint node,string instance,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,uint length,uint flags);

    // The USB boot protocol is only evidence for physical identity. Matching
    // uses the child's actual HardwareID array, never its CompatibleID list.
    static Device? Identify(string instance,string parent,string[] hardware,bool boot){
        var parts=instance.Split('\\');
        if(!boot||parts.Length!=3||parts[0]!="HID"||parts[2].Length==0||
            PeripheralNames.AuxiliaryHid("Keyboard",instance)||!PeripheralLinks.Physical(instance,"")||
            !parent.StartsWith(@"USB\"+parts[1]+@"\",StringComparison.Ordinal))return null;
        var exact=hardware.Where(id=>{
            var m=HidId.Match(id);
            return m.Success&&m.Groups[1].Value+m.Groups[2].Value==parts[1];
        }).Distinct(StringComparer.Ordinal).ToArray();
        return exact.Length==0?null:new(instance,exact);
    }
    internal static Device[] Attached(){
        var devices=new List<Device>();
        var parents=new HashSet<string>(StringComparer.Ordinal);
        var keys=new List<(string Id,string[] Hardware)>();
        using var query=new ManagementObjectSearcher(@"root\CIMV2",
            "SELECT PNPDeviceID,PNPClass,ClassGuid,Service,HardwareID,CompatibleID,ConfigManagerErrorCode "+
            "FROM Win32_PnPEntity WHERE Present=TRUE AND (PNPClass='Keyboard' OR PNPClass='HIDClass')");
        query.Options.Timeout=TimeSpan.FromSeconds(6);
        using var rows=query.Get();
        int count=0;
        foreach(ManagementObject row in rows)using(row){
            if(++count>1024)throw new InvalidDataException();
            if(row["ConfigManagerErrorCode"] is not uint code||code!=0)continue;
            string Read(string name)=>(row[name] as string??"").ToUpperInvariant();
            var id=Read("PNPDeviceID");
            if(id.Length is 0 or >512)continue;
            if(Read("PNPClass")=="HIDCLASS"&&Read("Service")=="HIDUSB"&&
               row["CompatibleID"] is string[] compatible&&compatible.Contains(@"USB\CLASS_03&SUBCLASS_01&PROT_01",StringComparer.OrdinalIgnoreCase))
                parents.Add(id);
            if(Read("PNPClass")=="KEYBOARD"&&Read("Service")=="KBDHID"&&Read("ClassGuid")=="{4D36E96B-E325-11CE-BFC1-08002BE10318}"&&
               row["HardwareID"] is string[] ids&&ids.Length is >0 and <=64)
                keys.Add((id,ids.Select(x=>x.ToUpperInvariant()).ToArray()));
        }
        foreach(var key in keys){
            var id=new StringBuilder(512);
            if(CM_Locate_DevNodeW(out var node,key.Id,0)!=0||CM_Get_Parent(out var p,node,0)!=0||CM_Get_Device_IDW(p,id,512,0)!=0)continue;
            var parent=id.ToString().ToUpperInvariant();
            if(Identify(key.Id,parent,key.Hardware,parents.Contains(parent)) is { } k)devices.Add(k);
        }
        return devices.ToArray();
    }
    static bool Blocked(){
        using var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var wu=root.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate");
        using var au=wu?.OpenSubKey("AU");
        using var mdm=root.OpenSubKey(@"SOFTWARE\Microsoft\PolicyManager\current\device\Update");
        static bool Set(RegistryKey? key,string name)=>key?.GetValue(name) is not (null or 0);
        return Set(wu,"DisableWindowsUpdateAccess")||Set(wu,"SetDisableUXWUAccess")||Set(au,"NoAutoUpdate")||
            Set(wu,"ExcludeWUDriversInQualityUpdate")||Set(mdm,"ExcludeWUDriversInQualityUpdate")||
            Set(mdm,"SetDisableUXWUAccess")||Set(wu,"DoNotConnectToWindowsUpdateInternetLocations")&&!Set(au,"UseWUServer");
    }
    static bool Matches(Device key,Offer offer)=>offer.Class=="KEYBOARD"&&key.Ids.Contains(offer.Id,StringComparer.Ordinal);
    // Count all exact offers before evaluating size/EULA: never break a tie
    // by silently preferring a cached or pre-approved package.
    static int Unique(Device key,Offer[] offers){
        int index=-1;
        for(int i=0;i<offers.Length;i++){
            if(!Matches(key,offers[i]))continue;
            if(index>=0)return -2;
            index=i;
        }
        return index;
    }
    static bool Safe(Offer offer)=>offer is {Entries:1,SameEntry:true,Single:true,Accepted:true,Size:>0 and <=MaxBytes};
    static Offer Describe(dynamic u){
        string kind=((string?)u.DriverClass??"").ToUpperInvariant(),id=((string?)u.DriverHardwareID??"").ToUpperInvariant();
        if(kind!="KEYBOARD"||!HidId.IsMatch(id))return new(kind,id,0,false,false,false,0,false);
        var entries=u.WindowsDriverUpdateEntries;
        int n=entries.Count;
        bool same=false;
        if(n==1){
            var entry=entries.Item(0);
            same=string.Equals((string?)entry.DriverClass,kind,StringComparison.OrdinalIgnoreCase)&&
                 string.Equals((string?)entry.DriverHardwareID,id,StringComparison.OrdinalIgnoreCase);
        }
        bool single=(int)u.Type==2&&(int)u.DeploymentAction==1&&!(bool)u.IsInstalled&&!(bool)u.IsHidden&&
            (int)u.DeviceProblemNumber==0&&(int)u.BundledUpdates.Count==0;
        return new(kind,id,n,same,single,(bool)u.EulaAccepted,checked((long)u.MaxDownloadSize),(bool)u.IsDownloaded);
    }
    static dynamic Create(string progId)=>Activator.CreateInstance(Type.GetTypeFromProgID(progId,true)!)!;
    static async Task<object> Finish(object owner,object operation,bool search,CancellationToken token){
        dynamic job=operation,source=owner;
        bool done=false;
        try{
            while(!(bool)job.IsCompleted)await Task.Delay(300,token);
            done=true;
            return search?source.EndSearch(job):source.EndDownload(job);
        }finally{
            // CleanUp blocks on unfinished jobs. Abort ours only and never
            // stop a Windows Update service or any other client's jobs.
            try{if(done)job.CleanUp();else job.RequestAbort();}catch(COMException){}
        }
    }
    static async Task<Outcome> Run(string? expected,Action<string> progress,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(Blocked())return new(Policy);
        var before=Attached();
        token.ThrowIfCancellationRequested();
        if(before.Length==0)return new("Нет подтверждённой исправной USB-клавиатуры. Загрузка пропущена.");
        if(before.Length!=1)return new("Подключено несколько клавиатур. Загрузка пропущена.");
        if(expected!=null&&before[0].Instance!=expected)return new("Клавиатура изменилась. Загрузка пропущена.");
        progress("Ищем драйвер клавиатуры в настроенном источнике Windows Update.");
        var session=Create("Microsoft.Update.Session");
        session.ClientApplicationID="F5 DeviceOps";
        var searcher=session.CreateUpdateSearcher();
        // ssDefault preserves a managed update service. Never register a
        // catalog, change WSUS settings, or force a public fallback.
        if((int)searcher.ServerSelection!=0)return new(Policy);
        searcher.CanAutomaticallyUpgradeService=false;
        searcher.IncludePotentiallySupersededUpdates=false;
        var callback=new KeyboardUpdateCallback();
        token.ThrowIfCancellationRequested();
        object search=searcher.BeginSearch(Query,callback,null);
        dynamic result=await Finish((object)searcher,search,true,token);
        int warnings=result.Warnings.Count;
        for(int i=0;i<Math.Min(16,warnings);i++)
            if((int)result.Warnings.Item(i).HResult==UpdateDisabled)return new(Policy);
        if((int)result.ResultCode!=2||warnings!=0)return new("Windows Update не завершил поиск без ошибок. Загрузка пропущена.",Status.Failed);
        var updates=result.Updates;
        int count=updates.Count;
        if(count is <0 or >256)return new("Слишком много предложений Windows Update. Загрузка пропущена.");
        var offers=new Offer[count];
        for(int i=0;i<count;i++){
            token.ThrowIfCancellationRequested();
            offers[i]=Describe((object)updates.Item(i));
        }
        int index=Unique(before[0],offers);
        if(index==-2)return new("Найдено несколько подходящих драйверов. Загрузка пропущена.");
        if(index<0)return new("Windows Update не предложил драйвер с точным совпадением для подключённой клавиатуры.");
        var candidate=offers[index];
        if(!candidate.Accepted)return new("Условия драйвера ещё не приняты. Загрузка пропущена.");
        if(!Safe(candidate))return new("Не подтверждён отдельный пакет драйвера клавиатуры до 128 МБ. Загрузка пропущена.");
        if(candidate.Cached)return new("Драйвер клавиатуры уже загружен в кэш Windows Update. Установка не запускалась.",Status.Ready);
        var selection=Create("Microsoft.Update.UpdateColl");
        var update=updates.Item(index);
        selection.Add(update);
        var loader=session.CreateUpdateDownloader();
        loader.Updates=selection;
        if(Attached() is not [var current]||current.Instance!=before[0].Instance||!Matches(current,candidate)||
           Describe((object)update)!=candidate)return new("Устройство или предложение изменилось. Загрузка пропущена.");
        if(Blocked())return new(Policy);
        token.ThrowIfCancellationRequested();
        progress("Загружаем один драйвер клавиатуры в кэш Windows Update без установки.");
        token.ThrowIfCancellationRequested();
        object download=loader.BeginDownload(callback,callback,null);
        dynamic completed=await Finish((object)loader,download,false,token);
        return (int)completed.ResultCode==2&&(int)completed.GetUpdateResult(0).ResultCode==2&&(bool)update.IsDownloaded?
            new("Драйвер клавиатуры загружен в кэш Windows Update. Установка не запускалась.",Status.Ready):
            new("Windows Update не подтвердил загрузку драйвера клавиатуры. Установка не запускалась.",Status.Failed);
    }
    internal static async Task<string> Download(Action<string> progress,CancellationToken cancel)=>
        (await DownloadFor(null,progress,cancel)).Message;
    internal static async Task<Outcome> DownloadFor(string? expected,Action<string> progress,CancellationToken cancel){
        if(!await Gate.WaitAsync(0,cancel))return new("Проверка драйвера клавиатуры уже выполняется.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        var token=limit.Token;
        // WMI and COM activation can also block. Retain the gate until the
        // underlying task actually exits, even if the caller has timed out.
        var work=Task.Run(async ()=>{
            try{return await Run(expected,progress,token);}
            finally{Gate.Release();}
        });
        try{return await work.WaitAsync(token);}
        catch(OperationCanceledException) when(!cancel.IsCancellationRequested){return new("Время ожидания Windows Update истекло. Загрузка не подтверждена.",Status.Failed);}
        catch(OperationCanceledException){throw;}
        catch(COMException e) when(e.HResult==UpdateDisabled){return new(Policy);}
        catch(Exception){return new("Не удалось проверить драйвер клавиатуры через Windows Update. Загрузка не подтверждена.",Status.Failed);}
    }
    internal static void SelfTest(){
        const string id=@"HID\VID_258A&PID_010C&MI_00",instance=id+@"\A",parent=@"USB\VID_258A&PID_010C&MI_00\B";
        const string rev=@"HID\VID_258A&PID_010C&REV_2001&MI_00";
        var key=Identify(instance,parent,[id,rev,"HID_DEVICE_SYSTEM_KEYBOARD"],true)??throw new Exception("Physical keyboard rejected");
        var offer=new Offer("KEYBOARD",rev,1,true,true,true,MaxBytes,false);
        const string auxiliary=@"HID\VID_3554&PID_FA09&MI_00";
        if(!Matches(key,offer)||!Safe(offer)||!Matches(key,offer with{Id=id})||
           Unique(key,[])!=-1||Unique(key,[offer with{Class="MOUSE"},offer])!=1||
           Unique(key,[offer,offer with{Id=id,Accepted=false}])!=-2||
           Matches(key,offer with{Class="FIRMWARE"})||Matches(key,offer with{Class="HIDCLASS"})||
           Matches(key,offer with{Id="HID_DEVICE_SYSTEM_KEYBOARD"})||Matches(key,offer with{Id=rev.Replace("2001","2002")})||
           Identify(instance,parent,[id],false)!=null||Identify(instance,parent.Replace("00","01"),[id],true)!=null||
           Identify(instance.Replace("00","01"),parent.Replace("00","01"),[id.Replace("00","01")],true)!=null||
           Identify(auxiliary+@"\A",@"USB\VID_3554&PID_FA09&MI_00\B",[auxiliary],true)!=null||
           Identify(instance,parent,[@"HID\VID_258A&PID_010C"],true)!=null||
           Safe(offer with{Entries=2})||Safe(offer with{SameEntry=false})||Safe(offer with{Single=false})||
           Safe(offer with{Accepted=false})||Safe(offer with{Size=0})||Safe(offer with{Size=MaxBytes+1}))
            throw new Exception("Keyboard driver eligibility failed");
    }
}
