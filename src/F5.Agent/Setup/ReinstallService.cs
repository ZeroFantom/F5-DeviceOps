using System.ServiceProcess;
using System.Text.Json;
using F5.Shared;
using Microsoft.Win32;

namespace F5.AgentInternal.Setup;

sealed partial class SetupForm {
    static string StationServiceImage=>Path.Combine(Root,"bin","F5.Service.exe");

    static bool ValidRegistration(RegisteredStation? cfg){
        if(cfg==null||!LocalTls.ValidPin(cfg.TlsPin))return false;
        var enrollment=new Enrollment(1,"service",Environment.MachineName,cfg.Server,cfg.Id,cfg.Token,cfg.AllowInsecureLab);
        return EnrollmentError(enrollment,Environment.MachineName)==null&&
            (cfg.TlsPin==null||new Uri(cfg.Server).Scheme=="https");
    }

    // Missing or malformed settings are distinct from an inaccessible or linked installation.
    static bool RegisteredStationSettingsValid(){
        var file=Path.Combine(Root,"settings.json");
        if(UpdaterPathAbsent(Root))return false;
        NoLink(Root);
        if(UpdaterPathAbsent(file))return false;
        try{return ValidRegistration(JsonSerializer.Deserialize<RegisteredStation>(ReadMigrationText(file,16384),Json));}
        catch(JsonException){return false;}
        catch(InvalidDataException){return false;}
    }

    // Match the exact image and account used by Setup, with no arguments, variables or other executables.
    static bool OwnStationService(string? image,string? account,object? type)=>
        type is 16&&string.Equals(account,"LocalSystem",StringComparison.OrdinalIgnoreCase)&&
        (string.Equals(image,StationServiceImage,StringComparison.OrdinalIgnoreCase)||
         string.Equals(image,"\""+StationServiceImage+"\"",StringComparison.OrdinalIgnoreCase));

    static bool StationServiceExists(){
        using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+ServiceName,false);
        if(key==null)return false;
        var image=key.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if(!OwnStationService(image,key.GetValue("ObjectName") as string,key.GetValue("Type")))
            throw new InstallationFailure("Регистрация F5DeviceOpsService не соответствует штатной службе станции. Замена отменена.");
        foreach(var path in new[]{Root,Path.Combine(Root,"bin"),StationServiceImage})
            if(!UpdaterPathAbsent(path))NoLink(path);
        return true;
    }

    static async Task StopStationService(){
        if(!StationServiceExists())return;
        using var sc=new ServiceController{ServiceName=ServiceName};
        // A failed new service can still be leaving START_PENDING when rollback begins.
        for(int i=0;i<120&&sc.Status==ServiceControllerStatus.StartPending;i++){
            await Task.Delay(250);
            sc.Refresh();
        }
        if(sc.Status==ServiceControllerStatus.StartPending)
            throw new InstallationFailure("Windows не завершила запуск службы F5. Повторите восстановление после завершения запуска.");
        if(sc.Status==ServiceControllerStatus.Stopped)return;
        if(sc.Status!=ServiceControllerStatus.StopPending)sc.Stop(stopDependentServices:false);
        await Task.Run(()=>sc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(30)));
    }

    static async Task DeleteStationService(){
        await StopStationService();
        if(!StationServiceExists())return;
        await Run("sc.exe","delete",ServiceName);
        // Deletion is deferred while another program holds an SCM handle.
        for(int i=0;i<100;i++){
            if(!StationServiceExists())return;
            await Task.Delay(150);
        }
        throw new InstallationFailure("Windows ещё удаляет F5DeviceOpsService. Закройте оснастку служб и повторите восстановление.");
    }

    static async Task CreateStationService(){
        if(StationServiceExists())throw new InstallationFailure("Служба станции уже зарегистрирована.");
        NoLink(Root);NoLink(Path.Combine(Root,"bin"));NoLink(StationServiceImage);
        await Run("sc.exe","create",ServiceName,"binPath=","\""+StationServiceImage+"\"","start=","auto","DisplayName=","F5 DeviceOps Maintenance");
        if(!StationServiceExists())throw new InstallationFailure("Регистрация службы станции не подтверждена.");
        await ConfigureServiceRecovery();
    }

    static void StationServiceSelfTest(){
        var image=StationServiceImage;
        if(!OwnStationService(image,"LocalSystem",16)||!OwnStationService("\""+image.ToLowerInvariant()+"\"","LocalSystem",16)||
           OwnStationService(image,"LocalService",16)||OwnStationService(image,"LocalSystem",32))
            throw new Exception("Invalid station service identity");
        foreach(var unexpected in new[]{null,"","F5.Service.exe",image+" --run",image+".old","\""+image+"\" --run",
            Path.Combine(Root,"bin","F5.Server.exe"),Path.Combine(Root,"F5.Service.exe")})
            if(OwnStationService(unexpected,"LocalSystem",16))throw new Exception("Unexpected service accepted");
        var cfg=new RegisteredStation("https://server.example",Guid.NewGuid().ToString("N"),new string('A',64),null);
        if(!ValidRegistration(cfg)||!ValidRegistration(cfg with{Server="http://localhost/",AllowInsecureLab=true}))
            throw new Exception("Valid station registration rejected");
        foreach(var invalid in new[]{null,cfg with{Server="http://server.example"},cfg with{Server="https://server.example/api"},
            cfg with{Token="bad"},cfg with{Id="bad"},cfg with{TlsPin="bad"}})
            if(ValidRegistration(invalid))throw new Exception("Damaged station registration accepted");
    }
}
