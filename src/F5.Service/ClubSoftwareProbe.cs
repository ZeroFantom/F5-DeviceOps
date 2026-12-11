using System.Management;
using System.ServiceProcess;
using F5.Shared;

/// <summary>Только чтение SCM и UWF WMI. Не запускает процессы, не меняет службы и фильтры.</summary>
internal static class ClubSoftwareProbe {
    internal static StationCompatibilityObservation Read(string stationId){
        var evidence=new Dictionary<string,bool>(StringComparer.Ordinal);bool complete=false;
        try{
            var services=ServiceController.GetServices();
            try{
                complete=true;
                foreach(var service in services){
                    try{
                        var product=StationCompatibility.Product(service.ServiceName,service.DisplayName);
                        if(product==null)continue;
                        var running=service.Status==ServiceControllerStatus.Running;
                        evidence[product]=evidence.GetValueOrDefault(product)||running;
                    }catch{complete=false;}
                }
            }finally{foreach(var service in services)service.Dispose();}
        }catch{complete=false;}
        bool? current=null,next=null;
        try{
            using var search=new ManagementObjectSearcher(new ManagementScope(@"root\standardcimv2\embedded"),
                new ObjectQuery("SELECT CurrentEnabled, NextEnabled FROM UWF_Filter"),
                new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(5),ReturnImmediately=true});
            using var results=search.Get();
            foreach(ManagementObject filter in results){
                using(filter){
                    if(filter["CurrentEnabled"] is bool c&&filter["NextEnabled"] is bool n){current=c;next=n;}
                }
                break;
            }
        }catch{/* Absent, inaccessible or unavailable provider is unknown, not disabled. */}
        return new(DateTimeOffset.UtcNow,complete,evidence.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new ClubSoftwareEvidence(x.Key,x.Value)).ToArray(),current,next,StationStateProbe.Read(stationId));
    }
}
