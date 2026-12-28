using System.Net;

namespace F5.AgentInternal;

internal static partial class ViceLinkPackage {
    sealed class TestArchive(string? location,bool chain) : HttpMessageHandler {
        internal int Calls {get; private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
            var expected=++Calls==1?Url:Mirror;
            if(Calls>2||request.RequestUri?.AbsoluteUri!=expected)throw new InvalidOperationException("Unexpected Vice Link destination");
            var redirect=location!=null&&(Calls==1||chain);
            var result=new HttpResponseMessage(redirect?HttpStatusCode.Found:HttpStatusCode.OK);
            if(redirect)result.Headers.Location=new Uri(location!,UriKind.RelativeOrAbsolute);
            else result.Content=new ByteArrayContent([1,2,3]);
            return Task.FromResult(result);
        }
    }

    internal static async Task DownloadSelfTest(){
        foreach(var (location,chain,success,calls) in new (string?,bool,bool,int)[]{
            (null,false,true,1),(Mirror,false,true,2),(Mirror,true,false,2),
            (Mirror.Replace("https:","http:"),false,false,1),(Mirror.Replace(".st/",".st.invalid/"),false,false,1),
            (Mirror+"?token=x",false,false,1),("/other",false,false,1)
        }){
            var handler=new TestArchive(location,chain);
            using var client=new HttpClient(handler);
            byte[]? bytes=null;
            try{bytes=await Download(client,CancellationToken.None);}
            catch(HttpRequestException) when(!success){}
            if(handler.Calls!=calls||(bytes!=null)!=success)throw new InvalidOperationException("Vice Link redirect policy");
            if(bytes==null)continue;
            try{Extract(bytes,"");throw new InvalidOperationException("Unverified archive accepted");}
            catch(InvalidDataException){}
        }
    }
}
