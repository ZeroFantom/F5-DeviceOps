using System.Globalization;
using System.Text.RegularExpressions;
namespace F5.Shared;
/// <summary>Идея гостя с признаком подтверждения отправки в клуб.</summary>
public sealed record GuestIdeaRequest(string Text,bool Confirmed);
/// <summary>Идентификатор принятого предложения для дальнейшего обращения.</summary>
public sealed record GuestIdeaReceipt(string Id);
/// <summary>Параметры запроса о бонусах или стоимости сеанса. Состав полей зависит от вида расчёта.</summary>
public sealed record GuestBonusRequest(string Status,string Kind,decimal? Amount=null,decimal? HourlyRate=null,int? Minutes=null,decimal? PaidRubles=null,decimal? PaidBonuses=null,bool? FullRegistration=null,int? QuarterHours=null,bool? QuarterEnd=null,string? Club=null,string? Zone=null,string? DayType=null);
/// <summary>Условия фиксированного или процентного начисления с указанием источника правила.</summary>
public sealed record GuestBonusRule(string Status,string Kind,string Basis,decimal Value,string Source);
/// <summary>Результат предварительного расчёта с пояснением и признаком необходимости ручной проверки.</summary>
public sealed record GuestBonusResult(bool Available,decimal? Bonuses,string Message,decimal? RefundRubles=null,decimal? RefundBonuses=null,bool NeedsReview=false);
/// <summary>Разбирает вопросы о тарифах и оценивает бонусы без изменения баланса гостя.</summary>
public static class GuestBonusCalculator {
    /// <summary>Проверяет, поддерживается ли основание для начисления в таблице правил.</summary>
    public static bool Kind(string? x)=>x is "session" or "compensation" or "period" or "topup" or "birthday";
    /// <summary>Проверяет длину текста и исключает управляющие символы и пробелы по краям.</summary>
    static bool Text(string? s,int max)=>s!=null&&s.Length>=1&&s.Length<=max&&s.Trim()==s&&!s.Any(char.IsControl);
    /// <summary>Проверяет статус, источник правила и допустимый диапазон ставки для указанной базы начисления.</summary>
    public static bool Valid(GuestBonusRule r)=>r!=null&&Text(r.Status,50)&&Kind(r.Kind)&&Text(r.Source,250)&&r.Value>=0&&((r.Basis=="percent"&&r.Value<=100)||(r.Basis=="fixed"&&r.Value<=1000000));
    /// <summary>Применяет единственное подходящее правило. При неоднозначности или нехватке данных возвращает причину отказа.</summary>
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
    /// <summary>Выявляет вопросы о тарифах и программе лояльности по ключевым словам.</summary>
    public static bool IsQuestion(string q)=>q.Contains("бонус",StringComparison.OrdinalIgnoreCase)||q.Contains("кешб",StringComparison.OrdinalIgnoreCase)||q.Contains("кэшб",StringComparison.OrdinalIgnoreCase)||q.Contains("компенсац",StringComparison.OrdinalIgnoreCase)||q.Contains("возврат",StringComparison.OrdinalIgnoreCase)||q.Contains("лояльност",StringComparison.OrdinalIgnoreCase)||q.Contains("статус гостя",StringComparison.OrdinalIgnoreCase)||q.Contains("тариф",StringComparison.OrdinalIgnoreCase)||q.Equals("Сколько стоит час?",StringComparison.OrdinalIgnoreCase);
    /// <summary>Примеры допустимого формата запросов о цене, возврате и бонусах.</summary>
    public const string Help="Бонусы: Золото; возврат; 150; 120; 100; 58 (рубли, бонусы, тариф за час, минуты). Бонусы: Золото; сессия; 500; 60 (фактически потраченные рубли, минуты; бонусы в сумму не включать). Бонусы: Золото; квартал; 280; конец. Бонусы: Золото; оплата; 550; 1000; полная (стоимость сессии, баланс бонусов, тип регистрации). Бонусы: Золото; день рождения. Бонусы: лояльность. Тарифы — цены этого ПК сейчас. Тарифы: 120 — стоимость 120 минут на этом ПК с текущего момента. Тарифы: Выхино; Premium; будни — сравнение другого зала. Не указывайте личные данные.";
    /// <summary>Разбирает короткий запрос на русском языке и возвращает null при неподдерживаемом формате.</summary>
    public static GuestBonusRequest? Parse(string q){
        if(q.Length>240)return null;
        if(q.Equals("Тарифы",StringComparison.OrdinalIgnoreCase)||q.Equals("Мой тариф",StringComparison.OrdinalIgnoreCase)||q.Equals("Сколько стоит час?",StringComparison.OrdinalIgnoreCase))return new("","tariff",DayType:"now");
        if(q.StartsWith("Тарифы:",StringComparison.OrdinalIgnoreCase)){var parts=q[7..].Split(';',StringSplitOptions.TrimEntries);if(parts.Length==1&&int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out var quoteMinutes)&&quoteMinutes is >=1 and <=1440)return new("","hourly-quote",Minutes:quoteMinutes,DayType:"now");return parts.Length==3?new("","tariff",Club:parts[0],Zone:parts[1],DayType:parts[2]):null;}
        if(!q.StartsWith("Бонусы:",StringComparison.OrdinalIgnoreCase))return null;
        var p=q[7..].Split(';',StringSplitOptions.TrimEntries);if(p.Length==1&&p[0].Equals("лояльность",StringComparison.OrdinalIgnoreCase))return new("","loyalty");if(p.Length<2||p.Length>6||!Text(p[0],50))return null;
        bool Dec(string s,out decimal d)=>decimal.TryParse(s.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out d);
        bool Int(string s,out int i)=>int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out i);
        var mode=p[1].ToLowerInvariant();
        if(mode=="оплата"&&p.Length==5&&Dec(p[2],out var total)&&Dec(p[3],out var balance)&&(p[4] is "полная" or "неполная"))return new(p[0],"payment",Amount:total,PaidBonuses:balance,FullRegistration:p[4]=="полная");
        if(mode=="возврат"&&p.Length==6&&Dec(p[2],out var rub)&&Dec(p[3],out var bonus)&&Dec(p[4],out var hourly)&&Int(p[5],out var mins))return new(p[0],"refund",HourlyRate:hourly,Minutes:mins,PaidRubles:rub,PaidBonuses:bonus);
        if(mode=="квартал"&&p.Length==4&&Int(p[2],out var hours)&&(p[3] is "конец" or "сейчас"))return new(p[0],"quarter",QuarterHours:hours,QuarterEnd:p[3]=="конец");
        if(mode=="регистрация"&&p.Length==2)return new(p[0],"registration");
        if((mode is "сессия" or "период")&&p.Length==4&&Dec(p[2],out var money)&&Int(p[3],out var duration))return new(p[0],mode=="сессия"?"session":"period",Amount:money,Minutes:duration,PaidBonuses:0);
        if(mode=="компенсация"&&p.Length==3&&(p[2] is "полная" or "неполная"))return new(p[0],"compensation",FullRegistration:p[2]=="полная");
        if(p.Length>4)return null;
        var kind=p[1].ToLowerInvariant() switch{"сессия"=>"session","компенсация"=>"compensation","период"=>"period","пополнение"=>"topup","день рождения"=>"birthday",_=>null};if(kind==null)return null;
        bool Num(string s,out decimal d)=>decimal.TryParse(s.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out d);
        if(p.Length==2)return new(p[0],kind);
        if(p.Length==3&&Num(p[2],out var amount))return new(p[0],kind,amount);
        if(p.Length==4&&p[2].EndsWith("/час")&&p[3].EndsWith("мин")&&Num(p[2][..^4].Trim(),out var rate)&&int.TryParse(p[3][..^3].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var minutes))return new(p[0],kind,null,rate,minutes);
        return null;
    }
    /// <summary>Проверяет расчёт по правилам и обработку некорректных запросов.</summary>
    public static void SelfTest(){
        var rules=new[]{new GuestBonusRule("TEST","session","percent",10,"Synthetic test only"),new GuestBonusRule("TEST","compensation","percent",100,"Synthetic test only"),new GuestBonusRule("TEST","birthday","fixed",50,"Synthetic test only")};
        void Assert(bool ok){if(!ok)throw new InvalidOperationException("Guest bonus contract failed");}
        Assert(Calculate(Parse("Бонусы: TEST; сессия; 500")!,rules).Bonuses==50);
        Assert(Calculate(Parse("Бонусы: TEST; компенсация; 200/час; 45 мин")!,rules).Bonuses==150);
        Assert(Calculate(new("TEST","birthday"),rules).Bonuses==50);
        Assert(!Calculate(new("Unknown","session",500),rules).Available&&!Calculate(new("TEST","session",500,100,30),rules).Available&&!Calculate(new("TEST","session",-1),rules).Available);
        Assert(!Calculate(new("TEST","session",500),[]).Available&&Parse("Бонусы: TEST; сессия; xyz")==null);
        Assert(Parse("Тарифы")?.Kind=="tariff"&&Parse("Тарифы: 120")?.Minutes==120&&Parse("Тарифы: Выхино; Premium; будни")?.Zone=="Premium");
        Console.WriteLine("PASS: configured bonus calculator, decimal arithmetic, missing rule rejection and explicit inputs");
    }
}
