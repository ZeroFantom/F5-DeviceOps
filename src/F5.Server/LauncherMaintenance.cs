using F5.Shared;

// Manual, evidence-based client maintenance. No installer, launcher or game is started by this store.
sealed class LauncherMaintenance(Database database,SoftwareStore software){
    readonly object gate=new();
    internal sealed record Entry(string Launcher,string State,string BeforeVersion,string? AfterVersion,DateTimeOffset Started,DateTimeOffset? Finished,string Actor,string? FinishedBy,string? Note,string? BeforeScanJobId,string? AfterScanJobId);
    internal sealed record Request(bool Confirm,string? Note=null);
    static string Key(string id,string launcher){
        if(!Guid.TryParseExact(id,"N",out _)||LauncherWorkflow.Find(launcher)==null)throw new InvalidDataException("Неизвестный лаунчер.");
        return "launcher-maintenance:"+id+":"+launcher;
    }
    static bool Fresh(PcSoftware? sample,DateTimeOffset now)=>sample!=null&&sample.At<=now.AddSeconds(5)&&now-sample.At<=TimeSpan.FromMinutes(3);
    static InstalledComponent? Client(PcSoftware? sample,string launcher)=>sample==null?null:(sample.Launchers??[]).Concat(sample.AdditionalLaunchers??[]).SingleOrDefault(x=>x.Key==launcher);
    static bool Eligible(InstalledComponent? client)=>client!=null&&LauncherLocation.Candidate(client)&&(client.Evidence=="Исполняемый файл"||client.Key=="steam"&&client.Evidence=="Steam client manifest");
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
                if(!Fresh(sample,now)||!Eligible(client))throw new InvalidDataException("Нужен свежий отчёт с однозначным клиентом на C: и подтверждённой версией.");
                next=new(launcher,"active",client!.Version!,null,now,null,actor,null,null,sample!.ScanJobId,null);
            }else{
                if(previous?.State!="active")throw new InvalidDataException("Нет активной операции.");
                if(action=="cancel"){
                    if(string.IsNullOrWhiteSpace(request.Note))throw new InvalidDataException("Укажите причину завершения без подтверждения.");
                    next=previous with{State="unverified",Finished=now,FinishedBy=actor,Note=request.Note.Trim()};
                }else if(action=="finish"){
                    var sample=software.ReadSample(id);var client=Client(sample,launcher);
                    if(!Fresh(sample,now)||sample!.At<=previous.Started||string.IsNullOrEmpty(sample.ScanJobId)||sample.ScanJobId==previous.BeforeScanJobId||!Eligible(client))
                        throw new InvalidDataException("Запросите новую проверку ПО после обслуживания. Нужен свежий отчёт с ID задания и клиентом на C:.");
                    next=previous with{State=Outcome(previous.BeforeVersion,client!.Version!),AfterVersion=client.Version,Finished=now,FinishedBy=actor,Note=request.Note?.Trim(),AfterScanJobId=sample.ScanJobId};
                }else throw new InvalidDataException("Неизвестная операция.");
            }
            using var t=c.BeginTransaction();Database.Put(c,t,"settings",key,Database.Json(next));t.Commit();return next;
        }
    }
    internal static string Outcome(string before,string after){
        if(string.Equals(before,after,StringComparison.Ordinal))return "unchanged";
        if(!Version.TryParse(before,out var a)||!Version.TryParse(after,out var b))return "changed-unclassified";
        return b>a?"version-increased":b<a?"version-decreased":"changed-unclassified";
    }
    internal static void SelfTest(){
        if(Outcome("1.2.3","1.2.4")!="version-increased"||Outcome("1.2.4","1.2.3")!="version-decreased"||
           Outcome("1.2","1.2")!="unchanged"||Outcome("build-a","build-b")!="changed-unclassified")throw new Exception("Launcher maintenance version comparison");
    }
}
