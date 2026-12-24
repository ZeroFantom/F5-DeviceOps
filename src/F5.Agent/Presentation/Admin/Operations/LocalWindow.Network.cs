using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using F5.Shared;
using Portal=F5.AgentInternal.GuestPortalUi;

namespace F5.AgentInternal;

internal sealed partial class LocalWindow {
    readonly Grid networkStrip=new(){VerticalAlignment=VerticalAlignment.Center,ColumnDefinitions=new("*,Auto"),ColumnSpacing=9,MaxWidth=650};
    NetworkBadges? shownNetwork;
    bool networkRendered,wideNetwork;
    Action? networkSizeChanged;
    long networkReceivedAt;

    void ExpireNetworkBadges(){
        if(shownNetwork!=null&&Environment.TickCount64-networkReceivedAt>=45_000){
            UpdateNetworkBadges(null);
            guest.UpdateRegion(null);
        }
    }

    // The guest and administrator share this header. Only this station's public exit
    // and current signals can appear here. Missing telemetry is not a negative result.
    void UpdateNetworkBadges(NetworkBadges? state){
        networkReceivedAt=Environment.TickCount64;
        if(networkRendered&&state==shownNetwork)return;
        networkRendered=true;shownNetwork=state;
        networkStrip.Children.Clear();
        var address=string.IsNullOrWhiteSpace(state?.PublicIp)?"IP неизвестен":"IP "+state.PublicIp;
        var location=string.Join(" · ",new[]{state?.Country??state?.CountryCode,state?.Region}
            .Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase));
        var away=state?.CountryCode is {Length:2} code&&!string.Equals(code,"RU",StringComparison.OrdinalIgnoreCase);
        var place=state==null?"Сеть · нет данных":location.Length==0?"Регион неизвестен":location;
        bool wide=address.Length>21||place.Length>25;
        if(wideNetwork!=wide){
            wideNetwork=wide;
            networkSizeChanged?.Invoke();
        }
        var accent=away?Brush.Parse("#FFD69B"):Portal.Muted;
        var geo=Portal.Text(place,12,accent,away);
        var ip=Portal.Text(address,12,state==null?Portal.Muted:Portal.Ink,true);
        ip.TextWrapping=TextWrapping.Wrap;
        geo.TextWrapping=TextWrapping.Wrap;geo.MaxLines=2;geo.TextTrimming=TextTrimming.CharacterEllipsis;
        var copy=new StackPanel{Spacing=1,Children={ip,geo}};
        var summary=NeonUi.IconLabel("Браузеры",copy,away?accent:Portal.Accent);
        string Details(bool? status)=>status switch{true=>"да",false=>"нет",_=>"нет данных"};
        var hint="Внешний "+address+"\n"+place;
        if(state!=null)hint+=$"\nАдаптер VPN подключён · {Details(state.Vpn)}"+
            $"\nПроцессы   Zapret · {Details(state.Zapret)}   Fixnet · {Details(state.Fixnet)}\nТуннель WARP подключён · {Details(state.Warp)}";
        ToolTip.SetTip(summary,hint);
        Avalonia.Automation.AutomationProperties.SetName(summary,hint);
        networkStrip.Children.Add(summary);
        var badges=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
        void Signal(string text,string color,string hint){
            var tone=Brush.Parse(color);
            var border=new Border{Child=Portal.Text(text,11,tone,true),Padding=new(7,4),Margin=new(3,1,0,1),
                CornerRadius=new(6),Background=Brush.Parse("#22"+color[1..])};
            ToolTip.SetTip(border,hint);Avalonia.Automation.AutomationProperties.SetName(border,hint);
            badges.Children.Add(border);
        }
        if(state?.Vpn==true)Signal("VPN","#CAB4FF","Подключён VPN-адаптер");
        if(state?.Zapret==true)Signal("Zapret","#74D4FF","Запущен процесс Zapret");
        if(state?.Warp==true)Signal("WARP","#FFC482","Подключён адаптер Cloudflare WARP.");
        if(state?.Fixnet==true)Signal("Fixnet","#86E6BF","Запущен процесс Fixnet");
        Grid.SetColumn(badges,1);networkStrip.Children.Add(badges);
    }
}
