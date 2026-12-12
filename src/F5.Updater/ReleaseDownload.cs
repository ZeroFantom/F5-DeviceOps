using System.Net;

/// <summary>Повторяем только чтение при кратком обрыве связи, до публикации файла в staging.</summary>
internal static class ReleaseDownload {
    static bool Transient(Exception e)=>e switch {
        HttpRequestException {StatusCode: {} status}=>status is HttpStatusCode.RequestTimeout or
            HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout,
        HttpRequestException request=>request.HttpRequestError is HttpRequestError.ConnectionError or
            HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded,
        HttpIOException io=>io.HttpRequestError==HttpRequestError.ResponseEnded,
        _=>false
    };

    internal static async Task<bool> Fetch(HttpClient http,string path,string file,long limit,CancellationToken ct){
        for(int attempt=0;;attempt++){
            ct.ThrowIfCancellationRequested();
            try{
                using var response=await http.GetAsync(path,HttpCompletionOption.ResponseHeadersRead,ct);
                if(response.StatusCode==HttpStatusCode.NoContent)return false;
                response.EnsureSuccessStatusCode();
                var expected=response.Content.Headers.ContentLength;
                if(expected>limit)throw new InvalidDataException("Release file exceeds limit");
                await using var input=await response.Content.ReadAsStreamAsync(ct);
                var part=file+"."+Guid.NewGuid().ToString("N")+".part";
                var output=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                try{
                    await using(output){
                        var buffer=new byte[131072];
                        long size=0;
                        int count;
                        while((count=await input.ReadAsync(buffer,ct))>0){
                            size+=count;
                            if(size>limit)throw new InvalidDataException("Release file exceeds limit");
                            await output.WriteAsync(buffer.AsMemory(0,count),ct);
                        }
                        if(expected.HasValue&&size!=expected)
                            throw new HttpIOException(HttpRequestError.ResponseEnded,"Incomplete release file");
                    }
                    File.Move(part,file);
                    return true;
                }finally{if(File.Exists(part))File.Delete(part);}
            }catch(Exception e) when(attempt<2&&Transient(e)&&!ct.IsCancellationRequested){
                await Task.Delay(TimeSpan.FromSeconds(1<<attempt),ct);
            }
        }
    }
}
