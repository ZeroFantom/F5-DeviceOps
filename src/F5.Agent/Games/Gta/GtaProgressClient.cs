using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using F5.Shared;

namespace F5.AgentInternal;

// Like model downloads these transfers exceed the JSON pipe budget. Connect only
// to the enrolled HTTPS origin, with its existing TLS pin and redirects disabled.
internal sealed partial class GtaProgressClient(Settings station,HttpClient? testClient=null) {
    internal sealed record Revision(byte[] Bytes,string Tag);
    const string Progress="gaming-profile/gta6";

    internal static byte[] Starter(){
        using var stream=typeof(GtaProgressClient).Assembly.GetManifestResourceStream("F5.Agent.Gta6Starter.zip")
            ??throw new InvalidDataException();
        var bytes=new byte[stream.Length];
        stream.ReadExactly(bytes);
        if(Convert.ToHexString(SHA256.HashData(bytes))!="794F936613BB8B57D6A2348C651B3677C6DBF22C987D6D3EF252F6B76B5D8382")throw new InvalidDataException();
        GtaSaveArchive.ValidateBase(bytes);
        return bytes;
    }

    static string Tag(byte[] bytes)=>"\""+Convert.ToHexString(SHA256.HashData(bytes))+"\"";
    static bool Matches(HttpResponseMessage response,byte[] bytes)=>
        response.Headers.ETag is { IsWeak:false } tag&&tag.Tag.Equals(Tag(bytes),StringComparison.OrdinalIgnoreCase);

    async Task<Revision?> Transfer(string? token,byte[]? upload,string? previous,CancellationToken cancel){
        var origin=new Uri(station.Server);
        if(origin.Scheme!=Uri.UriSchemeHttps||origin.UserInfo.Length!=0||upload!=null&&token==null)
            throw new InvalidOperationException();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=limit.Token;
        var path="/api/v1/agent/"+Uri.EscapeDataString(station.Id)+"/"+(token==null?"gta6-base":Progress);
        using var request=new HttpRequestMessage(upload==null?HttpMethod.Get:HttpMethod.Put,new Uri(origin,path));
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",station.Token);
        if(token!=null)request.Headers.Add(LocalTransport.GuestSessionHeader,token);
        if(upload!=null){
            GtaSaveArchive.Validate(upload);
            // Kestrel can reject an expired session or missing precondition before
            // reading the body. Wait for 100 Continue before streaming the archive.
            request.Headers.ExpectContinue=true;
            request.Content=new ByteArrayContent(upload);
            request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/zip");
            request.Headers.Add("X-F5-Confirmed","true");
            if(previous==null)request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
            else request.Headers.IfMatch.Add(new EntityTagHeaderValue(previous));
        }
        using var pinned=ModelCacheReceiver.PinnedClient(origin,station.TlsPin);
        using var response=await (testClient??pinned??ModelCacheReceiver.Http)
            .SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        if(upload==null&&response.StatusCode==HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        if(upload!=null){
            if(response.StatusCode!=HttpStatusCode.NoContent||!Matches(response,upload))throw new InvalidDataException();
            return null;
        }
        if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentType?.MediaType!="application/zip"||
            response.Content.Headers.ContentLength is not long length||length is <=0 or >GtaSaveArchive.MaxArchiveBytes)
            throw new InvalidDataException();
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        byte[] bytes=new byte[(int)length];
        await stream.ReadExactlyAsync(bytes,ct);
        if(!Matches(response,bytes))throw new InvalidDataException();
        GtaSaveArchive.Validate(bytes);
        return new(bytes,response.Headers.ETag!.Tag);
    }

    internal Task<Revision?> Base(CancellationToken ct)=>Transfer(null,null,null,ct);
    internal Task<Revision?> Load(GuestAccountGrant owner,CancellationToken ct)=>Transfer(owner.Token,null,null,ct);

    // Keep consent next to the only write. The session that read this revision
    // must still own the desktop after the asynchronous widget has closed.
    internal async Task<bool> Offer(GuestAccountGrant owner,byte[] snapshot,string? previous,
        Func<Task<bool>> current,Func<Task<bool>> ask,CancellationToken ct){
        if(!await current()||!await ask()||!await current())return false;
        ct.ThrowIfCancellationRequested();
        await Transfer(owner.Token,snapshot,previous,ct);
        return true;
    }
}
