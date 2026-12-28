using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.Security.Cryptography;
using F5.Shared;
using Microsoft.Win32;
using Outcome=KeyboardDrivers.Outcome;
using Status=KeyboardDrivers.Status;

internal static partial class KeyboardSupport {
    internal const string Cache=CommandId.UpdateKeyboardCache,Check=CommandId.UpdateKeyboardCheck,Install=CommandId.UpdateKeyboardInstall;
    const string Product="Redragon K673RGB-PRO";
    const string Pro="Redragon Ucal Pro · K673RGB-PRO",Max=Pro+"-MAX";
    const string RegistryPath=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{76530E21-07FB-47B8-B210-97D89A04DAC3}_is1";
    // Files from the verified Redragon K673RGB-PRO 2.0 distribution, 20240910.
    // A model selects one profile only. The other profile being present proves nothing.
    sealed record Profile(string Model,string Folder,long Length,string Hash){
        public bool Elf=>Folder=="ELF";
        public string Name=>Elf?"Redragon K649-RGB":Product;
        public string Version=>Elf?"1.6.6":"2.0";
        public string Registry=>Elf?@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6D3DD918-AC2B-49E6-9527-DBB1636FAF98}_is1":RegistryPath;
        public string App=>Elf?"KeyboardDrv.exe":"OemDrv.exe";
        public string Config=>Elf?"Cfg.ini":Path.Combine("Dev","kb",Folder,"KB.ini");
        public string Files=>App+" и "+Path.GetFileName(Config);
    }
    static Profile? Exact(string? model)=>model switch{
        PeripheralNames.ElfModel or PeripheralNames.ElfCandidate=>new(model,"ELF",6270,"450D7A87F7D9520F3059F4C77982AC41062831523C6DFD285DAE3E387AA0827A"),
        Pro=>new(Pro,"PRO",6064,"4AB8FB0F30C949A49830663193EEC30DF54BAFBD309FA5D1E9F92245AA86B8CA"),
        Max=>new(Max,"PRO-MAX",6054,"8A753BA17F0BCC63A33DC473BF41E7E28860B682A86EDC06654BA3785A65EE2B"),
        _=>null
    };
    static bool Verified(string path,long length,string hash){
        try{
            for(var dir=Path.GetDirectoryName(path);dir!=null;dir=Path.GetDirectoryName(dir)){
                if((File.GetAttributes(dir)&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=FileAttributes.Directory)
                    return false;
            }
            if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=0)return false;
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            return file.Length==length&&Convert.ToHexString(SHA256.HashData(file))==hash;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
    }
    static JobResult Installed(Profile profile){
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry32);
        using var key=machine.OpenSubKey(profile.Registry);
        var programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if(string.IsNullOrEmpty(programFiles))programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var root=Path.Combine(programFiles,profile.Name);
        // Never open a path supplied by Uninstall metadata. Verify the expected
        // machine-wide install and hash files under the system-known location.
        if(!Path.IsPathFullyQualified(root)||key?.GetValue("DisplayName") as string!=profile.Name||
           key.GetValue("DisplayVersion") as string!=profile.Version||key.GetValue("InstallLocation") is not string location||
           !string.Equals(Path.TrimEndingDirectorySeparator(location),root,StringComparison.OrdinalIgnoreCase))
            return new("failed",$"{profile.Model}. Стандартная установка Redragon {profile.Version} не подтверждена. Проверка файлов пропущена.");
        bool exe=profile.Elf
            ?Verified(Path.Combine(root,profile.App),2127872,"A456E6F176E6E0F717E3BF66E2D471211C2C0C2BD9BB01EF4A11CA2AC5922CC9")
            :Verified(Path.Combine(root,profile.App),2642944,"4F3EAB8B3F6A7D15CEB89A1350D1ABEBFE9B9153DC036EECFD662DC22452DC70");
        bool ini=Verified(Path.Combine(root,profile.Config),profile.Length,profile.Hash);
        return new(exe&&ini?"completed":"failed",$"{profile.Model}. Redragon {profile.Version} · "+
            $"{profile.App} {(exe?"проверен":"не подтверждён")}, профиль {profile.Folder} {(ini?"проверен":"не подтверждён")} по SHA-256. Программа не запускалась.");
    }
    static bool Allowed(Job job)=>job is {Kind:Cache or Check,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,Color:null,MouseAfterGHub:null,
        BrowserChanges:null,ConfirmNvidiaBundle:false,RestartConsent:null,RestartReason:null}&&Guid.TryParseExact(job.Id,"N",out _);
    internal static Task<JobResult> Run(Job job,Action<string> progress,CancellationToken cancel)=>
        job.Kind==Install?InstallProgram(job,progress,cancel,UcalSoftware.ServiceContext,Probe,Inspect,UcalSoftware.Stage):
        Execute(job,progress,cancel,KeyboardDrivers.Attached,PeripheralNames.RedragonSoftware,
            Installed,UcalSoftware.Prepare,KeyboardDrivers.DownloadFor);

    static async Task<JobResult> Execute(Job job,Action<string> progress,CancellationToken cancel,
        Func<KeyboardDrivers.Device[]> attached,Func<string,string?> model,Func<Profile,JobResult> installed,
        Func<bool,CancellationToken,Task<string>> prepare,Func<string,Action<string>,CancellationToken,Task<Outcome>> download){
        if(!Allowed(job))return new("declined","Команда клавиатуры доступна только администратору из веб-панели.");
        if(job.Created<DateTimeOffset.UtcNow.AddMinutes(-2)||job.Created>DateTimeOffset.UtcNow.AddMinutes(2))
            return new("declined","Срок запуска проверки клавиатуры истёк.");
        if(job.CancelRequested||cancel.IsCancellationRequested)return new("cancelled","Проверка клавиатуры отменена до запуска.");
        Outcome? software=null;
        try{
            progress("Проверяем подключение физической USB-клавиатуры.");
            var keys=await Task.Run(attached,cancel).WaitAsync(TimeSpan.FromSeconds(12),cancel);
            if(keys.Length!=1)return new("declined",keys.Length==0?"Не найдена исправная физическая USB-клавиатура.":
                "Подключено несколько клавиатур. Однозначно выбрать устройство не удалось.");
            var id=keys[0].Instance;
            cancel.ThrowIfCancellationRequested();
            Profile? profile;
            try{profile=Exact(model(id));}
            catch(Exception e) when(e is not OperationCanceledException){profile=null;}
            cancel.ThrowIfCancellationRequested();
            const string Unknown="Точная модель Redragon UCAL или ELF не подтверждена.";
            if(job.Kind==Check)return profile==null?new("declined",Unknown+" Проверка ПО пропущена."):installed(profile);
            if(profile==null)software=new(Unknown+" Подготовка ПО пропущена.");
            else{
                progress($"{profile.Model} · проверяем официальный пакет Redragon {profile.Version}.");
                try{
                    await prepare(profile.Elf,cancel);
                    software=new($"{profile.Model}. Архив Redragon {profile.Version} готов в кэше F5. SHA-256 архива и установщика проверены. Установка не запускалась.",Status.Ready);
                }catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
                catch(Exception e){
                    software=new(profile.Model+". "+(e switch{
                        InvalidDataException=>"Пакет Redragon не прошёл проверку целостности.",
                        TimeoutException=>"Истекло время подготовки пакета Redragon.",
                        _=>"Не удалось подготовить пакет Redragon."
                    }),Status.Failed);
                }
            }
            cancel.ThrowIfCancellationRequested();
            // A driver's exact Windows hardware ID is independent of the
            // vendor model. Never substitute one check for the other.
            Outcome driver;
            try{driver=await download(id,progress,cancel);}
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
            catch(Exception){driver=new("Проверка Windows Update не завершена.",Status.Failed);}
            var state=software.State==Status.Failed||driver.State==Status.Failed?"failed":
                software.State==Status.Ready||driver.State==Status.Ready?"completed":"declined";
            return new(state,software.Message+" "+driver.Message);
        }catch(OperationCanceledException) when(cancel.IsCancellationRequested){
            return new("cancelled",(software==null?"":software.Message+" ")+"Оставшиеся шаги отменены. Установка не запускалась.");
        }catch(Exception){
            return new("failed","Не удалось завершить локальную проверку клавиатуры. Установка не запускалась.");
        }
    }
    internal static void SelfTest(){
        KeyboardDrivers.SelfTest();
        UcalSoftware.SelfTest();
        InstallSelfTest();
        var job=new Job(Guid.NewGuid().ToString("N"),Cache,DateTimeOffset.UtcNow,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin);
        int probes=0,reads=0,checks=0,caches=0,drivers=0;
        string? name=Max;
        int count=1;
        bool fail=false;
        var windows=new Outcome("policy");
        JobResult Test(Job j)=>Execute(j,_=>{},default,()=>{
            probes++;
            return Enumerable.Repeat(new KeyboardDrivers.Device("local",[]),count).ToArray();
        },id=>{reads++;return id=="local"?name:null;},p=>{checks++;return new("completed",p.Folder);},
        (_,_)=>{caches++;return fail?throw new IOException("private metadata"):Task.FromResult("private metadata");},
        (id,_,_)=>{drivers++;return Task.FromResult(id=="local"?windows:new("unexpected",Status.Failed));}).GetAwaiter().GetResult();
        foreach(var denied in new[]{job with{Origin=null},job with{Origin="guest"},job with{Origin="local-service"},
            job with{Kind=CommandId.UpdateGhub},job with{Kind=Check,Origin="ADMIN-API"},job with{Color="#ffffff"},
            job with{Created=job.Created.AddMinutes(-3)},job with{Created=job.Created.AddMinutes(3)}})
            if(Test(denied).State!="declined")throw new Exception("Keyboard command origin");
        if(Test(job with{CancelRequested=true}).State!="cancelled"||probes!=0)throw new Exception("Early keyboard probe");
        foreach(int n in new[]{0,2}){
            count=n;
            if(Test(job).State!="declined"||reads+caches+drivers!=0)throw new Exception("Ambiguous keyboard");
        }
        count=1;
        if(Test(job with{Kind=Check}).Summary!="PRO-MAX")throw new Exception("Keyboard MAX profile");
        name=Pro;
        if(Test(job with{Kind=Check}).Summary!="PRO"||checks!=2||caches+drivers!=0)throw new Exception("Keyboard check downloads");
        name="Gaming Keyboard";
        if(Test(job with{Kind=Check}).State!="declined"||checks!=2||Test(job).State!="declined"||caches!=0||drivers!=1)
            throw new Exception("Generic keyboard evidence");
        windows=new("ready",Status.Ready);
        if(Test(job).State!="completed"||caches!=0||drivers!=2)throw new Exception("Independent Windows driver");
        name=Max;fail=true;
        var result=Test(job);
        if(result.State!="failed"||!result.Summary.Contains("ready")||result.Summary.Contains("private metadata")||caches!=1||drivers!=3)
            throw new Exception("Lost independent Windows driver result");
        fail=false;windows=new("policy");
        result=Test(job);
        if(result.State!="completed"||!result.Summary.Contains("policy")||result.Summary.Contains("private metadata")||
           reads!=7||caches!=2||drivers!=4)throw new Exception("Keyboard cache response");
        name=PeripheralNames.ElfCandidate;
        if(Test(job with{Kind=Check}).Summary!="ELF"||Test(job).State!="completed")
            throw new Exception("ELF profile detection");
        Console.WriteLine("PASS: physical keyboard, exact UCAL profile, independent driver and software cache, admin origin");
    }
}
