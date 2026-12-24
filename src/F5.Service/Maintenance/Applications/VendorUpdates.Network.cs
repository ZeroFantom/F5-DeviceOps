using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

static partial class VendorUpdates {
    const string CacheStage="Сервер F5 · получение пакета из кэша",ScenarioStage="Сервер F5 · получение сценария";
    const int CatalogLimit=8*1024*1024;
    static bool NetworkFailure(Exception e)=>e is HttpRequestException or HttpIOException or SocketException
        or AuthenticationException or OperationCanceledException;

    // Only idempotent catalog GETs are eligible. A failed trust decision, a
    // TLS alert without a known transport failure, an HTTP response, or an
    // invalid package must not be retried or sent to another origin.
    static bool TransientRead(Exception error){
        bool interrupted=false;
        for(Exception? e=error;e!=null;e=e.InnerException){
            if(e is AuthenticationException or HttpRequestException {StatusCode:not null})return false;
            if(e is HttpRequestException h&&h.HttpRequestError is not (HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError or HttpRequestError.ResponseEnded))return false;
            if(e is SocketException {SocketErrorCode:SocketError.ConnectionReset or SocketError.ConnectionAborted
                or SocketError.NetworkReset or SocketError.TimedOut} or EndOfStreamException or
                HttpRequestException {HttpRequestError:HttpRequestError.ResponseEnded} or
                HttpIOException {HttpRequestError:HttpRequestError.ResponseEnded})interrupted=true;
        }
        return interrupted;
    }
    static IOException NetworkMessage(string stage,Exception e){
        // Keep the final job result intelligible after Progress is cleared.
        // Do not include exception text, request paths, proxy or certificate details.
        string detail=e switch{
            HttpRequestException {StatusCode:HttpStatusCode.BadGateway} when stage==CacheStage=>
                "HTTP 502. Проверьте кэш и доступ сервера F5 к источнику производителя.",
            HttpRequestException {StatusCode:{} code}=>$"HTTP {(int)code}.",
            OperationCanceledException=>"Истекло время ожидания ответа.",
            HttpRequestException {HttpRequestError:HttpRequestError.NameResolutionError}=>"Не удалось определить адрес через DNS.",
            HttpRequestException {HttpRequestError:HttpRequestError.ProxyTunnelError}=>"Не удалось установить соединение через прокси.",
            HttpRequestException {HttpRequestError:HttpRequestError.SecureConnectionError} when TransientRead(e)=>
                "Соединение прервано при согласовании TLS.",
            _ when TransientRead(e)=>"Соединение прервано при получении данных.",
            AuthenticationException or HttpRequestException {HttpRequestError:HttpRequestError.SecureConnectionError}=>
                "Не удалось установить защищённое соединение TLS. Проверьте время на ПК, цепочку сертификатов и настройки прокси.",
            _=>"Не удалось связаться с источником по HTTPS."
        };
        return new IOException(stage+" · "+detail);
    }
    static Task<string> Text(string url,string[] hosts,CancellationToken cancel,string stage,Action<string>? progress=null)=>
        ReadCatalog(Http,new Uri(url),hosts,cancel,stage,progress,TimeSpan.FromMilliseconds(600));

    static async Task<string> ReadCatalog(HttpClient client,Uri origin,string[] hosts,CancellationToken cancel,
        string stage,Action<string>? progress,TimeSpan backoff){
        string location=stage;
        try{
            return await JobCancellation.Download(TimeSpan.FromSeconds(45),cancel,async budget=>{
                for(int attempt=0;;attempt++){
                    budget.ThrowIfCancellationRequested();
                    using var request=CancellationTokenSource.CreateLinkedTokenSource(budget);
                    if(attempt==0)request.CancelAfter(TimeSpan.FromSeconds(20));
                    var ct=request.Token;
                    try{
                        var uri=origin;
                        for(int i=0;i<5;i++){
                            CheckUri(uri,hosts);
                            location=stage+" · "+uri.IdnHost;
                            progress?.Invoke(location+(attempt==0?"":" · повторная попытка"));
                            using var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
                            if((int)response.StatusCode is >=300 and <400){
                                if(response.Headers.Location is not {} next||!Uri.TryCreate(uri,next,out var target))
                                    throw new InvalidDataException(location+" · некорректное перенаправление.");
                                uri=target;
                                continue;
                            }
                            response.EnsureSuccessStatusCode();
                            if(response.Content.Headers.ContentLength>CatalogLimit)throw new InvalidDataException(location+" · каталог слишком большой.");
                            using var body=await response.Content.ReadAsStreamAsync(ct);
                            using var bytes=new MemoryStream();
                            var buffer=new byte[32768];
                            int read;
                            while((read=await body.ReadAsync(buffer,ct))>0){
                                if(bytes.Length+read>CatalogLimit)throw new InvalidDataException(location+" · каталог слишком большой.");
                                bytes.Write(buffer,0,read);
                            }
                            return Encoding.UTF8.GetString(bytes.GetBuffer(),0,(int)bytes.Length);
                        }
                        throw new InvalidDataException(location+" · слишком много перенаправлений.");
                    }catch(Exception e) when(attempt==0&&!budget.IsCancellationRequested&&
                        (TransientRead(e)||e is OperationCanceledException&&ct.IsCancellationRequested)){
                        await Task.Delay(backoff,budget);
                    }
                }
            });
        }catch(Exception e) when(!cancel.IsCancellationRequested&&(NetworkFailure(e)||e is IOException)){
            throw NetworkMessage(location,e);
        }
    }

