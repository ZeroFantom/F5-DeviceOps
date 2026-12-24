using System.Net;
namespace F5.Shared;

/// <summary>Ограничивает повторные попытки heartbeat после отказа, не повторяя операции и не меняя регистрацию.</summary>
public sealed class ConnectionRetry {
    int failures;long next=long.MinValue;
    /// <summary>Проверяет по монотонным часам, наступил ли срок очередного обмена с сервером.</summary>
    public bool Due(long now)=>now>=next;
    /// <summary>Возвращает оставшееся время до попытки связи или ноль, если обмен уже разрешён.</summary>
    public TimeSpan Remaining(long now)=>TimeSpan.FromMilliseconds(Due(now)?0:next-now);
    /// <summary>Увеличивает задержку после ошибки с учётом случайной добавки и верхней границы 30 секунд.</summary>
    public void Failed(long now,int jitterMs){
        failures=Math.Min(failures+1,5);
        var delay=Math.Min(30000,1000L*(1L<<failures));
        next=now+Math.Min(30000,delay+Math.Clamp(jitterMs,0,1000));
    }
    /// <summary>Очищает историю отказов и разрешает немедленный обмен.</summary>
    public void Reset(){failures=0;next=long.MinValue;}
    // An authenticated rejection or application error is not evidence that the address changed.
    /// <summary>Выделяет сетевые сбои без ответа сервера, при которых можно повторить поиск его адреса.</summary>
    public static bool MayRediscover(Exception error)=>error is HttpRequestException{StatusCode:null} or TaskCanceledException or TimeoutException;
    // Only fixed codes; never persist response bodies, hostnames or exception messages.
    /// <summary>Преобразует ошибку соединения в фиксированный код журнала, исключая текст ответа и адреса.</summary>
    public static string HeartbeatFailure(Exception e,bool localRelay)=>e switch{
        HttpRequestException{StatusCode:HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden}=>"heartbeat-registration-rejected",
        HttpRequestException{StatusCode:HttpStatusCode.NotFound}=>"heartbeat-station-not-found",
        HttpRequestException{StatusCode: {} status} when (int)status>=500=>"heartbeat-server-unavailable",
        OperationCanceledException or TimeoutException=>"heartbeat-timeout",
        UnauthorizedAccessException when localRelay=>"heartbeat-ipc-access-denied",
        System.Text.Json.JsonException or InvalidDataException=>"heartbeat-invalid-response",
        IOException when localRelay=>"heartbeat-ipc-failed",
        HttpRequestException{StatusCode:null}=>"heartbeat-transport-failed",
        _=>"heartbeat-request-failed"
    };
    /// <summary>Проверяет классификацию отказов, задержки повторных попыток и условия поиска адреса.</summary>
    public static void SelfTest(){
        if(HeartbeatFailure(new HttpRequestException("secret",null,HttpStatusCode.Forbidden),false)!="heartbeat-registration-rejected"||
            HeartbeatFailure(new HttpRequestException("secret",null,HttpStatusCode.ServiceUnavailable),false)!="heartbeat-server-unavailable"||
            HeartbeatFailure(new IOException("secret"),true)!="heartbeat-ipc-failed"||
            HeartbeatFailure(new TimeoutException(),false)!="heartbeat-timeout")throw new Exception("Heartbeat diagnostic classification");
        var r=new ConnectionRetry();
        if(!r.Due(-100)||r.Remaining(-100)!=TimeSpan.Zero)throw new Exception("Initial connection retry");
        r.Failed(100,250);
        if(r.Due(2349)||!r.Due(2350)||r.Remaining(100)!=TimeSpan.FromMilliseconds(2250))throw new Exception("Connection retry delay");
        for(var i=0;i<20;i++)r.Failed(100,1000);
        if(r.Due(30099)||!r.Due(30100))throw new Exception("Connection retry cap");
        r.Reset();r.Failed(100,0);
        if(!r.Due(2100)||r.Due(2099))throw new Exception("Connection retry reset");
        if(!MayRediscover(new HttpRequestException())||!MayRediscover(new TaskCanceledException())||
            MayRediscover(new HttpRequestException("fixture",null,HttpStatusCode.Unauthorized))||
            MayRediscover(new HttpRequestException("fixture",null,HttpStatusCode.Forbidden))||
            MayRediscover(new HttpRequestException("fixture",null,HttpStatusCode.ServiceUnavailable))||
            MayRediscover(new InvalidDataException()))throw new Exception("Address recovery classification");
    }
}
