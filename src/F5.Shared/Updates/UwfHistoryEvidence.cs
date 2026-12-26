using System.Globalization;
namespace F5.Shared;

/// <summary>Пассивная корреляция событий UWF, не текущая конфигурация фильтра или отдельных томов.</summary>
public sealed record UwfHistoryEvidence(string State,string BootId,DateTimeOffset ObservedAt,DateTimeOffset? BootAt=null,DateTimeOffset? TransitionAt=null)
{
    /// <summary>Положительное предупреждение о защите; отсутствие предупреждения не разрешает запись.</summary>
    public bool Blocks()=>State is "likely-protected" or "transition-pending" or "conflict";
    /// <summary>Сверяет свежесть с независимо прочитанным контекстом загрузки.</summary>
    public bool Valid(UpdatePersistenceContext? context,DateTimeOffset now)=>
        context is {} c&&c.Valid()&&c.BootId==BootId&&ObservedAt>=now.AddMinutes(-3)&&ObservedAt<=now.AddMinutes(1)&&
        (State is "unknown" or "conflict"?BootAt==null&&TransitionAt==null:
         (State is "likely-unprotected" or "likely-protected" or "transition-pending")&&BootAt is {} b&&TransitionAt is {} t&&
         b<=ObservedAt&&t<=ObservedAt&&b>=ObservedAt.AddDays(-7)&&
         (State=="transition-pending"?t>=b:t<b&&(State=="likely-protected"?t>=ObservedAt.AddDays(-7):b-t<=TimeSpan.FromMinutes(15))));
    /// <summary>Передаёт только классификацию, идентификатор загрузки и время; без текста событий и путей.</summary>
    public string Header()=>string.Join("|",State,BootId,ObservedAt.ToUnixTimeMilliseconds(),BootAt?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)??"",TransitionAt?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)??"");
    /// <summary>Разбирает ограниченное значение транспортного заголовка.</summary>
    public static UwfHistoryEvidence? Parse(string? raw,UpdatePersistenceContext? context,DateTimeOffset now){
        if(raw is not {Length:>0 and <=180})return null;
        var p=raw.Split('|');if(p.Length!=5)return null;
        DateTimeOffset? Read(string s)=>long.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var n)&&n>=0&&n<=253402300799999?DateTimeOffset.FromUnixTimeMilliseconds(n):null;
        var at=Read(p[2]);var boot=Read(p[3]);var transition=Read(p[4]);
        if(at==null||p[3].Length>0&&boot==null||p[4].Length>0&&transition==null)return null;
        var value=new UwfHistoryEvidence(p[0],p[1],at.Value,boot,transition);
        return value.Valid(context,now)?value:null;
    }
}

