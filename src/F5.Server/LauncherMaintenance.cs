using F5.Shared;

// Manual, evidence-based client maintenance. No installer, launcher or game is started by this store.
sealed class LauncherMaintenance(Database database,SoftwareStore software){
    readonly object gate=new();
    internal sealed record Entry(string Launcher,string State,string BeforeVersion,string? AfterVersion,DateTimeOffset Started,DateTimeOffset? Finished,string Actor,string? FinishedBy,string? Note,string? BeforeScanJobId,string? AfterScanJobId,string? InstallDrive=null,string? InstallPath=null);
    internal sealed record Request(bool Confirm,string? Note=null);
    static string Key(string id,string launcher){
        if(!Guid.TryParseExact(id,"N",out _)||LauncherWorkflow.Find(launcher)==null)throw new InvalidDataException("Неизвестный лаунчер.");
        return "launcher-maintenance:"+id+":"+launcher;
    }
    static bool Fresh(PcSoftware? sample,DateTimeOffset now)=>sample!=null&&sample.At<=now.AddSeconds(5)&&now-sample.At<=TimeSpan.FromMinutes(3);
    static InstalledComponent? Client(PcSoftware? sample,string launcher)=>sample==null?null:(sample.Launchers??[]).Concat(sample.AdditionalLaunchers??[]).SingleOrDefault(x=>x.Key==launcher);
    static bool Eligible(InstalledComponent? client)=>client!=null&&LauncherLocation.Candidate(client)&&(client.Evidence=="Исполняемый файл"||client.Key=="steam"&&client.Evidence=="Steam client manifest");
    // Before support for D: only C: could start a maintenance record.
    static bool SameClient(Entry previous,InstalledComponent current)=>
        (previous.InstallDrive??"C:")==current.InstallDrive&&
        (previous.InstallDrive==null||string.Equals(previous.InstallPath,current.InstallPath,StringComparison.OrdinalIgnoreCase));
    static Entry? ReadCore(Microsoft.Data.Sqlite.SqliteConnection c,string key){
        using var cmd=Database.Command(c,null,"SELECT payload FROM settings WHERE id=$id",("$id",key));
        return cmd.ExecuteScalar() is string json?Database.Decode<Entry>(json):null;
    }
    internal Entry? Read(string id,string launcher){lock(gate){using var c=database.Open();return ReadCore(c,Key(id,launcher));}}
    internal Entry Change(string id,string launcher,string action,Request request,string actor,DateTimeOffset now){
        if(!request.Confirm||string.IsNullOrWhiteSpace(actor)||actor.Length>128)throw new InvalidDataException("Требуется подтверждение сотрудника.");
        if(request.Note?.Length>500||request.Note?.Any(char.IsControl)==true)throw new InvalidDataException("Примечание: не более 500 символов.");
        lock(gate){
            var key=Key(id,launcher);using var c=database.Open();var previous=ReadCore(c,key);Entry next;
            if(action=="start"){
                if(previous?.State=="active")throw new InvalidDataException("Сначала завершите предыдущую операцию.");
                var sample=software.ReadSample(id);var client=Client(sample,launcher);
                if(!Fresh(sample,now)||!Eligible(client))throw new InvalidDataException("Нужен свежий отчёт с единственным клиентом на C: или D: и подтверждённой версией.");
                next=new(launcher,"active",client!.Version!,null,now,null,actor,null,null,sample!.ScanJobId,null,client.InstallDrive,client.InstallPath);
            }else{
                if(previous?.State!="active")throw new InvalidDataException("Нет активной операции.");
                if(action=="cancel"){
                    if(string.IsNullOrWhiteSpace(request.Note))throw new InvalidDataException("Укажите причину завершения без подтверждения.");
                    next=previous with{State="unverified",Finished=now,FinishedBy=actor,Note=request.Note.Trim()};
                }else if(action=="finish"){
                    var sample=software.ReadSample(id);var client=Client(sample,launcher);
                    if(!Fresh(sample,now)||sample!.At<=previous.Started||string.IsNullOrEmpty(sample.ScanJobId)||sample.ScanJobId==previous.BeforeScanJobId||!Eligible(client))
                        throw new InvalidDataException("Запросите новую проверку ПО после обслуживания. Нужен свежий отчёт с ID задания и клиентом на C: или D:.");
                    if(!SameClient(previous,client!))throw new InvalidDataException("После обслуживания обнаружена другая копия лаунчера. Проверьте путь и диск.");
                    next=previous with{State=Outcome(launcher,previous.BeforeVersion,client!.Version!),AfterVersion=client.Version,Finished=now,FinishedBy=actor,Note=request.Note?.Trim(),AfterScanJobId=sample.ScanJobId};
                }else throw new InvalidDataException("Неизвестная операция.");
            }
            using var t=c.BeginTransaction();Database.Put(c,t,"settings",key,Database.Json(next));t.Commit();return next;
        }
    }
    internal static string Outcome(string launcher,string before,string after){
        if(string.Equals(before,after,StringComparison.Ordinal))return "unchanged";
        return LauncherWorkflow.CompareVersions(launcher,before,after) switch{
            >0=>"version-increased",
            <0=>"version-decreased",
            _=>"changed-unclassified"
        };
    }
    internal static void SelfTest(){
        var client=new InstalledComponent("epic","installed","1.2.3",null,null,"Исполняемый файл","D:",@"D:\Games\Epic\EpicGamesLauncher.exe");
        var entry=new Entry("epic","active","1.2.2",null,DateTimeOffset.UtcNow,null,"sample",null,null,null,null,"D:",client.InstallPath);
        if(!Eligible(client)||!SameClient(entry,client)||SameClient(entry,client with{InstallDrive="C:"})||
           SameClient(entry,client with{InstallPath=@"D:\Games\Other\EpicGamesLauncher.exe"})||
           SameClient(entry with{InstallDrive=null,InstallPath=null},client)||Eligible(client with{InstallDrive="ambiguous"}))
            throw new Exception("Launcher maintenance drive and path");
        if(Outcome("epic","1.2.3","1.2.4")!="version-increased"||Outcome("epic","1.2.4","1.2.3")!="version-decreased"||
           Outcome("epic","1.2","1.2")!="unchanged"||Outcome("epic","build-a","build-b")!="changed-unclassified"||
           Outcome("steam","1760000000","1760000001")!="version-increased"||Outcome("steam","1760000001","1760000000")!="version-decreased"||
           Outcome("steam","unknown","1760000001")!="changed-unclassified")throw new Exception("Launcher maintenance version comparison");
    }
}