    sealed class CatalogFixture(Func<int,HttpResponseMessage> send):HttpMessageHandler {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){
            if(request.Method!=HttpMethod.Get||request.RequestUri?.IdnHost!="www.nvidia.com")
                throw new InvalidOperationException("Unexpected catalog request");
            return Task.FromResult(send(++Calls));
        }
    }
    sealed class BrokenCatalogBody():MemoryStream("partial"u8.ToArray()){
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)=>
            Position<Length?base.ReadAsync(buffer,cancellationToken):
            ValueTask.FromException<int>(new HttpIOException(HttpRequestError.ResponseEnded,"unfinished response"));
    }
    static async Task CatalogNetworkSelfTest(){
        const string secret="private-test-value",label="NVIDIA · каталог видеокарт";
        var origin=new Uri("https://www.nvidia.com/?x="+secret);
        static HttpRequestException Reset()=>new(HttpRequestError.SecureConnectionError,secret,
            new IOException(secret,new SocketException((int)SocketError.ConnectionReset)));
        async Task Probe(Func<int,HttpResponseMessage> send,int calls,string? expected=null,CancellationToken cancel=default){
            var handler=new CatalogFixture(send);
            using var client=new HttpClient(handler);
            try{
                var body=await ReadCatalog(client,origin,NvidiaHosts,cancel,label,null,TimeSpan.Zero);
                if(expected!=null||body!="catalog")throw new InvalidOperationException("Unverified vendor response");
            }catch(IOException e) when(expected!=null&&e.Message.Contains(expected)&&e.Message.Contains(label)&&
                e.Message.Contains("www.nvidia.com")&&!e.Message.Contains(secret)){}
            catch(InvalidDataException e) when(expected=="redirect"&&!e.Message.Contains(secret)){}
            catch(OperationCanceledException e) when(cancel.IsCancellationRequested&&e.CancellationToken==cancel&&expected=="cancelled"){}
            if(handler.Calls!=calls)throw new InvalidOperationException("Wrong number of vendor requests");
        }
        await Probe(i=>i==1?throw Reset():new(HttpStatusCode.OK){Content=new StringContent("catalog")},2);
        await Probe(i=>new(HttpStatusCode.OK){Content=i==1?new StreamContent(new BrokenCatalogBody()):new StringContent("catalog")},2);
        await Probe(_=>throw Reset(),2,"прервано при согласовании TLS");
        await Probe(_=>throw new HttpRequestException(HttpRequestError.SecureConnectionError,secret,new AuthenticationException(secret)),1,"TLS");
        await Probe(_=>throw new HttpRequestException(HttpRequestError.SecureConnectionError,secret),1,"TLS");
        await Probe(_=>throw new HttpRequestException(HttpRequestError.NameResolutionError,secret),1,"DNS");
        await Probe(_=>new(HttpStatusCode.ServiceUnavailable),1,"503");
        await Probe(_=>new(HttpStatusCode.Found){Headers={Location=new Uri("https://example.invalid/"+secret)}},1,"redirect");
        using var stopped=new CancellationTokenSource();
        await Probe(_=>{stopped.Cancel();throw new OperationCanceledException();},1,"cancelled",stopped.Token);
        if(!NetworkMessage(CacheStage,new HttpRequestException(secret,null,HttpStatusCode.BadGateway)).Message.Contains("502")||
           !NetworkMessage(ScenarioStage,Reset()).Message.Contains(ScenarioStage))
            throw new InvalidOperationException("Missing F5 network stage");
        Console.WriteLine("PASS: vendor GET retry once on reset, strict TLS, redirect allowlist, cancellation and safe errors");
    }
}