/// <summary>Чистая классификация пассивно прочитанных событий, без управления UWF.</summary>
public static class UwfHistoryRules
{
    /// <summary>Минимальные метаданные события из заранее выбранного канала и провайдера.</summary>
    public sealed record Entry(long RecordId,DateTimeOffset At,int Id,int Level);
    /// <summary>Коррелирует последнее намерение 1001/1002 с двумя границами загрузки; ошибки и конкурирующие переходы не разрешают запись.</summary>
    public static UwfHistoryEvidence Evaluate(UpdatePersistenceContext context,DateTimeOffset now,DateTimeOffset bootEstimate,
        IReadOnlyList<Entry> system,IReadOnlyList<Entry> operational,IReadOnlyList<Entry> admin,bool complete)
    {
        UwfHistoryEvidence Unknown()=>new("unknown",context.BootId,now);
        UwfHistoryEvidence Conflict()=>new("conflict",context.BootId,now);
        if(!context.Valid()||!complete||system.Count>128||operational.Count>128||admin.Count>128)return Unknown();
        static bool Ordered(IReadOnlyList<Entry> rows,DateTimeOffset now){
            if(rows.Any(x=>x.RecordId<=0||x.At>now||x.At<now.AddDays(-7)))return false;
            for(var i=1;i<rows.Count;i++)if(rows[i].RecordId<=rows[i-1].RecordId||rows[i].At<rows[i-1].At)return false;
            return true;
        }
        if(!Ordered(system,now)||!Ordered(operational,now)||!Ordered(admin,now))return Conflict();
        var boots=system.Where(x=>x.Id==12).ToArray();
        if(boots.Length<2)return Unknown();
        var previous=boots[^2];var boot=boots[^1];
        if(boot.At<=previous.At||Math.Abs((boot.At-bootEstimate).TotalSeconds)>120)return Unknown();
        var recent=operational.Where(x=>x.At>=boots[0].At).ToArray();
        if(!recent.Any(x=>x.Id is 1001 or 1002 or 1026 or 1028))return Unknown();
        if(recent.Any(x=>x.At==boot.At&&x.Id is 1001 or 1002 or 1026 or 1028))return Conflict();
        var pending=recent.Where(x=>x.At>boot.At&&x.Id is 1001 or 1002 or 1026 or 1028).ToArray();
        if(pending.Length>0)return new("transition-pending",context.BootId,now,boot.At,pending[^1].At);
        var transition=recent.LastOrDefault(x=>x.At<boot.At&&x.Id is 1001 or 1002);
        if(transition==null)return Unknown();
        var next=boots.FirstOrDefault(b=>b.At>transition.At);
        var prior=boots.LastOrDefault(b=>b.At<transition.At);
        if(next==null||prior==null||next.At-transition.At>TimeSpan.FromMinutes(15))return Unknown();
        if(recent.Count(x=>x.At>=prior.At&&x.At<=next.At&&x.Id is 1001 or 1002)!=1)return Conflict();
        if(recent.Any(x=>x.At==next.At&&x.Id is 1026 or 1028)||
           system.Any(x=>x.Id==104&&x.At>=prior.At||x.Id==1&&x.At>=transition.At)||
           admin.Any(x=>x.At>=transition.At&&x.Level is 1 or 2)||
           recent.Any(x=>x.At>=transition.At&&x.Level is 1 or 2))return Conflict();
        // A protective intent may be carried forward conservatively. Never carry a
        // positive unprotected inference into a subsequent, otherwise ordinary boot.
        if(transition.Id==1002&&next.RecordId!=boot.RecordId)return Unknown();
        return new(transition.Id==1001?"likely-protected":"likely-unprotected",context.BootId,now,boot.At,transition.At);
    }
    /// <summary>Проверяет последовательности включения/выключения, неоднозначность, ошибки и смену загрузки.</summary>
    public static void SelfTest(){
        var now=new DateTimeOffset(2026,1,1,7,30,0,TimeSpan.Zero);
        var ctx=new UpdatePersistenceContext(Guid.NewGuid().ToString("N"),["C:","E:"]);
        var start=new Entry(1,now.AddHours(-2),12,4);var request=new Entry(7,now.AddMinutes(-16).AddSeconds(-10),1002,4);
        var boot=new Entry(2,request.At.AddSeconds(47),12,4);
        var later=new Entry(10,boot.At.AddMinutes(5),1001,4);
        var boot2=new Entry(3,later.At.AddSeconds(53),12,4);var boot3=new Entry(4,boot2.At.AddMinutes(3),12,4);
        UwfHistoryEvidence Eval(Entry[] sys,Entry[] op,Entry[]? errors=null,bool complete=true,DateTimeOffset? estimated=null)=>
            Evaluate(ctx,now,estimated??sys.Last(x=>x.Id==12).At,sys,op,errors??[],complete);
        var thaw=Eval([start,boot],[request]);var frozen=Eval([start,boot,boot2],[request,later]);
        if(thaw.State!="likely-unprotected"||thaw.Blocks()||!thaw.Valid(ctx,now)||frozen.State!="likely-protected"||!frozen.Blocks()||
           Eval([start,boot,boot2,boot3],[request,later,new(11,boot3.At.AddSeconds(-53),1013,4)]).State!="likely-protected"||
           Eval([start,boot,boot2],[request]).State!="unknown"||
           Eval([start,boot],[request,later]).State!="transition-pending"||
           Eval([start,boot],[request,later with{At=boot.At}]).State!="conflict"||
           Eval([start,boot],[request,later with{At=request.At.AddSeconds(1)}]).State!="conflict"||
           Eval([start,boot],[request],errors:[new(1,request.At,99,2)]).State!="conflict"||
           Eval([start,boot],[request],complete:false).State!="unknown"||
           Eval([start,boot],[request],estimated:boot.At.AddMinutes(5)).State!="unknown"||
           Eval([start,boot],[request with{At=boot.At.AddMinutes(-30)}]).State!="unknown"||
           Eval([start,boot,new(3,boot.At.AddSeconds(1),104,4)],[request]).State!="conflict"||
           Eval([start,boot,new(3,boot.At.AddSeconds(-1),1,4)],[request]).State!="conflict"||
           UwfHistoryEvidence.Parse(thaw.Header(),ctx,now)?.State!="likely-unprotected"||
           UwfHistoryEvidence.Parse(thaw.Header(),ctx with{BootId=Guid.NewGuid().ToString("N")},now)!=null||
           UwfHistoryEvidence.Parse(thaw.Header(),ctx,now.AddMinutes(4))!=null)
            throw new InvalidOperationException("UWF event history classification");
    }
}
