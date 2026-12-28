using F5.Shared;
using Microsoft.Win32;

internal static partial class KeyboardSupport {
    sealed record Identity(string Instance,Guid Container,Profile Profile);
    enum Presence {Missing,Verified,Unconfirmed}
    static readonly SemaphoreSlim InstallGate=new(1,1);
    static Identity? Probe(){
        var keys=KeyboardDrivers.Attached();
        if(keys.Length!=1)return null;
        var id=keys[0].Instance;
        if(PeripheralNames.ContainerId(id) is not {} container||
           Exact(PeripheralNames.RedragonSoftware(id)) is not {} profile||
           PeripheralNames.ContainerId(id)!=container)return null;
        return new(id,container,profile);
    }
    static bool Exists(string path){
        try{File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
    }
    static bool Related(string? name)=>name!=null&&(name.Contains("K649",StringComparison.OrdinalIgnoreCase)||name.Contains("K673",StringComparison.OrdinalIgnoreCase)||
        name.Contains("Redragon",StringComparison.OrdinalIgnoreCase)&&name.Contains("Ucal",StringComparison.OrdinalIgnoreCase));
    static Presence Inspect(Profile profile){
        const string uninstall=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        UcalSoftware.ProtectedFolder(pf);
        var expected=Path.Combine(pf,profile.Name);
        // Registry redirection varies between installer versions. Never follow
        // paths from the registry, and don't assume an unreadable key is absent.
        bool registered=false;
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){
            using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
            using var keys=machine.OpenSubKey(uninstall)??throw new IOException();
            foreach(var name in keys.GetSubKeyNames()){
                var standard=string.Equals(uninstall+"\\"+name,profile.Registry,StringComparison.OrdinalIgnoreCase);
                if(standard&&view==RegistryView.Registry32){registered=true;continue;}
                using var key=keys.OpenSubKey(name)??throw new IOException();
                if(standard||Related(name)||Related(key.GetValue("DisplayName",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string)||
                   key.GetValue("InstallLocation",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is string dir&&
                   string.Equals(dir.TrimEnd('\\','/'),expected,StringComparison.OrdinalIgnoreCase))return Presence.Unconfirmed;
            }
        }
        if(registered)return Installed(profile).State=="completed"?Presence.Verified:Presence.Unconfirmed;
        var programs=Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        var native=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        UcalSoftware.ProtectedFolder(native);
        UcalSoftware.ProtectedFolder(programs);
        if(Exists(expected)||Exists(Path.Combine(programs,profile.Name))||Exists(Path.Combine(native,profile.Name)))
            return Presence.Unconfirmed;
        return Presence.Missing;
    }
    static bool Fresh(Job job)=>job.Created>=DateTimeOffset.UtcNow.AddMinutes(-2)&&job.Created<=DateTimeOffset.UtcNow.AddMinutes(2);
    static async Task<JobResult> InstallProgram(Job job,Action<string> progress,CancellationToken cancel,
        Func<bool> service,Func<Identity?> probe,Func<Profile,Presence> inspect,Func<bool,CancellationToken,Task<UcalSoftware.ISetup>> stage){
        const string skipped=" Установка не запускалась.";
        if(job is not {Kind:Install,Origin:F5.Shared.DeviceOpsDefaults.Server.AdminJobOrigin,Color:null,MouseAfterGHub:null,BrowserChanges:null,
            ConfirmNvidiaBundle:false,ConfirmNvidiaAppTerms:false,RestartConsent:null,RestartReason:null,
            GameMaintenanceWindowId:null,GameDeliveredAt:null,GameReview:null,GameUpdatePermitAt:null}||
           !Guid.TryParseExact(job.Id,"N",out _)||!Fresh(job))
            return new("declined","Нужна новая команда установки Redragon от администратора из веб-панели.");
        if(job.CancelRequested||cancel.IsCancellationRequested)return new("cancelled","Команда Redragon отменена."+skipped);
        if(!InstallGate.Wait(0))return new("declined","Уже выполняется проверка или установка Redragon.");
        Task<Identity?> Read()=>Task.Run(probe,cancel).WaitAsync(TimeSpan.FromSeconds(12),cancel);
        static JobResult? Existing(Presence state,Profile profile)=>state switch{
            Presence.Missing=>null,
            Presence.Verified=>new("completed",$"{profile.Model}. Redragon {profile.Version} уже установлена. Проверены реестр, {profile.Files}. Переустановка не нужна."),
            _=>new("declined","Обнаружена другая или неподтверждённая установка Redragon. Существующие файлы не изменены.")
        };
        bool launched=false;
        try{
            if(!service())return new("declined","Установка доступна только службе F5 от имени LocalSystem."+skipped);
            progress("Проверяем единственную физическую клавиатуру и установленное ПО Redragon.");
            var original=await Read();
            if(original==null)return new("declined","Не подтверждена единственная USB-клавиатура Redragon UCAL или ELF K649."+skipped);
            var profile=original.Profile;
            // Legacy UCAL policies never authorize an ELF installation.
            if((job.KeyboardModel!=null||profile.Elf)&&job.KeyboardModel!=profile.Model)
                return new("declined","Модель изменилась или нет подтверждения ELF для этого ПК."+skipped);
            // The common ELF VID/PID and model text are not sufficient proof of the approved instance.
            if(profile.Elf ? job.KeyboardInstance==null ||
                    job.KeyboardInstance!=PeripheralNames.ElfStamp(original.Instance,original.Container)
                : job.KeyboardInstance!=null)
                return new("declined","Не подтверждён выбранный экземпляр клавиатуры. Обновите инвентаризацию и снова сверьте наклейку."+skipped);
            if(Existing(inspect(profile),profile) is {} current)return current;
            cancel.ThrowIfCancellationRequested();
            progress($"{profile.Model} · сверяем SHA-256 архива и неподписанного установщика Redragon {profile.Version}.");
            using var setup=await stage(profile.Elf,cancel);
            progress("Пакет подтверждён. Повторно проверяем ПО и клавиатуру перед установкой без перезагрузки.");
            if(Existing(inspect(profile),profile) is {} found)return found;
            if(await Read()!=original)return new("declined","Состав, экземпляр или профиль клавиатуры изменился."+skipped);
            cancel.ThrowIfCancellationRequested();
            if(!Fresh(job)||!service())return new("declined","Контекст службы или срок команды изменился."+skipped);
            launched=true;
            var code=await setup.Start(cancel);
            if(code==null)return new("failed","Установщик Redragon не завершился за 3 минуты. Повторный запуск заблокирован до ручной проверки.");
            if(code is not (0 or 3010))return new("failed",$"Установщик Redragon завершился с кодом {code}. Проверьте состояние программы.");
            // Once setup owns the transaction, report its real result even if
            // cancellation was requested. An exit code alone is not evidence.
            var verified=inspect(profile)==Presence.Verified;
            if(code==3010)return new("failed","Redragon запросила перезагрузку. ПК не перезагружался. После перезагрузки проверьте установку.");
            if(!verified)return new("failed",$"Установщик завершился, но реестр или {profile.Files} не подтвердили установку Redragon {profile.Version}.");
            return new("completed",$"{profile.Model}. Redragon {profile.Version} установлена. Проверены запись в реестре и SHA-256 {profile.Files}. ПК не перезагружался.");
        }catch(OperationCanceledException) when(cancel.IsCancellationRequested){
            return new("cancelled","Команда Redragon отменена до запуска установщика.");
        }catch(System.ComponentModel.Win32Exception) when(launched){
            return new("failed","Windows не разрешила запуск Redragon или не подтвердила его завершение. Проверьте политику запуска и состояние установки.");
        }catch(Exception) when(launched){
            return new("failed","Не удалось подтвердить результат установки Redragon. Проверьте состояние вручную.");
        }catch(InvalidDataException){
            return new("failed","Не совпадает утверждённый пакет Redragon."+skipped);
        }catch(UcalSoftware.PendingSetup){
            return new("declined","Обнаружена рабочая папка предыдущей установки Redragon. До ручной проверки повторный запуск заблокирован.");
        }catch(UnauthorizedAccessException){
            return new("declined","Каталог Redragon или права доступа не прошли проверку."+skipped);
        }catch(Exception){
            return new("failed","Не удалось проверить клавиатуру, реестр, рабочую папку или пакет Redragon."+skipped);
        }finally{InstallGate.Release();}
    }
}
