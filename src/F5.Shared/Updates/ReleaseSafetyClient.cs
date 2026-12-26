using System.Net.Http.Json;
using System.Text.Json;

namespace F5.Shared;

/// <summary>Кратковременный допуск сервера; ручное подтверждение не является измерением состояния фильтра записи.</summary>
public sealed record UpdatePersistenceDecision(bool Allowed,string State,string Reason,DateTimeOffset? Until=null,bool Manual=false,bool EventCorroborated=false);

/// <summary>Проверяет допуск до загрузки и до начала изменения компонентов, без обращения к фильтрам записи.</summary>
public static class ReleaseSafetyClient
{
    /// <summary>Передаёт только текущую загрузку Windows, тома и безымянный результат WTS.</summary>
    public static UwfHistoryEvidence? Headers(HttpClient http,string? attempt)
    {
        foreach(var name in new[]{"X-F5-Persistence-Protocol","X-F5-Update-Boot","X-F5-Update-Volumes","X-F5-Update-Session","X-F5-Persistence-Attempt","X-F5-Uwf-History-Protocol","X-F5-Uwf-History"})http.DefaultRequestHeaders.Remove(name);
        http.DefaultRequestHeaders.Add("X-F5-Persistence-Protocol","1");
        UwfHistoryEvidence? history=null;
        http.DefaultRequestHeaders.Add("X-F5-Uwf-History-Protocol","1");
        if(UpdatePersistenceContext.Read() is {} context){
            http.DefaultRequestHeaders.Add("X-F5-Update-Boot",context.BootId);
            http.DefaultRequestHeaders.Add("X-F5-Update-Volumes",string.Join(",",context.Volumes));
            history=UwfEventHistoryReader.Read(context);
            if(history!=null)http.DefaultRequestHeaders.Add("X-F5-Uwf-History",history.Header());
        }
        http.DefaultRequestHeaders.Add("X-F5-Update-Session",UpdateSessionGuard.SessionEvidenceExitCode()==0?"clear":"unknown");
        if(attempt!=null&&Guid.TryParseExact(attempt,"N",out _))http.DefaultRequestHeaders.Add("X-F5-Persistence-Attempt",attempt);
        return history;
    }
    /// <summary>Последняя локальная проверка без сети перед заменой; неизвестное состояние защищённой станции не разрешает запись.</summary>
    public static bool LocalHistoryAllows(bool eventCorroborated){
        var history=UwfEventHistoryReader.Read(UpdatePersistenceContext.Read());
        return eventCorroborated?history?.State=="likely-unprotected":history?.Blocks()!=true;
    }
    static UpdatePersistenceDecision Unavailable()=>new(false,"unknown","Нет свежего подтверждения сохранности обновления. Проверьте сервер и технический режим.");
    /// <summary>Отсутствие нового протокола или просроченный допуск блокируют новую загрузку.</summary>
    public static async Task<UpdatePersistenceDecision> Check(HttpClient http,string purpose,string version,string? attempt,CancellationToken ct=default)
    {
        if(purpose is not ("release" or "updater")||!ReleaseVersion.UpdateCompatible(version))return Unavailable();
        var history=Headers(http,attempt);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try{
            using var response=await http.GetAsync("../release-safety?purpose="+purpose+"&version="+version,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
            if(!response.IsSuccessStatusCode||response.Content.Headers.ContentLength>8192)return Unavailable();
            using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);
            using var bytes=new MemoryStream();var buffer=new byte[2048];int count;
            while((count=await stream.ReadAsync(buffer,timeout.Token))>0){if(bytes.Length+count>8192)return Unavailable();bytes.Write(buffer,0,count);}
            var answer=JsonSerializer.Deserialize<UpdatePersistenceDecision>(bytes.ToArray(),new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if(answer==null||string.IsNullOrWhiteSpace(answer.Reason)||answer.Reason.Length>1000)return Unavailable();
            if(!answer.Allowed)return answer;
            if(history?.Blocks()==true)return Unavailable();
            if(answer.Manual)return Unavailable();
            if(answer.EventCorroborated){
                var now=DateTimeOffset.UtcNow;
                if(answer.State!="event-corroborated-window"||answer.Until<=now||answer.Until>now.AddMinutes(6)||answer.Until==null||
                    purpose!="release"||history?.State!="likely-unprotected"||UpdateSessionGuard.SessionEvidenceExitCode()!=0)return Unavailable();
            }else if(answer.State!="ordinary-declared"||answer.Until!=null)return Unavailable();
            return answer;
        }catch(Exception e) when(e is IOException or HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException){return Unavailable();}
    }
}
