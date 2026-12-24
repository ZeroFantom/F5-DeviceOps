using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;

static partial class VendorUpdates {
    static Version? InstalledMouseHub(){
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LGHUB","lghub.exe");
        if(!File.Exists(path)||AppVersion(true) is not {} installed)return null;
        return ClientVersion(path) is {} fileVersion&&fileVersion!=installed?null:installed;
    }

    // The server had a fresh offer. Reconfirm locally, then use only the signed installed
    // client. A missing client must never turn a lighting request into a fresh installation.
    static async Task<string> BeforeMouse(Job job,Func<Version?> read,Func<CancellationToken,Task<Version>> lookup,
        Func<Version,Version,Task<string>> update,Action<string> progress,CancellationToken cancel){
        if(!MouseContinuation.Authorized(job))throw new InvalidDataException("Некорректное задание обновления G HUB перед подсветкой.");
        cancel.ThrowIfCancellationRequested();
        progress("Перед настройкой мыши проверяем G HUB и каталог Logitech.");
        Version before,latest;
        const string skip="Новая версия G HUB не подтверждена. Обновление пропущено.";
        try{
            if(read() is not {} installed)return skip;
            before=installed;
            latest=await lookup(cancel);
            cancel.ThrowIfCancellationRequested();
            if(!SoftwareStatus.GHubUpdateAvailable(before,latest)||read()!=before)return skip;
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Security.SecurityException or System.ComponentModel.Win32Exception or InvalidOperationException or
            HttpRequestException or OperationCanceledException or TimeoutException or FormatException){
            cancel.ThrowIfCancellationRequested();
            return skip;
        }
        // Never swallow an error once Windows automation might have started the update.
        cancel.ThrowIfCancellationRequested();
        return await update(before,latest);
    }

    static async Task MouseHubSelfTest(){
        var mouse=new MouseContinuation(Guid.NewGuid().ToString("N"),"#772211");
        var job=new Job(Guid.NewGuid().ToString("N"),CommandId.UpdateGhub,DateTimeOffset.UtcNow,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,MouseAfterGHub:mouse);
        var old=new Version(2026,7,1032100,0);
        var latest=new Version(2026,8,1032158);
        int started=0;
        Task<string> Check(Func<Version?> read,Job? request=null,bool offline=false,bool failure=false)=>
            BeforeMouse(request??job,read,_=>offline?throw new HttpRequestException():Task.FromResult(latest),
                (previous,target)=>{
                    started++;
                    if(previous!=old||target!=latest)throw new Exception("Wrong G HUB version");
                    return failure?Task.FromException<string>(new IOException("uncertain")):Task.FromResult("ok");
                },_=>{},default);
        foreach(var invalid in new[]{job with{Origin="telegram"},job with{MouseAfterGHub=null},
            job with{MouseAfterGHub=mouse with{Color="unknown"}},job with{Kind=CommandId.RgbMouse}}){
            try{await Check(()=>old,invalid);throw new Exception("Unauthorized G HUB job");}
            catch(InvalidDataException){}
        }
        int reads=0;
        await Check(()=>null);
        await Check(()=>throw new InvalidDataException());
        await Check(()=>old,offline:true);
        await Check(()=>new Version(2026,8,1032158,0));
        await Check(()=>new Version(2026,9,1,0));
        await Check(()=>++reads==1?old:null);
        if(started!=0||reads!=2||await Check(()=>old)!="ok"||started!=1)
            throw new Exception("Unexpected G HUB action for mouse lighting");
        try{await Check(()=>old,failure:true);throw new Exception("G HUB failure suppressed");}
        catch(IOException e) when(e.Message=="uncertain"&&started==2){}
    }
}
