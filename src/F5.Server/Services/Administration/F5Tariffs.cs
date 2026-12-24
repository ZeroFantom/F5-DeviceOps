using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using F5.Shared;

// Fixed official URLs, no guest-supplied host. Public prices are for current estimates only.
internal sealed class F5Tariffs {
    static readonly Dictionary<string,string> Clubs=new(StringComparer.OrdinalIgnoreCase){
        ["Медведково"]="medvedkovo",["Солнцево"]="solncevo",["Коломенская"]="kolomenskaya",["Семеновская"]="semenovskaya",["Выхино"]="vyhino",["Южная"]="yuzhnaya",["Щелковская"]="shchelkovskaya",["Сокол"]="sokol",["Люблино"]="lyublino"
    };
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(8)};
    static readonly TimeSpan Timeout=TimeSpan.FromSeconds(1);
    readonly SemaphoreSlim gate=new(1,1);
    readonly Dictionary<string,(DateTimeOffset At,Dictionary<string,Prices> Rows)> cache=new();
    readonly Dictionary<string,DateTimeOffset> failed=new();
    internal sealed record Prices(int Hour,int Three,int Five,int Night,int Day);
    static string? Zone(string? value)=>value?.Trim().ToLowerInvariant() switch{"premium" or "премиум"=>"premium","vip" or "вип"=>"vip","elite" or "элит" or "элите"=>"elite","standard" or "стандарт"=>"standard",_=>null};
    static string? Day(string? value)=>value?.Trim().ToLowerInvariant() switch{"будни" or "weekday"=>"weekday","выходные" or "weekend"=>"weekend",_=>null};
    static string Plain(string html){
        var opts=RegexOptions.IgnoreCase|RegexOptions.Singleline;
        html=Regex.Replace(html,@"<(script|style|noscript|svg|iframe)\b[^>]*>.*?</\1\s*>"," ",opts,Timeout);
        html=Regex.Replace(html,@"<!--.*?-->"," ",opts,Timeout);
        var text=WebUtility.HtmlDecode(Regex.Replace(html,@"<[^>]+>"," ",opts,Timeout));
        return Regex.Replace(text,@"\s+"," ",RegexOptions.None,Timeout).Trim();
    }
    internal static Dictionary<string,Prices> Parse(string html){
        var text=Plain(html);
        var start=text.IndexOf("НАШИ ЦЕНЫ",StringComparison.OrdinalIgnoreCase);
        if(start<0)return [];
        text=text[start..];
        var end=text.IndexOf("ДРУГИЕ ЦЕНТРЫ",StringComparison.OrdinalIgnoreCase);if(end>=0)text=text[..end];
        var headers=Regex.Matches(text,@"АРЕНДА\s+ПЕРСОНАЛЬНОГО\s+КОМПЬЮТЕРА.{0,30}?\b(ПРЕМИУМ|PREMIUM|VIP|ВИП|ELITE|ЭЛИТ|STANDARD|СТАНДАРТ)\s+ЗАЛЕ",RegexOptions.IgnoreCase,Timeout);
        var pairs=new Dictionary<string,List<(Prices Weekday,Prices Weekend)>>();
        var mobile=new Dictionary<string,List<Prices>>();
        for(var i=0;i<headers.Count;i++){
            var h=headers[i];var zone=Zone(h.Groups[1].Value);if(zone==null)continue;
            var at=h.Index+h.Length;var next=i+1<headers.Count?headers[i+1].Index:text.Length;var section=text[at..next];
            // Only recognize both explicit tariff periods. A changed schedule must be reviewed.
            if(!Regex.IsMatch(section,@"ПОНЕДЕЛЬНИК\s+09:00\s*[-–—]\s*ПЯТНИЦА\s+21:00",RegexOptions.IgnoreCase,Timeout)||!Regex.IsMatch(section,@"ПЯТНИЦА\s+21:00\s*[-–—]\s*ПОНЕДЕЛЬНИК\s+09:00",RegexOptions.IgnoreCase,Timeout))continue;
            var labels=Regex.Matches(section,@"ЧАСОВОЙ\s+ТАРИФ|ПАКЕТ\s+НА\s+3\s+ЧАСА|ПАКЕТ\s+НА\s+5\s+ЧАСОВ|ПАКЕТ\s+[«“""]?НОЧЬ|ПАКЕТ\s+[«“""]?СУТКИ",RegexOptions.IgnoreCase,Timeout);
            if(labels.Count!=5)continue;
            var expected=new[]{"ЧАСОВОЙ","ПАКЕТ НА 3","ПАКЕТ НА 5","НОЧЬ","СУТКИ"};
            var columns=new List<int[]>();bool ok=true;
            for(var k=0;k<5;k++){
                if(!labels[k].Value.Contains(expected[k],StringComparison.OrdinalIgnoreCase)){ok=false;break;}
                var s=section[(labels[k].Index+labels[k].Length)..(k<4?labels[k+1].Index:section.Length)];
                // Exactly one or two contiguous RUB price entries immediately after the row label;
                // exclude print services and later unrelated content.
                var match=Regex.Match(s,@"^\s*(?:(?:[«“""]?\s*СКИДКА\s+\d+%\s*[»”""]?)|(?:[»”""]?\s*С\s+\d{1,2}:\d{2}\s+ДО\s+\d{1,2}:\d{2})|[»”""])?\s*(?<a>\d{1,5})\s*РУБ\.?(?:\s+(?<b>\d{1,5})\s*РУБ\.?)?",RegexOptions.IgnoreCase,Timeout);
                if(!match.Success||!int.TryParse(match.Groups["a"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var a)||a<1){ok=false;break;}
                if(match.Groups["b"].Success){if(!int.TryParse(match.Groups["b"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var b)||b<1){ok=false;break;}columns.Add([a,b]);}
                else columns.Add([a]);
            }
            if(!ok||columns.Count!=5||columns.Any(c=>c.Length!=columns[0].Length))continue;
            Prices At(int col)=>new(columns[0][col],columns[1][col],columns[2][col],columns[3][col],columns[4][col]);
            if(columns[0].Length==2){if(!pairs.TryGetValue(zone,out var values))pairs[zone]=values=[];values.Add((At(0),At(1)));}
            else{if(!mobile.TryGetValue(zone,out var values))mobile[zone]=values=[];values.Add(At(0));}
        }
        var result=new Dictionary<string,Prices>();
        foreach(var (zone,values) in pairs){
            if(values.Distinct().Count()!=1)continue;
            var pair=values[0];
            // Duplicate mobile tables must agree with at least one of the two prices; never infer weekdays from single-column tables.
            if(mobile.TryGetValue(zone,out var singles)&&singles.Any(x=>x!=pair.Weekday&&x!=pair.Weekend))continue;
            result[zone+":weekday"]=pair.Weekday;result[zone+":weekend"]=pair.Weekend;
        }
        return result;
    }
    internal async Task<GuestBonusResult> Estimate(GuestBonusRequest q,CancellationToken ct){
        GuestBonusResult No(string message)=>new(false,null,message);
        var club=q.Club?.Trim().Replace('ё','е').Replace('Ё','Е');var zone=Zone(q.Zone);var day=q.DayType=="now"?GuestTariffZones.Period(DateTimeOffset.UtcNow):Day(q.DayType);
        if(club==null||!Clubs.TryGetValue(club,out var slug)||zone==null||day==null)return No("Укажите клуб, зал и будни/выходные. Официальный список: https://f5center.com/price");
        var url="https://f5center.com/all-center/"+slug;
        if(!await gate.WaitAsync(TimeSpan.FromSeconds(10),ct))return No("Тарифы обновляются; попробуйте позже. "+url);
        try{
            var now=DateTimeOffset.UtcNow;
            if(!cache.TryGetValue(slug,out var current)||now-current.At>TimeSpan.FromMinutes(15)){
                if(failed.TryGetValue(slug,out var last)&&now-last<TimeSpan.FromMinutes(2))return No("Актуальные цены не подтверждены. "+url);
                try{
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(8));var downloadToken=deadline.Token;
                    using var response=await Http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,downloadToken);response.EnsureSuccessStatusCode();
                    if(response.Content.Headers.ContentLength>2*1024*1024)throw new IOException("Page too large");
                    await using var stream=await response.Content.ReadAsStreamAsync(downloadToken);using var buffer=new MemoryStream();var chunk=new byte[16384];int n;
                    while((n=await stream.ReadAsync(chunk.AsMemory(),downloadToken))>0){if(buffer.Length+n>2*1024*1024)throw new IOException("Page too large");buffer.Write(chunk,0,n);}
                    var parsed=Parse(Encoding.UTF8.GetString(buffer.ToArray()));if(parsed.Count==0)throw new InvalidDataException("Unknown tariff layout");
                    current=(DateTimeOffset.UtcNow,parsed);cache[slug]=current;failed.Remove(slug);
                }catch(Exception) when(!ct.IsCancellationRequested){failed[slug]=now;return No("Не удалось однозначно прочитать свежие тарифы. Проверьте официальный сайт: "+url);}
            }
            if(!current.Rows.TryGetValue(zone+":"+day,out var price))return No("Цена для выбранного зала не подтверждена. "+url);
            if(q.Kind=="hourly-quote"){if(q.Minutes is not {} duration||duration<1||duration>1440||!current.Rows.TryGetValue(zone+":weekday",out var wd)||!current.Rows.TryGetValue(zone+":weekend",out var we))return No("Укажите 1–1440 минут. Обе цены должны быть подтверждены.");var cost=GuestTariffZones.HourlyCost(DateTimeOffset.UtcNow,duration,wd.Hour,we.Hour);return new(true,null,$"{club}, {GuestTariffZones.Label(zone)}: {duration} мин с текущего момента ≈ {cost:0.00} ₽ по почасовому тарифу. Будни {wd.Hour}, выходные {we.Hour} ₽/час. Без пакетов, скидок и акций; не использовать для исторического возврата. Источник: {url}.");}
            return new(true,null,$"{club}, {zone}, {(day=="weekday"?"будни":"выходные")}: {price.Hour} ₽/час; 3 часа — {price.Three} ₽; 5 часов — {price.Five} ₽; ночь — {price.Night} ₽; сутки — {price.Day} ₽. Будни: понедельник 09:00 — пятница 21:00, московское время. Проверено {current.At:dd.MM.yyyy HH:mm} UTC. Источник: {url}. Для возврата используйте тариф действовавший при сессии, не текущую цену. Мобильное бронирование: условия на https://f5center.com/appF5.");
        }finally{gate.Release();}
    }
    internal static void SelfTest(){
        const string header="АРЕНДА ПЕРСОНАЛЬНОГО КОМПЬЮТЕРА» В PREMIUM ЗАЛЕ» СТОИМОСТЬ В БУДНИ (ПОНЕДЕЛЬНИК 09:00 – ПЯТНИЦА 21:00) СТОИМОСТЬ В ВЫХОДНЫЕ (ПЯТНИЦА 21:00 – ПОНЕДЕЛЬНИК 09:00) ";
        const string two="Часовой тариф 160 РУБ. 200 РУБ. ПАКЕТ НА 3 ЧАСА «СКИДКА 10%» 430 РУБ. 540 РУБ. ПАКЕТ НА 5 ЧАСОВ «СКИДКА 20%» 640 РУБ. 800 РУБ. ПАКЕТ «НОЧЬ» С 22:00 ДО 08:00 800 РУБ. 1000 РУБ. Пакет «СУТКИ» 2200 РУБ. 2800 РУБ.";
        const string one="Часовой тариф 200 РУБ. ПАКЕТ НА 3 ЧАСА «СКИДКА 10%» 540 РУБ. ПАКЕТ НА 5 ЧАСОВ «СКИДКА 20%» 800 РУБ. ПАКЕТ «НОЧЬ» С 22:00 ДО 08:00 1000 РУБ. Пакет «СУТКИ» 2800 РУБ.";
        var rows=Parse("НАШИ ЦЕНЫ "+header+two+header+one);
        if(rows.Count!=2||rows["premium:weekday"].Hour!=160||rows["premium:weekend"].Five!=800||Parse("НАШИ ЦЕНЫ "+header+one).Count!=0||Parse("НАШИ ЦЕНЫ "+header+two+header+two.Replace("160 РУБ.","170 РУБ.")).Count!=0)throw new InvalidOperationException("F5 tariff parse contract failed");
        Console.WriteLine("PASS: official tariff table parsing, duplicate mobile table, ambiguous price rejection");
    }
}
