using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // Обращения, идеи и локальные игровые комнаты.
    static string? TicketCategory(string q)=>q.Trim().TrimEnd('.','!').ToLowerInvariant() switch{
        "позови администратора" or "вызови администратора"=>"general","позови администратора: звук"=>"audio","позови администратора: периферия"=>"peripheral","позови администратора: игра"=>"game","позови администратора: сеть"=>"network",_=>null};
    const string GameHelp="Создайте локальный сервер CS2, лобби Dota 2 (Local Host, если доступно) или мир Minecraft Java для LAN. В чате: Игра: CS2; 27015, Игра: Dota 2; 27015 (проверьте порт) или Игра: Minecraft; порт из сообщения игры. Затем Позови: имя ПК, имя ПК. Приглашения — список входящих. Принять: ID или Отклонить: ID. Закрыть комнату — отмена. Нужна одна сеть клуба.";
    async Task<GuestActionResult> GameAction(GuestAction action,ChatTarget chat){
        if(!CanExecute(action))return new(false,GuestMcp.Denied);
        try{
            if(action.Name=="lan_open"){
                var p=(action.Value??"").Split(';');if(p.Length!=2||!int.TryParse(p[1],out var port)||!GuestLanGames.Valid(p[0],port))return new(false,GameHelp);
                var ips=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up).SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address.ToString()).Where(GuestLanGames.PrivateIPv4).Distinct().Take(16).ToArray();
                using var response=await send(HttpMethod.Post,"game-rooms/open",new GuestLanOpen(p[0],port,ips,true));return new(response.IsSuccessStatusCode,response.IsSuccessStatusCode?"Комната открыта на 15 минут. Теперь позовите друзей по именам ПК.":"Не удалось открыть комнату. Проверьте локальный адрес и порт.");
            }
            if(action.Name=="lan_invite"){using var response=await send(HttpMethod.Post,"game-rooms/invite",new GuestLanNames((action.Value??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries),true));return new(response.IsSuccessStatusCode,response.IsSuccessStatusCode?"Приглашения отправлены на 2 минуты. Друзья должны открыть чат и нажать «Играть вместе» / «Приглашения».":"Не удалось отправить приглашения. Проверьте имена ПК и открытую комнату.");}
            if(action.Name=="lan_close"){using var response=await send(HttpMethod.Post,"game-rooms/close",new GuestLanDecision(false,true));return new(response.IsSuccessStatusCode,response.IsSuccessStatusCode?"Комната закрыта.":"Закрытие не подтверждено.");}
            if(action.Name=="lan_list"){
                using var response=await send(HttpMethod.Get,"game-rooms/invitations",null);
                if(!response.IsSuccessStatusCode)return new(false,"Приглашения недоступны.");
                var list=await response.Content.ReadFromJsonAsync<GuestLanInvitation[]>()??[];
                // Accept Vice Link invitations where the private connection card can be shown.
                return new(true,list.Length==0?"Нет активных приглашений.":string.Join("\n",list.Select(i=>
                    GuestLanGames.Label(i.Game)+" от "+i.HostName+(i.Game=="gta6"
                        ?" · откройте «Комнаты» → «Приглашения» для подключения."
                        :": Принять: "+i.Id+" или Отклонить: "+i.Id))));
            }
            if(!Guid.TryParseExact(action.Value,"N",out _))return new(false,"Неверный ID приглашения.");var accept=action.Name=="lan_accept";using var r=await send(HttpMethod.Post,"game-rooms/invitations/"+action.Value,new GuestLanDecision(accept,true));if(!r.IsSuccessStatusCode)return new(false,"Приглашение истекло или недоступно.");if(!accept)return new(true,"Приглашение отклонено.");var join=await r.Content.ReadFromJsonAsync<GuestLanJoin>();var instruction=join==null?null:GuestLanGames.Instruction(join.Game,join.Address,join.Port);if(instruction==null)return new(false,"Адрес не подтверждён.");
            if(SameChat(chat)&&CanExecute(action)&&AssistantOwner?.Clipboard is {} clipboard)try{await clipboard.SetTextAsync(GuestLanGames.ConnectText(join!.Game,join.Address,join.Port)??"");}catch{}
            return new(true,instruction+" Адрес можно скопировать из ответа; подключение завершите в игре.");
        }catch{return new(false,"Игровая комната недоступна.");}
    }
    async Task<GuestActionResult> SendIdea(GuestAction action){if(!CanExecute(action))return new(false,GuestMcp.Denied);try{using var response=await send(HttpMethod.Post,"guest-ideas",new GuestIdeaRequest(action.Value??"",true));var receipt=response.IsSuccessStatusCode?await response.Content.ReadFromJsonAsync<GuestIdeaReceipt>():null;return receipt!=null?new(true,"Спасибо! Идея передана администраторам. Номер: "+receipt.Id[..8]):new(false,"Предложение не подтверждено сервером. Попробуйте позже.");}catch{return new(false,"Связь недоступна; отправка не подтверждена.");}}
    async Task<GuestActionResult> Ticket(GuestAction action){
        if(!CanExecute(action))return new(false,GuestMcp.Denied);
        try{
            using var response=action.Name=="ticket_status"?await send(HttpMethod.Get,"guest-ticket",null):await send(HttpMethod.Post,"guest-ticket",new GuestTicketRequest(action.Value??"",true));
            if(response.StatusCode==System.Net.HttpStatusCode.NoContent)return new(true,"Обращений пока нет.");
            if(!response.IsSuccessStatusCode)return new(false,"Сервер не подтвердил обращение. Обратитесь к администратору лично.");
            var ticket=await response.Content.ReadFromJsonAsync<GuestTicketState>();if(ticket==null)return new(false,"Статус обращения не подтверждён.");
            var state=ticket.Status switch{"new"=>"Ожидает администратора","accepted"=>"Принято администратором","closed"=>"Закрыто",_=>"Неизвестен"};
            return new(true,"Обращение "+ticket.Id[..Math.Min(8,ticket.Id.Length)]+": "+GuestTicketCategories.Label(ticket.Category)+". "+state+".");
        }catch{return new(false,"Связь с сервером недоступна. Обращение могло быть принято; проверьте статус или обратитесь лично.");}
    }
}
