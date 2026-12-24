using System.Security.Cryptography;

// In-memory grants owned by the single Telegram polling loop. Never used by widget queries.
internal sealed class TelegramTicketConfirmation {
    internal record Scope(long Bot,string Club,long User,string Account);
    internal record Grant(string Ticket,string Expected,string Next,DateTimeOffset Until);
    readonly Dictionary<(Scope Scope,string Code),Grant> grants=new();
    internal void Clear()=>grants.Clear();
    internal string Issue(Scope scope,GuestTickets.ChatTicket[] rows,DateTimeOffset now){
        foreach(var key in grants.Where(p=>p.Value.Until<=now||p.Key.Scope==scope).Select(p=>p.Key).ToArray())grants.Remove(key);
        if(grants.Count>=500)grants.Clear();
        var lines=new List<string>{"F5 · Открытые обращения"};
        foreach(var row in rows.Take(5)){
            if(row.Status is not ("new" or "accepted")||!Guid.TryParseExact(row.Id,"N",out _))continue;
            var next=row.Status=="new"?"accepted":"closed";
            var code=Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
            grants.Add((scope,code),new(row.Id,row.Status,next,now.AddMinutes(2)));
            lines.Add(row.Station+" · "+row.Category+" · "+(row.Status=="new"?"новое":"принято"));
            lines.Add((next=="accepted"?"Принять: ":"Закрыть: ")+"/ticket_confirm "+code);
        }
        if(lines.Count==1)lines.Add("Нет открытых обращений.");
        else lines.Add("Показано до 5 обращений. Для подтверждения отправьте команду целиком. Код одноразовый, действует 2 минуты. Новый список отменяет прежние коды.");
        return string.Join("\n",lines);
    }
    internal Grant? Take(Scope scope,string? code,DateTimeOffset now){
        if(code==null||code.Length!=16||!code.All(Uri.IsHexDigit))return null;
        return grants.Remove((scope,code.ToUpperInvariant()),out var grant)&&grant.Until>now?grant:null;
    }
    internal static string? Code(string? raw){
        var parts=(raw??"").Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        return parts.Length==2?parts[1]:null;
    }
    internal static void SelfTest(){
        var now=DateTimeOffset.UtcNow;var scope=new Scope(1,"club",123,"account");
        var other=scope with{User=456};var row=new GuestTickets.ChatTicket(Guid.NewGuid().ToString("N"),"PC-1","audio","new");
        var ledger=new TelegramTicketConfirmation();
        string Issue()=>ledger.Issue(scope,[row],now).Split("/ticket_confirm ",StringSplitOptions.None)[1].Split('\n')[0];
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Telegram ticket confirmation contract");}
        var first=Issue();Assert(ledger.Take(other,first,now)==null&&ledger.Take(scope with{Account="other"},first,now)==null&&ledger.Take(scope with{Club="other"},first,now)==null&&ledger.Take(scope with{Bot=2},first,now)==null);
        var grant=ledger.Take(scope,first,now);Assert(grant?.Ticket==row.Id&&grant.Expected=="new"&&grant.Next=="accepted"&&ledger.Take(scope,first,now)==null);
        var old=Issue();var next=Issue();Assert(ledger.Take(scope,old,now)==null&&ledger.Take(scope,next,now.AddMinutes(2))==null);
        var reset=Issue();ledger.Clear();Assert(ledger.Take(scope,reset,now)==null);
        Assert(Code("/ticket_confirm AABB")== "AABB"&&Code("/ticket_confirm AABB extra")==null);
        Console.WriteLine("PASS: ticket confirmation scope, expiry, replacement and replay rejection");
    }
}
