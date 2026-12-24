using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using Avalonia.Controls;
using System.Net.Http.Json;
using F5.Shared;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // All choices are fixed. The account token travels in the existing scoped guest
    // header. A status poll can never enqueue another command.
    StackPanel GuestConnections(Action back,out Action refresh){
        var title=Portal.Text("Zapret и WARP",23,strong:true);
        var hint=Portal.Text("Для чего нужно подключение?",14,Portal.Muted);
        var options=new Grid{ColumnDefinitions=new("*,*,*"),ColumnSpacing=6};
        string[] labels=["Discord","YouTube","WARP"];
        string[] targets=["discord","youtube","warp"];
        string[] descriptions=[
            "Если Discord не открывается или не подключается, Zapret проверит доступ к сервису. Голосовой канал проверьте в приложении.",
            "Если YouTube не загружается, Zapret проверит доступ к сайту. Видео можно открыть в браузере.",
            "Если игра не подключается к серверам, например в Apex Legends, попробуйте WARP. Он меняет маршрут всего ПК и может прервать текущее соединение."
        ];
        int selected=0;
        bool busy=false;
        var detail=Portal.Text("",14);
        var status=Portal.Text("",13,Portal.Accent);
        var run=Portal.Button("",primary:true);
        var close=Portal.Button("‹   В профиль",quiet:true);
        close.Click+=(_,_)=>back();
        var panel=new StackPanel{Spacing=12,IsVisible=false,Children={title,hint,options,detail,run,status,close}};
        void Update(){
            if(!panel.IsVisible)return;
            options.IsEnabled=!busy&&LanAvailable&&networkTools;
            bool blocked=mcp.RegionBlocks(ToolIds.Zapret);
            run.IsEnabled=options.IsEnabled&&!blocked;
            var problem=!networkTools?"Администратор отключил сетевые инструменты.":blocked?"Для текущего IP не подтверждён регион подключения.":null;
            if(!busy&&problem!=null)status.Text=problem;
            else if(!busy&&status.Text?.StartsWith("Для текущего IP",StringComparison.Ordinal)==true)status.Text="";
            status.IsVisible=!string.IsNullOrEmpty(status.Text);
        }
        void Select(int index){
            selected=index;
            detail.Text=descriptions[index];
            run.Content=index==2?"Включить Zapret и WARP":"Запустить Zapret для "+labels[index];
            status.Text="";
            for(int i=0;i<options.Children.Count;i++){
                var button=(Button)options.Children[i];
                button.Foreground=i==index?Portal.Accent:Portal.Muted;
                button.Background=i==index?Portal.Field:Avalonia.Media.Brushes.Transparent;
            }
            Update();
        }
        for(int i=0;i<labels.Length;i++){
            int index=i;
            var button=Portal.Button(labels[i],quiet:true);
            button.Padding=new(4,6);
            button.Click+=(_,_)=>Select(index);
            Grid.SetColumn(button,i);options.Children.Add(button);
        }
        Select(0);
        run.Click+=async(_,_)=>{
            if(busy||!LanAvailable||!networkTools||mcp.RegionBlocks(ToolIds.Zapret))return;
            var epoch=accountEpoch;
            var token=guestAccount?.Token;
            bool Live()=>epoch==accountEpoch&&GuestLeaseAvailable&&GuestSignedIn&&guestAccount?.Token==token&&networkTools;
            busy=true;status.Text="Передаём запрос…";Update();
            try{
                var request=new GuestConnectionRequest(targets[selected]);
                for(int i=0;i<160&&Live();i++){
                    using var response=await send(HttpMethod.Post,"guest-network",request);
                    if(!Live())return;
                    if(!response.IsSuccessStatusCode){
                        status.Text=(int)response.StatusCode switch{
                            403 or 401=>"Вход или доступ к сетевым инструментам больше не подтверждён.",
                            409=>"Станция занята или профиль не готов. Уточните у администратора.",
                            429=>"Недавний запрос уже принят.",
                            _=>"Служба недоступна. Сообщите администратору."
                        };
                        return;
                    }
                    var result=await response.Content.ReadFromJsonAsync<GuestConnectionStatus>();
                    if(result==null||!Guid.TryParseExact(result.JobId,"N",out _))throw new InvalidDataException();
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
