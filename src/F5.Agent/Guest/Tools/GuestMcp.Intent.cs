using ToolIds = F5.Shared.DeviceOpsDefaults.Agent.GuestTools;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.ServiceProcess;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestMcp {
    // Разбор намерений и проверка адресов; не выдаёт разрешения на действие.
    internal static bool NavigationBlocked(string text)=>Block.IsMatch(text);
    internal static bool ValidUrl(string? value)=>GuestBrowserCommands.ValidUrl(value);
    internal static bool Network(string name)=>name is ToolIds.Warp or ToolIds.Fixnet or ToolIds.Zapret or ToolIds.ApexNetwork or ToolIds.ApexWarp;
    static (GuestAction? Action,string? Message) SearchRequest(string kind,string query){
        // A declined assisted search must not become an ordinary browser launch.
        if(!GuestWebSession.ValidQuery(query))return (null,"Уточните поисковый запрос. Не включайте пароли, контактные данные и коды подтверждения.");
        return (new(kind,query,GuestBrowserCommands.Label(kind,query)),null);
    }
    internal static (GuestAction? Action,string? Message) Interpret(string text){
        try{
            var s=text.Trim().ToLowerInvariant();
            if(Block.IsMatch(s))return (null,Denied);
            if(GuestPrompt.IsInternal(text))return (null,GuestPrompt.PrivateReply);
            var sections=Regex.Match(text.Trim(),@"(?i)^(?:пожалуйста,?\s*)?(?:покажи(?:те)?|прочитай(?:те)?)\s+(?:разделы|оглавление)\s+(?:статьи\s+)?(https://\S+)$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(sections.Success){var url=sections.Groups[1].Value;if(!GuestBrowserCommands.WikiArticle(url))return (null,"Укажите HTTPS-адрес публичной статьи русской Википедии.");return (new(ToolIds.WikiSections,url,GuestBrowserCommands.Label(ToolIds.WikiSections,url)),null);}
            var section=Regex.Match(text.Trim(),@"(?i)^(?:пожалуйста,?\s*)?открой(?:те)?\s+раздел\s+(.+)$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(section.Success){var target=section.Groups[1].Value;if(!GuestBrowserCommands.TrySection(target,out _,out _))return (null,"Укажите: Открой раздел HTTPS-адрес статьи | точное название раздела.");return (new(ToolIds.WikiSection,target,GuestBrowserCommands.Label(ToolIds.WikiSection,target)),null);}
            var wiki=Regex.Match(text.Trim(),@"(?i)^(?:пожалуйста,?\s*)?(?:найди(?:те)?|поищи(?:те)?)\s+в\s+википедии\s+(.+)$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(wiki.Success)return SearchRequest(ToolIds.WikiSearch,wiki.Groups[1].Value.Trim());
            var search=Regex.Match(text.Trim(),@"(?i)^(?:пожалуйста,?\s*)?(?:найди(?:те)?|поищи(?:те)?)\s+(?:в интернете|в браузере|в гугле)\s+(.+)$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(search.Success)return SearchRequest(ToolIds.Search,search.Groups[1].Value.Trim());
            var guide=Regex.Match(text.Trim(),@"(?i)^(?:найди|поищи)(?:те)?\s+(?:гайд|руководство)\s+(?:по\s+)?(.+)$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(guide.Success){
                var query=guide.Groups[1].Value.Trim()+" игровой гайд";
                return SearchRequest(ToolIds.Search,query);
            }
            var site=Regex.Match(s,@"^(?:пожалуйста,?\s*)?открой(?:те)?\s+(?:сайт\s+)?(youtube|ютуб|discord|дискорд|google|гугл|яндекс|steam|стим|twitch|твич|вконтакте|вк)\s*[.!]?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(site.Success){var url=site.Groups[1].Value switch{"youtube" or "ютуб"=>"https://www.youtube.com/","discord" or "дискорд"=>"https://discord.com/","google" or "гугл"=>"https://www.google.com/","яндекс"=>"https://ya.ru/","steam" or "стим"=>"https://store.steampowered.com/","twitch" or "твич"=>"https://www.twitch.tv/",_=>"https://vk.com/"};return (new(ToolIds.Page,url,"Открыть "+url),null);}
            if(GuestFaceitRepair.MissingFiles(s))return (new(GuestFaceitRepair.ActionName,null,GuestFaceitRepair.Label),null);
            if(Regex.IsMatch(s,@"^\s*(?:пожалуйста,?\s*)?(?:запусти(?:те)?|открой(?:те)?)\s+(?:apex(?: legends)?|апекс(?: легендс)?)\s*[.!]?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return (new(ToolIds.Apex,null,"Запросить запуск Apex Legends через Steam"),null);
            if(Regex.IsMatch(s,@"^\s*(?:пожалуйста,?\s*)?(?:(?:включи(?:те)?|запусти(?:те)?)\s+)?(?:apex(?: legends)?|апекс(?: легендс)?)\s+через\s+(?:warp|варп|уорп)\s*[.!]?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return (new(ToolIds.ApexWarp,null,"Запустить утверждённый Zapret и подключить WARP для Apex"),null);
            if((Has(s,"apex")||Has(s,"апекс"))&&new[]{"не подключа","не соединя","не пуска","не заходит","не входит","не грузит","не находит матч","не видно сервер","unable to connect","бесконечная загрузка","черный экран","чёрный экран","не работает в россии","сетевой фикс","почини apex","почини апекс"}.Any(v=>Has(s,v))&&!Regex.IsMatch(s,@"^\s*(?:не\s+(?:включай|запускай|почини)|как|почему|можно ли|зачем|что будет)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return (new(ToolIds.ApexNetwork,null,"Запустить утверждённый сетевой профиль Apex (Zapret)"),null);
            if((Has(s,"apex")||Has(s,"апекс"))&&new[]{"не запуска","не открыва","ошиб","вылет","античит","anti-cheat","eac","почин","фикс","не работает"}.Any(v=>Has(s,v)))
                return (null,ApexHelp);
            if(new[]{"discord","дискорд","youtube","ютуб","ютьюб"}.Any(v=>Has(s,v))&&new[]{"не работает","не грузит","не открыва","не подключа","не воспроизвод","почини","исправь","включи zapret","включи запрет","сетевой фикс"}.Any(v=>Has(s,v))&&!Regex.IsMatch(s,@"^\s*(?:не\s+(?:включай|запускай|почини|исправляй)|как|почему|можно ли|зачем|что будет)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                return (new(ToolIds.Zapret,null,"Запустить утверждённый профиль Zapret для Discord / YouTube"),null);
            if(!Verb.IsMatch(s))return (null,null);
            if(Regex.IsMatch(s,@"\b(?:не|нельзя)\s+(?:откро|запусти|включи|поменяй|измени|сделай|поставь)",RegexOptions.IgnoreCase))return (null,null);
            if(Regex.IsMatch(s,@"^\s*(?:как|почему|можно ли|зачем|что будет)",RegexOptions.IgnoreCase))return (null,null);
            if(GuestPrompt.IsInternal(text))return (null,GuestPrompt.PrivateReply);
            var actions=new List<GuestAction>();
            if(Has(s,"браузер")||Has(s,"сайт")||Has(s,"страниц")||Has(s,"ссылк")||Address.IsMatch(text)){
                if(Has(s,"file:")||Has(s,"javascript:")||Has(s,"data:")||Has(s,"chrome:")||Has(s,"ms-settings:")||Has(s,"ftp:")||Has(s,"http://")||Has(s,"\\")||Regex.IsMatch(s,@"\b(?:[a-z]:/|localhost)\b",RegexOptions.IgnoreCase))return (null,"Пожалуйста, укажите обычную публичную HTTPS-ссылку.");
                var addresses=Address.Matches(text).Select(m=>m.Value.TrimEnd('.',',','!','?',')',']')).Distinct().ToArray();
                if(addresses.Length>1)return (null,"Пожалуйста, укажите одну страницу за раз.");
                string? url=addresses.Length==0?null:addresses[0];
                if(url!=null&&!url.Contains("://"))url="https://"+url;
                if(url!=null&&!ValidUrl(url))return (null,"Пожалуйста, укажите обычную публичную HTTPS-ссылку.");
                if(url==null&&!Has(s,"браузер"))return (null,"Пожалуйста, пришлите адрес страницы.");
                actions.Add(url==null?new(ToolIds.Browser,null,"Открыть браузер на странице F5"):new(ToolIds.Page,url,"Открыть "+url));
            }
            if(Has(s,"warp")||Has(s,"варп")||Has(s,"уорп"))actions.Add(new(ToolIds.Warp,null,"Запустить утверждённый Zapret и подключить WARP"));
            if(Has(s,"fixnet")||Has(s,"фикснет")||Has(s,"фикс нет"))actions.Add(new(ToolIds.Fixnet,null,"Запустить Fixnet"));
            if(Has(s,"zapret")||Has(s,"запрет"))actions.Add(new(ToolIds.Zapret,null,"Включить Zapret"));
            if(Has(s,"подсвет")||Has(s,"rgb")){
                var colors=Colors.Where(c=>Has(s,c.Stem)).Select(c=>c.Hex)
                    .Concat(Regex.Matches(text,@"(?i)#[0-9a-f]{6}(?![0-9a-f])").Select(m=>m.Value.ToUpperInvariant()))
                    .Distinct().ToArray();
                if(colors.Length!=1)return (null,"Пожалуйста, укажите один цвет подсветки, например синий.");
                var hex=colors[0];
                bool board=Has(s,"плат")||Has(s,"материн")||Has(s,"motherboard");
                bool memory=Has(s,"памят")||Has(s,"оператив")||Has(s,"озу")||Has(s,"ram");
                bool keyboard=Has(s,"клав")||Has(s,"redragon")||Has(s,"reddragon")||Has(s,"keyboard");
                bool mouse=Has(s,"мыш")||Has(s,"mouse");
                if(keyboard&&(mouse||board||memory)||mouse&&(board||memory))
                    return (null,"Выберите одну зону подсветки — плату, память, мышь или клавиатуру.");
                var (name,zone)=keyboard?(ToolIds.KeyboardRgb,"клавиатуры до выхода из профиля"):
                    mouse?(ToolIds.MouseRgb,"мыши"):board&&!memory?(ToolIds.BoardRgb,"платы"):
                    memory&&!board?(ToolIds.MemoryRgb,"памяти"):(ToolIds.PcRgb,"платы и памяти");
                actions.Add(new(name,hex,$"Изменить подсветку {zone} на {hex}"));
            }
            if(actions.Count>1)return (null,"Пожалуйста, попросите выполнить только одно действие за раз.");
            return actions.Count==1?(actions[0],null):(null,null);
        }catch(RegexMatchTimeoutException){return (null,Denied);}
    }
}
