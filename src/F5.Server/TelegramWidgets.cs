using System.IO.Compression;
using System.Text;
using System.Text.Json;

internal static class TelegramWidgets {
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    internal sealed record Station(string Name,bool Agent,bool Service);
    internal sealed record NotificationSummary(int Health,int Equipment,int Guest);
    internal static int NotificationCode(bool enabled,bool recipient)=>!enabled?0:recipient?2:1;
    internal static string Error(string text)=>JsonSerializer.Serialize(new{error=text},Json);
    internal static bool TryQuery(JsonElement query,out long user,out int message,out string data){
        user=0;message=0;data="";
        if(query.ValueKind!=JsonValueKind.Object||!query.TryGetProperty("from",out var from)||from.ValueKind!=JsonValueKind.Object||
            !from.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.Number||!id.TryGetInt64(out user)||user<=0||
            !query.TryGetProperty("chat",out var chat)||chat.ValueKind!=JsonValueKind.Object||
            !chat.TryGetProperty("type",out var kind)||kind.ValueKind!=JsonValueKind.String||kind.GetString()!="private"||
            !chat.TryGetProperty("id",out var chatId)||chatId.ValueKind!=JsonValueKind.Number||!chatId.TryGetInt64(out var actual)||actual!=user||
            !query.TryGetProperty("message_id",out var msg)||msg.ValueKind!=JsonValueKind.Number||!msg.TryGetInt32(out message)||message<=0||
            query.TryGetProperty("inline_message_id",out _)||query.TryGetProperty("widget_id",out _)||
            !query.TryGetProperty("data",out var value)||value.ValueKind!=JsonValueKind.String)return false;
        if(query.TryGetProperty("type",out var type)&&(type.ValueKind!=JsonValueKind.Object||
            !type.TryGetProperty("type",out var typeName)||typeName.ValueKind!=JsonValueKind.String||typeName.GetString()!="data"))return false;
        data=value.GetString()??"";
        return Encoding.UTF8.GetByteCount(data) is >=1 and <=64;
    }
    internal static string Reply(string data,Station[] stations,NotificationSummary? notices=null){
        int page=0;
        bool problems=data.StartsWith("problems:",StringComparison.Ordinal);
        int prefix=problems?9:6;
        if(data!="status"&&(!(problems||data.StartsWith("fleet:",StringComparison.Ordinal))||
            !int.TryParse(data.AsSpan(prefix),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out page)||page<0||page>100000))
            return Error("Неизвестный запрос");
        var selected=problems?stations.Where(x=>!x.Agent||!x.Service).ToArray():stations;
        const int size=4;
        var pages=Math.Max(1,(selected.Length+size-1)/size);page=Math.Min(page,pages-1);
        var rows=selected.Skip(page*size).Take(size).Select(x=>new{name=x.Name.Length>20?x.Name[..20]:x.Name,agent=x.Agent,service=x.Service}).ToArray();
        var result=JsonSerializer.Serialize(new{total=stations.Length,online=stations.Count(x=>x.Agent),services=stations.Count(x=>x.Service),page,pages,rows,notices,filtered=selected.Length},Json);
        return Encoding.UTF8.GetByteCount(result)<=1024?result:Error("Слишком большой ответ");
    }
    internal const string Html="""
<style>
body{font-family:system-ui;color:var(--tg-theme-text-color,currentColor);margin:8px}h3{margin:0 0 6px;font-size:17px}p{margin:5px 0;font-size:12px}button{border:0;border-radius:10px;background:light-dark(#e5e7eb,#344153);color:currentColor;padding:9px 12px;font-weight:600}.stats{display:flex;gap:8px}.stat{flex:1;background:light-dark(#edf2f7,#263341);padding:10px;border-radius:12px}b{font-size:20px;display:block}.row{display:flex;justify-content:space-between;padding:8px 0;border-bottom:1px solid #87909b55}.nav{display:flex;justify-content:space-between;align-items:center;margin-top:8px}small{font-size:11px}.notice{margin-top:10px;padding:8px 10px;border:1px solid #87909b55;border-radius:12px}.notice p{display:flex;justify-content:space-between;gap:8px}.notice span{text-align:right}
</style>
<h3>F5 · Pocket Control</h3><p id="state">Подключение…</p>
<div class="stats"><div class="stat"><b id="total">—</b><small>ПК</small></div><div class="stat"><b id="online">—</b><small>Agent</small></div><div class="stat"><b id="services">—</b><small>Service</small></div></div>
<p><button id="filter" aria-pressed="false">Только проблемы</button> <small id="count">—</small></p><div id="rows"></div><div class="nav"><button id="prev">‹</button><small id="page">—</small><button id="next">›</button><button id="refresh">Обновить</button></div>
<section class="notice" aria-label="Мои уведомления"><strong>🔔 Мои уведомления</strong><p>Состояние ПК <span id="health">—</span></p><p>Комплектация <span id="equipment">—</span></p><p>Обращения <span id="guest">—</span></p><small>Настройка — в веб-панели F5. Это назначение, не подтверждение доставки.</small></section>
<script>
const $=id=>document.getElementById(id);let page=0,pages=1,busy=false,problems=false;
function clear(){for(const id of ['total','online','services','page','count','health','equipment','guest'])$(id).textContent='—';$('rows').textContent=''}
function noticeLabel(v){return v===0?'Выкл.':v===1?'Не назначены':v===2?'Вкл. для вас':'—'}
function show(d){if(!d||d.error){clear();$('state').textContent=d&&d.error||'Нет данных';return}page=d.page;pages=d.pages;$('count').textContent='ПК: '+d.filtered;for(const k of ['health','equipment','guest'])$(k).textContent=noticeLabel(d.notices?.[k]);$('total').textContent=String(d.total);$('online').textContent=String(d.online);$('services').textContent=String(d.services);$('page').textContent=(page+1)+' / '+pages;$('rows').textContent='';for(const r of d.rows){const line=document.createElement('div'),name=document.createElement('span'),status=document.createElement('small');line.className='row';name.textContent=r.name;status.textContent=(r.agent?'Agent ●':'Agent ○')+' / '+(r.service?'Service ●':'Service ○');line.appendChild(name);line.appendChild(status);$('rows').appendChild(line)}$('state').textContent='Данные обновлены'}
function ask(p){if(busy)return;busy=true;$('state').textContent='Запрос…';TelegramWidget.request((problems?'problems:':'fleet:')+p).then(a=>show(JSON.parse(a.result||'null'))).catch(()=>{clear();$('state').textContent='Нет ответа. Обновите или отправьте /panel.'}).finally(()=>{busy=false})}
$('filter').addEventListener('click',()=>{if(busy)return;problems=!problems;page=0;pages=1;clear();$('filter').setAttribute('aria-pressed',String(problems));$('filter').textContent=problems?'Все ПК':'Только проблемы';ask(0)});$('prev').addEventListener('click',()=>ask(Math.max(0,page-1)));$('next').addEventListener('click',()=>ask(Math.min(pages-1,page+1)));$('refresh').addEventListener('click',()=>ask(page));ask(0);setInterval(()=>{if(!document.hidden)ask(page)},10000);TelegramWidget.ready();
</script>
""";
    internal static void SelfTest(){
        var bytes=Encoding.UTF8.GetBytes(Html);using var compressed=new MemoryStream();using(var z=new ZLibStream(compressed,CompressionLevel.SmallestSize,true))z.Write(bytes);
        if(bytes.Length>32768||compressed.Length>4096||Html.Contains("fetch(")||Html.Contains("https://"))throw new InvalidOperationException("Widget HTML transport contract");
        using var sample=JsonDocument.Parse("""{"from":{"id":123},"chat":{"id":123,"type":"private"},"message_id":42,"type":{"type":"data"},"data":"fleet:0"}""");
        if(!TryQuery(sample.RootElement,out var user,out var message,out var data)||user!=123||message!=42||data!="fleet:0")throw new InvalidOperationException("Widget query validation");
        foreach(var bad in new[]{"""{"from":{"id":123},"chat":{"id":124,"type":"private"},"message_id":42,"data":"status"}""","""{"from":{"id":123},"chat":{"id":123,"type":"group"},"message_id":42,"data":"status"}""","""{"from":{"id":123},"chat":{"id":123,"type":"private"},"message_id":42,"widget_id":"1","data":"status"}"""}){using var doc=JsonDocument.Parse(bad);if(TryQuery(doc.RootElement,out _,out _,out _))throw new InvalidOperationException("Unsafe widget query");}
        var rows=Enumerable.Range(0,30).Select(i=>new Station(new string('Я',20),i%2==0,true)).ToArray();
        using var reply=JsonDocument.Parse(Reply("fleet:99",rows));if(reply.RootElement.GetProperty("page").GetInt32()!=7||reply.RootElement.GetProperty("rows").GetArrayLength()!=2||Encoding.UTF8.GetByteCount(Reply("fleet:0",rows))>1024||!Reply("restart",rows).Contains("error"))throw new InvalidOperationException("Widget bounded read-only paging");
        using var filtered=JsonDocument.Parse(Reply("problems:99",rows));
        if(filtered.RootElement.GetProperty("filtered").GetInt32()!=15||filtered.RootElement.GetProperty("total").GetInt32()!=30||filtered.RootElement.GetProperty("page").GetInt32()!=3||filtered.RootElement.GetProperty("rows").GetArrayLength()!=3||!Reply("problems:-1",rows).Contains("error"))throw new InvalidOperationException("Widget problem filter");
        using var empty=JsonDocument.Parse(Reply("problems:0",[new Station("PC",true,true)]));
        if(empty.RootElement.GetProperty("filtered").GetInt32()!=0||empty.RootElement.GetProperty("pages").GetInt32()!=1||empty.RootElement.GetProperty("rows").GetArrayLength()!=0)throw new InvalidOperationException("Widget empty problem filter");
        var notices=new NotificationSummary(NotificationCode(true,true),NotificationCode(true,false),NotificationCode(false,true));
        using var withNotices=JsonDocument.Parse(Reply("fleet:0",rows,notices));
        var n=withNotices.RootElement.GetProperty("notices");
        if(n.GetProperty("health").GetInt32()!=2||n.GetProperty("equipment").GetInt32()!=1||n.GetProperty("guest").GetInt32()!=0||Encoding.UTF8.GetByteCount(Reply("fleet:0",rows,notices))>1024)throw new InvalidOperationException("Widget personal notification contract");
        Console.WriteLine("PASS: Telegram widget transport limits, private queries, bounded read-only paging and personal notification status");
    }
}
