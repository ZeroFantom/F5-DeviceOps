using System.Security.Cryptography;
using F5.Shared;

sealed partial class Store {
    // UAC switches desktops and locks the Agent. Only this specific operation survives that transition.
    readonly Dictionary<string,(string Kind,string RequestId,DateTimeOffset Until)> localApprovals=new();

    /// <summary>Создаёт короткое разрешение на локальный запрос по действующей PIN-сессии.</summary>
    internal bool ApproveLocal(string id,LocalApproval req){
        lock(gate){
            if(!PinStatus(id,req.Session).SessionValid||!Guid.TryParseExact(req.RequestId,"N",out _))return false;
            localApprovals[id]=(req.Kind,req.RequestId,DateTimeOffset.UtcNow.AddSeconds(60));
            return true;
        }
    }

    /// <summary>Сопоставляет и погашает локальный запрос перед передачей службе.</summary>
    internal bool ConsumeLocal(string id,LocalJobRequest req){
        lock(gate){
            if(!localApprovals.TryGetValue(id,out var approval)||req.Kind!=approval.Kind||req.RequestId!=approval.RequestId)return false;
            localApprovals.Remove(id);
            return approval.Until>DateTimeOffset.UtcNow;
        }
    }
    readonly Dictionary<string,PinGrant> pinGrants=new(StringComparer.Ordinal);
    const string ClubPinKey="club-admin-pin:v1";

    /// <summary>Сохранённая ревизия общего PIN с привязкой к клубу.</summary>
    sealed record ClubPinPolicy(string Club,PinVerifier Verifier,string Revision,DateTimeOffset Updated);
    ClubPinPolicy? clubPin;

    /// <summary>Учитывает переход с индивидуального PIN на общий PIN клуба.</summary>
    bool PinConfigured(AgentRecord a)=>clubPin==null?a.AdminPin!=null:clubPin.Club==a.Club;

    /// <summary>Возвращает только состояние настройки, время и ревизию PIN.</summary>
    internal object ClubPinState(){lock(gate)return new{configured=clubPin!=null,revision=clubPin?.Revision,updated=clubPin?.Updated};}
    internal bool ClubPinConfigured{get{lock(gate)return clubPin!=null;}}

    /// <summary>Проверяет привязку PIN к клубу в мастере настройки.</summary>
    internal string? InitializationPinRevision(string club){lock(gate)return clubPin?.Club==club?clubPin.Revision:null;}

    /// <summary>Загружает и проверяет сохранённый в базе верификатор клуба.</summary>
    ClubPinPolicy? ReadClubPin(){
        using var c=database.Open();using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",ClubPinKey));
        if(cmd.ExecuteScalar() is not string json)return null;
        var p=Database.Decode<ClubPinPolicy>(json);
        if(string.IsNullOrWhiteSpace(p.Club)||p.Club.Length>80||p.Verifier==null||
            p.Verifier.Salt is not {Length:32}||!p.Verifier.Salt.All(Uri.IsHexDigit)||
            p.Verifier.Hash is not {Length:64}||!p.Verifier.Hash.All(Uri.IsHexDigit)||
            !Guid.TryParseExact(p.Revision,"N",out _)||p.Updated==default)
            throw new InvalidDataException("Invalid club PIN policy");
        return p;
    }
    /// <summary>Заменяет общеклубный PIN атомарно, удаляя индивидуальные верификаторы и старые разрешения.</summary>

