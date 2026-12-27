using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using Avalonia.Controls;
using System.Net.Http.Json;
using F5.Shared;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // All choices are fixed. The account token travels in the existing scoped guest
    // header. A status poll can never enqueue another command.
    Control GuestConnections(Action back,out Action refresh){
        var hint=Portal.Text("Выберите подключение или проверку сервиса",14,Portal.Muted);
        var options=new Grid{ColumnDefinitions=new("*,*,*"),RowDefinitions=new("Auto,Auto"),ColumnSpacing=6,RowSpacing=6};
        string[] labels=["Zapret","Zapret + WARP","VPN LANGAME","Discord","YouTube"];
        string[] targets=["zapret","zapret-warp","langame-vpn","discord","youtube"];
        string[] descriptions=[
            "Запустить подготовленный Zapret и проверить разрешённые клубом ресурсы. Может временно изменить подключение.",
            "Запустить Zapret и подключить утверждённый WARP в глобальном режиме UDP. Меняет маршрут всего ПК и может прервать текущее соединение.",
            "Переключить VPN LANGAME только на этом ПК. Если VPN включён, команда выключит его, и наоборот. Состояние оценивается по внешнему IP, но не подтверждается API. Проверьте его перед повтором.",
            "Если Discord не открывается или не подключается, Zapret проверит доступ к сервису. Голосовой канал проверьте в приложении.",
            "Если YouTube не загружается, Zapret проверит доступ к сайту. Видео можно открыть в браузере."
        ];
        int selected=0;
        bool busy=false,vpnConfirmed=false,vpnAttempted=false;
        string? vpnBeforeIp=null;
        bool IsVpn()=>targets[selected]=="langame-vpn";
        bool RegionBlocked()=>!IsVpn()&&mcp.RegionBlocks(ToolIds.Zapret);
        var detail=Portal.Text("",14);
        var status=Portal.Text("",13,Portal.Accent);
        var vpnStatus=Portal.Text("",13,Portal.Muted);
        var run=Portal.Button("",primary:true);
        var header=Portal.AppHeader("Сетевые подключения",()=>{vpnConfirmed=false;back();});
        var details=NeonUi.Panel(new StackPanel{Spacing=12,Children={hint,options,detail,vpnStatus,run,status}});
        details.VerticalAlignment=Avalonia.Layout.VerticalAlignment.Top;
        var view=new ScrollViewer{Content=details,Margin=new(15,0,15,12),
            HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled};
        var panel=new Grid{IsVisible=false,RowDefinitions=new("Auto,*"),Children={header,view}};
        Grid.SetRow(view,1);
        panel.SizeChanged+=(_,e)=>{
            int count=e.NewSize.Width>=765?5:e.NewSize.Width>=480?3:2;
            options.ColumnDefinitions=new(string.Join(",",Enumerable.Repeat("*",count)));
            options.RowDefinitions=new(string.Join(",",Enumerable.Repeat("Auto",(labels.Length+count-1)/count)));
            for(int i=0;i<options.Children.Count;i++){
                Grid.SetColumn(options.Children[i],i%count);Grid.SetRow(options.Children[i],i/count);
            }
        };
        void Update(){
            if(!panel.IsVisible||!LanAvailable||!networkTools||!GuestSignedIn||!GuestLeaseAvailable)vpnConfirmed=false;
            if(!panel.IsVisible)return;
            options.IsEnabled=!busy&&LanAvailable&&networkTools&&GuestSignedIn&&GuestLeaseAvailable;
            bool blocked=RegionBlocked();
            var badges=GuestNetworkCurrent();
            vpnStatus.IsVisible=IsVpn();
            vpnStatus.Text="VPN LANGAME · "+(badges?.LangameVpnByIp switch{
                true=>"вероятно включён (IP вне РФ: "+badges.CountryCode+")",
                false=>"вероятно выключен (IP РФ)",
                _=>badges?.Warp==true||badges?.Fixnet==true?"неизвестно: активен WARP/Fixnet":"неизвестно: нет свежих данных"
            });
            if(vpnAttempted&&vpnBeforeIp!=null&&badges?.PublicIp!=null)
                vpnStatus.Text+="\n"+(vpnBeforeIp==badges.PublicIp?"Внешний IP пока не изменился.":"Внешний IP изменился. Это не подтверждение VPN от API.");

            run.Content=targets[selected] switch {
                "zapret"=>"Включить Zapret",
                "zapret-warp"=>"Включить Zapret + WARP",
                "langame-vpn"=>vpnConfirmed?"Подтвердить переключение VPN":"Переключить VPN LANGAME",
                _=>"Запустить Zapret для "+labels[selected]
            };
            run.IsEnabled=options.IsEnabled&&!blocked;
            var problem=!networkTools?"Администратор отключил сетевые инструменты.":blocked?"Для текущего IP не подтверждён регион подключения.":null;
            if(!busy&&problem!=null)status.Text=problem;
            else if(!busy&&status.Text?.StartsWith("Для текущего IP",StringComparison.Ordinal)==true)status.Text="";
            status.IsVisible=!string.IsNullOrEmpty(status.Text);
        }
        void Select(int index){
            selected=index;vpnConfirmed=false;vpnAttempted=false;vpnBeforeIp=null;
            detail.Text=descriptions[index];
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
            Grid.SetColumn(button,i%3);Grid.SetRow(button,i/3);options.Children.Add(button);
        }
        Select(0);
        run.Click+=async(_,_)=>{
            if(busy||!LanAvailable||!networkTools||!GuestSignedIn||!GuestLeaseAvailable||RegionBlocked())return;
            bool vpn=IsVpn();
            if(vpn&&!vpnConfirmed){vpnConfirmed=true;status.Text="Подтвердите однократное переключение. Если VPN уже включён, он выключится.";Update();return;}
            vpnConfirmed=false;
            if(vpn){vpnBeforeIp=GuestNetworkCurrent()?.PublicIp;vpnAttempted=true;}
            var epoch=accountEpoch;
            var token=guestAccount?.Token;
            bool Live()=>epoch==accountEpoch&&GuestLeaseAvailable&&GuestSignedIn&&guestAccount?.Token==token&&networkTools;
            busy=true;status.Text="Передаём запрос…";Update();
            try{
                var request=vpn?new GuestConnectionRequest(targets[selected],RequestId:Guid.NewGuid().ToString("N"),Confirm:true):new GuestConnectionRequest(targets[selected]);
                for(int i=0;i<160&&Live();i++){
                    using var response=await send(HttpMethod.Post,"guest-network",request);
                    if(!Live())return;
                    if(!response.IsSuccessStatusCode){
                        status.Text=(int)response.StatusCode switch{
                            403 or 401=>"Вход или доступ к сетевым инструментам больше не подтверждён.",
                            409=>vpn?"VPN LANGAME не настроен, занят или запрос уже обработан. Проверьте подключение перед повтором.":"Станция занята или профиль не готов. Уточните у администратора.",
                            429=>"Недавний запрос уже принят.",
                            _=>"Служба недоступна. Сообщите администратору."
                        };
                        return;
                    }
                    var result=await response.Content.ReadFromJsonAsync<GuestConnectionStatus>();
                    if(result==null||!Guid.TryParseExact(result.JobId,"N",out _))throw new InvalidDataException();
                    if(vpn&&result.JobId!=request.RequestId)throw new InvalidDataException();
                    status.Text=result.Message;Update();
                    if(vpn||result.State is not ("queued" or "delivered"))return;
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
