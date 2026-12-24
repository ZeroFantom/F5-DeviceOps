namespace F5.Shared;

/// <summary>Ограничивает частоту повторной доставки результата независимо от heartbeat; не запускает задание повторно.</summary>
public sealed class ResultRetry {
    int failures;long next;
    /// <summary>Определяет, можно ли снова отправить результат задания по текущей монотонной отметке.</summary>
    public bool Due(long now)=>now>=next;
    /// <summary>Увеличивает интервал повторной доставки до 60 секунд по монотонным часам.</summary>
    public void Failed(long now){failures=Math.Min(failures+1,6);next=now+Math.Min(60_000,1000L*(1L<<failures));}
    /// <summary>После подтверждения результата снимает задержку и обнуляет счётчик отказов.</summary>
    public void Reset(){failures=0;next=0;}
    /// <summary>Ограничивает описание результата восемью тысячами символов, сохраняя статус.</summary>
    public static JobResult Normalize(JobResult result){
        var summary=result.Summary??"Нет описания результата";
        if(summary.Length>8000)summary=summary[..7999]+"…";
        return result with{Summary=summary};
    }
    /// <summary>Проверяет интервалы повторов, их сброс и ограничение длины текста результата.</summary>
    public static void SelfTest(){
        var r=new ResultRetry();if(!r.Due(100))throw new InvalidOperationException("Initial result retry");
        r.Failed(100);if(r.Due(2099)||!r.Due(2100))throw new InvalidOperationException("Result retry interval");
        for(int i=0;i<20;i++)r.Failed(100);if(r.Due(60099)||!r.Due(60100))throw new InvalidOperationException("Result retry cap");
        r.Reset();if(!r.Due(100))throw new InvalidOperationException("Retry reset");
        var normalized=Normalize(new("completed",new string('x',9000)));if(normalized.State!="completed"||normalized.Summary.Length!=8000)throw new InvalidOperationException("Result size");
    }
}