    /// <summary>Меняет общий PIN, отзывает активные разрешения и сохраняет новую ревизию.</summary>
    internal void SetClubPin(string pin){
        var verifier=AdminPins.Create(pin);
        lock(gate){
            var club=RequireClub();
            var next=new ClubPinPolicy(club,verifier,Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow);
            var updates=records.Select(a=>a with{AdminPin=null,Snapshot=a.Snapshot is {} s?s with{MaintenanceAllowed=false}:null}).ToArray();
            // Fence stale database copies even when no stations exist or their identities did not change.
            var generation=BeginRecovery();
            using(var c=database.Open())using(var t=c.BeginTransaction()){
                Database.Put(c,t,"settings",ClubPinKey,Database.Json(next));
                foreach(var a in updates)Database.Put(c,t,"agents",a.Id,Database.Json(a));
                if(generation!=null)PutIdentityGeneration(c,t,generation);
                t.Commit();
            }
            records.Clear();records.AddRange(updates);clubPin=next;
            pinGrants.Clear();localApprovals.Clear();
            FinishRecovery(records,generation);Changed?.Invoke();
        }
    }
    /// <summary>Сохраняет независимые PIN-верификаторы и отзывает действующие локальные сеансы выбранных станций.</summary>
    /// <param name="ids">ID зарегистрированных станций.</param>
    /// <param name="pin">Проверенный PIN; не сохраняется в открытом виде.</param>
    /// <returns>Ложь, если хотя бы одна станция не существует.</returns>
    public bool SetPins(string[] ids,string pin){
        var unique=ids.Distinct(StringComparer.Ordinal).ToArray();
        // Independent random salts, even when administrators select a shared PIN for several PCs.
        lock(gate){if(clubPin!=null||unique.Any(id=>!records.Any(a=>a.Id==id)))return false;}
        var verifiers=unique.ToDictionary(id=>id,_=>AdminPins.Create(pin),StringComparer.Ordinal);
        lock(gate){if(clubPin!=null||unique.Any(id=>!records.Any(a=>a.Id==id)))return false;var updates=unique.Select(id=>records.First(a=>a.Id==id) with{AdminPin=verifiers[id],Snapshot=records.First(a=>a.Id==id).Snapshot is {} s?s with{MaintenanceAllowed=false}:null}).ToArray();SaveMany(updates);foreach(var a in updates){records[records.FindIndex(x=>x.Id==a.Id)]=a;pinGrants.Remove(a.Id);localApprovals.Remove(a.Id);}Changed?.Invoke();return true;}
    }
    /// <summary>Проверяет PIN без блокировки повторного ввода и выдаёт краткоживущий локальный сеанс.</summary>
    /// <param name="id">ID станции, токен Agent проверен вызывающим маршрутом.</param>
    /// <param name="pin">Введённый PIN, не включать в журнал.</param>
    /// <returns>200 с сеансом, 403 при отказе.</returns>
    public IResult VerifyPin(string id,string? pin){lock(gate){
        var a=FindStation(id);if(a==null||!PinConfigured(a))return Results.StatusCode(403);
        var now=DateTimeOffset.UtcNow;
        var verifier=clubPin?.Verifier??a.AdminPin;
        if(verifier==null||!AdminPins.Valid(pin)||!AdminPins.Verify(pin!,verifier))return Results.StatusCode(403);
        if(clubPin==null&&(verifier.Failures!=0||verifier.BlockedUntil!=null))
            Save(a with{AdminPin=verifier with{Failures=0,BlockedUntil=null}});
        var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));var expires=now.AddMinutes(5);pinGrants[id]=new(AdminPins.Hash(token),expires);return Results.Ok(new AdminPinGrant(token,expires));
    }}
    /// <summary>Проверяет наличие PIN и действительность выданного сеанса станции.</summary>
    /// <param name="id">ID станции.</param>
    /// <param name="token">Необязательный секрет локального сеанса.</param>
    /// <returns>Признаки настройки PIN и действующего разрешения.</returns>
    /// <summary>Отзывает только предъявленный сеанс; запоздалый выход не затрагивает новый PIN-сеанс.</summary>

    /// <summary>Отзывает локальный сеанс администратора.</summary>
    internal void RevokePin(string id,string? token){
        lock(gate){
            if(!PinStatus(id,token).SessionValid)return;
            pinGrants.Remove(id);
            if(FindStation(id) is {} station&&station.Snapshot is {MaintenanceAllowed:true} snapshot)
                Save(station with{Snapshot=snapshot with{MaintenanceAllowed=false}});
            Changed?.Invoke();
        }
    }

    /// <summary>Возвращает доступность локальных функций без раскрытия PIN.</summary>
    public AdminPinStatus PinStatus(string id,string? token){lock(gate){var configured=records.Any(a=>a.Id==id&&PinConfigured(a));if(!configured||!AdminPins.ValidSession(token)||!pinGrants.TryGetValue(id,out var grant))return new(configured,false);if(grant.ExpiresAt<=DateTimeOffset.UtcNow){pinGrants.Remove(id);return new(configured,false);}return new(true,CryptographicOperations.FixedTimeEquals(Convert.FromHexString(grant.Hash),Convert.FromHexString(AdminPins.Hash(token!))));}}
}
