using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using Avalonia.Controls;
using System.Net.Http.Json;
using F5.Shared;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    sealed record NetworkChoice(string Label, string Target, string Description);
    static readonly NetworkChoice[] internetChoices=[
        new("Zapret","zapret","Проверит доступ к разрешённым клубом ресурсам. Соединение может ненадолго прерваться."),
        new("Zapret + WARP","zapret-warp","Изменит маршрут всего ПК и включит WARP в режиме UDP. Соединение может прерваться."),
        new("Discord","discord","Проверит доступ к Discord через Zapret. Голосовой канал проверьте в приложении."),
        new("YouTube","youtube","Проверит доступ к YouTube через Zapret. Видео можно открыть в браузере.")
    ];

    /// <summary>До входа в профиль доступен только отдельный канал службы для физической консоли.</summary>
    Control GuestConnections(Action back,out Action refresh,bool beforeLogin=false){
        var choices=beforeLogin?internetChoices.Where(c=>GuestConnection.ConsoleTarget(c.Target)).ToArray():internetChoices;
        var options=new Grid{ColumnDefinitions=new("*,*"),RowDefinitions=new(beforeLogin?"Auto":"Auto,Auto"),ColumnSpacing=6,RowSpacing=6};
        int selected=0;
        bool busy=false;
        bool RegionBlocked()=>mcp.RegionBlocks(ToolIds.Zapret);
        bool Available()=>beforeLogin?InternetBeforeLogin:LanAvailable&&networkTools;
        var detail=Portal.Text("",14);
        var status=Portal.Text("",13,Portal.Accent);
        var run=Portal.Button("",primary:true);
        var header=Portal.AppHeader(beforeLogin?"Интернет без входа":"Сетевые подключения",back);
        var details=NeonUi.Panel(new StackPanel{Spacing=12,Children={options,detail,run,status}});
        details.VerticalAlignment=Avalonia.Layout.VerticalAlignment.Top;
        var view=new ScrollViewer{Content=details,Margin=new(15,0,15,12),
            HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        var panel=new Grid{IsVisible=false,RowDefinitions=new("Auto,*"),Children={header,view}};
        Grid.SetRow(view,1);
        panel.SizeChanged+=(_,e)=>{
            int count=!beforeLogin&&e.NewSize.Width>=650?4:2;
            options.ColumnDefinitions=new(string.Join(",",Enumerable.Repeat("*",count)));
            options.RowDefinitions=new(string.Join(",",Enumerable.Repeat("Auto",(choices.Length+count-1)/count)));
            for(int i=0;i<options.Children.Count;i++){
                Grid.SetColumn(options.Children[i],i%count);Grid.SetRow(options.Children[i],i/count);
            }
        };
        void Update(){
            if(!panel.IsVisible)return;
            options.IsEnabled=!busy&&Available();
            bool blocked=RegionBlocked();
            var choice=choices[selected];
            run.Content=GuestConnection.ConsoleTarget(choice.Target)?"Включить "+choice.Label:"Запустить Zapret для "+choice.Label;
            run.IsEnabled=options.IsEnabled&&!blocked;
            var problem=!networkTools?"Администратор отключил сетевые инструменты.":blocked?"Для текущего IP не подтверждён регион подключения.":null;
            if(!busy&&problem!=null)status.Text=problem;
            else if(!busy&&status.Text?.StartsWith("Для текущего IP",StringComparison.Ordinal)==true)status.Text="";
            status.IsVisible=!string.IsNullOrEmpty(status.Text);
        }
        void Select(int index){
            selected=index;
            detail.Text=choices[index].Description;
            status.Text="";
            for(int i=0;i<options.Children.Count;i++){
                var button=(Button)options.Children[i];
                button.Foreground=i==index?Portal.Accent:Portal.Muted;
                button.Background=i==index?Portal.Field:Avalonia.Media.Brushes.Transparent;
            }
            Update();
        }
        for(int i=0;i<choices.Length;i++){
            int index=i;
            var button=Portal.Button(choices[i].Label,quiet:true);
            button.Padding=new(4,6);
            button.Click+=(_,_)=>Select(index);
            Grid.SetColumn(button,i%2);Grid.SetRow(button,i/2);options.Children.Add(button);
        }
        Select(0);
        run.Click+=async(_,_)=>{
            if(busy||!panel.IsEffectivelyVisible||!Available()||RegionBlocked())return;
            var epoch=accountEpoch;
            var token=guestAccount?.Token;
            bool Live()=>epoch==accountEpoch&&guestAccount?.Token==token&&Available();
            busy=true;status.Text="Передаём запрос…";Update();
            try{
                var request=new GuestConnectionRequest(choices[selected].Target);
                var path=beforeLogin?LocalTransport.GuestInternetPath:"guest-network";
                for(int i=0;i<160&&Live();i++){
                    using var response=await send(HttpMethod.Post,path,request);
                    if(!Live())return;
                    if(!response.IsSuccessStatusCode){
                        status.Text=(int)response.StatusCode switch{
                            403 or 401=>beforeLogin?"Доступ закрыт. Проверьте сеанс Windows или войдите в профиль F5.":"Войдите заново или проверьте доступ у администратора.",
                            409=>"Станция занята или профиль не готов. Уточните у администратора.",
                            429=>"Недавний запрос уже принят.",
                            _=>"Служба недоступна. Сообщите администратору."
                        };
                        return;
                    }
                    var result=await response.Content.ReadFromJsonAsync<GuestConnectionStatus>();
                    if(result==null||!Guid.TryParseExact(result.JobId,"N",out _))throw new InvalidDataException();
                    if(request.JobId!=null&&result.JobId!=request.JobId)throw new InvalidDataException();
                    status.Text=result.Message;Update();
                    if(result.State is not ("queued" or "delivered"))return;
                    request=new(JobId:result.JobId);
                    await Task.Delay(2000);
                }
                if(Live())status.Text="Результат пока не получен. Обратитесь к администратору.";
            }catch{status.Text="Потеряна связь. Проверьте подключение перед повторным запуском.";}
            finally{busy=false;Update();}
        };
        refresh=Update;
        return panel;
    }
}
