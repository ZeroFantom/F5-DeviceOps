using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using F5.Shared;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

// Exercise the published client payload on the server's own LAN IPv4.
// No installer, background services, persistent certificates or live club data.
internal static class BootstrapLocalTest {
    internal static async Task Run(){
        var root=Directory.CreateTempSubdirectory("f5-local-bootstrap-").FullName;
        var previous=Environment.GetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir);
        try{
            Environment.SetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir,root);
            TestRole(Path.Combine(root,"existing"));
            if(!RemoteDeployment.ClientKitReady()){
                Console.WriteLine("SKIP: same-PC bootstrap requires the published Windows client kit.");
                return;
            }
            var adapter=SetupNetwork.ReadInterfaces(NetworkInterface.GetAllNetworkInterfaces).Interfaces
                .FirstOrDefault(n=>SshManagement.PrivateIp(n.Address));
            if(adapter==null){
                Console.WriteLine("SKIP: same-PC bootstrap requires an active private IPv4.");
                return;
            }
            await Exercise(root,IPAddress.Parse(adapter.Address));
        }finally{
            Environment.SetEnvironmentVariable(F5.Shared.DeviceOpsDefaults.Variables.DataDir,previous);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root,true);
        }
    }

    static void TestRole(string path){
        var store=new Store(new Database(path));store.ConfigureClub("TEST");
        var host=BootstrapPairing.LocalStationName;
        var pc=store.CreateBatch([new(host,host,"TEST")])[0];
        void Contact(string token,bool local)=>store.ServiceWrite(pc.Id,token,()=>{
            store.Poll(pc.Id,null,true,new(ReleaseVersion.Current),fromServerHost:local);
            return Results.NoContent();
        });
        Contact(pc.Token,true);
        if(store.Views().Single().ServerHost)throw new Exception("Name or Agent token conferred server role");
        Contact(pc.ServiceToken,true);
        if(store.Views().Single() is not {ServerHost:true,ServiceOnline:true,Online:false})
            throw new Exception("Local Service did not confirm an existing server station");
        Contact(pc.ServiceToken,false);
        if(store.Views().Single().ServerHost)throw new Exception("Remote Service retained stale server role");
        Console.WriteLine("PASS: server station role requires authenticated local Service contact or verified enrollment");
    }

    static async Task Exercise(string root,IPAddress ip){
        using var key=RSA.Create(2048);
        var request=new CertificateRequest("CN=F5 bootstrap test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(ip);request.CertificateExtensions.Add(san.Build());
        using var generated=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddMinutes(10));
        // Schannel needs a usable private key. Import without persisting it in a certificate store.
        using var cert=X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12),null,X509KeyStorageFlags.UserKeySet);
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{Args=[],ContentRootPath=root});
        builder.Configuration.Sources.Clear(); // Never inherit additional endpoints from the host.
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server=>server.Listen(ip,0,listener=>{
            // Drop other hosts before even negotiating TLS.
            listener.Use(next=>connection=>connection.RemoteEndPoint is IPEndPoint peer&&peer.Address.Equals(ip)
                ?next(connection):Task.CompletedTask);
            listener.UseHttps(cert);
        }));
        await using var app=builder.Build();
        BootstrapBundles? bundles=null;
        app.Use(async (ctx,next)=>{
            if(bundles==null||!BootstrapBundles.AllowLanHttps(ctx)){ctx.Response.StatusCode=403;return;}
            await next();
        });
        // A valid synthetic policy for remote PCs must never be granted to the server itself.
        var ssh=SshManagement.Validate(new("admin","ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4f"));
        var policy=new BootstrapDefaults("TEST","Tester","",ssh);
        app.MapPost("/api/bootstrap/auto",(HttpContext ctx,BootstrapAutoRequest r)=>bundles!.Register(ctx,r,null,policy));
        app.MapGet("/api/bootstrap/kit/{id}",(HttpContext ctx,string id)=>bundles!.Kit(ctx,id));

        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct=timeout.Token;
        await app.StartAsync(ct);
        try{
            var origin=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            var store=new Store(new Database(root));store.ConfigureClub("TEST");
            var keyDir=Directory.CreateDirectory(Path.Combine(root,"test-keys"));
            BootstrapBundles NewInstance(){
                var instance=new BootstrapBundles(store,origin,LocalTls.Pin(cert));
                var keys=DataProtectionProvider.Create(keyDir,b=>{
                    b.SetApplicationName("F5.Bootstrap.Test");
                    if(OperatingSystem.IsWindows())b.ProtectKeysWithDpapi(protectToLocalMachine:false);
                });
                instance.EnablePersistence(root,keys);
                return instance;
            }
            bundles=NewInstance();
            // Issue the ticket entirely in-process. No administrative endpoints are exposed.
            var admin=new DefaultHttpContext();admin.Connection.RemoteIpAddress=IPAddress.Loopback;
            using var output=new FileStream(Path.Combine(root,"bundle.zip"),FileMode.CreateNew,FileAccess.ReadWrite,
                FileShare.None,65536,FileOptions.Asynchronous|FileOptions.DeleteOnClose);
            admin.RequestAborted=ct;admin.Response.Body=output;
            await (await bundles.Download(admin)).ExecuteAsync(admin);
            if(admin.Response.StatusCode!=200||output.Length==0)throw new Exception("Cannot issue local bundle");
            output.Position=0;
            BootstrapBundle bundle;
            using(var zip=new ZipArchive(output,ZipArchiveMode.Read,true)){
                if(!zip.Entries.Any(e=>e.FullName.StartsWith("updater/",StringComparison.Ordinal)
                    &&e.FullName.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&e.Length>0))
                    throw new Exception("Missing updater executable");
                using var input=zip.GetEntry("updater/F5-enrollment.json")!.Open();
                bundle=JsonSerializer.Deserialize<BootstrapBundle>(input,JsonSerializerOptions.Web)!;
            }
            if(bundle.Server!=origin.AbsoluteUri||bundle.TlsPin!=LocalTls.Pin(cert)||bundle.Version!=ReleaseVersion.Current)
                throw new Exception("Unexpected local bundle metadata");
            bundles=NewInstance(); // Restart before first use of the downloaded invitation.
            using var client=new HttpClient(LocalTls.Handler(origin,bundle.TlsPin)){BaseAddress=origin,Timeout=Timeout.InfiniteTimeSpan};
            var enroll=new BootstrapAutoRequest(bundle.Ticket,Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                BootstrapPairing.LocalStationName,bundle.Version,"Tester");
            var other=enroll.Machine.Equals("OTHER-PC",StringComparison.OrdinalIgnoreCase)?"SECOND-PC":"OTHER-PC";
            using var spoof=await client.PostAsJsonAsync("/api/bootstrap/auto",enroll with{Machine=other},ct);
            if(spoof.StatusCode!=HttpStatusCode.Forbidden||spoof.Headers.GetValues("X-F5-Bootstrap-Reason").Single()!="host-name"||store.Views().Length!=0)
                throw new Exception("Local enrollment accepted an unrelated station name");
            using var response=await client.PostAsJsonAsync("/api/bootstrap/auto",enroll,ct);
            response.EnsureSuccessStatusCode();
            var grant=await response.Content.ReadFromJsonAsync<BootstrapAutoGrant>(ct)??throw new Exception("Missing local grant");
            if(grant.Machine!=enroll.Machine||grant.Ssh!=null||!store.Auth(grant.Id,grant.AgentToken)||
               !store.Auth(grant.Id,grant.ServiceToken,true)||store.Auth(grant.Id,grant.ServiceToken))
                throw new Exception("Incorrect same-PC grant or role separation");
            bundles=NewInstance(); // Restart between registration and authenticated kit transfer.
            using var repair=await client.PostAsJsonAsync("/api/bootstrap/auto",enroll with{InstalledId=grant.Id},ct);
            if(repair.StatusCode!=HttpStatusCode.NoContent)throw new Exception("Local repair tried to create another station");
            using var resumed=await client.PostAsJsonAsync("/api/bootstrap/auto",enroll,ct);
            if(await resumed.Content.ReadFromJsonAsync<BootstrapAutoGrant>(ct)!=grant)
                throw new Exception("Interrupted installation did not resume the same grant");
            var station=new Store(new Database(root)).Views().Single();
            if(station.Id!=grant.Id||!station.ServerHost||station.Online||station.ServiceOnline)
                throw new Exception("Incorrect server role or initial station status after reload");
            async Task<HttpResponseMessage> Kit(string token){
                using var req=new HttpRequestMessage(HttpMethod.Get,"/api/bootstrap/kit/"+grant.Id);
                req.Headers.Authorization=new("Bearer",token);
                return await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            }
            using var denied=await Kit(grant.AgentToken);
            if(denied.StatusCode!=HttpStatusCode.Unauthorized)throw new Exception("Agent token received client kit");
            using var kit=await Kit(grant.ServiceToken);
            kit.EnsureSuccessStatusCode();
            using var stream=new FileStream(Path.Combine(root,"kit.zip"),FileMode.CreateNew,FileAccess.ReadWrite,
                FileShare.None,65536,FileOptions.Asynchronous|FileOptions.DeleteOnClose);
            await kit.Content.CopyToAsync(stream,ct);
            stream.Position=0;
            var digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));
            if(kit.Content.Headers.ContentLength is not >0||kit.Headers.GetValues("X-F5-SHA256").Single()!=digest)
                throw new Exception("Invalid bootstrap client kit transfer");
            using var payload=new ZipArchive(stream,ZipArchiveMode.Read);
            foreach(var part in new[]{"agent","service","updater"})
                if(!payload.Entries.Any(e=>e.FullName.Equals($"{part}/F5.{part}.exe",StringComparison.OrdinalIgnoreCase)&&e.Length>0))
                    throw new Exception($"Missing {part} executable in download");
            Console.WriteLine("PASS: same-PC pinned LAN HTTPS, protected invitation and grant restart, role isolation and client kit SHA-256");
        }finally{await app.StopAsync(CancellationToken.None);}
    }
}
