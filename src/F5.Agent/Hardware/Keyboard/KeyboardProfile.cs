using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using F5.Shared;
using System.Text.Json;

namespace F5.AgentInternal;

// The profile remembers an instruction for F5, never HID reports or firmware state.
internal sealed class KeyboardProfile {
    const string Pro="Redragon Ucal Pro · K673RGB-PRO",Max=Pro+"-MAX";
    sealed record Rule(string Station,string Model,string Color,bool Managed=false);
    readonly string path;
    internal string Station {get;}
    readonly Func<string,string?,Func<bool>,CancellationToken,Task<string>> start;
    readonly Func<CancellationToken,Task<string>> stop;
    readonly SemaphoreSlim gate=new(1,1);
    volatile bool checkedProfile,persistent;
    internal bool NeedsResume=>!checkedProfile||persistent&&UcalLighting.LastError!=null;

    internal KeyboardProfile(string folder,string station):this(folder,station,Start,UcalLighting.Restore){}
    static async Task<string> Start(string color,string? model,Func<bool> allowed,CancellationToken ct){
        await PcLighting.PreparePeripheral(allowed,ct);
        return await UcalLighting.ApplyVerified(color,model,allowed,ct);
    }
    KeyboardProfile(string folder,string station,Func<string,string?,Func<bool>,CancellationToken,Task<string>> apply,
        Func<CancellationToken,Task<string>> restore){
        if(!Guid.TryParseExact(station,"N",out _))throw new InvalidDataException();
        Station=station;
        path=Path.Combine(folder,"keyboard-"+station+".json");
        start=apply;stop=restore;
    }

