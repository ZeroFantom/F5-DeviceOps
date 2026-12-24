using System.Globalization;
namespace F5.Shared;
/// <summary>Вычисляет уровень гостя и долю оплаты бонусами по правилам клуба.</summary>
public static class F5Loyalty {
    /// <summary>Уровень программы лояльности, процент и минимальное число часов.</summary>
    public sealed record Tier(string Name,int Percent,int Hours);
    /// <summary>Возвращает ступени лояльности по возрастанию порога игрового времени.</summary>
    public static Tier[] Tiers()=>[new("Стандарт",2,0),new("Бронза",4,100),new("Серебро",6,200),new("Золото",8,300),new("Платина",10,400)];
    static int Index(string? status)=>Array.FindIndex(Tiers(),t=>t.Name.Equals(status,StringComparison.OrdinalIgnoreCase));
    /// <summary>Находит уровень по отображаемому названию без учёта регистра.</summary>
    public static Tier? Find(string? status){var i=Index(status);return i<0?null:Tiers()[i];}
    /// <summary>Рассчитывает статус за квартал и ограничивает понижение в конце периода одной ступенью.</summary>
    public static Tier? Quarter(string status,int hours,bool end){
        var old=Index(status);if(old<0||hours<0||hours>2232)return null;
        var tiers=Tiers();var earned=Array.FindLastIndex(tiers,t=>hours>=t.Hours);
        return tiers[end?Math.Max(old-1,earned):Math.Max(old,earned)];
    }
    /// <summary>Возвращает первый день квартала, следующего за указанной датой.</summary>
    public static DateOnly NextQuarter(DateOnly date)=>new DateOnly(date.Year,((date.Month-1)/3)*3+1,1).AddMonths(3);
    static decimal Round(decimal x)=>decimal.Round(x,0,MidpointRounding.AwayFromZero);
    static GuestBonusResult No(string s)=>new(false,null,s);
    static string F(decimal n)=>n.ToString("0.##",CultureInfo.GetCultureInfo("ru-RU"));
    /// <summary>Доля суммы покупки, которую можно оплатить бонусами.</summary>
    public const decimal MaxBonusShare=0.5m;
    // Quote a prospective payment. Do not reject or alter historical transactions.
    /// <summary>Вычисляет предельную сумму списания бонусов для этой оплаты.</summary>
    public static decimal MaxBonusPayment(decimal total,decimal balance,bool registered)=>registered?Math.Min(balance,decimal.Floor(total*MaxBonusShare*100m)/100m):0m;
    /// <summary>Проверяет данные запроса гостя и формирует расчёт с пояснением.</summary>
    public static GuestBonusResult Calculate(GuestBonusRequest q){
        if(q.Kind=="payment"){
            if(q.Amount is not {} total||total<=0||total>10000000||q.PaidBonuses is not {} balance||balance<0||balance>10000000||q.FullRegistration==null)return No("Укажите стоимость сессии, доступный баланс бонусов и тип регистрации.");
            var max=MaxBonusPayment(total,balance,q.FullRegistration==true);
            return new(true,null,"Стоимость сессии: "+F(total)+" ₽. Максимальная оплата бонусами: "+F(max)+". Минимальная оплата рублями: "+F(total-max)+" ₽. Лимит — 50% стоимости всей сессии, с учётом доступного баланса; без полной регистрации бонусы недоступны. Это расчёт, не списание.");
        }
        var tier=Find(q.Status);
        if(q.Kind=="registration"||q.Kind=="birthday")return new(true,500,"500 бонусов; использовать можно после полной регистрации. Это условия программы, не подтверждение начисления на аккаунт.");
        if(q.Kind=="loyalty")return new(true,null,"Стандарт 2% (от 0 ч), Бронза 4% (от 100 ч), Серебро 6% (от 200 ч), Золото 8% (от 300 ч), Платина 10% (от 400 ч). Часы за календарный квартал; на его границе статус может снизиться не более чем на один уровень. Бонусами оплачивается до 50% стоимости сессии, в том числе при покупке пакета; использовать бонусы можно только после полной регистрации. Скидка мобильного бронирования по официальному сайту: 20%; проверьте условия и итоговую стоимость перед покупкой: https://f5center.com/appF5. Для возврата укажите реально оплаченные суммы и фактическую почасовую стоимость.");
        if(q.Kind=="quarter"){
            if(q.QuarterHours is not {} hours||Quarter(q.Status,hours,q.QuarterEnd==true) is not {} next)return No("Укажите текущий статус и часы за квартал.");
            return new(true,null,"Расчётный статус: "+next.Name+" ("+next.Percent+"%). "+(q.QuarterEnd==true?"На границе квартала.":"До конца квартала по указанным часам.")+" Фактический статус проверьте в личном кабинете.");
        }
        if(q.Kind=="refund"){
            if(q.PaidRubles is not {} rub||q.PaidBonuses is not {} bonus||rub<0||bonus<0||rub>10000000||bonus>10000000||rub+bonus<=0||q.HourlyRate is not {} rate||rate<=0||rate>100000||q.Minutes is not {} min||min<0||min>1440||tier==null)return No("Укажите статус, оплаченные рубли и бонусы, тариф за час и минуты.");
            var used=Math.Min(rub+bonus,rate*min/60m);var spentRub=Math.Min(rub,used);var spentBonus=used-spentRub;
            var refundRub=rub-spentRub;var refundBonus=bonus-spentBonus;var possible=Round(spentRub*tier.Percent/100m);
            var cashback=possible;
            var msg="Стоимость использованного времени: "+F(used)+"; потрачено рублей: "+F(spentRub)+"; возврат на баланс: около "+F(Round(refundRub))+" ₽ и "+F(Round(refundBonus))+" бонусов. ";
            if(bonus>(rub+bonus)*MaxBonusShare)msg+="Исходная оплата превышает лимит 50% бонусами; проверьте лог. ";
            msg+="Расчётный кэшбэк за потраченные рубли: "+F(cashback)+" бонусов (при соблюдении условий начисления и минимальной длительности).";
            return new(true,cashback,msg+" Округление до целых предварительное; сверить с логом LANGAME.",Round(refundRub),Round(refundBonus),false);
        }
        if(q.Kind=="compensation"){
            if(q.FullRegistration!=true)return No("Обычная компенсация требует полной регистрации. Массовое ЧП рассматривает администрация отдельно.");
            return No("Компенсация выдаётся бонусами. Размер согласовывает администратор; универсальной ставки в предоставленных условиях нет.");
        }
        if(q.Kind is "session" or "period"){
            if(tier==null)return No("Укажите один из пяти статусов.");
            if(q.Amount is not {} amount||amount<0||amount>10000000||q.PaidBonuses is <0 or >10000000||q.Minutes is not {} m||m<=0||m>525600)return No("Укажите фактически потраченные рубли и длительность. Оплаченные бонусами суммы не включайте в базу кэшбэка.");
            var value=Round(amount*tier.Percent/100m);
            return new(true,value,"Предварительный кэшбэк: "+F(amount)+" × "+tier.Percent+"% ≈ "+F(value)+" бонусов. Только с фактически потраченных рублей, в том числе при смешанной оплате; минимальный интервал начисления и округление нужно сверить с LANGAME.");
        }
        return No("Нет подтверждённого правила для этого начисления.");
    }
    /// <summary>Проверяет границы кварталов, переходы между уровнями и расчёт бонусов.</summary>
    public static void SelfTest(){
        void Assert(bool b){if(!b)throw new InvalidOperationException("F5 loyalty contract failed");}
        Assert(Tiers().Select(t=>t.Percent).SequenceEqual(new[]{2,4,6,8,10}));
        Assert(MaxBonusPayment(550,1000,true)==275&&MaxBonusPayment(550,100,true)==100&&MaxBonusPayment(550,1000,false)==0);
        Assert(MaxBonusPayment(101.01m,1000,true)==50.50m);
        Assert(Calculate(new("Золото","payment",Amount:550,PaidBonuses:1000,FullRegistration:true)).Available);
        Assert(!Calculate(new("Золото","payment",Amount:550,PaidBonuses:1000)).Available);
        Assert(Calculate(new("Золото","refund",HourlyRate:100,Minutes:60,PaidRubles:100,PaidBonuses:200)).Message.Contains("превышает лимит"));
        Assert(Quarter("Золото",20,true)?.Name=="Серебро"&&Quarter("Золото",20,false)?.Name=="Золото"&&Quarter("Бронза",400,false)?.Name=="Платина");
        Assert(NextQuarter(new DateOnly(2026,12,8))==new DateOnly(2027,1,1));
        var x=Calculate(new("Золото","refund",HourlyRate:100,Minutes:58,PaidRubles:150,PaidBonuses:120));
        Assert(x.RefundRubles==53&&x.RefundBonuses==120&&x.Bonuses==8&&!x.NeedsReview);
        var y=Calculate(new("Золото","refund",HourlyRate:100,Minutes:120,PaidRubles:275,PaidBonuses:275));
        Assert(y.RefundRubles==75&&y.RefundBonuses==275);
        var z=Calculate(new("Золото","refund",HourlyRate:100,Minutes:360,PaidRubles:275,PaidBonuses:275));
        Assert(z.RefundRubles==0&&z.RefundBonuses==0);
        Assert(Calculate(new("Золото","session",Amount:100,Minutes:60,PaidBonuses:0)).Bonuses==8);
        Assert(Calculate(new("Золото","session",Amount:100,Minutes:60,PaidBonuses:100)).Bonuses==8);
        Assert(Calculate(new("Золото","refund",HourlyRate:100,Minutes:120,PaidRubles:150,PaidBonuses:120)).Bonuses==12);
        Assert(Calculate(new("Золото","birthday")).Bonuses==500&&!Calculate(new("Золото","compensation",FullRegistration:false)).Available);
        Console.WriteLine("PASS: F5 loyalty thresholds, quarter transition, refund split, mixed payment cashback and registration");
    }
}
