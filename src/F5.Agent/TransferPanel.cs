using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Threading;
using Portal=F5.AgentInternal.GuestPortalUi;
using System.Net.Http.Json;
using System.Security.Cryptography;
using F5.Shared;
using ComboBox=Avalonia.Controls.ComboBox;
using ListBox=Avalonia.Controls.ListBox;
using Button=Avalonia.Controls.Button;
using TextBlock=Avalonia.Controls.TextBlock;

namespace F5.AgentInternal;
internal sealed partial class TransferPanel(LocalWindow owner,Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,Func<string?> session,Func<string?> identity) {
    readonly ComboBox peers=new(){HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="Нет доступных ПК",MinHeight=38};
    readonly ListBox offers=new(){MinHeight=100,MaxHeight=195};
    readonly TextBlock hint=Portal.Text("",13,Portal.Accent),fileLabel=Portal.Text("Файл не выбран",14),
        empty=Portal.Text("Нет передач",14,Portal.Muted),phase=Portal.Text("",13,Portal.Muted);
    readonly DispatcherTimer refreshTimer=new(){Interval=TimeSpan.FromSeconds(6)};
    Button pick=null!,offer=null!,accept=null!,upload=null!,receive=null!,cancel=null!;
    bool refreshing;
    const string RefreshError="Не удалось обновить передачи. Повторим автоматически.";
    readonly Dictionary<string,string> sources=new(StringComparer.Ordinal),saved=new(StringComparer.Ordinal);
    string? path; TransferPeer[] peerRows=[]; TransferView[] rows=[];bool working;
    internal bool Working=>working;
    string Session()=>session()??throw new InvalidOperationException("Введите PIN администратора снова.");
    string Id()=>identity()??throw new InvalidOperationException("ПК не зарегистрирован.");
    void Check(string token){if(session()!=token)throw new InvalidOperationException("Сеанс заблокирован. Введите PIN повторно.");}
    async Task<T> Post<T>(string action,object body) where T:class {using var r=await send(HttpMethod.Post,"transfer/"+action,body);r.EnsureSuccessStatusCode();return await r.Content.ReadFromJsonAsync<T>()??throw new IOException("Пустой ответ сервера.");}
    async Task PostVoid(string action,object body){using var r=await send(HttpMethod.Post,"transfer/"+action,body);r.EnsureSuccessStatusCode();}
    async Task Run(Func<Task> action){
        if(working)return;
        working=true;Sync();
        try{await action();}finally{working=false;Sync();}
    }
    static string Size(long bytes)=>bytes>=1048576?$"{bytes/1048576d:0.#} МиБ":bytes>=1024?$"{bytes/1024d:0.#} КиБ":$"{bytes} Б";
    static string State(TransferView item)=>item.State switch{
        "offered"=>"Ждёт подтверждения","accepted" when item.Uploaded>0=>$"{Size(item.Uploaded)} из {Size(item.Size)}",
        "accepted"=>"Подтверждено","ready"=>"Можно получить","completed"=>"Получено","cancelled"=>"Отменено",
        "hash-failed"=>"Ошибка проверки",_=>"Нет данных"
    };
    void Sync(){
        var selected=SelectedOrNull();
        var outgoing=selected!=null&&selected.SourceId==identity();
        bool available=!working&&session()!=null;
        pick.IsEnabled=available;
        offer.IsEnabled=available&&peers.SelectedIndex>=0&&path!=null;
        accept.IsVisible=!outgoing&&selected?.State=="offered";
        upload.IsVisible=outgoing&&selected?.State=="accepted"&&sources.ContainsKey(selected.Id);
        receive.IsVisible=!outgoing&&selected?.State=="ready";
        cancel.IsVisible=selected?.State is "offered" or "accepted" or "ready";
        accept.IsEnabled=upload.IsEnabled=receive.IsEnabled=cancel.IsEnabled=available;
        phase.Text=selected?.State switch{
            "accepted" when outgoing&&!upload.IsVisible=>"Исходный файл недоступен. Создайте новое предложение.",
            "accepted" when !outgoing=>"Ожидаем отправку файла.",
            "offered" when outgoing=>"Ожидаем подтверждение получателя.",
            "ready" when outgoing=>"Ожидаем сохранение файла.",
            _=>""
        };
        phase.IsVisible=phase.Text.Length>0;
        offers.IsVisible=rows.Length>0;empty.IsVisible=!offers.IsVisible;
        hint.IsVisible=!string.IsNullOrEmpty(hint.Text);
    }
    internal void AddTo(StackPanel page,Func<string,Func<Task>,bool,Button> button){
        Button Action(string title,Func<Task> run,bool primary=false){
            var b=button(title,()=>Run(run),primary);
            b.MinHeight=38;b.Margin=new(0);b.HorizontalAlignment=HorizontalAlignment.Stretch;
            b.Background=primary?Portal.Accent:Portal.Field;b.Foreground=primary?Portal.Background:Portal.Ink;
            b.BorderThickness=new(0);
            return b;
        }
        pick=Action("Выбрать файл",Pick);
        offer=Action("Предложить передачу",Offer,true);
        accept=Action("Принять",Accept,true);upload=Action("Отправить",Upload,true);
        receive=Action("Сохранить",Receive,true);cancel=Action("Отменить",Cancel);
        AutomationProperties.SetName(peers,"Получатель");
        AutomationProperties.SetName(offers,"Передачи");
        fileLabel.VerticalAlignment=VerticalAlignment.Center;
        fileLabel.MaxLines=2;fileLabel.TextTrimming=Avalonia.Media.TextTrimming.CharacterEllipsis;
        var file=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=12,Children={fileLabel,pick}};
        Grid.SetColumn(pick,1);
        var target=new StackPanel{Spacing=8,Children={Portal.Text("Получатель",13,Portal.Muted),peers}};
        var source=new StackPanel{Spacing=8,Children={Portal.Text("Файл до 16 МиБ",13,Portal.Muted),file}};
        page.Children.Add(NeonUi.Section("Новая передача",new StackPanel{Spacing=12,Children={
            NeonUi.AdaptiveGrid(310,target,source),offer,
            Portal.Text("Копирование начнётся после подтверждения на втором ПК.",13,Portal.Muted)}},"Передача файлов"));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8,Children={accept,upload,receive,cancel}};
        page.Children.Add(NeonUi.Section("Передачи клуба",new StackPanel{Spacing=9,Children={empty,offers,phase,actions,hint,
            Portal.Text(@"Файлы сохраняются в %LOCALAPPDATA%\F5-DeviceOps\received без замены.",12,Portal.Muted)}},"Журнал"));
        offers.SelectionChanged+=(_,_)=>Sync();
        peers.SelectionChanged+=(_,_)=>Sync();
        async Task Poll(){
            if(working||refreshing||session()==null||!page.IsEffectivelyVisible||!owner.IsActive||peers.IsDropDownOpen)return;
            try{await Refresh();}catch{if(session()!=null){hint.Text=RefreshError;Sync();}}
        }
        refreshTimer.Tick+=async(_,_)=>await Poll();
        page.AttachedToVisualTree+=(_,_)=>{refreshTimer.Start();Dispatcher.UIThread.Post(async()=>await Poll());};
        page.DetachedFromVisualTree+=(_,_)=>refreshTimer.Stop();
        Sync();
    }
    internal void Locked(){
        refreshTimer.Stop();path=null;peerRows=[];rows=[];peers.ItemsSource=null;offers.ItemsSource=null;peers.PlaceholderText="Нет доступных ПК";
        hint.Text="";fileLabel.Text="Файл не выбран";Sync();
    }
    internal async Task Refresh(){
        var token=Session();refreshing=true;
        if(TopLevel.GetTopLevel(peers)==owner)refreshTimer.Start();
        try{
            var list=await Post<TransferList>("list",new AdminPinSession(token));Check(token);
            if(peers.IsDropDownOpen)return;
            if(!peerRows.SequenceEqual(list.Peers)){
                var peer=peers.SelectedIndex>=0&&peers.SelectedIndex<peerRows.Length?peerRows[peers.SelectedIndex].Id:null;
                peerRows=list.Peers;peers.ItemsSource=peerRows.Select(x=>x.Name).ToArray();
                peers.SelectedIndex=Array.FindIndex(peerRows,x=>x.Id==peer);
                peers.PlaceholderText=peerRows.Length==0?"Нет доступных ПК":"Выберите ПК";
            }
            if(!rows.SequenceEqual(list.Transfers)){
                var selected=SelectedOrNull()?.Id;
                rows=list.Transfers;
                var id=Id();
                offers.ItemsSource=rows.Select(x=>(x.SourceId==id?"→ "+x.TargetName:"← "+x.SourceName)+" · "+x.Name+" · "+Size(x.Size)+" · "+State(x)).ToArray();
                offers.SelectedIndex=Array.FindIndex(rows,x=>x.Id==selected);
                if(selected==null&&rows.Length>0)offers.SelectedIndex=0;
                foreach(var k in sources.Keys.Where(k=>!rows.Any(r=>r.Id==k)).ToArray())sources.Remove(k);
                foreach(var k in saved.Keys.Where(k=>!rows.Any(r=>r.Id==k)).ToArray())saved.Remove(k);
            }
            if(hint.Text==RefreshError)hint.Text="";
            Sync();
        }finally{refreshing=false;}
    }
    TransferView? SelectedOrNull()=>offers.SelectedIndex>=0&&offers.SelectedIndex<rows.Length?rows[offers.SelectedIndex]:null;
    TransferView Selected()=>SelectedOrNull()??throw new InvalidOperationException("Выберите передачу.");
    async Task Offer(){var token=Session();if(peers.SelectedIndex<0||peers.SelectedIndex>=peerRows.Length||path==null)throw new InvalidOperationException("Выберите ПК и файл.");var target=peerRows[peers.SelectedIndex];var selectedPath=path;await using var f=OpenLocal(selectedPath);var hash=Convert.ToHexString(await SHA256.HashDataAsync(f));Check(token);var offer=await Post<TransferView>("offer",new TransferOfferRequest(token,target.Id,Path.GetFileName(selectedPath),f.Length,hash));sources[offer.Id]=selectedPath;Check(token);hint.Text="Предложение отправлено.";await Refresh();}
    async Task Accept(){var token=Session();var t=Selected();if(t.TargetId!=Id()||t.State!="offered")throw new InvalidOperationException("Выберите входящее предложение.");await Post<TransferView>("accept",new TransferAction(token,t.Id));Check(token);hint.Text="Передача от "+t.SourceName+" подтверждена.";await Refresh();}
    async Task Upload(){var token=Session();var t=Selected();if(t.SourceId!=Id()||t.State!="accepted"||!sources.TryGetValue(t.Id,out var src))throw new InvalidOperationException("Нужна принятая передача и исходный файл в текущем агенте.");await using var f=OpenLocal(src);if(f.Length!=t.Size||!Convert.ToHexString(await SHA256.HashDataAsync(f)).Equals(t.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Исходный файл изменился. Отмените передачу.");f.Position=t.Uploaded;hint.IsVisible=true;while(f.Position<f.Length){Check(token);var offset=f.Position;var data=new byte[(int)Math.Min(TransferPolicy.ChunkBytes,f.Length-offset)];await f.ReadExactlyAsync(data);Check(token);var state=await Post<TransferView>("upload",new TransferChunkRequest(token,t.Id,offset,data));Check(token);if(state.Uploaded!=f.Position)throw new IOException("Смещение передачи не подтверждено.");hint.Text=$"Отправлено {state.Uploaded} / {state.Size} байт";}await Refresh();}
    async Task Receive(){var token=Session();var t=Selected();if(t.TargetId!=Id()||t.State!="ready"||!TransferPolicy.Name(t.Name)||!TransferPolicy.Id(t.Id)||!TransferPolicy.Hash(t.Sha256)||t.Size<1||t.Size>TransferPolicy.MaxBytes)throw new InvalidOperationException("Выберите готовую входящую передачу.");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","received");
        var parent=Path.GetDirectoryName(root)!;
        CheckLocal(Path.GetDirectoryName(parent)!);Directory.CreateDirectory(parent);CheckLocal(parent);
        Directory.CreateDirectory(root);CheckLocal(root);
        var dest=Path.Combine(root,t.Name);
        if(!saved.ContainsKey(t.Id)){
            if(File.Exists(dest)||Directory.Exists(dest))throw new IOException("Файл с таким именем уже существует. Переименуйте его перед получением.");
            var temp=Path.Combine(root,"."+t.Id+"."+Guid.NewGuid().ToString("N")+".part");
            try{
                await using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                    hint.IsVisible=true;while(f.Position<t.Size){Check(token);var offset=f.Position;var chunk=await Post<TransferChunk>("read",new TransferReadRequest(token,t.Id,offset));Check(token);if(chunk.Offset!=offset||chunk.Data.Length!=Math.Min(TransferPolicy.ChunkBytes,t.Size-offset))throw new IOException("Некорректный блок файла.");await f.WriteAsync(chunk.Data);hint.Text=$"Получено {f.Position} / {t.Size} байт";}
                    f.Position=0;var actual=Convert.ToHexString(await SHA256.HashDataAsync(f));if(!actual.Equals(t.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("SHA-256 файла не совпал.");await f.FlushAsync();
                }
                Check(token);CheckLocal(root);File.Move(temp,dest,false);saved[t.Id]=dest;
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        await using(var f=OpenLocal(saved[t.Id])){if(f.Length!=t.Size||!Convert.ToHexString(await SHA256.HashDataAsync(f)).Equals(t.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Полученный файл изменился.");}
        Check(token);await PostVoid("receipt",new TransferReceipt(token,t.Id,t.Sha256));Check(token);hint.Text="Файл сохранён: "+dest;await Refresh();
    }
    async Task Cancel(){var token=Session();var t=Selected();await PostVoid("cancel",new TransferAction(token,t.Id));Check(token);sources.Remove(t.Id);hint.Text="Передача отменена.";await Refresh();}
}
