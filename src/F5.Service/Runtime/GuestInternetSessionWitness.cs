/// <summary>Локальное доказательство текущей физической консоли и неизменного обычного процесса Agent. Не передаётся по сети.</summary>
internal sealed record GuestDesktopStamp(int Session,long Logon,long Connected,long Disconnected,int Pid,long Started,string Owner)
{
    /// <summary>Отбрасывает неполные и невозможные идентификаторы сеанса и процесса.</summary>
    internal bool Valid=>Session>0&&Logon>0&&Connected>0&&Disconnected>=0&&Pid>0&&Started>0&&!string.IsNullOrWhiteSpace(Owner);
}

/// <summary>Одноразовое подтверждение физической консоли с отзывом при любом изменении сеанса.</summary>
internal sealed class GuestInternetSessionWitness(TimeProvider clock)
{
    readonly object gate=new();
    bool started;
    long generation;
    sealed record Permit(Guid Id,long Generation,long Issued,GuestDesktopStamp Desktop);
    Permit? pending;
    static readonly TimeSpan Lifetime=TimeSpan.FromSeconds(5);
    void Invalidate(){generation++;pending=null;}

    /// <summary>Метка для привязки запроса к непрерывному наблюдению от heartbeat до выдачи разрешения.</summary>
    internal long? CurrentGeneration
    {
        get { lock (gate) return started ? generation : null; }
    }

    /// <summary>Начало наблюдения после старта зарегистрированного Windows Service.</summary>
    internal void Start(){lock(gate){Invalidate();started=true;}}
    /// <summary>Остановка или ошибка отзывают все разрешения без возможности возобновления старой попытки.</summary>
    internal void Stop(){lock(gate){Invalidate();started=false;}}
    /// <summary>Любое уведомление SCM о смене сеанса отзывается синхронно, включая неизвестную причину.</summary>
    internal void SessionChanged(){lock(gate)Invalidate();}
    static GuestDesktopStamp? SafeRead(Func<GuestDesktopStamp?> read){
        try{return read() is {Valid:true} proof?proof:null;}
        catch(Exception e) when(e is not OutOfMemoryException){return null;}
    }
    bool Fresh(long issued){var now=clock.GetTimestamp();return now>=issued&&clock.GetElapsedTime(issued,now)<Lifetime;}

    /// <summary>Проверяет свежую независимую информацию о сеансе; новый запрос отзывается при любом изменении поколения.</summary>
    internal Guid? Issue(Func<GuestDesktopStamp?> read, long? expectedGeneration = null){
        long observed,issued;
        lock (gate)
        {
            if (!started || expectedGeneration is { } expected && generation != expected) return null;
            Invalidate();
            observed = generation;
            issued = clock.GetTimestamp();
        }
        var proof=SafeRead(read);
        lock(gate){
            if(!started||generation!=observed||proof==null||!Fresh(issued))return null;
            var id=Guid.NewGuid();pending=new(id,observed,issued,proof);return id;
        }
    }
    /// <summary>Потребляет ровно одно подтверждение, сверяя новое наблюдение и отсутствие событий за время проверки.</summary>
    internal bool Consume(Guid id,Func<GuestDesktopStamp?> read){
        Permit grant;
        lock(gate){
            if(!started||pending is not {} p||p.Id!=id)return false;
            pending=null;grant=p;
            if(generation!=grant.Generation||!Fresh(grant.Issued))return false;
        }
        var proof=SafeRead(read);
        lock(gate)return started&&generation==grant.Generation&&Fresh(grant.Issued)&&proof==grant.Desktop;
    }
}
