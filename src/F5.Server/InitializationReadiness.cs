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
        // Telegram is optional; do not make a network request if no verified link exists.
        var link=selected==null||telegram.StaffBotId()==0?null:await Check(async()=>binding.Verified(telegram.StaffBotId())==null?null:await telegram.VerifyInitializationOwner(club,binding,ct),ct);
        var storageRevision=await Check<string>(async()=>await storage.VerifyForInitialization(club,ct),ct);
        ct.ThrowIfCancellationRequested();
        var current=store.ClubState();
        var missing=new List<string>();
        if(current.Conflict||current.Name!=club)missing.Add("club");
        if(selected==null||owner.Current()?.Id!=selected.Id)missing.Add("owner");
        if(pin==null||store.InitializationPinRevision(club)!=pin)missing.Add("pin");
        if(tlsPin==null)missing.Add("https");
        if(sshPin==null)missing.Add("ssh");
        if(link!=null&&(link.OwnerId!=selected?.Id||binding.Verified(link.BotId)!=link))link=null;
        if(storageRevision==null||storage.Revision(club)!=storageRevision)missing.Add("nas");
        if(missing.Count!=0)return new(missing.ToArray(),null);
        return new([],new ServerInitialization.Evidence(club,selected!.Id,link?.BotId??0,link?.UserId??0,tlsPin!,sshPin!,storageRevision!,
            true,true,true,true,link!=null,link!=null,true,pin,true));
    }
}
