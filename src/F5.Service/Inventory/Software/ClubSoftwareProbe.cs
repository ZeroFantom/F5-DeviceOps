using System.ServiceProcess;
using F5.Shared;

/// <summary>Чтение SCM и уже существующих событий Windows; фильтр UWF не опрашивается.</summary>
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

        // Keep the existing API contract, but do not load or call the UWF WMI provider.
        // Null means unknown; it must never be interpreted as UWF disabled.
        bool? current=null,next=null;
        var update=UpdatePersistenceContext.Read();var history=UwfEventHistoryReader.Read(update);
        return new(DateTimeOffset.UtcNow,complete,evidence.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new ClubSoftwareEvidence(x.Key,x.Value)).ToArray(),current,next,StationStateProbe.Read(stationId),update,true,history);
    }
}
