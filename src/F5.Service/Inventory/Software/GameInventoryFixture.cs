using F5.Shared;

static partial class SoftwareInventory {
    internal static void GameInventorySelfTest(){
        var root=Path.Combine(Path.GetTempPath(),"f5-games-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try{
            string Dir(params string[] segments){var path=Path.Combine(new[]{root}.Concat(segments).ToArray());Directory.CreateDirectory(path);return path;}
            void FileAt(string path,string content="fixture"){Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,content);}
            var steam=Dir("SteamLibrary");var steamApps=Dir("SteamLibrary","steamapps");
            Dir("SteamLibrary","steamapps","common","Fixture Registered");
            Dir("SteamLibrary","steamapps","common","Fixture Partial");
            Dir("SteamLibrary","steamapps","common","Fixture Folder");
            FileAt(Path.Combine(steamApps,"common","Fixture Nested","Binaries","Win64","fixture.exe"));
            Dir("SteamLibrary","steamapps","common","Steamworks Shared");
            FileAt(Path.Combine(steamApps,"appmanifest_101.acf"),""" "AppState" { "appid" "101" "name" "Fixture Registered" "installdir" "Fixture Registered" "StateFlags" "4" "buildid" "500" } """);
            FileAt(Path.Combine(steamApps,"appmanifest_102.acf"),""" "AppState" { "appid" "102" "name" "Fixture Partial" "installdir" "Fixture Partial" "StateFlags" "2" "buildid" "501" } """);
            FileAt(Path.Combine(steamApps,"appmanifest_103.acf"),""" "AppState" { "appid" "103" "name" "Fixture Unknown" "installdir" "Fixture Unknown" "StateFlags" "4" "buildid" "502" } """);
            var epic=Dir("EpicManifests");var gamePath=Dir("Epic Games","Fixture Epic");
            FileAt(Path.Combine(epic,"fixture.item"),System.Text.Json.JsonSerializer.Serialize(new{DisplayName="Fixture Epic",InstallLocation=gamePath,bIsIncompleteInstall=true,CatalogNamespace="ns",CatalogItemId="item",AppName="app",AppVersionString="1.0"}));
            var games=Dir("Games");
            FileAt(Path.Combine(games,"Fixture Standalone","Bin","Win64","fixture.exe"));
            Dir("Games","Fixture Empty");
            FileAt(Path.Combine(games,"Utilities","tool.exe"));
            FileAt(Path.Combine(games,"Steam","steam.exe"));
            var direct=Dir("Program Files (x86)");
            FileAt(Path.Combine(direct,"Overwatch","_retail_","Overwatch.exe"));
            FileAt(Path.Combine(direct,"Ordinary Utility","tool.exe"));
            // The same folder can be reached from two recognized roots; never follow
            // redirected directories. Symlink creation may be disabled on Windows CI.
            var link=Path.Combine(games,"Fixture Redirect");
            bool linked=false;
            try{Directory.CreateSymbolicLink(link,Path.Combine(games,"Fixture Standalone"));linked=true;}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or PlatformNotSupportedException){}
            var rows=ScanGames([steam],epic,[(games,"Локальная папка (кандидат)"),(Path.Combine(root,"Epic Games"),"Epic Games")],[direct],false,OrdinaryChain,_=>"E:");
            void Expect(string name,string evidence,string? id=null,string? build=null){
                var row=rows.SingleOrDefault(r=>r.Name==name);
                if(row==null||row.Evidence!=evidence||row.Drive!="E:"||row.ProductId!=id||row.BuildVersion!=build||!GameEvidence.Valid(row))
                    throw new Exception("Inventory fixture wrong evidence: "+name);
            }
            Expect("Fixture Registered","manifest","101","500");
            Expect("Fixture Partial","partial","102");
            Expect("Fixture Unknown","unknown","103");
            Expect("Fixture Folder","folder");
            Expect("Fixture Nested","files");
            Expect("Fixture Epic","partial","ns:item:app");
            Expect("Fixture Standalone","files");
            Expect("Fixture Empty","folder");
            Expect("Overwatch","files");
            if(rows.Any(r=>r.Name is "Utilities" or "Steam" or "Ordinary Utility" or "Steamworks Shared" or "Fixture Redirect"))
                throw new Exception("Ordinary, redirected or launcher folders became games");
            if(linked)Directory.Delete(link);
            var second=Dir("SteamLibrary2");var secondApps=Dir("SteamLibrary2","steamapps");Dir("SteamLibrary2","steamapps","common","Fixture Registered");
            File.Copy(Path.Combine(steamApps,"appmanifest_101.acf"),Path.Combine(secondApps,"appmanifest_101.acf"));
            var duplicates=ScanGames([steam,second],null,[],[],false,OrdinaryChain,_=>"E:");
            if(duplicates.Count(r=>r.ProductId=="101")!=2)throw new Exception("Distinct copies on one drive were merged");
            var complete=ScanGames([steam],epic,[(games,"Локальная папка (кандидат)")],[direct],true,OrdinaryChain,_=>"E:");
            if(!complete.Any(r=>r.Name=="Fixture Registered")||complete.Any(r=>r.Evidence is "partial" or "unknown" or "folder"))
                throw new Exception("Guest/complete scan accepted ambiguous evidence");
            if(GameEvidence.Manifest(rows.Single(r=>r.Name=="Fixture Partial"))||!GameEvidence.Manifest(rows.Single(r=>r.Name=="Fixture Registered"))||
               GameEvidence.Valid(new("Fixture","Steam","D:","101","500","partial"))||
               GameEvidence.Valid(new("Fixture","Steam","D:","101",null,"files"))||
               GameEvidence.Valid(new("Fixture","Steam","D:",Evidence:"arbitrary")))
                throw new Exception("Inventory evidence contract failed");
            Console.WriteLine("PASS: game inventory evidence, orphan/partial manifests, nested binaries, known direct games and bounded private/launcher exclusion");
        }finally{Directory.Delete(root,true);}
    }
}
