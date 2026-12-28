using F5.Shared;
using Microsoft.AspNetCore.DataProtection;
using System.Net;
using System.Security.Cryptography;

sealed class GuestLanRooms(Store store,GuestSupport support,GamePresetLibrary library,GuestAccounts accounts,GuestFriends friends){
    sealed record Room(string Host,string Club,string Game,string Address,int Port,DateTimeOffset Expires,string Name,GuestGamePreset Preset,byte[]? Salt,byte[]? Hash,string Instance="",GuestLanTeamAssignment[]? Teams=null,OpenRoomGrant? OpenGrant=null);
    // Only the confirmed friend route can mint a grant. The key and invitations live in memory only.
    readonly IDataProtector invitePasswords=new EphemeralDataProtectionProvider().CreateProtector("F5.ViceLink.Friend.v1");
    // Distinct from recipient-specific friend invitations. This opt-in room
    // secret lives only in the ephemeral room record; removal ends new access.
    readonly IDataProtector openPasswords=new EphemeralDataProtectionProvider().CreateProtector("F5.ViceLink.OpenRoom.v1");
    sealed record OpenRoomGrant(string HostGeneration,string ProtectedPassword);
    IDataProtector OpenProtector(string club,string instance,string generation)=>openPasswords.CreateProtector(club,instance,generation);
    sealed record FriendGrant(string Room,string From,string To,string HostSession,string TargetSession,string ProtectedPassword);
    sealed record Invitation(string Id,string Host,string Target,DateTimeOffset Expires,
        [property:System.Text.Json.Serialization.JsonIgnore] FriendGrant? Grant=null);
    sealed record Preparation(GuestLanHostPlan Plan,string State,int Invited=0,string LaunchState="manual");
    readonly Dictionary<string,Preparation> preparations=new(StringComparer.Ordinal);
    Dictionary<string,string> previousPresence=new(StringComparer.Ordinal);
    readonly HashSet<string> probing=new(StringComparer.Ordinal);
    readonly HashSet<string> matchBusy=new(StringComparer.Ordinal);
    readonly Dictionary<string,Cs2MatchResult> matchResults=new(StringComparer.Ordinal);
    readonly Dictionary<string,DateTimeOffset> lastProbe=new(StringComparer.Ordinal);
    readonly object gate=new();readonly Dictionary<string,Room> rooms=new();readonly Dictionary<string,Invitation> invites=new();
    readonly Dictionary<string,(DateTimeOffset Since,int Count)> attempts=new();readonly GuestLanAttendance attendance=new();readonly GuestLanChat chat=new();readonly GuestLanInviteHistory inviteHistory=new();
    volatile bool viceLink;
    internal bool ViceLink=>viceLink;
    internal void SetViceLink(bool enabled){
        lock(gate){
            viceLink=enabled;
            if(!enabled)foreach(var room in rooms.Values.Where(r=>r.Game=="gta6").ToArray())RemoveHost(room.Host);
        }
    }
    static byte[] PasswordHash(string password,byte[] salt)=>Rfc2898DeriveBytes.Pbkdf2(password,salt,600000,HashAlgorithmName.SHA256,32);
    static bool PasswordValid(string? password)=>password==null||password.Length is >=4 and <=64&&!password.Any(char.IsControl);
    static bool PasswordMatches(Room r,string? password)=>r.Hash==null||password!=null&&PasswordValid(password)&&CryptographicOperations.FixedTimeEquals(r.Hash,PasswordHash(password,r.Salt!));
    static bool Eq(string? a,string? b)=>a!=null&&b!=null&&string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    bool Ready(string id,string club)=>Eq(store.ClubOf(id),club)&&support.AccountsEnabled(id)&&accounts.Current(id)!=null&&store.Views().Any(a=>a.Id==id&&a.Online);
    void Prune(DateTimeOffset now){
        // A new login must not inherit the previous guest's invitations, chat access or host room.
        var currentPresence=accounts.Presence();
        foreach(var (station,generation) in previousPresence){
            if(currentPresence.TryGetValue(station,out var next)&&next==generation)continue;
            RemoveHost(station);attendance.RemoveTarget(station);
            foreach(var invitation in invites.Values.Where(i=>i.Target==station).ToArray())invites.Remove(invitation.Id);
            foreach(var host in rooms.Keys)inviteHistory.Clear(host,station);
            if(preparations.TryGetValue(station,out var p)&&p.State=="pending")preparations[station]=p with{State="cancelled"};
        }
        previousPresence=currentPresence;
        foreach(var key in lastProbe.Where(p=>now-p.Value>TimeSpan.FromMinutes(10)).Select(p=>p.Key).ToArray())lastProbe.Remove(key);
        foreach(var (host,entry) in preparations.ToArray()){
            if(entry.Plan.Expires.AddMinutes(10)<=now)preparations.Remove(host);
            else if(entry.State=="pending"&&entry.Plan.Expires<=now)preparations[host]=entry with{State="expired"};
        }foreach(var id in attempts.Where(x=>now-x.Value.Since>=TimeSpan.FromMinutes(1)).Select(x=>x.Key).ToArray())attempts.Remove(id);foreach(var id in rooms.Where(x=>x.Value.Expires<=now||!Ready(x.Key,x.Value.Club)).Select(x=>x.Key).ToArray())RemoveHost(id);
        inviteHistory.Prune(now);
        foreach(var item in invites.Values.Where(x=>x.Expires<=now||!rooms.TryGetValue(x.Host,out var r)||!Ready(x.Target,r.Club)).ToArray()){
            invites.Remove(item.Id);
            if(rooms.ContainsKey(item.Host))inviteHistory.Remember(item.Host,item.Target,item.Expires<=now?"expired":"unavailable",now);
        }
        attendance.Prune(now,(host,target)=>rooms.TryGetValue(host,out var r)&&Ready(target,r.Club));}
    void RemoveHost(string host){matchResults.Remove(host);if(rooms.Remove(host)&&preparations.TryGetValue(host,out var plan)&&plan.State=="published")preparations[host]=plan with{State="closed"};chat.Remove(host);inviteHistory.RemoveHost(host);attendance.RemoveHost(host);foreach(var id in invites.Where(x=>x.Value.Host==host).Select(x=>x.Key).ToArray())invites.Remove(id);}
    /// <summary>При автовыборе хост уточняет только версию проверенного мира. Все остальные правила плана сохраняются.</summary>
    static bool MatchesPlan(GuestGamePreset plan,GuestGamePreset actual){
        if(plan.Minecraft is {Version:null} mc&&actual.Minecraft?.Version is {} id&&GuestGamePresets.ValidMinecraftVersion(id))
            plan=plan with{Minecraft=mc with{Version=id}};
        return Database.Json(plan)==Database.Json(actual);
    }

