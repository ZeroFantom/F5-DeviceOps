using System.Security.Cryptography;

// Separate, single-use wake grants; never issued or consumed by Widget callbacks.
internal sealed class TelegramWakeConfirmation {
    internal record Grant(string Code,string StationId,string Name,string RequestId,DateTimeOffset Until);
    readonly Dictionary<TelegramTicketConfirmation.Scope,Grant> grants=new();
    internal void Clear()=>grants.Clear();
    internal Grant Issue(TelegramTicketConfirmation.Scope scope,string stationId,string name,DateTimeOffset now){
        foreach(var key in grants.Where(p=>p.Value.Until<=now).Select(p=>p.Key).ToArray())grants.Remove(key);
        if(grants.Count>=100)grants.Clear();
        var grant=new Grant(Convert.ToHexString(RandomNumberGenerator.GetBytes(8)),stationId,name,Guid.NewGuid().ToString("N"),now.AddMinutes(2));
        grants[scope]=grant;return grant;
    }
    internal Grant? Take(TelegramTicketConfirmation.Scope scope,string? code,DateTimeOffset now){
        if(code==null||code.Length!=16||!code.All(Uri.IsHexDigit)||!grants.TryGetValue(scope,out var grant)||!string.Equals(code,grant.Code,StringComparison.OrdinalIgnoreCase))return null;
        grants.Remove(scope);return grant.Until>now?grant:null;
    }
    internal static string Outcome(IResult result){
        if(result is IValueHttpResult {Value:PowerControl.Operation operation})return operation.State=="packet-sent"?
            "F5: пакет Wake-on-LAN отправлен. Включение не подтверждено; проверьте /status.":
            "F5: результат отправки не подтверждён. Проверьте станцию, не повторяйте автоматически.";
        return "F5: включение отклонено сервером. Проверьте состояние и настройку Wake-on-LAN.";
    }
    internal static void SelfTest(){
        var ledger=new TelegramWakeConfirmation();var now=DateTimeOffset.UtcNow;var scope=new TelegramTicketConfirmation.Scope(1,"club",123,"account");
        var first=ledger.Issue(scope,"station","PC-1",now);
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Telegram Wake confirmation contract");}
        Assert(ledger.Take(scope with{User=456},first.Code,now)==null&&ledger.Take(scope with{Account="other"},first.Code,now)==null&&ledger.Take(scope with{Club="other"},first.Code,now)==null&&ledger.Take(scope with{Bot=2},first.Code,now)==null);
        Assert(ledger.Take(scope,first.Code,now)==first&&ledger.Take(scope,first.Code,now)==null&&Guid.TryParseExact(first.RequestId,"N",out _));
        var old=ledger.Issue(scope,"station","PC-1",now);var next=ledger.Issue(scope,"station2","PC-2",now);
        Assert(ledger.Take(scope,old.Code,now)==null&&ledger.Take(scope,next.Code,now.AddMinutes(2))==null);
        var reset=ledger.Issue(scope,"station","PC-1",now);ledger.Clear();Assert(ledger.Take(scope,reset.Code,now)==null);
        var op=new PowerControl.Operation(first.RequestId,now,"wake","telegram-chat","account","test","packet-sent");
        Assert(Outcome(Results.Ok(op)).Contains("Включение не подтверждено")&&Outcome(Results.Ok(op with{State="uncertain"})).Contains("не подтверждён")&&Outcome(Results.StatusCode(403)).Contains("отклонено"));
        Console.WriteLine("PASS: Telegram wake confirmation, scope, expiry, replay and honest outcome");
    }
}
