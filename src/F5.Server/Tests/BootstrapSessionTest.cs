using System.Net;
using System.Security.Cryptography;
using System.Text;
using F5.Shared;
using Microsoft.AspNetCore.DataProtection;

internal sealed partial class BootstrapBundles {
    static async Task SessionSelfTest(string root){
        var db=new Database(root);
        new Store(db).ConfigureClub("TEST");
        var keys=new EphemeralDataProtectionProvider();
        var address=new Uri("https://f5.test:5275/");
        var pin=new string('A',64);
        const string ip="192.168.10.11",key="test-release-key";
        static string NewSecret()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        static void Assert(bool expected){if(!expected)throw new Exception("Protected bootstrap session test failed");}
        static int Status(IResult r)=>(r as IStatusCodeHttpResult)?.StatusCode??200;
        BootstrapBundles Restart(Uri? changedAddress=null,string? changedPin=null,IDataProtectionProvider? changedKeys=null){
            var server=new BootstrapBundles(new Store(db),changedAddress??address,changedPin??pin);
            server.EnablePersistence(root,changedKeys??keys);return server;
        }
        var ticket=NewSecret();
        var request=new BootstrapAutoRequest(ticket,NewSecret(),"PC-01",ReleaseVersion.Current,"Игрок 1");
        var first=Restart();
        first.Activate(Hash(ticket),"TEST",DateTimeOffset.UtcNow.AddMinutes(10),key);
        var credentials=(BootstrapAutoGrant)((IValueHttpResult)Restart().RegisterCore(ip,request,key)).Value!;
        var file=Path.Combine(root,SessionName);var bytes=File.ReadAllBytes(file);
        foreach(var secret in new[]{ticket,request.Nonce,credentials.AgentToken,credentials.ServiceToken})
            Assert(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret))<0);
        var restarted=Restart();
        Assert(((IValueHttpResult)restarted.RegisterCore(ip,request,key)).Value is BootstrapAutoGrant replay&&replay==credentials);
        Assert(Status(restarted.RegisterCore(ip,request with{InstalledId=credentials.Id},key))==204);
        Assert(Status(restarted.RegisterCore(ip,request with{Nonce=NewSecret()},key))==409);
        Assert(Status(restarted.RegisterCore("192.168.10.12",request,key))==409);
        Assert(Status(restarted.RegisterCore(ip,request with{AgentUser="Other"},key))==409);
        Assert(Status(restarted.RegisterCore(ip,request with{Machine="pc-01"},key))==200);
        Assert(restarted.downloads[credentials.Id].Ip==ip);
        var ctx=new DefaultHttpContext();ctx.Request.Scheme="http";
        Assert(Status(restarted.Register(ctx,request,key))==403&&ctx.Response.Headers["X-F5-Bootstrap-Reason"]=="network");
        ctx.Request.Scheme="https";
        ctx.Connection.RemoteIpAddress=ctx.Connection.LocalIpAddress=IPAddress.Parse("192.168.10.12");
        ctx.Request.Headers.Authorization="Bearer "+credentials.ServiceToken;
        Assert(Status(await restarted.Kit(ctx,credentials.Id,key))==403&&ctx.Response.Headers["X-F5-Bootstrap-Reason"]=="address-changed");
        Assert(Status(restarted.RegisterCore(ip,request,"different key",ctx:ctx))==403&&ctx.Response.Headers["X-F5-Bootstrap-Reason"]=="invitation");
        Assert(Status(Restart(new Uri("https://other.test/")).RegisterCore(ip,request,key))==403);
        Assert(Status(Restart(changedPin:new string('B',64)).RegisterCore(ip,request,key))==403);
        Assert(Status(Restart(changedKeys:new EphemeralDataProtectionProvider()).RegisterCore(ip,request,key))==403);

        var storage=restarted.sessionFile!;var saved=storage.Read()!;
        foreach(var changed in new[]{saved with{Version="0.0.0"},saved with{Ticket=saved.Ticket with{Club="OTHER"}},
            saved with{Ticket=saved.Ticket with{Expires=DateTimeOffset.UtcNow.AddSeconds(-1)}}}){
            storage.Save(changed);Assert(Status(Restart().RegisterCore(ip,request,key))==403);
        }
        bytes[bytes.Length/2]^=1;File.WriteAllBytes(file,bytes);
        Assert(Status(Restart().RegisterCore(ip,request,key))==403);
        storage.Save(saved);

        // A cancelled response leaves the original ticket live, and a completed
        // response rotates the invitation without interrupting existing kit grants.
        var replacement=NewSecret();
        async Task Transfer(bool cancel){
            Assert(restarted.issue.Wait(0));
            var temp=new FileStream(Path.Combine(root,"fixture.bin"),FileMode.CreateNew,FileAccess.ReadWrite,
                FileShare.None,4096,FileOptions.DeleteOnClose);
            temp.WriteByte(1);temp.Position=0;
            var result=new IssuedBundle(temp,restarted.issue,
                ()=>restarted.Activate(Hash(replacement),"TEST",DateTimeOffset.UtcNow.AddMinutes(20),key));
            var reply=new DefaultHttpContext();reply.RequestAborted=new CancellationToken(cancel);
            try{await result.ExecuteAsync(reply);Assert(!cancel);}
            catch(OperationCanceledException) when(cancel){}
            Assert(restarted.issue.CurrentCount==1);
        }
        await Transfer(true);Assert(Status(Restart().RegisterCore(ip,request,key))==200);
        await Transfer(false);var rotated=Restart();
        Assert(Status(rotated.RegisterCore(ip,request,key))==403);
        Assert(rotated.downloads.ContainsKey(credentials.Id));
        request=request with{Ticket=replacement,Machine="PC-02"};
        Assert(Status(rotated.RegisterCore("192.168.10.12",request,key))==200);
        var admin=new DefaultHttpContext();admin.Connection.RemoteIpAddress=IPAddress.Loopback;
        Assert(Status(rotated.Revoke(admin))==204);
        Assert(Status(await rotated.Kit(ctx,credentials.Id,key))==403&&ctx.Response.Headers["X-F5-Bootstrap-Reason"]=="download");
        rotated.Activate(Hash(replacement),"TEST",DateTimeOffset.UtcNow.AddMinutes(20),key,generation:0);
        Assert(!File.Exists(file)&&Restart().downloads.Count==0&&Status(Restart().RegisterCore(ip,request,key))==403);
        Console.WriteLine("PASS: protected bootstrap restart, scoped retries, cancelled transfer, rotation and revocation");
    }
}
