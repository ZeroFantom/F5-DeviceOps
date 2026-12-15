using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using F5.Shared;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class TransferPanel {
    sealed record Choice(string Name,string Path,bool Folder,long Size);
    const FileAttributes Unsupported=FileAttributes.ReparsePoint|FileAttributes.Device|FileAttributes.Offline;

    // Check ancestors from the drive down before touching children of a redirected folder.
    static void CheckLocal(string path){
        if(!Path.IsPathFullyQualified(path)||Path.GetPathRoot(path) is not {Length:3} root||
            !char.IsAsciiLetter(root[0])||root[1]!=':'||root[2]!='\\'||path.Contains('/')||path.AsSpan(2).Contains(':')||
            !string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase)||new DriveInfo(root).DriveType!=DriveType.Fixed)
            throw new IOException("Требуется локальный фиксированный диск.");
        var current=root;
        foreach(var part in path[root.Length..].Split('\\',StringSplitOptions.RemoveEmptyEntries)){
            if(!TransferPolicy.Name(part))throw new IOException("Недопустимый путь.");
            current=Path.Combine(current,part);
            if((File.GetAttributes(current)&Unsupported)!=0)throw new IOException("Ссылки, перенаправленные папки и облачные файлы недоступны.");
        }
    }

    static FileStream OpenLocal(string p){
        CheckLocal(p);
        var info=new FileInfo(p);
        if(!info.Exists||info.Length is <1 or >TransferPolicy.MaxBytes||!TransferPolicy.Name(info.Name))
            throw new IOException("Нужен обычный локальный файл размером до 16 МиБ.");
        var stream=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{
            CheckLocal(p);
            if(stream.Length is <1 or >TransferPolicy.MaxBytes||stream.Length!=info.Length)throw new IOException("Файл изменился.");
            return stream;
        }catch{stream.Dispose();throw;}
    }

    static List<Choice> ReadFolder(string folder,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        CheckLocal(folder);
        var list=new List<Choice>();
        var options=new EnumerationOptions{AttributesToSkip=Unsupported|FileAttributes.System,IgnoreInaccessible=false};
        foreach(var item in new DirectoryInfo(folder).EnumerateFileSystemInfos("*",options)){
            cancel.ThrowIfCancellationRequested();
            if(!TransferPolicy.Name(item.Name))continue;
            try{
                if(item is DirectoryInfo)list.Add(new(item.Name,item.FullName,true,0));
                else if(item is FileInfo f&&f.Length is >=1 and <=TransferPolicy.MaxBytes)list.Add(new(f.Name,f.FullName,false,f.Length));
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){/* Moved while listing. */}
        }
        list.Sort((a,b)=>a.Folder==b.Folder?StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name):a.Folder?-1:1);
        return list;
    }

    static Control ChoiceRow(Choice item){
        var name=Portal.Text(item.Name,14,strong:item.Folder);
        name.MaxLines=1;name.TextTrimming=TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(name,item.Name);
        var size=Portal.Text(item.Folder?"Папка  ›":Size(item.Size),13,item.Folder?Portal.Accent:Portal.Muted);
        Grid.SetColumn(size,1);
        return new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=12,Children={name,size}};
    }

    async Task Pick(){
        var token=Session();
        if(owner.InteractionOpen||!owner.IsActive)return;
        using var lifetime=new CancellationTokenSource();
        var cancel=lifetime.Token;
        var drive=new ComboBox{Width=90,MinHeight=38};
        AutomationProperties.SetName(drive,"Локальный диск");
        var up=Portal.Button("↑ Выше");up.MinHeight=38;
        var search=new TextBox{Watermark="Поиск в папке",MaxLength=180,MinHeight=38};
        AutomationProperties.SetName(search,"Поиск в папке");
        Grid.SetColumn(up,1);Grid.SetColumn(search,2);
        var navigation=new Grid{ColumnDefinitions=new("Auto,Auto,*"),ColumnSpacing=10,Children={drive,up,search}};
        var location=Portal.Text("",13,Portal.Muted);location.MaxLines=2;location.TextTrimming=TextTrimming.CharacterEllipsis;
        var items=new ListBox{ItemTemplate=new FuncDataTemplate<Choice>((choice,_)=>choice==null?null:ChoiceRow(choice))};
        AutomationProperties.SetName(items,"Папки и файлы до 16 МиБ");
        var feedback=Portal.Text("Ищем локальные диски…",13,Portal.Muted);
        feedback.VerticalAlignment=VerticalAlignment.Center;
        var select=Portal.Button("Выбрать",primary:true);select.IsEnabled=false;
        var dismiss=Portal.Button("Отмена");
        Grid.SetColumn(dismiss,1);Grid.SetColumn(select,2);
        var footer=new Grid{ColumnDefinitions=new("*,Auto,Auto"),ColumnSpacing=10,Children={feedback,dismiss,select}};
        var body=new Grid{RowDefinitions=new("Auto,Auto,*,Auto"),RowSpacing=10,Children={navigation,location,items,footer}};
        Grid.SetRow(location,1);Grid.SetRow(items,2);Grid.SetRow(footer,3);
        body.DetachedFromVisualTree+=(_,_)=>lifetime.Cancel();
        var modal=owner.ShowInteractionAsync("Файл для передачи",body,search,wide:true);
        string? selected=null,folder=null;
        List<Choice> entries=[];
        bool Alive()=>!cancel.IsCancellationRequested&&session()==token&&owner.interactionLayer.Current(body);
        bool busy=false;
        void Enable(bool value){
            busy=!value;drive.IsEnabled=search.IsEnabled=items.IsEnabled=value;
            up.IsEnabled=value&&folder!=null&&Path.GetDirectoryName(folder)!=null;
            select.IsEnabled=value&&items.SelectedItem!=null;
        }
        void Filter(){
            if(!Alive()||busy)return;
            var query=search.Text?.Trim()??"";
            var matches=query.Length==0?entries:entries.Where(x=>x.Name.Contains(query,StringComparison.OrdinalIgnoreCase)).ToList();
            items.ItemsSource=matches;items.SelectedIndex=-1;
            feedback.Text=matches.Count==0?"Нет подходящих файлов или папок":$"{matches.Count} · до 16 МиБ";
        }
        async Task Visit(string destination){
            if(!Alive())return;
            Enable(false);search.Text="";items.ItemsSource=null;
            location.Text=destination;ToolTip.SetTip(location,destination);
            feedback.Text="Открываем папку…";
            try{
                var result=await Task.Run(()=>ReadFolder(destination,cancel),cancel);
                if(!Alive())return;
                folder=destination;entries=result;Enable(true);Filter();
            }catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
                if(!Alive())return;
                if(folder==null||Path.GetPathRoot(destination)!=Path.GetPathRoot(folder)){entries=[];folder=destination;}
                location.Text=folder;ToolTip.SetTip(location,folder);Enable(true);Filter();
                feedback.Text="Папка недоступна";
            }
        }
        async Task Choose(){
            if(!Alive()||busy||items.SelectedItem is not Choice item)return;
            if(item.Folder){await Visit(item.Path);return;}
            Enable(false);
            try{
                await Task.Run(()=>{using var f=OpenLocal(item.Path);},cancel);
                if(!Alive()||!owner.IsActive)return;
                selected=item.Path;owner.FinishInteraction(body);
            }catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
                if(Alive()){Enable(true);feedback.Text="Файл недоступен. Выберите другой.";}
            }
        }
        dismiss.Click+=(_,_)=>owner.FinishInteraction(body,false);
        search.TextChanged+=(_,_)=>Filter();
        up.Click+=async(_,_)=>{if(!busy&&Path.GetDirectoryName(folder) is {} parent)await Visit(parent);};
        drive.SelectionChanged+=async(_,_)=>{if(!busy&&drive.SelectedItem is string root)await Visit(root);};
        items.SelectionChanged+=(_,_)=>{
            select.IsEnabled=!busy&&items.SelectedItem!=null;
            select.Content=items.SelectedItem is Choice{Folder:true}?"Открыть":"Выбрать";
        };
        select.Click+=async(_,_)=>await Choose();
        items.DoubleTapped+=async(_,_)=>await Choose();
        items.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;await Choose();}};
        try{
            var drives=await Task.Run(()=>DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady)
                .Select(d=>d.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray(),cancel).WaitAsync(cancel);
            if(!Alive())return;
            if(drives.Length==0)throw new IOException("Нет доступных локальных дисков.");
            var initial=Path.GetDirectoryName(path)??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,Environment.SpecialFolderOption.DoNotVerify);
            if(!drives.Contains(Path.GetPathRoot(initial),StringComparer.OrdinalIgnoreCase))initial=drives[0];
            Enable(false);drive.ItemsSource=drives;
            drive.SelectedIndex=Array.FindIndex(drives,d=>string.Equals(d,Path.GetPathRoot(initial),StringComparison.OrdinalIgnoreCase));
            _=Visit(initial);
            if(!await modal||selected==null||!owner.IsActive)return;
            Check(token);
            path=selected;fileLabel.Text=Path.GetFileName(path);
        }catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        finally{owner.FinishInteraction(body,false);lifetime.Cancel();}
    }
}