    bool Valid(Rule? rule)=>rule is {Model:Pro or Max,Color:not null}&&rule.Station==Station&&
        MaintenanceJobs.Valid(CommandId.RgbKeyboard,rule.Color);
    Rule? Read(){
        if(!File.Exists(path))return null;
        LauncherWorkflow.RequireOrdinaryFile(path);
        using var input=File.OpenRead(path);
        if(input.Length is <2 or >512)throw new InvalidDataException();
        var bytes=new byte[input.Length];
        input.ReadExactly(bytes);
        var rule=JsonSerializer.Deserialize<Rule>(bytes);
        return Valid(rule)?rule:throw new InvalidDataException();
    }
    void Save(Rule? rule){
        for(var folder=Path.GetDirectoryName(path);folder!=null;folder=Path.GetDirectoryName(folder))
            if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        if(File.Exists(path))LauncherWorkflow.RequireOrdinaryFile(path);
        if(rule==null){File.Delete(path);return;}
        if(!Valid(rule))throw new InvalidDataException();
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                LauncherWorkflow.RequireOrdinaryFile(tmp);
                JsonSerializer.Serialize(output,rule);
                output.Flush(true);
            }
            File.Move(tmp,path,true);
        }finally{File.Delete(tmp);}
    }

    internal Task<string> Change(string? color,bool remember,Func<bool> allowed,CancellationToken ct)=>
        Run(color,remember,false,allowed,ct,false);
    internal Task<string> ChangeFromServer(string? color,bool remember,Func<bool> allowed,CancellationToken ct)=>
        Run(color,remember,false,allowed,ct,true);
    internal Task<string> Resume(Func<bool> allowed,CancellationToken ct,string? desired=null)=>Run(desired,true,true,allowed,ct,true);
    async Task<string> Run(string? color,bool remember,bool resume,Func<bool> allowed,CancellationToken ct,bool managed){
        void Check(){
            ct.ThrowIfCancellationRequested();
            if(!allowed())throw new InvalidOperationException("Сеанс Windows недоступен или станция занята.");
        }
        await gate.WaitAsync(ct);
        try{
            Rule? saved=null;
            if(resume){
                if(!NeedsResume)return "";
                // Opening the next HID session clears its previous transport error.
                // A failed reconnect must still be eligible for a later retry.
                checkedProfile=false;
                saved=Read();
                // A server rule must still be authorized on the next boot. A
                // local PIN rule (including pre-1.1.42 files) is independent.
                if(saved is {Managed:false})color=saved.Color;
                if(color==null){checkedProfile=true;persistent=false;return "";}
            }
            Check();
            if(color==null){
                if(remember)throw new InvalidOperationException("Укажите цвет клавиатуры.");
                await stop(ct);
                // A storage failure must not leave the old stream running or
                // automatically start it again in this process.
                checkedProfile=true;persistent=false;
                Save(null);
                return "Передача цвета остановлена. Автовосстановление F5 отключено. Подсветкой управляет клавиатура.";
            }
            if(!MaintenanceJobs.Valid(CommandId.RgbKeyboard,color))throw new InvalidOperationException("Введите цвет в формате #RRGGBB.");
            var model=await start(color,saved?.Model,allowed,ct);
            try{
                Check();
                if(model is not (Pro or Max)||saved!=null&&model!=saved.Model)
                    throw new InvalidOperationException("Модель клавиатуры не подтверждена.");
                if(remember&&(!resume||saved==null||saved.Managed&&saved.Color!=color))
                    Save(new(Station,model,color,managed));
                checkedProfile=true;persistent=remember;
            }catch{
                // A failed commit must not leave an unacknowledged stream running.
                await stop(CancellationToken.None);
                throw;
            }
            return remember?$"{model} · {color}. F5 возобновит цвет при следующем входе с этой моделью. Прошивка не менялась.":
                $"{model} · {color} до выхода из агента. Сохранённый цвет не изменён.";
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){
            throw new InvalidOperationException("Не удалось прочитать или изменить сохранённый цвет клавиатуры в профиле F5.");
        }finally{gate.Release();}
    }

    internal static async Task SelfTest(){
        var directory=Directory.CreateTempSubdirectory("f5-keyboard-");
        try{
            var id=Guid.NewGuid().ToString("N");
            int writes=0,stops=0;
            string attached=Pro;
            KeyboardProfile New(string station)=>new(directory.FullName,station,(color,expected,allowed,token)=>{
                if(!allowed()||token.IsCancellationRequested||expected!=null&&expected!=attached)
                    throw new InvalidOperationException("blocked");
                writes++;return Task.FromResult(attached);
            },_=>{stops++;return Task.FromResult("stopped");});
            var profile=New(id);
            const string color="#AC38FF";
            await profile.Change(color,true,()=>true,default);
            await profile.Resume(()=>true,default);
            if(writes!=1||profile.Read()!=new Rule(id,Pro,color))throw new Exception("Keyboard rule commit");
            var restarted=New(id);
            attached=Max;
            try{await restarted.Resume(()=>true,default);throw new Exception("Keyboard model mismatch accepted");}
            catch(InvalidOperationException){}
            attached=Pro;
            try{await restarted.Resume(()=>false,default);throw new Exception("Keyboard restore without permission");}
            catch(InvalidOperationException){}
            var other=New(Guid.NewGuid().ToString("N"));
            File.Copy(profile.path,other.path);
            try{await other.Resume(()=>true,default);throw new Exception("Keyboard rule replayed on a different PC");}
            catch(InvalidOperationException){}
            await restarted.Resume(()=>true,default);
            await restarted.Resume(()=>true,default);
            if(writes!=2)throw new Exception("Keyboard restore must run once per process");
            await restarted.Change("#112233",false,()=>true,default);
            if(writes!=3||restarted.Read()!=new Rule(id,Pro,color))throw new Exception("Temporary keyboard color changed a persistent rule");
            await restarted.Change(color,true,()=>true,default);
            await restarted.Change(null,false,()=>true,default);
            await New(id).Resume(()=>true,default);
            if(stops!=1||writes!=4||File.Exists(profile.path))throw new Exception("Keyboard restore left an active rule");
            int permissionChecks=0;
            try{
                await restarted.Change(color,true,()=>++permissionChecks<3,default);
                throw new Exception("Revoked keyboard rule was saved");
            }catch(InvalidOperationException){}
            if(stops!=2||writes!=5||File.Exists(profile.path))throw new Exception("Revoked keyboard stream survived");
            var fresh=New(id);
            await fresh.Resume(()=>true,default,color);
            if(writes!=6||fresh.Read()!=new Rule(id,Pro,color,true))throw new Exception("Missing station keyboard target");
            await New(id).Resume(()=>true,default);
            if(writes!=6)throw new Exception("Revoked keyboard color replayed");
            await New(id).ChangeFromServer("#112233",true,()=>true,default);
            await New(id).Resume(()=>true,default,color);
            if(writes!=8||fresh.Read()!=new Rule(id,Pro,color,true))throw new Exception("Stale keyboard target");
            File.WriteAllText(profile.path,"{}");
            try{await New(id).Resume(()=>true,default);throw new Exception("Invalid keyboard rule");}
            catch(InvalidOperationException){}
            if(writes!=8)throw new Exception("Broken keyboard rule reached device");
            Console.WriteLine("PASS: keyboard profile restart, matching station and model, temporary override and reset");
        }finally{directory.Delete(true);}
    }
}
