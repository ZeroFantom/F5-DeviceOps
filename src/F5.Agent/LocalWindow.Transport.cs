using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Animation;
using Avalonia.Media;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using F5.Shared;
using Button = Avalonia.Controls.Button;
using TextBox = Avalonia.Controls.TextBox;
using ComboBox = Avalonia.Controls.ComboBox;
using ListBox = Avalonia.Controls.ListBox;
using CheckBox = Avalonia.Controls.CheckBox;
using Control = Avalonia.Controls.Control;
using ProgressBar = Avalonia.Controls.ProgressBar;
using Brush = Avalonia.Media.Brush;
using Brushes = Avalonia.Media.Brushes;
using Color = Avalonia.Media.Color;
using SystemDecorations = Avalonia.Controls.SystemDecorations;
using Orientation = Avalonia.Layout.Orientation;
using WindowState = Avalonia.Controls.WindowState;
using NativeMenu = Avalonia.Controls.NativeMenu;
using NativeMenuItem = Avalonia.Controls.NativeMenuItem;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using VerticalAlignment = Avalonia.Layout.VerticalAlignment;

namespace F5.AgentInternal;
/// <summary>IPC-запросы, сигналы пробуждения и проверяемая передача AI-моделей.</summary>
internal sealed partial class LocalWindow {
    async Task ReceiveModelPart(string lease,int part,string destination,CancellationToken ct){
        var c=cfg??throw new InvalidOperationException("Станция не зарегистрирована");
        if(!Valid(c)||!Guid.TryParseExact(lease,"N",out _)||part<0||part>AiModelFiles.LicenseIndex)throw new InvalidDataException("Invalid model transfer");
        var origin=new Uri(c.Server);if(origin.Scheme!="https")throw new InvalidOperationException("Для передачи моделей требуется HTTPS.");
        bool license=part==AiModelFiles.LicenseIndex;
        if(File.Exists(destination))ModelCacheReceiver.CheckFile(destination);
        await using var file=new FileStream(destination,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,128*1024,true);
        if(license)file.SetLength(0);
        else if(await ModelCacheReceiver.Verify(file,AiModelFiles.Parts[part].Sha256,ct))return;
        if(file.Length>=AiModelFiles.MaxPart)file.SetLength(0);
        long offset=file.Length;
        using var request=new HttpRequestMessage(HttpMethod.Get,new Uri(origin,"api/v1/agent/"+c.Id+"/ai-model/"+lease+"/"+part));
        request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",c.Token);
        if(offset>0)request.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(offset,null);
        using var pinned=ModelCacheReceiver.PinnedClient(origin,c.TlsPin);
        using var response=await (pinned??ModelCacheReceiver.Http).SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(response.StatusCode==System.Net.HttpStatusCode.RequestedRangeNotSatisfiable){file.SetLength(0);throw new IOException("Resume range rejected; retry");}
        response.EnsureSuccessStatusCode();
        if(!response.Headers.TryGetValues("X-F5-SHA256",out var hashes))throw new InvalidDataException("Missing model hash");
        var values=hashes.ToArray();if(values.Length!=1||!CentralAssets.HashValid(values[0]))throw new InvalidDataException("Invalid model hash");
        if(!license&&!values[0].Equals(AiModelFiles.Parts[part].Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Unexpected model hash");
        var (start,total)=ModelCacheReceiver.Plan(response,offset,license?AiModelFiles.MaxLicense:AiModelFiles.MaxPart);
        if(start==0)file.SetLength(0);file.Position=start;
        await using var source=await response.Content.ReadAsStreamAsync(ct);
        await ModelCacheReceiver.CopyRemaining(source,file,total,start,ct);await file.FlushAsync(ct);
        if(license){file.Position=0;var data=new byte[(int)file.Length];await file.ReadExactlyAsync(data,ct);if(!AiModelFiles.LicenseValid(data)||!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).Equals(values[0],StringComparison.OrdinalIgnoreCase)){file.SetLength(0);throw new InvalidDataException("License integrity");}}
        else if(!await ModelCacheReceiver.Verify(file,AiModelFiles.Parts[part].Sha256,ct)){file.SetLength(0);throw new InvalidDataException("GGUF integrity");}
    }

    // The request deadline must never outlive Agent shutdown, even before connecting to the pipe.
    internal static CancellationTokenSource RequestDeadline(CancellationToken shutdown){var timeout=CancellationTokenSource.CreateLinkedTokenSource(shutdown);timeout.CancelAfter(TimeSpan.FromSeconds(17));return timeout;}
    internal static void RequestLifetimeSelfTest(){using var shutdown=new CancellationTokenSource();using var first=RequestDeadline(shutdown.Token);if(first.IsCancellationRequested)throw new InvalidOperationException("Request prematurely cancelled");shutdown.Cancel();using var late=RequestDeadline(shutdown.Token);if(!first.IsCancellationRequested||!late.IsCancellationRequested)throw new InvalidOperationException("Request survived Agent shutdown");}
    Task<HttpResponseMessage> Send(HttpMethod method,string path,object? body=null)=>SendGuest(method,path,body,null);
    async Task<HttpResponseMessage> SendGuest(HttpMethod method,string path,object? body,string? guestToken){var c=cfg??throw new InvalidOperationException("Станция не зарегистрирована");using var timeout=RequestDeadline(lifetime.Token);var ct=timeout.Token;ct.ThrowIfCancellationRequested();await using var pipe=new System.IO.Pipes.NamedPipeClientStream(".",LocalTransport.PipeName,System.IO.Pipes.PipeAccessRights.ReadWrite|System.IO.Pipes.PipeAccessRights.Synchronize,System.IO.Pipes.PipeOptions.Asynchronous,System.Security.Principal.TokenImpersonationLevel.Identification,System.IO.HandleInheritability.None);await pipe.ConnectAsync(2000,ct);var apps=path=="heartbeat"?DesktopAppStatus():null;
        var receipt=apps!=null?hubReceipt??appReceipt:null;
        var game=apps!=null&&receipt==null?GameHeartbeat():null;
        bool? available=path=="heartbeat"?CanUseAutomation():null;
        var refused=available!=null&&workerDeclined==workerRequested?workerDeclined:null;
        var issue=available==true&&refused==null&&workerStart?.Id==workerRequested?workerStart:null;
        await LocalTransport.Write(pipe,new LocalAgentRequest(c.Id,c.Token,method.Method,path,body==null?null:JsonSerializer.Serialize(body,new JsonSerializerOptions(JsonSerializerDefaults.Web)),guestToken,available,refused,apps=="ready",receipt,apps,game,issue,HubSupported:available!=null),ct);
        var reply=await LocalTransport.Read<LocalAgentReply>(pipe,ct);ct.ThrowIfCancellationRequested();
        if(method==HttpMethod.Post&&path=="heartbeat"&&reply.Status==200){
            ApplyRecoveredOrigin(c,reply.ServerOrigin);workerRequested=reply.WorkerJob;appRequested=reply.AppJob;
            hubRequested=reply.Hub;
            if(hubReceipt?.Id!=hubRequested?.Id)hubReceipt=null;
            if(workerStart?.Id!=workerRequested)workerStart=null;
            if(workerDeclined!=workerRequested)workerDeclined=null;
        }
        return new HttpResponseMessage((System.Net.HttpStatusCode)reply.Status){Content=new StringContent(reply.Body??"",System.Text.Encoding.UTF8,"application/json")};}
    async Task ListenHints(){long previous=0;while(!lifetime.IsCancellationRequested){try{var c=cfg;if(c==null)return;using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(17));var ct=timeout.Token;await using var pipe=new System.IO.Pipes.NamedPipeClientStream(".",LocalTransport.PipeName,System.IO.Pipes.PipeAccessRights.ReadWrite|System.IO.Pipes.PipeAccessRights.Synchronize,System.IO.Pipes.PipeOptions.Asynchronous,System.Security.Principal.TokenImpersonationLevel.Identification,System.IO.HandleInheritability.None);await pipe.ConnectAsync(2000,ct);await LocalTransport.Write(pipe,new LocalAgentRequest(c.Id,c.Token,"WAIT","wake",previous.ToString(System.Globalization.CultureInfo.InvariantCulture)),ct);var reply=await LocalTransport.Read<LocalAgentReply>(pipe,ct);if(reply.Status==200&&long.TryParse(reply.Body,out var version)&&version!=previous){previous=version;Dispatcher.UIThread.Post(async()=>await Tick());}else if(reply.Status!=200)await Task.Delay(5000,lifetime.Token);}catch(OperationCanceledException) when(lifetime.IsCancellationRequested){break;}catch{try{await Task.Delay(5000,lifetime.Token);}catch(OperationCanceledException){break;}}}}
}
