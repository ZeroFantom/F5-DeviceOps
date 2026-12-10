/// <summary>Собирает серверные доказательства для финального шага мастера.
/// Не публикует квитанцию и не открывает обычную авторизацию.
/// Вызывать только в авторизованном сериализованном setup-сеансе, после включения общего шлюза.</summary>
internal sealed class InitializationReadiness(Store store,InitializationOwner owner,InitializationTelegram binding,TelegramClub telegram,ClubStorage storage,InitializationTls? tls){
    internal sealed record Result(string[] Missing,ServerInitialization.Evidence? Evidence);
    static async Task<T?> Check<T>(Func<Task<T?>> operation,CancellationToken ct) where T:class{
        try{return await operation();}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception) when(!ct.IsCancellationRequested){return null;}
    }
    internal async Task<Result> Collect(CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var state=store.ClubState();
        if(state.Conflict||state.Name==null)return new(["club"],null);
        var club=state.Name;
        var selected=owner.Current();
        var pin=store.InitializationPinRevision(club);
        var tlsPin=tls==null?null:await Check(()=>tls.Verify(ct),ct);
        var sshPin=await Check(()=>SshDeployment.VerifyInitializationIdentity(ct),ct);
        var link=selected==null?null:await Check(()=>telegram.VerifyInitializationOwner(club,binding,ct),ct);
        var nas=await Check<string>(async()=>await storage.VerifyForInitialization(club,ct),ct);
        ct.ThrowIfCancellationRequested();
        var current=store.ClubState();
        var missing=new List<string>();
        if(current.Conflict||current.Name!=club)missing.Add("club");
        if(selected==null||owner.Current()?.Id!=selected.Id)missing.Add("owner");
        if(pin==null||store.InitializationPinRevision(club)!=pin)missing.Add("pin");
        if(tlsPin==null)missing.Add("https");
        if(sshPin==null)missing.Add("ssh");
        if(link==null||link.OwnerId!=selected?.Id||binding.Verified(link.BotId)!=link)missing.Add("telegram");
        if(nas==null||storage.Revision(club)!=nas)missing.Add("nas");
        if(missing.Count!=0)return new(missing.ToArray(),null);
        return new([],new ServerInitialization.Evidence(club,selected!.Id,link!.BotId,link.UserId,tlsPin!,sshPin!,nas!,
            true,true,true,true,true,true,true,pin,true));
    }
}
