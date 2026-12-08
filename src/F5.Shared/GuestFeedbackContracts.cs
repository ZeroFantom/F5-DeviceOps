using System.Globalization;
using System.Text.RegularExpressions;
namespace F5.Shared;
public sealed record GuestIdeaRequest(string Text,bool Confirmed);
public sealed record GuestIdeaReceipt(string Id);
public sealed record GuestBonusRequest(string Status,string Kind,decimal? Amount=null,decimal? HourlyRate=null,int? Minutes=null);
public sealed record GuestBonusRule(string Status,string Kind,string Basis,decimal Value,string Source);
public sealed record GuestBonusResult(bool Available,decimal? Bonuses,string Message);
public static class GuestBonusCalculator {
    public static bool Kind(string? x)=>x is "session" or "compensation" or "period" or "topup" or "birthday";
    static bool Text(string? s,int max)=>s!=null&&s.Length>=1&&s.Length<=max&&s.Trim()==s&&!s.Any(char.IsControl);
    public static bool Valid(GuestBonusRule r)=>r!=null&&Text(r.Status,50)&&Kind(r.Kind)&&Text(r.Source,250)&&r.Value>=0&&((r.Basis=="percent"&&r.Value<=100)||(r.Basis=="fixed"&&r.Value<=1000000));
    public static GuestBonusResult Calculate(GuestBonusRequest q,GuestBonusRule[] rules){
        GuestBonusResult No(string why)=>new(false,null,why);
        if(q==null||!Text(q.Status,50)||!Kind(q.Kind))return No("Укажите статус гостя и причину начисления.");
        var rule=rules.Where(r=>Valid(r)&&r.Kind==q.Kind&&r.Status.Equals(q.Status,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(rule.Length!=1)return No("Нет подтверждённого правила для этого статуса и причины. Уточните условия у администратора.");
        var r=rule[0];
        if(q.Amount is <0 or >10000000||q.HourlyRate is <0 or >100000||q.Minutes is <1 or >525600)return No("Проверьте сумму, тариф и длительность.");
        if(q.Amount!=null&&(q.HourlyRate!=null||q.Minutes!=null)||q.HourlyRate.HasValue!=q.Minutes.HasValue)return No("Укажите либо фактическую подходящую сумму, либо тариф за час и минуты.");
        if(r.Basis=="fixed")return new(true,r.Value,$"Расчёт: {r.Value:0.##} бонусов (фиксированное начисление). Источник: {r.Source}. Это оценка, не начисление.");
        decimal? amount=q.Amount;
        if(amount==null&&q.HourlyRate is {} rate&&q.Minutes is {} minutes)amount=rate*minutes/60m;
        if(amount==null||amount>10000000)return No("Укажите фактическую сумму, на которую начисляются бонусы, или постоянный тариф за час и длительность.");
        var result=decimal.Round(amount.Value*r.Value/100m,2,MidpointRounding.AwayFromZero);
        return new(true,result,$"Расчёт: {amount.Value:0.##} × {r.Value:0.##}% = {result:0.##} бонусов. Источник: {r.Source}. Это оценка; фактическое округление и начисление проверяет администратор.");
    }
    public static bool IsQuestion(string q)=>q.Contains("бонус",StringComparison.OrdinalIgnoreCase)||q.Contains("кешб",StringComparison.OrdinalIgnoreCase)||q.Contains("кэшб",StringComparison.OrdinalIgnoreCase)||q.Contains("компенсац",StringComparison.OrdinalIgnoreCase);
    public const string Help="Для расчёта напишите: Бонусы: статус; сессия; 500 (сумма в рублях). Или: Бонусы: статус; компенсация; 200/час; 45 мин. Причины: сессия, компенсация, период, пополнение, день рождения. Для периода используйте фактическую общую сумму подходящих расходов. Не указывайте имя или телефон.";
    public static GuestBonusRequest? Parse(string q){
        if(q.Length>240||!q.StartsWith("Бонусы:",StringComparison.OrdinalIgnoreCase))return null;
        var p=q[7..].Split(';',StringSplitOptions.TrimEntries);if(p.Length<2||p.Length>4||!Text(p[0],50))return null;
        var kind=p[1].ToLowerInvariant() switch{"сессия"=>"session","компенсация"=>"compensation","период"=>"period","пополнение"=>"topup","день рождения"=>"birthday",_=>null};if(kind==null)return null;
        bool Num(string s,out decimal d)=>decimal.TryParse(s.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out d);
        if(p.Length==2)return new(p[0],kind);
        if(p.Length==3&&Num(p[2],out var amount))return new(p[0],kind,amount);
        if(p.Length==4&&p[2].EndsWith("/час")&&p[3].EndsWith("мин")&&Num(p[2][..^4].Trim(),out var rate)&&int.TryParse(p[3][..^3].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var minutes))return new(p[0],kind,null,rate,minutes);
        return null;
    }
    public static void SelfTest(){
        var rules=new[]{new GuestBonusRule("TEST","session","percent",10,"Synthetic test only"),new GuestBonusRule("TEST","compensation","percent",100,"Synthetic test only"),new GuestBonusRule("TEST","birthday","fixed",50,"Synthetic test only")};
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest bonus contract failed");}
        Assert(Calculate(Parse("Бонусы: TEST; сессия; 500")!,rules).Bonuses==50);
        Assert(Calculate(Parse("Бонусы: TEST; компенсация; 200/час; 45 мин")!,rules).Bonuses==150);
        Assert(Calculate(new("TEST","birthday"),rules).Bonuses==50);
        Assert(!Calculate(new("Unknown","session",500),rules).Available&&!Calculate(new("TEST","session",500,100,30),rules).Available&&!Calculate(new("TEST","session",-1),rules).Available);
        Assert(!Calculate(new("TEST","session",500),[]).Available&&Parse("Бонусы: TEST; сессия; xyz")==null);
        Console.WriteLine("PASS: configured bonus calculator, decimal arithmetic, missing rule rejection and explicit inputs");
    }
}