    internal IResult Open(string host,string? observed,GuestLanOpen req,bool verified=false){
        if(req.VerifyServer!=verified||req.OpenToClub&&req.Game!="gta6")return Results.BadRequest();
        var club=store.ClubOf(host);
        if(!req.Confirmed||club==null||!GuestLanGames.ValidDuration(req.DurationMinutes)||!GuestLanGames.Valid(req.Game,req.Port)||!GuestLanGames.PrivateIPv4(observed)||req.LocalAddresses==null||req.LocalAddresses.Length>16||!req.LocalAddresses.Contains(observed!,StringComparer.Ordinal)||!Ready(host,club))return Results.BadRequest(new{error="Требуется активный ПК в локальной сети и совпадение его адреса с прямым подключением к серверу."});
        if(req.Game=="gta6"&&!GuestLanGames.ValidGtaPassword(req.Password))return Results.BadRequest();
        var name=req.Name??(req.Game switch{"cs2"=>"Counter Strike 2","gta6"=>"GTA 6 Vice Link",_=>GuestLanGames.Label(req.Game)});
        var preset=req.Preset??GuestGamePresets.Default(req.Game);
        if(!GuestGamePresets.SafeName(name,48)||!GuestGamePresets.Valid(req.Game,preset)||!PasswordValid(req.Password))return Results.BadRequest(new{error="Проверьте название, параметры и пароль комнаты."});
        lock(gate){
            if(req.Game=="gta6"&&!ViceLink)return Results.StatusCode(403);
            var now=DateTimeOffset.UtcNow;Prune(now);if(rooms.Count>=1000&&!rooms.ContainsKey(host))return Results.StatusCode(429);
            var pending=preparations.GetValueOrDefault(host);
            if(verified&&req.PlanId!=null&&(pending?.Plan.AutoStart!=true||pending.LaunchState!="steam-requested"))return Results.Conflict();
            if(req.PlanId!=null||pending?.State=="pending"){
                if(pending?.State!="pending"||req.PlanId!=pending.Plan.Id||req.Game!=pending.Plan.Game||name!=pending.Plan.Name||
                    req.DurationMinutes!=pending.Plan.DurationMinutes||req.Password!=null||
                    (req.Game!="minecraft"&&!pending.Plan.AutoPort&&req.Port!=pending.Plan.Port)||!MatchesPlan(pending.Plan.Preset,preset))
                    return Results.Conflict(new{error="Параметры задания администратора изменились или срок подготовки истёк."});
            }
            var salt=req.Password==null?null:RandomNumberGenerator.GetBytes(32);var hash=salt==null?null:PasswordHash(req.Password!,salt);
            var instance=Guid.NewGuid().ToString("N");OpenRoomGrant? openGrant=null;
            if(req.OpenToClub){
                // The modern host must opt in under its actual request-scoped lease.
                if(accounts.RequestProfile(host)==null||accounts.BrowserRequestSession(host) is not {} generation||!Ready(host,club))return Results.NotFound();
                try{openGrant=new(generation,OpenProtector(club,instance,generation).Protect(req.Password!));}
                catch(CryptographicException){return Results.StatusCode(503);}
            }
            RemoveHost(host);rooms[host]=new(host,club,req.Game,observed!,req.Port,now.AddMinutes(req.DurationMinutes),name,preset,salt,hash,instance,pending?.State=="pending"?pending.Plan.Teams:null,openGrant);
            if(pending?.State=="pending"){
                int count=0;
                foreach(var target in pending.Plan.TargetIds.Where(x=>Ready(x,club))){
                    var result=Invite(new(host,[target],true),club);
                    if(result is IStatusCodeHttpResult{StatusCode:204})count++;
                }
                preparations[host]=pending with{State="published",Invited=count,LaunchState=verified?"verified-map":pending.LaunchState};
            }
            return Results.NoContent();}
    }
    async Task<IResult> OpenFromAgent(string host,string? observed,GuestLanOpen req,CancellationToken ct){
        if(!req.VerifyServer)return Open(host,observed,req);
        if(!req.Confirmed||!GuestLanGames.PrivateIPv4(observed)||req.Game!="cs2"||req.LocalAddresses is not {Length:<=16}||
            !req.LocalAddresses.Contains(observed!,StringComparer.Ordinal)||!GuestLanGames.Valid("cs2",req.Port))return Results.BadRequest();
        string map;string session;
        lock(gate){
            var now=DateTimeOffset.UtcNow;Prune(now);
            if(store.ClubOf(host) is not {} club||!Ready(host,club)||!previousPresence.TryGetValue(host,out var current))
                return Results.Conflict();
            session=current;
            preparations.TryGetValue(host,out var entry);
            if(req.PlanId==null){
                if(entry?.State=="pending"||!GuestGamePresets.Valid("cs2",req.Preset))return Results.Conflict();
                map=req.Preset!.Cs2!.Maps[0];
            }else{
                if(entry?.State!="pending"||entry.LaunchState!="steam-requested"||entry.Plan.Game!="cs2"||
                    !entry.Plan.AutoStart||req.PlanId!=entry.Plan.Id||!entry.Plan.AutoPort&&req.Port!=entry.Plan.Port)
                    return Results.Conflict();
                map=entry.Plan.Preset.Cs2!.Maps[0];
            }
            if(probing.Contains(host)||lastProbe.TryGetValue(host,out var last)&&now-last<TimeSpan.FromSeconds(3))return Results.StatusCode(429);
            probing.Add(host);lastProbe[host]=now;
        }
        try{
            if(!await Cs2RoomProbe.Check(observed!,req.Port,map,ct))return Results.StatusCode(425);
            // Revalidate the live preparation under the ordinary Open lock after the network round trip.
            lock(gate){
                Prune(DateTimeOffset.UtcNow);
                if(previousPresence.GetValueOrDefault(host)!=session)return Results.Conflict();
                return Open(host,observed,req,true);
            }
        }finally{lock(gate)probing.Remove(host);}
    }
    IResult Extend(string host,string? observed,GuestLanExtend req){
        if(!req.Confirmed||!GuestLanGames.ValidDuration(req.DurationMinutes))return Results.BadRequest();
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);if(!rooms.TryGetValue(host,out var room)||!Eq(observed,room.Address))return Results.NotFound();
            rooms[host]=room with{Expires=now.AddMinutes(req.DurationMinutes)};return Results.NoContent();}
    }
    internal GuestLanRoomView[] List(string? club){
        lock(gate){Prune(DateTimeOffset.UtcNow);var names=store.Views().ToDictionary(x=>x.Id,x=>x.Name);
            return rooms.Values.Where(r=>club==null||Eq(r.Club,club)).Select(r=>new GuestLanRoomView(r.Host,accounts.Display(r.Host,names.GetValueOrDefault(r.Host,"ПК")),r.Game,r.Expires,r.Name,r.Hash!=null,r.Preset,attendance.For(r.Host).Select(m=>new GuestLanMember(accounts.Display(m.Target,names.GetValueOrDefault(m.Target,"ПК")),m.Reported?"reported":"address-issued")).ToArray(),(r.Teams??[]).Where(t=>names.ContainsKey(t.StationId)).Select(t=>new GuestLanTeamView(t.StationId,accounts.Display(t.StationId,names[t.StationId]),t.Team)).ToArray(),r.OpenGrant!=null,r.Instance)).ToArray();}
    }
    internal IResult Invite(GuestLanInviteRequest req,string? scope=null)=>IssueInvitations(req,scope,null);
    IResult IssueInvitations(GuestLanInviteRequest req,string? scope,FriendGrant? grant){
        if(!req.Confirmed||req.TargetIds==null||req.TargetIds.Length is <1 or >20||req.TargetIds.Any(x=>!Guid.TryParseExact(x,"N",out _))||req.TargetIds.Distinct().Count()!=req.TargetIds.Length||!Guid.TryParseExact(req.HostId,"N",out _))return Results.BadRequest(new{error="Выберите до 20 разных ПК."});
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);if(!rooms.TryGetValue(req.HostId,out var room)||scope!=null&&!Eq(scope,room.Club))return Results.NotFound(new{error="Хост не открыл игровую комнату."});
            if(req.TargetIds.Any(x=>x==room.Host||!Ready(x,room.Club)))return Results.BadRequest(new{error="Все участники должны быть на связи, в том же клубе и войти в гостевые профили."});
            var members=attendance.For(room.Host).Select(x=>x.Target).ToHashSet(StringComparer.Ordinal);
            if(grant!=null){
                // A direct invitation gets a fresh ID. Never attach credentials to an existing admin invitation.
                if(room.Instance!=grant.Room||req.TargetIds is not [var friend]||members.Contains(friend))return Results.Conflict();
                foreach(var old in invites.Values.Where(i=>i.Host==room.Host&&i.Target==friend).ToArray())invites.Remove(old.Id);
            }
            var targets=req.TargetIds.Where(x=>!members.Contains(x)&&!invites.Values.Any(i=>i.Host==room.Host&&i.Target==x)).ToArray();
            if(invites.Count+targets.Length>2000||targets.Any(x=>invites.Values.Count(i=>i.Target==x)>=5))return Results.StatusCode(429);
            foreach(var target in targets){
                inviteHistory.Clear(room.Host,target);
                var id=Guid.NewGuid().ToString("N");invites[id]=new(id,room.Host,target,now.AddMinutes(2),grant);}
            return Results.NoContent();}
    }
    IResult InviteFriend(string host,GuestFriendInvite req){
        if(!req.Confirmed||!Guid.TryParseExact(req.ProfileId,"N",out _)||accounts.Current(host) is not {} me||!friends.AreFriends(me.Id,req.ProfileId))return Results.BadRequest();
        var club=store.ClubOf(host);if(club==null)return Results.NotFound();
        lock(gate){
            Prune(DateTimeOffset.UtcNow);
            var target=accounts.ActiveProfiles().FirstOrDefault(x=>x.Value.Id==req.ProfileId).Key;
            if(target==null||!Ready(target,club))return Results.NotFound(new{error="Друг сейчас не в сети клуба."});
            // Resolve at dispatch, rather than caching the last PC in the client.
            if(accounts.Current(target)?.Id!=req.ProfileId)return Results.Conflict();
            if(req.ViceLinkPassword is not {} password)return Invite(new(host,[target],true),club);
            if(!rooms.TryGetValue(host,out var room)||room.Game!="gta6"||room.Hash==null||
                !GuestLanGames.ValidGtaPassword(password)||!PasswordMatches(room,password))return Results.BadRequest();
            if(accounts.BrowserRequestSession(host) is not {} source||accounts.BrowserRequestSession(target) is not {} recipient||
                accounts.Current(host)?.Id!=me.Id||accounts.Current(target)?.Id!=req.ProfileId)return Results.Conflict();
            var grant=new FriendGrant(room.Instance,me.Id,req.ProfileId,source,recipient,invitePasswords.Protect(password));
            return IssueInvitations(new(host,[target],true),club,grant);
        }
    }
    IResult InviteNames(string host,GuestLanNames req){
        if(req.Names==null||req.Names.Length is <1 or >20||req.Names.Any(n=>string.IsNullOrWhiteSpace(n)||n.Length>80))return Results.BadRequest();
        var club=store.ClubOf(host);if(club==null)return Results.NotFound();var pcs=store.Views().Where(x=>Eq(x.Club,club)).ToArray();var ids=new List<string>();
        foreach(var name in req.Names){var matches=pcs.Where(x=>Ready(x.Id,club)&&(Eq(x.Name,name)||Eq(accounts.Current(x.Id)?.Nick??"",name))).ToArray();if(matches.Length!=1)return Results.BadRequest(new{error="Ник или имя ПК не найдено либо неоднозначно."});ids.Add(matches[0].Id);}
        return Invite(new(host,ids.ToArray(),req.Confirmed),club);
    }
    GuestLanInvitation[] Pending(string target){
        lock(gate){Prune(DateTimeOffset.UtcNow);var names=store.Views().ToDictionary(x=>x.Id,x=>x.Name);return invites.Values.Where(i=>i.Target==target).Select(i=>new GuestLanInvitation(i.Id,accounts.Display(i.Host,names.GetValueOrDefault(i.Host,"ПК")),rooms[i.Host].Game,i.Expires,i.Host,rooms[i.Host].Name,rooms[i.Host].Hash!=null,rooms[i.Host].Teams?.FirstOrDefault(t=>t.StationId==target)?.Team,i.Grant!=null)).ToArray();}
    }
    // One club-scoped snapshot; no addresses, account names or access tokens.
    GuestLanLobby Lobby(string id,string club){
        lock(gate){
            var roomsView=List(club);var pending=Pending(id);
            var peers=store.Views().Where(x=>x.Id!=id&&Eq(x.Club,club)&&x.Online&&support.AccountsEnabled(x.Id)&&accounts.Current(x.Id)!=null)
                .OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id,StringComparer.Ordinal)
                .Take(1000).Select(x=>new GuestLanPeer(x.Id,accounts.Display(x.Id,x.Name))).ToArray();
            var chatRooms=rooms.Values.Where(r=>Eq(r.Club,club)&&ChatMember(r,id))
                .Select(r=>new GuestLanChatRoom(r.Host,r.Name)).OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase).ToArray();
            var outgoing=Array.Empty<GuestLanInviteStatus>();
            if(rooms.TryGetValue(id,out var own)&&Eq(own.Club,club)){
                var names=store.Views().Where(x=>Eq(x.Club,club)).ToDictionary(x=>x.Id,x=>x.Name);
                string Name(string target)=>names.GetValueOrDefault(target,"ПК");
                outgoing=attendance.For(id).Where(x=>names.ContainsKey(x.Target)).Select(x=>new GuestLanInviteStatus(x.Target,Name(x.Target),x.Reported?"reported":"accepted"))
                    .Concat(invites.Values.Where(x=>x.Host==id&&names.ContainsKey(x.Target)).Select(x=>new GuestLanInviteStatus(x.Target,Name(x.Target),"pending",x.Expires)))
                    .Concat(inviteHistory.For(id,Name).Where(x=>names.ContainsKey(x.TargetId)))
                    .DistinctBy(x=>x.TargetId).OrderBy(x=>x.Station,StringComparer.OrdinalIgnoreCase).ToArray();
            }
            var preparation=preparations.GetValueOrDefault(id);
            return new(id,roomsView,pending,peers,chatRooms,outgoing,preparation?.State=="pending"?preparation.Plan:null,ViceLink);
        }
    }
    IResult Prepare(GuestLanPrepare req){
        // A Vice Link host must choose its own room password on the station.
        if(req.Game=="gta6"||!req.Confirmed||!Guid.TryParseExact(req.HostId,"N",out _)||!GuestLanGames.Valid(req.Game,req.Port)||
            !GuestLanGames.ValidDuration(req.DurationMinutes)||req.AutoStart&&req.Game!="cs2"||!GuestGamePresets.SafeName(req.Name,48)||!GuestGamePresets.Valid(req.Game,req.Preset)||
            req.TargetIds is not {Length:<=20}||req.TargetIds.Any(x=>x==req.HostId||!Guid.TryParseExact(x,"N",out _))||
            req.TargetIds.Distinct().Count()!=req.TargetIds.Length||!GuestLanTeams.Valid(req.Game,req.HostId,req.TargetIds,req.Teams))return Results.BadRequest(new{error="Проверьте хост, настройки игры, участников и команды."});
        lock(gate){
            var now=DateTimeOffset.UtcNow;Prune(now);var club=store.ClubOf(req.HostId);
            if(club==null||!Ready(req.HostId,club)||req.TargetIds.Any(x=>!Ready(x,club)))return Results.BadRequest(new{error="Хост и участники должны быть в сети и войти в гостевые профили."});
            if(rooms.ContainsKey(req.HostId)||preparations.GetValueOrDefault(req.HostId)?.State=="pending")return Results.Conflict(new{error="У хоста уже есть комната или задание."});
            if(preparations.Count>=1000&&!preparations.ContainsKey(req.HostId))return Results.StatusCode(429);
            var plan=new GuestLanHostPlan(Guid.NewGuid().ToString("N"),req.HostId,req.Game,req.Name,req.Port,req.DurationMinutes,req.Preset,req.TargetIds,now.AddMinutes(5),req.AutoStart,req.Teams,req.AutoPort);
            preparations[req.HostId]=new(plan,"pending",LaunchState:req.AutoStart?"waiting":"manual");return Results.Ok(plan);
        }
    }
    IResult LaunchReport(string host,GuestLanLaunchReport req){
        lock(gate){
            Prune(DateTimeOffset.UtcNow);
            if(!preparations.TryGetValue(host,out var entry)||entry.State!="pending"||!entry.Plan.AutoStart||entry.Plan.Id!=req.PlanId)return Results.NotFound();
            // The one-time claim precedes the side effect. A lost response must not start Steam twice.
            if(req.Action=="claim"&&entry.LaunchState=="waiting"){preparations[host]=entry with{LaunchState="claimed"};return Results.NoContent();}
            if(entry.LaunchState=="claimed"&&req.Action is "steam-requested" or "launch-failed"){
                preparations[host]=entry with{LaunchState=req.Action};return Results.NoContent();
            }
            if(entry.LaunchState=="steam-requested"&&req.Action=="probe-timeout"){
                preparations[host]=entry with{LaunchState="probe-timeout"};return Results.NoContent();
            }
            return Results.Conflict();
        }
    }
    IResult ControlAction(GuestLanAdminAction req){
        if(!req.Confirmed||!Guid.TryParseExact(req.HostId,"N",out _))return Results.BadRequest();
        lock(gate){
            Prune(DateTimeOffset.UtcNow);
            if(req.Action=="cancel"){
                if(!preparations.TryGetValue(req.HostId,out var p)||p.State!="pending"||req.PlanId!=p.Plan.Id)return Results.Conflict();
                preparations[req.HostId]=p with{State="cancelled"};return Results.NoContent();
            }
            if(req.Action=="close"){
                if(!rooms.ContainsKey(req.HostId))return Results.NotFound();
                RemoveHost(req.HostId);return Results.NoContent();
            }
            return Results.BadRequest();
        }
    }
    async Task<IResult> MatchAction(Cs2MatchRequest req,CancellationToken ct){
        if(!req.Confirmed||!Guid.TryParseExact(req.HostId,"N",out _)||!Guid.TryParseExact(req.Instance,"N",out _)||
            Cs2MatchControl.Command(req)==null||!Cs2MatchControl.ValidPassword(req.Password))return Results.BadRequest(new{error="Проверьте параметры команды и пароль RCON."});
        Room room;
        lock(gate){
            Prune(DateTimeOffset.UtcNow);
            if(!rooms.TryGetValue(req.HostId,out var found)||found.Game!="cs2"||found.Instance!=req.Instance)return Results.Conflict(new{error="Комната изменилась. Обновите список."});
            if(!matchBusy.Add(req.HostId))return Results.StatusCode(429);
            room=found;
        }
        try{
            var result=await Cs2MatchControl.Run(room.Address,room.Port,req,ct);
            if(req.Action=="map"&&req.Map!=null&&result.State is "sent" or "uncertain"){
                for(int i=0;i<3&&!ct.IsCancellationRequested;i++){
                    await Task.Delay(TimeSpan.FromSeconds(2),ct);
                    if(await Cs2RoomProbe.Check(room.Address,room.Port,req.Map,ct)){
                        result=new("map-verified",req.Action,"Игровой сервер подтвердил выбранную карту.",req.Map);break;
                    }
                }
            }
            result=result with{At=DateTimeOffset.UtcNow};
            lock(gate){
                Prune(DateTimeOffset.UtcNow);
                if(!rooms.TryGetValue(req.HostId,out var live)||live.Instance!=room.Instance)return Results.Conflict(new{error="Комната была закрыта или заменена во время выполнения."});
                matchResults[req.HostId]=result;
            }
            return Results.Ok(result);
        }finally{lock(gate)matchBusy.Remove(req.HostId);}
    }
    object Control(){
        lock(gate){
            Prune(DateTimeOffset.UtcNow);var stations=store.Views();
            var eligible=stations.Where(x=>x.Online&&support.AccountsEnabled(x.Id)&&accounts.Current(x.Id)!=null).Select(x=>new{x.Id,x.Name,x.Club,x.Online,x.ServiceOnline,guest=accounts.Current(x.Id),minecraftVersions=MinecraftVersions.Normalize(x.Snapshot?.MinecraftVersions),inventoryAt=x.Snapshot?.InventoryAt}).ToArray();
            return new{stations=eligible,rooms=List(null),quick=new[]{"cs2","minecraft","dota2","gta6"}.SelectMany(GuestGamePresets.Quick),preparations=preparations.Values.ToArray(),
                matchControls=rooms.Values.Where(r=>r.Game=="cs2").Select(r=>new{hostId=r.Host,instance=r.Instance,busy=matchBusy.Contains(r.Host),last=matchResults.GetValueOrDefault(r.Host)}).ToArray()};
        }
    }
    bool ChatMember(Room room,string id)=>Ready(id,room.Club)&&(room.Host==id||attendance.For(room.Host).Any(x=>x.Target==id));
    IResult ReadChat(string id,string host){
        if(!Guid.TryParseExact(host,"N",out _))return Results.BadRequest();
        lock(gate){Prune(DateTimeOffset.UtcNow);return rooms.TryGetValue(host,out var room)&&ChatMember(room,id)?Results.Ok(chat.Read(host,id)):Results.NotFound();}
    }
    IResult SendChat(string id,string host,GuestLanChatSend req){
        var text=GuestLanChat.Normalize(req?.Text);
        if(text==null||!Guid.TryParseExact(host,"N",out _))return Results.BadRequest();
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);
            if(!rooms.TryGetValue(host,out var room)||!ChatMember(room,id))return Results.NotFound();
            var name=store.Views().FirstOrDefault(x=>x.Id==id)?.Name??"ПК";
            return chat.Send(host,id,accounts.Display(id,name),text,now)?Results.NoContent():Results.StatusCode(429);
        }
    }
    IResult InvitePeers(string host,GuestLanPeerInvite req){
        var club=store.ClubOf(host);
        return club==null||req==null?Results.NotFound():Invite(new(host,req.TargetIds,req.Confirmed),club);
    }
    IResult Decide(string target,string id,GuestLanDecision req){
        if(!req.Confirmed)return Results.BadRequest();
        lock(gate){Prune(DateTimeOffset.UtcNow);if(!invites.TryGetValue(id,out var i)||i.Target!=target||!rooms.TryGetValue(i.Host,out var room))return Results.NotFound();
            if(!req.Accept){invites.Remove(id);inviteHistory.Remember(i.Host,target,"declined",DateTimeOffset.UtcNow);return Results.NoContent();}
            string? password=null;
            if(i.Grant is {} grant){
                if(room.Game!="gta6"||room.Instance!=grant.Room||!friends.AreFriends(grant.From,grant.To)||
                    accounts.Current(i.Host)?.Id!=grant.From||accounts.Current(target)?.Id!=grant.To||
                    accounts.BrowserRequestSession(i.Host)!=grant.HostSession||accounts.BrowserRequestSession(target)!=grant.TargetSession){
                    invites.Remove(id);return Results.NotFound();
                }
                password=invitePasswords.Unprotect(grant.ProtectedPassword);
            }else if(room.Hash!=null)return Results.Conflict(new{error="Закрытая комната: подключитесь через список комнат и пароль."});
            var result=Issue(room,target,DateTimeOffset.UtcNow,password);
            if(result is IStatusCodeHttpResult{StatusCode:200})invites.Remove(id);
            return result;
        }
    }
    IResult Join(string target,GuestLanJoinRequest req){
        if(!req.Confirmed||!Guid.TryParseExact(req.HostId,"N",out _)||!PasswordValid(req.Password)||
           (req.OpenToClub?(req.Password!=null||!Guid.TryParseExact(req.RoomInstance,"N",out var expected)||expected==Guid.Empty):req.RoomInstance!=null))return Results.BadRequest();
        lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);
            if(!rooms.TryGetValue(req.HostId,out var room)||target==room.Host||!Ready(target,room.Club))return Results.NotFound();
            if(room.Hash!=null){
                var prior=attempts.GetValueOrDefault(target,(Since:now,Count:0));if(prior.Count>=5)return Results.StatusCode(429);attempts[target]=(prior.Since,prior.Count+1);
                if(req.OpenToClub)return OpenJoin(room,target,req.RoomInstance!);
                if(!PasswordMatches(room,req.Password))return Results.StatusCode(403);
            }else if(req.OpenToClub)return Results.NotFound();
            return CompleteJoin(room,target,now);
        }
    }
    IResult OpenJoin(Room room,string target,string instance){
        if(room.Game!="gta6"||room.Hash==null||room.OpenGrant is not {} grant||room.Instance!=instance||
           accounts.BrowserRequestSession(target) is not {} recipient)return Results.NotFound();
        // Room gate is held by Join. This additionally serializes guest lease
        // changes through admission, so a stale request cannot receive a grant.
        return accounts.WithOpenLanAdmission(room.Host,grant.HostGeneration,target,recipient,()=>{
            if(!ViceLink||!rooms.TryGetValue(room.Host,out var current)||current.Instance!=instance||
               current.OpenGrant!=grant||current.Expires<=DateTimeOffset.UtcNow||!Ready(room.Host,room.Club)||!Ready(target,room.Club))return Results.NotFound();
            string password;
            try{password=OpenProtector(room.Club,instance,grant.HostGeneration).Unprotect(grant.ProtectedPassword);}
            catch(CryptographicException){return Results.Conflict();}
            if(!GuestLanGames.ValidGtaPassword(password))return Results.Conflict();
            var now=DateTimeOffset.UtcNow;
            if(current.Expires<=now||!Ready(room.Host,room.Club)||!Ready(target,room.Club))return Results.NotFound();
            return CompleteJoin(current,target,now,password);
        });
    }
    IResult CompleteJoin(Room room,string target,DateTimeOffset now,string? openPassword=null){
        var result=Issue(room,target,now,openPassword:openPassword);
        if(result is IStatusCodeHttpResult{StatusCode:200})
            foreach(var invite in invites.Values.Where(i=>i.Host==room.Host&&i.Target==target).ToArray())invites.Remove(invite.Id);
        return result;
    }
    IResult Issue(Room room,string target,DateTimeOffset now,string? friendPassword=null,string? openPassword=null){
        if(friendPassword!=null&&openPassword!=null)return Results.Conflict();
        var receipt=attendance.Issue(room.Host,target,now);if(receipt==null)return Results.StatusCode(429);
        inviteHistory.Clear(room.Host,target);
        return Results.Ok(new GuestLanJoin(room.Game,room.Address,room.Port,receipt,friendPassword,openPassword,room.Game=="gta6"?room.Instance:null));
    }
    IResult Attendance(string target,GuestLanAttendanceUpdate req){if(!req.Confirmed||!Guid.TryParseExact(req.Receipt,"N",out _))return Results.BadRequest();lock(gate){var now=DateTimeOffset.UtcNow;Prune(now);return attendance.Update(target,req.Receipt,req.Joined,now)?Results.NoContent():Results.NotFound();}}
    // HTTP smoke tests use loopback, which must never be treated as a private LAN peer.
    internal static void GtaSelfTest(Database db,string root,GuestAccounts accounts,Func<string,string,GuestAccountGrant> register){
        var store=new Store(db);store.ConfigureClub("TEST");
        var pcs=store.CreateBatch([new("PC01","PC01","TEST"),new("PC02","PC02","TEST")]);
        var host=pcs[0].Id;var peer=pcs[1].Id;
        File.WriteAllText(Path.Combine(root,"guest-support.json"),Database.Json(new[]{host,peer}));
        var friends=new GuestFriends(db,accounts);
        var api=new GuestLanRooms(store,new GuestSupport(root),new GamePresetLibrary(db),accounts,friends);
        foreach(var pc in pcs)store.Poll(pc.Id,new Snapshot(pc.Machine,"Windows",[],null,ReleaseVersion.Current),false);
        const string address="192.168.10.11",password="TestRoom-6924";
        var open=new GuestLanOpen("gta6",27460,[address],true,Password:password,Preset:new());
        var join=new GuestLanJoinRequest(host,password,true);
        static int? Code(IResult r)=>(r as IStatusCodeHttpResult)?.StatusCode;
        if(Code(api.Open(host,address,open))!=400)throw new InvalidOperationException("Anonymous GTA host");
        var hostGrant=register(host,"RoomHost");
        if(Code(api.Open(host,address,open))!=403)throw new InvalidOperationException("GTA hosting enabled by default");
        api.SetViceLink(true);
        if(Code(api.Open(host,address,open with{Password=null}))!=400||Code(api.Open(host,address,open with{Password="weak"}))!=400||
           Code(api.Open(host,address,open with{Port=27461}))!=400||Code(api.Open(host,"192.168.10.12",open))!=400||
           Code(api.Open(host,address,open))!=204||Code(api.Join(peer,join))!=404)
            throw new InvalidOperationException("GTA room publication or anonymous join");
        var peerGrant=register(peer,"RoomPeer");
        var source=accounts.Current(host)!;var target=accounts.Current(peer)!;
        var direct=new GuestFriendInvite(target.Id,true,password);
        var accept=new GuestLanDecision(true,true);
        void Befriend(){
            if(Code(friends.Request(source,new(target.Nick)))!=204||Code(friends.Decide(target,new(source.Id,"accept")))!=204)
                throw new InvalidOperationException("GTA friend setup");
        }
        if(Code(api.InviteFriend(host,direct))!=400)throw new InvalidOperationException("Non-friend invite");
        Befriend();
        if(Code(api.InviteFriend(host,direct with{ViceLinkPassword="WrongRoom-12"}))!=400||
           Code(api.Invite(new(host,[peer],true)))!=204)throw new InvalidOperationException("GTA invite password check");
        var ordinary=api.Pending(peer).Single();
        if(ordinary.ViceLinkFriend||Code(api.Decide(peer,ordinary.Id,accept))!=409||Code(api.InviteFriend(host,direct))!=204)
            throw new InvalidOperationException("GTA admin invite granted access");
        var revoked=api.Pending(peer).Single();
        if(Code(api.Decide(peer,ordinary.Id,accept))!=404||Code(friends.Decide(target,new(source.Id,"remove")))!=204||
           Code(api.Decide(peer,revoked.Id,accept))!=404)throw new InvalidOperationException("Stale friend invite");
        Befriend();
        if(Code(api.InviteFriend(host,direct))!=204)throw new InvalidOperationException("GTA friend invite");
        var invite=api.Pending(peer).Single();
        if(!invite.ViceLinkFriend||!invite.Locked||Database.Json(api.Control()).Contains(password)||
           Database.Json(api.Lobby(peer,"TEST")).Contains(password)||Database.Json(api.Lobby(host,"TEST")).Contains(password)||
           Code(api.Decide(host,invite.Id,accept))!=404||Code(api.Decide(peer,invite.Id,new(true,false)))!=400||
           api.Decide(peer,invite.Id,accept) is not IValueHttpResult{Value:GuestLanJoin{ViceLinkPassword:password,RoomInstance:var friendInstance}}||friendInstance!=api.rooms[host].Instance||
           Code(api.Decide(peer,invite.Id,accept))!=404)throw new InvalidOperationException("GTA friend invite disclosure or replay");
        var listed=api.List("TEST");
        if(listed is not [{Game:"gta6",Name:"GTA 6 Vice Link",Locked:true}]||api.List("OTHER").Length!=0||
           Database.Json(listed).Contains(password)||Database.Json(listed).Contains(address)||
           Code(api.Join(peer,join with{Password=null}))!=403||Code(api.Join(peer,join with{Password="WrongRoom-12"}))!=403||
           api.Join(peer,join) is not IValueHttpResult{Value:GuestLanJoin{Game:"gta6",Address:address,Port:27460,Receipt:not null,ViceLinkPassword:null,RoomInstance:var privateInstance}}||privateInstance!=listed[0].RoomInstance)
            throw new InvalidOperationException("GTA room isolation or join");
        api.SetViceLink(false);
        if(Code(api.Join(peer,join))!=404||Code(api.Open(host,address,open))!=403)throw new InvalidOperationException("Disabled GTA room");
        api.SetViceLink(true);
        if(Code(api.Open(host,address,open))!=204)throw new InvalidOperationException("GTA hosting not restored");
        IResult Scoped(string station,GuestAccountGrant grant,Func<IResult> action)=>(IResult)accounts.WithGuestSession(station,grant.Token,
            ()=>ValueTask.FromResult<object?>(action())).AsTask().GetAwaiter().GetResult()!;
        var modern=open with{OpenToClub=true};
        if(Code(api.Open(host,address,modern))!=404||Code(Scoped(host,hostGrant,()=>api.Open(host,address,modern with{Password="weak"})))!=400)
            throw new InvalidOperationException("Open GTA requires current host profile and strong transport password");
        GuestLanRoomView Publish(){
            if(Code(Scoped(host,hostGrant,()=>api.Open(host,address,modern)))!=204)throw new InvalidOperationException("Explicit modern GTA room publication");
            var view=api.List("TEST").Single();
            if(!GuestLanGames.OpenGtaRoom(view)||!view.Locked||!view.OpenToClub||view.RoomInstance is not {Length:32})
                throw new InvalidOperationException("Open GTA needs distinct metadata and transport lock");
            return view;
        }
        var modernView=Publish();
        var modernJoin=new GuestLanJoinRequest(host,null,true,true,modernView.RoomInstance);
        IResult Modern(GuestLanJoinRequest? request=null)=>Scoped(peer,peerGrant,()=>api.Join(peer,request??modernJoin));
        void ResetAttempts()=>api.attempts.Clear(); // isolates independent synthetic cases, never called on a live server
        ResetAttempts();
        if(Code(api.Join(peer,modernJoin))!=404||Code(Scoped(host,hostGrant,()=>api.Join(peer,modernJoin)))!=404||
           Code(Modern(modernJoin with{RoomInstance=Guid.NewGuid().ToString("N")}))!=404||
           Code(Modern(modernJoin with{Password=password}))!=400||Code(Modern(modernJoin with{RoomInstance=null}))!=400)
            throw new InvalidOperationException("Open GTA scope, explicit request, exact instance");
        ResetAttempts();
        if(Code(api.Join(peer,join with{Password=null}))!=403||Code(api.Join(peer,join with{Password="WrongRoom-12"}))!=403||
           api.Join(peer,join) is not IValueHttpResult{Value:GuestLanJoin{OpenTransportPassword:null,ViceLinkPassword:null}})
            throw new InvalidOperationException("Open room changed legacy password requirements");
        ResetAttempts();
        if(Code(api.Invite(new(host,[peer],true)))!=204)throw new InvalidOperationException("Open room invite setup");
        var visible=Database.Json(api.List("TEST"))+Database.Json(api.Control())+Database.Json(api.Lobby(peer,"TEST"))+Database.Json(api.Pending(peer));
        if(visible.Contains(password)||visible.Contains(address)||visible.Contains("ProtectedPassword")||visible.Contains("OpenTransportPassword")||api.List("OTHER").Length!=0)
            throw new InvalidOperationException("Open GTA directory leaked connection material");
        if(Modern() is not IValueHttpResult{Value:GuestLanJoin{OpenTransportPassword:password,ViceLinkPassword:null,RoomInstance:var admitted,Receipt:not null}}||admitted!=modernView.RoomInstance)
            throw new InvalidOperationException("Authorized open GTA admission");
        api.attempts[peer]=(DateTimeOffset.UtcNow,5);
        if(Code(Modern())!=429)throw new InvalidOperationException("Open GTA bypassed attempt budget");
        ResetAttempts();
        var newView=Publish();
        if(newView.RoomInstance==modernView.RoomInstance||Code(Modern())!=404)throw new InvalidOperationException("Old GTA instance replay");
        modernJoin=modernJoin with{RoomInstance=newView.RoomInstance};
        // Force a corrupt protected value in the synthetic in-memory room; no grant/attendance may be issued.
        var current=api.rooms[host];
        api.rooms[host]=current with{OpenGrant=current.OpenGrant! with{ProtectedPassword="fixture-corrupt"}};
        if(Code(Modern())!=409||api.attendance.For(host).Length!=0)throw new InvalidOperationException("Corrupt open GTA grant disclosed or issued attendance");
        api.rooms[host]=current with{OpenGrant=current.OpenGrant! with{HostGeneration=Guid.NewGuid().ToString("N")}};
        if(Code(Modern())!=404)throw new InvalidOperationException("Wrong host generation accepted");
        api.rooms[host]=current;
        // Exercise the same admission/Issue path with a full synthetic room ledger; avoid Prune removing the synthetic station rows.
        for(int i=0;i<100;i++)api.attendance.Issue(host,"fixture-"+i,DateTimeOffset.UtcNow);
        if(Code(Scoped(peer,peerGrant,()=>{lock(api.gate)return api.OpenJoin(current,peer,current.Instance);}))!=429)
            throw new InvalidOperationException("Open GTA returned secret when attendance was full");
        api.attendance.RemoveHost(host);ResetAttempts();
        api.rooms[host]=current with{Club="OTHER"};
        if(Code(Modern())!=404)throw new InvalidOperationException("Cross-club GTA admission");
        modernJoin=modernJoin with{RoomInstance=Publish().RoomInstance};
        api.rooms[host]=api.rooms[host] with{Expires=DateTimeOffset.UtcNow.AddSeconds(-1)};
        if(Code(Modern())!=404)throw new InvalidOperationException("Expired GTA admission");
        modernJoin=modernJoin with{RoomInstance=Publish().RoomInstance};
        var stale=Scoped(peer,peerGrant,()=>{register(peer,"RoomPeerReplacement");return api.Join(peer,modernJoin);});
        if(Code(stale)!=404||Code(Modern())!=403)throw new InvalidOperationException("Recipient changed under earlier GTA request");
        // Open publication is tied to the host generation; replacing host profile invalidates every future grant.
        register(host,"RoomHostReplacement");
        if(api.List("TEST").Length!=0)throw new InvalidOperationException("Open GTA host generation retained after logout/replacement");
        Console.WriteLine("PASS: open GTA explicit scoped admission, legacy lock, instance, generation, isolation, rate, attendance and protected secret failure");
        accounts.ApplySupportPolicy([host],false,()=>{});
        if(Code(api.Join(peer,join))!=404)throw new InvalidOperationException("Revoked GTA host");
        Console.WriteLine("PASS: guest-only Vice Link host, password, club isolation, join and revocation");
    }
    internal static void SelfTest(){
        GuestLanAttendance.SelfTest();GuestLanChat.SelfTest();GuestLanInviteHistory.SelfTest();Cs2RoomProbe.SelfTest();Cs2MatchControl.SelfTest();GuestLanTeams.SelfTest();GamePresetLibrary.SelfTest();
        var salt=RandomNumberGenerator.GetBytes(32);var room=new Room("host","club","cs2","192.168.1.2",27015,DateTimeOffset.UtcNow.AddMinutes(1),"Тест",GuestGamePresets.Default("cs2"),salt,PasswordHash("test123",salt));
        if(!PasswordMatches(room,"test123")||PasswordMatches(room,"wrong")||PasswordMatches(room,null)||!PasswordMatches(room with{Hash=null,Salt=null},null))throw new InvalidOperationException("Room password contract failed");
        Console.WriteLine("PASS: password protected room directory");
    }
    internal void Map(RouteGroupBuilder admin,RouteGroupBuilder agent,Func<HttpContext,string> bearer){
        bool Auth(HttpContext c,string id)=>store.Auth(id,bearer(c))&&support.AccountsEnabled(id)&&accounts.Current(id)!=null;
        admin.MapGet("/game-rooms",()=>Results.Ok(List(null)));
        admin.MapGet("/game-rooms/control",()=>Results.Ok(Control()));
        admin.MapGet("/game-rooms/presets",()=>Results.Ok(library.List()));
        admin.MapPost("/game-rooms/presets",(HttpContext c,SaveGamePreset req)=>AdminSessions.SameOrigin(c)?library.Save(req):Results.Unauthorized());
        admin.MapPost("/game-rooms/presets/delete",(HttpContext c,DeleteGamePreset req)=>AdminSessions.SameOrigin(c)?library.Delete(req):Results.Unauthorized());
        admin.MapPost("/game-rooms/prepare",(HttpContext c,GuestLanPrepare req)=>AdminSessions.SameOrigin(c)?Prepare(req):Results.Unauthorized());
        admin.MapPost("/game-rooms/match-action",(HttpContext c,Cs2MatchRequest req)=>AdminSessions.SameOrigin(c)?MatchAction(req,c.RequestAborted):Task.FromResult(Results.Unauthorized()));
        admin.MapPost("/game-rooms/control-action",(HttpContext c,GuestLanAdminAction req)=>AdminSessions.SameOrigin(c)?ControlAction(req):Results.Unauthorized());
        admin.MapPost("/game-rooms/invite",(HttpContext c,GuestLanInviteRequest req)=>AdminSessions.SameOrigin(c)?Invite(req):Results.Unauthorized());
        agent.MapGet("/game-rooms",(HttpContext c,string id)=>!Auth(c,id)||store.ClubOf(id) is not {} club?Results.Unauthorized():Results.Ok(List(club)));
        agent.MapGet("/game-rooms/lobby",(HttpContext c,string id)=>!Auth(c,id)||store.ClubOf(id) is not {} club?Results.Unauthorized():Results.Ok(Lobby(id,club)));
        agent.MapPost("/game-rooms/invite-friend",(HttpContext c,string id,GuestFriendInvite req)=>!Auth(c,id)?Results.Unauthorized():InviteFriend(id,req));
        agent.MapPost("/game-rooms/invite-peers",(HttpContext c,string id,GuestLanPeerInvite req)=>!Auth(c,id)?Results.Unauthorized():InvitePeers(id,req));
        agent.MapGet("/game-rooms/chat/{hostId}",(HttpContext c,string id,string hostId)=>!Auth(c,id)?Results.Unauthorized():ReadChat(id,hostId));
        agent.MapPost("/game-rooms/chat/{hostId}",(HttpContext c,string id,string hostId,GuestLanChatSend req)=>!Auth(c,id)?Results.Unauthorized():SendChat(id,hostId,req));
        agent.MapPost("/game-rooms/attendance",(HttpContext c,string id,GuestLanAttendanceUpdate req)=>!Auth(c,id)?Results.Unauthorized():Attendance(id,req));
        agent.MapPost("/game-rooms/join",(HttpContext c,string id,GuestLanJoinRequest req)=>!Auth(c,id)?Results.Unauthorized():Join(id,req));
        agent.MapPost("/game-rooms/launch",(HttpContext c,string id,GuestLanLaunchReport req)=>!Auth(c,id)?Results.Unauthorized():LaunchReport(id,req));
        agent.MapPost("/game-rooms/open",(HttpContext c,string id,GuestLanOpen req)=>!Auth(c,id)?Task.FromResult(Results.Unauthorized()):OpenFromAgent(id,c.Connection.RemoteIpAddress?.MapToIPv4().ToString(),req,c.RequestAborted));
        agent.MapPost("/game-rooms/extend",(HttpContext c,string id,GuestLanExtend req)=>!Auth(c,id)?Results.Unauthorized():Extend(id,c.Connection.RemoteIpAddress?.MapToIPv4().ToString(),req));
        agent.MapPost("/game-rooms/close",(HttpContext c,string id,GuestLanDecision req)=>{if(!Auth(c,id))return Results.Unauthorized();if(!req.Confirmed)return Results.BadRequest();lock(gate)RemoveHost(id);return Results.NoContent();});
        agent.MapPost("/game-rooms/invite",(HttpContext c,string id,GuestLanNames req)=>!Auth(c,id)?Results.Unauthorized():InviteNames(id,req));
        agent.MapGet("/game-rooms/invitations",(HttpContext c,string id)=>!Auth(c,id)?Results.Unauthorized():Results.Ok(Pending(id)));
        agent.MapPost("/game-rooms/invitations/{inviteId}",(HttpContext c,string id,string inviteId,GuestLanDecision req)=>!Auth(c,id)?Results.Unauthorized():Decide(id,inviteId,req));
    }
}
