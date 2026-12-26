using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
namespace F5.Shared;

/// <summary>Пассивно читает уже существующие записи Windows Event Log. Никогда не загружает UWF, не меняет журналы и не переключает защиту.</summary>
public static class UwfEventHistoryReader
{
    const string Provider="Microsoft-Windows-UnifiedWriteFilter",Operational=Provider+"/Operational",Admin=Provider+"/Admin";
    const string SystemProvider="Microsoft-Windows-Kernel-General",EventLogProvider="Microsoft-Windows-Eventlog";
    const string SystemQuery="*[System[((Provider[@Name='Microsoft-Windows-Kernel-General'] and (EventID=12 or EventID=1)) or (Provider[@Name='Microsoft-Windows-Eventlog'] and EventID=104)) and TimeCreated[timediff(@SystemTime) <= 604800000]]]";
    const string OperationQuery="*[System[(Provider[@Name='Microsoft-Windows-UnifiedWriteFilter'] and (EventID=1001 or EventID=1002 or EventID=1026 or EventID=1028 or Level=1 or Level=2)) and TimeCreated[timediff(@SystemTime) <= 604800000]]]";
    const string AdminQuery="*[System[(Provider[@Name='Microsoft-Windows-UnifiedWriteFilter'] and (Level=1 or Level=2)) and TimeCreated[timediff(@SystemTime) <= 604800000]]]";
    const int Cap=128;
    /// <summary>Отсутствие канала, отказ чтения, неполное покрытие или несовпадение загрузки остаются неизвестными.</summary>
    public static UwfHistoryEvidence? Read(UpdatePersistenceContext? context){
        if(context==null||!context.Valid())return null;
        if(!OperatingSystem.IsWindows())return new("unknown",context.BootId,DateTimeOffset.UtcNow);
        return ReadWindows(context);
    }
    [SupportedOSPlatform("windows")]
    static UwfHistoryEvidence ReadWindows(UpdatePersistenceContext context){
        var now=DateTimeOffset.UtcNow;
        UwfHistoryEvidence Unknown()=>new("unknown",context.BootId,DateTimeOffset.UtcNow);
        try{
            var uptime=Environment.TickCount64;
            if(uptime<0||uptime>TimeSpan.FromDays(7).TotalMilliseconds)return Unknown();
            var timer=Stopwatch.StartNew();
            bool Expired()=>timer.Elapsed>TimeSpan.FromSeconds(2);
            UwfHistoryRules.Entry[] Scan(string channel,string query,Func<string?,int,bool> valid){
                using var reader=new EventLogReader(new EventLogQuery(channel,PathType.LogName,query){ReverseDirection=true});
                var rows=new List<UwfHistoryRules.Entry>();
                while(rows.Count<=Cap&&!Expired()){
                    using var item=reader.ReadEvent(TimeSpan.FromMilliseconds(125));
                    if(item==null){rows.Reverse();return rows.ToArray();}
                    if(item.LogName!=channel||!valid(item.ProviderName,item.Id)||item.RecordId is not >0||item.TimeCreated==null||item.Level==null)
                        throw new IOException("Incomplete event history");
                    rows.Add(new(item.RecordId.Value,new DateTimeOffset(item.TimeCreated.Value.ToUniversalTime()),item.Id,item.Level.Value));
                }
                throw new IOException("Event history budget exhausted");
            }
            var sys=Scan("System",SystemQuery,(p,id)=>p==SystemProvider&&id is 12 or 1||p==EventLogProvider&&id==104);
            var boots=sys.Where(x=>x.Id==12).ToArray();
            if(boots.Length<2)return Unknown();
            using(var oldestReader=new EventLogReader(new EventLogQuery("System",PathType.LogName){ReverseDirection=false})){
                using var oldest=oldestReader.ReadEvent(TimeSpan.FromMilliseconds(125));
                if(oldest?.TimeCreated==null||oldest.TimeCreated.Value.ToUniversalTime()>boots[0].At.UtcDateTime)return Unknown();
            }
            bool CompleteChannel(string channel){
                if(Expired())return false;
                using var configuration=new EventLogConfiguration(channel);
                if(!configuration.IsEnabled)return false;
                var info=EventLogSession.GlobalSession.GetLogInformation(channel,PathType.LogName);
                return info.RecordCount is >=0&&(info.RecordCount==0||info.OldestRecordNumber==1);
            }
            if(!CompleteChannel(Operational)||!CompleteChannel(Admin))return Unknown();
            var op=Scan(Operational,OperationQuery,(p,id)=>p==Provider);
            var errors=Scan(Admin,AdminQuery,(p,id)=>p==Provider);
            if(Expired()||!CompleteChannel(Operational)||!CompleteChannel(Admin))return Unknown();
            var after=DateTimeOffset.UtcNow;
            if(after<now||Math.Abs((after-now-timer.Elapsed).TotalSeconds)>2||
               UpdatePersistenceContext.Read() is not {} current||!context.Matches(current))return Unknown();
            return UwfHistoryRules.Evaluate(context,after,now-TimeSpan.FromMilliseconds(uptime),sys,op,errors,true);
        }catch(Exception e) when(e is EventLogException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Security.SecurityException){return Unknown();}
    }
}
