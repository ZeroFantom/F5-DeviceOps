using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;
using F5.Shared;

namespace F5.Network;

// Compiled into Agent and Service. Windows ACL and a local administrator's approval are the trust boundary.
// No downloaded BAT, shell, elevation, service creation or remote configuration arguments.
internal static class ApexNetwork {
    const string ProfileKey=@"SOFTWARE\F5\DeviceOps\NetworkProfiles\Apex";
    const string ServiceKey=@"SYSTEM\CurrentControlSet\Services\zapret";
    static string ApprovedProfile(){
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var profile=machine.OpenSubKey(ProfileKey);
        using var service=machine.OpenSubKey(ServiceKey);
        var name=profile?.GetValue("Name") as string;
        var expected=profile?.GetValue("ServiceImageSha256") as string;
        var image=service?.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if(string.IsNullOrWhiteSpace(name)||name.Length>100||name.Any(char.IsControl)||string.IsNullOrWhiteSpace(image))throw new InvalidOperationException("Сетевой профиль Zapret не утверждён на этом ПК.");
        var actual=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(image)));
        if(!ApexNetworkPolicy.Matches(expected,actual))throw new InvalidOperationException("Конфигурация Zapret изменилась. Требуется повторная проверка техником.");
        return name;
    }
    internal static bool Ready(){try{_ = ApprovedProfile();return true;}catch{return false;}}
    internal sealed class RegionUnavailable():InvalidOperationException("Запуск Zapret отклонён. Сервер не подтвердил, что внешний IP станции находится в России.");
    internal static void RequireRegion(Func<bool> zapretAllowed){
        if(!zapretAllowed())throw new RegionUnavailable();
    }
    internal static string Run(bool restart,CancellationToken ct,Func<bool> zapretAllowed){
        ct.ThrowIfCancellationRequested();
        RequireRegion(zapretAllowed);
        var profile=ApprovedProfile();
        using var service=new ServiceController("zapret");
        service.Refresh();
        var status=service.Status;
        if(status==ServiceControllerStatus.Running&&!restart)return "Профиль "+profile+" уже запущен. Доступность Discord, YouTube и Apex не проверена. Если подключения нет, обратитесь к администратору.";
        if(status!=ServiceControllerStatus.Stopped&&status!=ServiceControllerStatus.Running)throw new InvalidOperationException("Состояние службы меняется. Повторите после завершения операции.");
        if(restart&&status==ServiceControllerStatus.Running){
            if(!service.CanStop||service.DependentServices.Length!=0)throw new InvalidOperationException("Службу нельзя безопасно перезапустить.");
            ct.ThrowIfCancellationRequested();
            RequireRegion(zapretAllowed);
            service.Stop();
            service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(15));
        }
        // After stopping, finish the restart even if the initiating UI has closed.
        // The server may revoke regional approval while Service Control Manager is stopping.
        _ = ApprovedProfile();
        if(status==ServiceControllerStatus.Stopped)ct.ThrowIfCancellationRequested();
        RequireRegion(zapretAllowed);
        service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(15));
        service.Refresh();
        if(service.Status!=ServiceControllerStatus.Running)throw new InvalidOperationException("Запуск Zapret не подтверждён.");
        return "Профиль "+profile+": служба Zapret запущена. Проверьте Discord, YouTube или подключение в Apex. Доступность ресурсов автоматически не подтверждена.";
    }
}
