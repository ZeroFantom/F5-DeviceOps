using F5.Shared;
using System.Net;
using System.Net.Http.Headers;

namespace F5.AgentInternal;

internal sealed partial class GtaProgressClient {
    sealed class SaveProbe(byte[] archive,GuestAccountGrant owner):HttpMessageHandler {
        internal int Writes;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel){
            if(req.Method!=HttpMethod.Put||req.Headers.ExpectContinue!=true||req.RequestUri?.AbsolutePath!="/api/v1/agent/test/gaming-profile/gta6"||
                req.Headers.GetValues(LocalTransport.GuestSessionHeader).Single()!=owner.Token||
                req.Headers.GetValues("X-F5-Confirmed").Single()!="true"||req.Content==null||
                !(await req.Content.ReadAsByteArrayAsync(cancel)).SequenceEqual(archive))throw new InvalidOperationException();
            bool create=req.Headers.IfNoneMatch.SingleOrDefault()?.Tag=="*";
            bool replace=req.Headers.IfMatch.SingleOrDefault()?.Tag==Tag(archive);
            if(create!=(Writes==0)||replace!=(Writes>0))throw new InvalidOperationException();
            Writes++;
            return new(HttpStatusCode.NoContent){Headers={ETag=new EntityTagHeaderValue(Tag(archive))}};
        }
    }
    internal static async Task SelfTest(){
        var bytes=Starter();
        var owner=new GuestAccountGrant(new("test","test"),Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.AddMinutes(2));
        using var probe=new SaveProbe(bytes,owner);
        using var http=new HttpClient(probe);
        var client=new GtaProgressClient(new("https://station.invalid","test","test"),http);
        static Task<bool> Yes()=>Task.FromResult(true);
        static Task<bool> No()=>Task.FromResult(false);
        int checks=0;
        Task<bool> Changed()=>Task.FromResult(++checks==1);
        if(await client.Offer(owner,bytes,null,Yes,No,default)||
            await client.Offer(owner,bytes,null,No,Yes,default)||
            await client.Offer(owner,bytes,null,Changed,Yes,default)||probe.Writes!=0||
            !await client.Offer(owner,bytes,null,Yes,Yes,default)||
            !await client.Offer(owner,bytes,Tag(bytes),Yes,Yes,default)||probe.Writes!=2)
            throw new InvalidOperationException("GTA progress consent");
    }
}
