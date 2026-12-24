using CommandId = F5.Shared.DeviceOpsDefaults.Commands;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

internal static class TelegramWidgets {
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    internal sealed record Station(string Name,bool Agent,bool Service,string? Id=null);
    internal static bool LightingAction(string kind,string hex)=>
        kind=="pair"?F5.Shared.MaintenanceJobs.Valid(CommandId.RgbMouse,hex):
        (F5.Shared.MaintenanceJobs.MsiColor(kind)||kind is CommandId.RgbKeyboardPersist or CommandId.RgbMouse or CommandId.RgbSetupGhub or CommandId.UpdateGhub)&&
        F5.Shared.MaintenanceJobs.Valid(kind,hex==""?null:hex);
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
        if(data.StartsWith("problems:",StringComparison.Ordinal))data="fleet:problem:"+data[9..];
        int page=0;string filter="all";
        if(data!="status"){
            var parts=data.Split(':');
            if(parts.Length is not (2 or 3)||parts[0]!="fleet"||
                !int.TryParse(parts[^1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out page)||page<0||page>100000)
                return Error("Неизвестный запрос");
            if(parts.Length==3)filter=parts[1];
        }
        var matched=filter switch{
            "all"=>stations,
            "problem"=>stations.Where(x=>!x.Agent||!x.Service).ToArray(),
            "agent"=>stations.Where(x=>!x.Agent).ToArray(),
            "service"=>stations.Where(x=>!x.Service).ToArray(),
            _=>null
        };
        if(matched==null)return Error("Неизвестный запрос");
        const int size=4;
        var pages=Math.Max(1,(matched.Length+size-1)/size);page=Math.Min(page,pages-1);
        var rows=matched.Skip(page*size).Take(size).Select(x=>new{id=x.Id,name=x.Name.Length>20?x.Name[..20]:x.Name,agent=x.Agent,service=x.Service}).ToArray();
        var result=JsonSerializer.Serialize(new{total=stations.Length,online=stations.Count(x=>x.Agent),services=stations.Count(x=>x.Service),matched=matched.Length,filtered=matched.Length,page,pages,rows,notices},Json);
        return Encoding.UTF8.GetByteCount(result)<=1024?result:Error("Слишком большой ответ");
    }
    internal static string TicketReply(int fresh,int accepted,int attention,int high)=>
        JsonSerializer.Serialize(new{fresh,accepted,attention,high},Json);
    internal static string ReleaseReply(string current,string[] packages,string[] states){
        var versions=packages.Where(Releases.ValidVersion).Distinct(StringComparer.Ordinal).OrderByDescending(v=>Version.Parse(v)).Take(5).ToArray();
        var result=JsonSerializer.Serialize(new{current=Releases.ValidVersion(current)?current:null,versions,
            active=states.Count(s=>s is "queued" or "waiting" or "downloading" or "applying"),
            completed=states.Count(s=>s=="completed"),failed=states.Count(s=>s is "failed" or "rolled-back"),
            unknown=states.Count(s=>s is not ("queued" or "waiting" or "downloading" or "applying" or "completed" or "failed" or "rolled-back"))},Json);
        return Encoding.UTF8.GetByteCount(result)<=1024?result:Error("Слишком большой ответ");
    }
    internal const string Html="""
<style>
body{font-family:system-ui;color:var(--tg-theme-text-color,currentColor);margin:8px}h3{margin:0 0 6px;font-size:17px}p{margin:5px 0;font-size:12px}button{border:0;border-radius:10px;background:light-dark(#e5e7eb,#344153);color:currentColor;padding:9px 12px;font-weight:600}.stats{display:flex;gap:8px}.stat{flex:1;background:light-dark(#edf2f7,#263341);padding:10px;border-radius:12px}b{font-size:20px;display:block}.row{display:flex;justify-content:space-between;padding:8px 0;border-bottom:1px solid #87909b55}.nav{display:flex;justify-content:space-between;align-items:center;margin-top:8px}small{font-size:11px}.notice{margin-top:10px;padding:8px 10px;border:1px solid #87909b55;border-radius:12px}.notice p{display:flex;justify-content:space-between;gap:8px}.notice span{text-align:right}.filter{display:flex;align-items:center;justify-content:space-between;gap:6px;margin-top:8px}.filter select{max-width:70%;color:currentColor;background:light-dark(#edf2f7,#263341);padding:5px;border:1px solid #87909b55;border-radius:8px}button:disabled,select:disabled{opacity:.55}
button.row,#pc select{width:100%;min-width:0}#pc input{height:36px}
</style>
<h3>F5 · Pocket Control</h3><p id="state">Подключение…</p>
<div class="nav"><button id="mode">Релизы</button><button id="ticketMode">Обращения</button></div><section id="fleet"><div class="stats"><div class="stat"><b id="total">—</b><small>ПК</small></div><div class="stat"><b id="online">—</b><small>Agent</small></div><div class="stat"><b id="services">—</b><small>Service</small></div></div>
<div class="filter"><label for="filter">Станции</label><select id="filter"><option value="all">Все</option><option value="problem">С проблемами связи</option><option value="agent">Agent недоступен</option><option value="service">Service недоступен</option></select></div><p>Найдено: <span id="matched">—</span></p><div id="rows"></div><div class="nav"><button id="prev">‹</button><small id="page">—</small><button id="next">›</button><button id="refresh">Обновить</button></div>
<section class="notice" aria-label="Мои уведомления"><strong>🔔 Мои уведомления</strong><p>Состояние ПК <span id="health">—</span></p><p>Комплектация <span id="equipment">—</span></p><p>Обращения <span id="guest">—</span></p><small>Настройка — в веб-панели F5. Это назначение, не подтверждение доставки.</small></section></section>
<section class="notice" id="releases" hidden aria-label="Релизы"><strong>Локальные релизы F5</strong><p>Версия сервера <span id="current">—</span></p><p>Пакеты на сервере <span id="versions">—</span></p><p>В процессе <span id="active">—</span></p><p>Завершено <span id="completed">—</span></p><p>Ошибки и откаты <span id="failed">—</span></p><p>Неизвестно <span id="unknown">—</span></p><small>Показаны назначения ПК текущего клуба и до пяти локальных версий. Наличие пакета не подтверждает подпись или доступность обновления в интернете.</small><p><button id="releaseRefresh">Обновить</button></p></section>
<section class="notice" id="tickets" hidden aria-label="Обращения"><strong>Гостевые обращения</strong><p>Новые <span id="fresh">—</span></p><p>Принятые <span id="accepted">—</span></p><p>Открыты 5–15 мин. <span id="attention">—</span></p><p>Открыты от 15 мин. <span id="high">—</span></p><small>Только открытые обращения текущего клуба. Для обработки используйте веб-панель.</small><p><button id="ticketRefresh">Обновить</button></p></section>
<script>
const $=id=>document.getElementById(id);let page=0,pages=1,busy=false,releaseMode=false,ticketMode=false;
function clear(){for(const id of ['total','online','services','page','matched','health','equipment','guest','current','versions','active','completed','failed','unknown','fresh','accepted','attention','high'])$(id).textContent='—';$('rows').textContent=''}
function noticeLabel(v){return v===0?'Выкл.':v===1?'Не назначены':v===2?'Вкл. для вас':'—'}
function showTicket(d){if(!d||d.error){clear();$('state').textContent=d&&d.error||'Нет данных';return}for(const k of ['fresh','accepted','attention','high'])$(k).textContent=String(d[k]??'—');$('state').textContent='Данные обновлены'}
function showRelease(d){if(!d||d.error){clear();$('state').textContent=d&&d.error||'Нет данных';return}for(const k of ['current','active','completed','failed','unknown'])$(k).textContent=String(d[k]??'—');$('versions').textContent=Array.isArray(d.versions)?d.versions.join(', ')||'Нет пакетов':'—';$('state').textContent='Данные обновлены'}
function card(r,line){
 if(busy)return;
 const old=$('pc');if(old){const same=old.previousElementSibling===line;old.remove();if(same)return}
 const box=document.createElement('section');box.id='pc';box.className='notice';line.after(box);
 box.textContent='Загрузка…';
 const query=q=>TelegramWidget.request(q).then(a=>JSON.parse(a.result));
 query('pc:'+r.id).then(d=>{
 if(!d.nonce)throw Error();
 box.innerHTML='<strong></strong><p></p><select aria-label="Действие"><option value="rgb-msi-board">Плата</option><option value="rgb-msi-dram">Память</option><option value="rgb-mouse">Мышь</option><option value="rgb-keyboard-persist">Клавиатура</option><option value="rgb-setup-ghub">G HUB · настройки по умолчанию</option><option value="update-ghub">G HUB · обновить</option></select><select aria-label="Получатели"></select><div class="nav"><input type="color" aria-label="Цвет" value="#00a0ff"><button>Далее</button></div><p></p>';
 const [title,info,op,s,c,b,n]=box.querySelectorAll('strong,p,select,input,button');
 title.textContent=r.name;
 s.add(new Option(r.name,'p'));
 if(d.group)s.add(new Option(d.group+' · '+d.count,'g'));
 s.add(new Option('Все ПК · '+d.total,'a'));
 info.textContent='Последний отчёт · SSH '+(d.ssh||'—')+' · AI '+(d.ai||'—');
 let request;
 s.onchange=op.onchange=c.oninput=()=>{request=null;s.hidden=c.hidden=['rgb-setup-ghub','update-ghub'].includes(op.value);if(s.hidden)s.value='p';b.textContent='Далее';n.textContent=''};
 b.onclick=async()=>{
 if(!request){
 request='run:'+d.nonce+':'+s.value+':'+op.value+':'+(c.hidden?'':c.value);
 n.textContent=s.selectedOptions[0].text+' · '+op.selectedOptions[0].text+(c.hidden?'':' '+c.value)+(op.value==='rgb-mouse'?'':op.value==='rgb-keyboard-persist'?' · Сохранить цвет в F5':' · Может открыться окно на ПК');
 b.textContent='Подтвердить';return}
 b.disabled=s.disabled=op.disabled=c.disabled=true;
 try{const a=await query(request);n.textContent=a.error||({queued:'В очереди',busy:'ПК занят',offline:'Нет связи','old-agent':'Обновите Agent','service-offline':'Служба недоступна'})[a.status]||a.status||'Команда недоступна'}
 catch{n.textContent='Нет ответа. Проверьте историю команд.'}
 };
 }).catch(()=>box.textContent='Нет данных');
}
function show(d){if(!d||d.error){clear();$('state').textContent=d&&d.error||'Нет данных';return}page=d.page;pages=d.pages;for(const k of ['health','equipment','guest'])$(k).textContent=noticeLabel(d.notices?.[k]);$('matched').textContent=String(d.matched);$('total').textContent=String(d.total);$('online').textContent=String(d.online);$('services').textContent=String(d.services);$('page').textContent=(page+1)+' / '+pages;$('rows').textContent='';for(const r of d.rows){const line=document.createElement(r.id?'button':'div'),name=document.createElement('span'),status=document.createElement('small');line.className='row';if(r.id)line.onclick=()=>card(r,line);name.textContent=r.name;status.textContent=(r.agent?'Agent ●':'Agent ○')+' / '+(r.service?'Service ●':'Service ○');line.appendChild(name);line.appendChild(status);$('rows').appendChild(line)}if(!d.rows.length)$('rows').textContent='Нет станций по фильтру';$('state').textContent='Данные обновлены'}
function ask(p){if(busy)return;busy=true;for(const id of ['filter','prev','next','refresh','mode','releaseRefresh','ticketMode','ticketRefresh'])$(id).disabled=true;$('state').textContent='Запрос…';TelegramWidget.request(ticketMode?'tickets':releaseMode?'releases':'fleet:'+$('filter').value+':'+p).then(a=>(ticketMode?showTicket:releaseMode?showRelease:show)(JSON.parse(a.result||'null'))).catch(()=>{clear();$('state').textContent='Нет ответа. Обновите или отправьте /panel.'}).finally(()=>{busy=false;for(const id of ['filter','prev','next','refresh','mode','releaseRefresh','ticketMode','ticketRefresh'])$(id).disabled=false})}
function navigate(mode){if(busy)return;releaseMode=mode==='releases';ticketMode=mode==='tickets';clear();$('fleet').hidden=releaseMode||ticketMode;$('releases').hidden=!releaseMode;$('tickets').hidden=!ticketMode;$('mode').textContent=releaseMode?'Парк ПК':'Релизы';$('ticketMode').textContent=ticketMode?'Парк ПК':'Обращения';ask(page)}
$('mode').addEventListener('click',()=>navigate(releaseMode?'fleet':'releases'));$('ticketMode').addEventListener('click',()=>navigate(ticketMode?'fleet':'tickets'));$('ticketRefresh').addEventListener('click',()=>ask(page));$('releaseRefresh').addEventListener('click',()=>ask(page));$('filter').addEventListener('change',()=>ask(0));$('prev').addEventListener('click',()=>ask(Math.max(0,page-1)));$('next').addEventListener('click',()=>ask(Math.min(pages-1,page+1)));$('refresh').addEventListener('click',()=>ask(page));ask(0);setInterval(()=>{if(!document.hidden&&!$('pc'))ask(page)},10000);TelegramWidget.ready();
</script>
""";
    internal static void SelfTest(){
        if(!LightingAction(CommandId.RgbKeyboardPersist,"#FF6000")||LightingAction(CommandId.RgbKeyboardPersist,"")||LightingAction(CommandId.RgbKeyboardRestore,"")||LightingAction(CommandId.RgbOpenrgbPc,"#FF6000")||!LightingAction(CommandId.RgbMsiBoth,"#00A0FF")||!LightingAction(CommandId.RgbSetupGhub,"")||!LightingAction(CommandId.UpdateGhub,"")||
           LightingAction(CommandId.RestartPc,"")||LightingAction(CommandId.RgbMouse,"")||LightingAction(CommandId.UpdateGhub,"#00A0FF"))throw new Exception("Widget lighting contract");
        var bytes=Encoding.UTF8.GetBytes(Html);using var compressed=new MemoryStream();using(var z=new ZLibStream(compressed,CompressionLevel.SmallestSize,true))z.Write(bytes);
        if(bytes.Length>32768||compressed.Length>4096||Html.Contains("fetch(")||Html.Contains("https://"))throw new InvalidOperationException("Widget HTML transport contract");
        using var sample=JsonDocument.Parse("""{"from":{"id":123},"chat":{"id":123,"type":"private"},"message_id":42,"type":{"type":"data"},"data":"fleet:0"}""");
        if(!TryQuery(sample.RootElement,out var user,out var message,out var data)||user!=123||message!=42||data!="fleet:0")throw new InvalidOperationException("Widget query validation");
        foreach(var bad in new[]{"""{"from":{"id":123},"chat":{"id":124,"type":"private"},"message_id":42,"data":"status"}""","""{"from":{"id":123},"chat":{"id":123,"type":"group"},"message_id":42,"data":"status"}""","""{"from":{"id":123},"chat":{"id":123,"type":"private"},"message_id":42,"widget_id":"1","data":"status"}"""}){using var doc=JsonDocument.Parse(bad);if(TryQuery(doc.RootElement,out _,out _,out _))throw new InvalidOperationException("Unsafe widget query");}
        var rows=Enumerable.Range(0,30).Select(i=>new Station(new string('Я',20),i%2==0,true,Guid.NewGuid().ToString("N"))).ToArray();
        using var reply=JsonDocument.Parse(Reply("fleet:99",rows));if(reply.RootElement.GetProperty("page").GetInt32()!=7||reply.RootElement.GetProperty("rows").GetArrayLength()!=2||Encoding.UTF8.GetByteCount(Reply("fleet:0",rows))>1024||!Reply("restart",rows).Contains("error"))throw new InvalidOperationException("Widget bounded read-only paging");
        using(var legacy=JsonDocument.Parse(Reply("problems:99",rows))){
            if(legacy.RootElement.GetProperty("filtered").GetInt32()!=15||legacy.RootElement.GetProperty("page").GetInt32()!=3||
                legacy.RootElement.GetProperty("rows").GetArrayLength()!=3||!Reply("problems:-1",rows).Contains("error"))throw new InvalidOperationException("Legacy problem filter");
        }
        var mixed=new[]{new Station("A",true,true),new Station("B",false,true),new Station("C",true,false),new Station("D",false,false),new Station("E",false,true),new Station("F",false,false)};
        foreach(var (query,expected,names) in new[]{("fleet:problem:0",5,"B,C,D,E"),("fleet:problem:99",5,"F"),("fleet:agent:0",4,"B,D,E,F"),("fleet:service:0",3,"C,D,F"),("fleet:all:0",6,"A,B,C,D")}){
            using var filtered=JsonDocument.Parse(Reply(query,mixed));var root=filtered.RootElement;
            if(root.GetProperty("total").GetInt32()!=6||root.GetProperty("online").GetInt32()!=2||root.GetProperty("services").GetInt32()!=3||
                root.GetProperty("matched").GetInt32()!=expected||string.Join(",",root.GetProperty("rows").EnumerateArray().Select(x=>x.GetProperty("name").GetString()))!=names)throw new InvalidOperationException("Widget diagnostic filter");
        }
        using(var empty=JsonDocument.Parse(Reply("fleet:problem:9",[mixed[0]]))){
            if(empty.RootElement.GetProperty("matched").GetInt32()!=0||empty.RootElement.GetProperty("page").GetInt32()!=0||empty.RootElement.GetProperty("rows").GetArrayLength()!=0)throw new InvalidOperationException("Widget empty filter");
        }
        foreach(var bad in new[]{"fleet:restart:0","fleet:all:-1","fleet:all:100001","fleet:all:0:1","fleet:ALL:0"})if(!Reply(bad,mixed).Contains("error"))throw new InvalidOperationException("Widget malformed filter");
        var notices=new NotificationSummary(NotificationCode(true,true),NotificationCode(true,false),NotificationCode(false,true));
        using var withNotices=JsonDocument.Parse(Reply("fleet:0",rows,notices));
        var n=withNotices.RootElement.GetProperty("notices");
        if(n.GetProperty("health").GetInt32()!=2||n.GetProperty("equipment").GetInt32()!=1||n.GetProperty("guest").GetInt32()!=0||Encoding.UTF8.GetByteCount(Reply("fleet:0",rows,notices))>1024)throw new InvalidOperationException("Widget personal notification contract");
        using(var releases=JsonDocument.Parse(ReleaseReply("1.1.0",["1.2.0","1.1.0","invalid","1.2.0"],["queued","applying","completed","failed","rolled-back","unknown"]))){
            var r=releases.RootElement;
            if(r.GetProperty("current").GetString()!="1.1.0"||r.GetProperty("versions").GetArrayLength()!=2||r.GetProperty("versions")[0].GetString()!="1.2.0"||
                r.GetProperty("active").GetInt32()!=2||r.GetProperty("completed").GetInt32()!=1||r.GetProperty("failed").GetInt32()!=2||r.GetProperty("unknown").GetInt32()!=1)throw new InvalidOperationException("Widget release summary");
        }
        Console.WriteLine("PASS: Telegram widget transport limits, private queries, bounded read-only paging and personal notification status");
    }
}
