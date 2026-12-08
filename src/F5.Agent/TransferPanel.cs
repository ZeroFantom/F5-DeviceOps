using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System.Net.Http.Json;
using System.Security.Cryptography;
using F5.Shared;
using ComboBox=Avalonia.Controls.ComboBox;
using ListBox=Avalonia.Controls.ListBox;
using Button=Avalonia.Controls.Button;
using TextBlock=Avalonia.Controls.TextBlock;

namespace F5.AgentInternal;
internal sealed class TransferPanel(Window owner,Func<HttpMethod,string,object?,Task<HttpResponseMessage>> send,Func<string?> session,Func<string?> identity) {
    readonly ComboBox peers=new(){MinWidth=220};
    readonly ListBox offers=new(){MinHeight=140};
    readonly TextBlock hint=new(){TextWrapping=Avalonia.Media.TextWrapping.Wrap},fileLabel=new(){Text="Файл не выбран",TextWrapping=Avalonia.Media.TextWrapping.Wrap};
    readonly Dictionary<string,string> sources=new(StringComparer.Ordinal),saved=new(StringComparer.Ordinal);
    string? path; TransferPeer[] peerRows=[]; TransferView[] rows=[];bool working;
    internal bool Working=>working;
    string Session()=>session()??throw new InvalidOperationException("Введите PIN администратора снова.");
    string Id()=>identity()??throw new InvalidOperationException("ПК не зарегистрирован.");
    void Check(string token){if(session()!=token)throw new InvalidOperationException("Сеанс заблокирован. Введите PIN повторно.");}
    async Task<T> Post<T>(string action,object body) where T:class {using var r=await send(HttpMethod.Post,"transfer/"+action,body);r.EnsureSuccessStatusCode();return await r.Content.ReadFromJsonAsync<T>()??throw new IOException("Пустой ответ сервера.");}
    async Task PostVoid(string action,object body){using var r=await send(HttpMethod.Post,"transfer/"+action,body);r.EnsureSuccessStatusCode();}
    async Task Run(Func<Task> action){if(working)return;working=true;try{await action();}finally{working=false;}}
    internal void AddTo(StackPanel page,Func<string,Func<Task>,bool,Button> button){
        page.Children.Add(new TextBlock{Text="Передача одного файла до 16 МиБ внутри клуба. Получатель должен войти с PIN и подтвердить предложение. Копирование, не перемещение; файлы не запускаются.",TextWrapping=Avalonia.Media.TextWrapping.Wrap});
        page.Children.Add(button("Обновить список",()=>Run(Refresh),true));page.Children.Add(peers);page.Children.Add(button("Выбрать файл",()=>Run(Pick),false));page.Children.Add(fileLabel);page.Children.Add(button("Предложить передачу",()=>Run(Offer),true));page.Children.Add(offers);
        page.Children.Add(button("Принять предложение",()=>Run(Accept),true));page.Children.Add(button("Отправить после подтверждения",()=>Run(Upload),true));page.Children.Add(button("Получить готовый файл",()=>Run(Receive),true));page.Children.Add(button("Отклонить / отменить",()=>Run(Cancel),false));page.Children.Add(hint);
        page.Children.Add(new TextBlock{Text="Полученные файлы: %LOCALAPPDATA%\\F5-DeviceOps\\received. Существующие файлы не заменяются.",TextWrapping=Avalonia.Media.TextWrapping.Wrap});
    }
    internal void Locked(){peers.ItemsSource=null;offers.ItemsSource=null;peerRows=[];rows=[];hint.Text="";fileLabel.Text="Файл скрыт до входа";}
    internal async Task Refresh(){var token=Session();var list=await Post<TransferList>("list",new AdminPinSession(token));Check(token);var selected=SelectedOrNull()?.Id;var peer=peers.SelectedIndex>=0&&peers.SelectedIndex<peerRows.Length?peerRows[peers.SelectedIndex].Id:null;
        peerRows=list.Peers;rows=list.Transfers;peers.ItemsSource=peerRows.Select(x=>x.Name).ToArray();peers.SelectedIndex=Array.FindIndex(peerRows,x=>x.Id==peer);if(peers.SelectedIndex<0&&peerRows.Length>0)peers.SelectedIndex=0;
        offers.ItemsSource=rows.Select(x=>(x.SourceId==Id()?"→ "+x.TargetName:"← "+x.SourceName)+" · "+x.Name+" · "+x.State+" · "+x.Uploaded+"/"+x.Size).ToArray();offers.SelectedIndex=Array.FindIndex(rows,x=>x.Id==selected);if(offers.SelectedIndex<0&&rows.Length>0)offers.SelectedIndex=0;
        fileLabel.Text=path==null?"Файл не выбран":Path.GetFileName(path);
        foreach(var k in sources.Keys.Where(k=>!rows.Any(r=>r.Id==k)).ToArray())sources.Remove(k);
        foreach(var k in saved.Keys.Where(k=>!rows.Any(r=>r.Id==k)).ToArray())saved.Remove(k);
    }
    TransferView? SelectedOrNull()=>offers.SelectedIndex>=0&&offers.SelectedIndex<rows.Length?rows[offers.SelectedIndex]:null;
    TransferView Selected()=>SelectedOrNull()??throw new InvalidOperationException("Выберите передачу.");
    async Task Pick(){_ = Session();var chosen=await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Файл для передачи администратору другого ПК",AllowMultiple=false});if(chosen.Count!=1)return;path=chosen[0].TryGetLocalPath()??throw new IOException("Требуется локальный файл.");if(session()!=null)fileLabel.Text=Path.GetFileName(path);}
    static void CheckLocal(string p){p=Path.GetFullPath(p);var root=Path.GetPathRoot(p);if(root==null||root.Length!=3||new DriveInfo(root).DriveType!=DriveType.Fixed)throw new IOException("Требуется локальный фиксированный диск.");for(string? q=p;q!=null;q=Path.GetDirectoryName(q))if((File.GetAttributes(q)&FileAttributes.ReparsePoint)!=0)throw new IOException("Ссылки и перенаправленные каталоги не поддерживаются.");}
    static FileStream OpenLocal(string p){CheckLocal(p);var info=new FileInfo(p);if(!info.Exists||info.Length<1||info.Length>TransferPolicy.MaxBytes||!TransferPolicy.Name(info.Name))throw new IOException("Нужен обычный локальный файл размером до 16 МиБ.");return new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read);}
    async Task Offer(){var token=Session();if(peers.SelectedIndex<0||peers.SelectedIndex>=peerRows.Length||path==null)throw new InvalidOperationException("Выберите ПК и файл.");var target=peerRows[peers.SelectedIndex];var selectedPath=path;await using var f=OpenLocal(selectedPath);var hash=Convert.ToHexString(await SHA256.HashDataAsync(f));Check(token);var offer=await Post<TransferView>("offer",new TransferOfferRequest(token,target.Id,Path.GetFileName(selectedPath),f.Length,hash));sources[offer.Id]=selectedPath;Check(token);hint.Text="Предложение отправлено. Дождитесь подтверждения получателя.";await Refresh();}
    async Task Accept(){var t=Selected();if(t.TargetId!=Id()||t.State!="offered")throw new InvalidOperationException("Выберите входящее предложение.");await Post<TransferView>("accept",new TransferAction(Session(),t.Id));hint.Text="Передача от "+t.SourceName+" подтверждена.";await Refresh();}
    async Task Upload(){var token=Session();var t=Selected();if(t.SourceId!=Id()||t.State!="accepted"||!sources.TryGetValue(t.Id,out var src))throw new InvalidOperationException("Нужна принятая передача и исходный файл в текущем агенте.");await using var f=OpenLocal(src);if(f.Length!=t.Size||!Convert.ToHexString(await SHA256.HashDataAsync(f)).Equals(t.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Исходный файл изменился. Отмените передачу.");f.Position=t.Uploaded;while(f.Position<f.Length){Check(token);var offset=f.Position;var data=new byte[(int)Math.Min(TransferPolicy.ChunkBytes,f.Length-offset)];await f.ReadExactlyAsync(data);var state=await Post<TransferView>("upload",new TransferChunkRequest(token,t.Id,offset,data));Check(token);if(state.Uploaded!=f.Position)throw new IOException("Смещение передачи не подтверждено.");hint.Text=$"Отправлено {state.Uploaded} / {state.Size} байт";}await Refresh();}
    async Task Receive(){var token=Session();var t=Selected();if(t.TargetId!=Id()||t.State!="ready"||!TransferPolicy.Name(t.Name)||!TransferPolicy.Id(t.Id)||!TransferPolicy.Hash(t.Sha256)||t.Size<1||t.Size>TransferPolicy.MaxBytes)throw new InvalidOperationException("Выберите готовую входящую передачу.");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"F5-DeviceOps","received");
        CheckLocal(Path.GetDirectoryName(Path.GetDirectoryName(root)!)!);Directory.CreateDirectory(root);CheckLocal(root);
        var dest=Path.Combine(root,t.Name);
        if(!saved.ContainsKey(t.Id)){
            if(File.Exists(dest)||Directory.Exists(dest))throw new IOException("Файл с таким именем уже существует. Переименуйте его перед получением.");
            var temp=Path.Combine(root,"."+t.Id+"."+Guid.NewGuid().ToString("N")+".part");
            try{
                await using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                    while(f.Position<t.Size){Check(token);var offset=f.Position;var chunk=await Post<TransferChunk>("read",new TransferReadRequest(token,t.Id,offset));Check(token);if(chunk.Offset!=offset||chunk.Data.Length!=Math.Min(TransferPolicy.ChunkBytes,t.Size-offset))throw new IOException("Некорректный блок файла.");await f.WriteAsync(chunk.Data);hint.Text=$"Получено {f.Position} / {t.Size} байт";}
                    f.Position=0;var actual=Convert.ToHexString(await SHA256.HashDataAsync(f));if(!actual.Equals(t.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("SHA-256 файла не совпал.");await f.FlushAsync();
                }
                Check(token);CheckLocal(root);File.Move(temp,dest,false);saved[t.Id]=dest;
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        await using(var f=OpenLocal(saved[t.Id])){if(f.Length!=t.Size||!Convert.ToHexString(await SHA256.HashDataAsync(f)).Equals(t.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Полученный файл изменился.");}
        Check(token);await PostVoid("receipt",new TransferReceipt(token,t.Id,t.Sha256));hint.Text="Файл сохранён: "+dest;await Refresh();
    }
    async Task Cancel(){var t=Selected();await PostVoid("cancel",new TransferAction(Session(),t.Id));sources.Remove(t.Id);hint.Text="Передача отменена.";await Refresh();}
}
