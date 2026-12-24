using System.Text.Json;
using System.Text.RegularExpressions;

namespace F5.AgentInternal;

// This route belongs only to a question typed locally. It is not an MCP command, a
// server job or an entry point for model-supplied URLs, selectors or executable paths.
internal static class AssistantNavigation {
    internal const string App="assist_app", Web="assist_web";
    internal static bool IsWorker(string action)=>action is App or Web;
    internal sealed record Request(string Worker,string Target,string Goal,bool Visit=false) {
        internal GuestAction Offer(string question)=>new(Worker,question, Worker==App
            ? $"FlaUI · Посмотреть кнопки и вкладки в открытом окне {GuestAppPilot.Label(Target)}"
            : Visit ? $"Chrome · Открыть в отдельном окне и прочитать ссылки на {Target}"
            : $"Chrome · Отправить в Google запрос «{Target}» и посмотреть ссылки в отдельном окне");
    }
    const RegexOptions Options=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase;
    static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(100);
    static readonly Regex Structured=new(@"^(?:идея|предложение|граф|сценарий|игра|позови|принять|отклонить):",Options,Limit);
    static readonly Regex Search=new(@"^(?:пожалуйста,?\s*)?(?:(?:в\s+(?:браузере|интернете|гугле|google|chrome)\s+)?(?:найди(?:те)?|поищи(?:те)?|загугли(?:те)?|отыщи(?:те)?)\s+|поиск\s*[:·]\s*)(.+)$",Options,Limit);
    static readonly Regex SearchLocation=new(@"^(?:через|в)\s+(?:браузер[ае]?|интернет[ае]?|гугл[ае]?|google|chrome)(?:\s+|$)",Options,Limit);
    static readonly Regex WebContext=new(@"\b(?:браузер[ае]?|интернет[ае]?|гугл[ае]?|google|chrome|загугли(?:те)?|поиск|сайт[ае]?|википедии)\b",Options,Limit);
    static readonly Regex WebTopic=new(@"\b(?:помощь|поддержк\w*|гайд|инструкци\w*|руководство)\b",Options,Limit);
    static readonly Regex Verb=new(@"\b(?:открой(?:те)?|перейди(?:те)?|посмотри(?:те)?|выбери(?:те)?|нажми(?:те)?|кликни(?:те)?|покажи(?:те)?|проверь(?:те)?|изучи(?:те)?|исследуй(?:те)?|найди(?:те)?|переключи(?:те)?|зайди(?:те)?|что (?:видно|открыто|есть))\b",Options,Limit);
    static readonly Regex Url=new(@"https://[^\s<>«»""]+",Options,Limit);
    static readonly Regex NotAction=new(@"^(?:как|почему|можно ли|зачем|что будет)\b|\b(?:не|нельзя)\s+(?:наж|отк|перей|поищ|выб|зай|най|покаж|клик|посмотр|провер|загугл|отыщ|изуч|исслед|переключ)|\b(?:парол\w*|оплат\w*|купи\w*|логин\w*|код подтверждения|token|password|секрет\w*|войти|зарегистр\w*)\b",Options,Limit);
    internal static Request? Parse(string? question){
        if(question is not {Length:>0 and <=240} q||q.Any(char.IsControl)||GuestPrompt.IsInternal(q))return null;
        try{
            if(Structured.IsMatch(q)||NotAction.IsMatch(q)||GuestMcp.NavigationBlocked(q))return null;
            var urls=Url.Matches(q);
            if(urls.Count>0){
                // An explicit Wiki section or contents request belongs to the dedicated adapter.
                if(GuestMcp.Interpret(q).Action is {Name:"browser_wiki_section" or "browser_wiki_sections"})return null;
                var url=urls[0].Value.TrimEnd('.',',','!',')');
                var goal=q.Replace(url,"",StringComparison.Ordinal).Trim();
                return urls.Count==1&&Verb.IsMatch(goal)&&GuestWebSession.ValidUrl(url)?new(Web,url,goal,true):null;
            }
            var search=Search.Match(q);
            // A search explicitly addressed to a browser wins even if its subject is an application.
            bool web=WebContext.IsMatch(q);
            if(search.Success&&(web||WebTopic.IsMatch(q))){
                var subject=search.Groups[1].Value.Trim();
                if(subject.StartsWith("в Википедии ",StringComparison.OrdinalIgnoreCase))return null;
                var query=SearchLocation.Replace(subject,"",1).Trim();
                return GuestWebSession.ValidQuery(query)?new(Web,query,query):null;
            }
            var app=GuestAppPilot.Kind(q);
            return !web&&app!=null&&Verb.IsMatch(q)&&q.Length<=160?new(App,app,q):null;
        }catch(RegexMatchTimeoutException){return null;}
    }
    internal static int? ReadId(string? text,IReadOnlyList<int> ids){
        if(text==null||text.Length>64)return null;
        try{
            using var json=JsonDocument.Parse(text);
            var root=json.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Count()!=1||
               !root.TryGetProperty("id",out var field)||field.ValueKind!=JsonValueKind.Number||
               !field.TryGetInt32(out int id)||id<=0||ids.Count(x=>x==id)!=1)return null;
            return id;
        }catch(JsonException){return null;}
    }
    internal static void SelfTest(){
        static void Check(bool ok){if(!ok)throw new InvalidOperationException("Assistant navigation contract");}
        Check(Parse("В Steam открой библиотеку") is { Worker:App,Target:"steam" });
        Check(Parse("Посмотри вкладки в G HUB") is {Worker:App,Target:"ghub"});
        Check(Parse("В MSI Center нажми Mystic Light") is {Worker:App,Target:"msi"});
        Check(Parse("В NVIDIA App открой драйверы") is {Worker:App,Target:"nvidia-app"});
        Check(Parse("Не открывай драйверы в NVIDIA App")==null&&Parse("Покажи вкладки NVIDIA Overlay")==null);
        Check(Parse("Найди в интернете поддержку Steam") is { Worker:Web,Target:"поддержку Steam",Visit:false });
        Check(Parse("В браузере найди настройки Steam") is {Worker:Web,Target:"настройки Steam"});
        foreach(var q in new[]{"Не открывай в Steam настройки","Как открыть Steam?","Steam","Покажи пароль Steam","Удали Steam","В Steam открой cmd.exe","Открой https://127.0.0.1/","Открой https://u:p@github.com","Найди в Википедии Dota 2","Посмотри чужой профиль","Найди в браузере пароль от Steam"})Check(Parse(q)==null);
        foreach(var q in new[]{"Не посмотри настройки Steam","Найди в интернете","Найди в Википедии Steam",
            "Идея: открой библиотеку Steam","Открой сайт Steam","Покажи разделы статьи https://ru.wikipedia.org/wiki/Chess",
            "Открой раздел https://ru.wikipedia.org/wiki/Chess | History"})Check(Parse(q)==null);
        Check(Parse("Открой https://f5center.com/rules") is {Worker:Web,Visit:true});
        Check(Parse("Открой раздел Настройки в G HUB") is {Worker:App,Target:"ghub"});
        Check(Parse("Найди через браузер помощь по играм") is {Worker:Web,Target:"помощь по играм"});
        Check(ReadId("{\"id\":2}",[1,2])==2&&ReadId("{\"id\":2}",[2,2])==null);
        foreach(var json in new[]{"{}","[]","3","{\"id\":0}","{\"id\":8}","{\"id\":2,\"id\":2}","{\"id\":2,\"url\":\"https://example.org\"}"})Check(ReadId(json,[1,2])==null);
    }
}
