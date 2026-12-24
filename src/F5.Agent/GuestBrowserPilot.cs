using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Threading;
using F5.Shared;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;

namespace F5.AgentInternal;

/// <summary>Chrome sessions always use a new temporary profile and an explicitly verified driver.</summary>
internal static class GuestBrowserPilot {
    static string Chrome=>BrowserAutomation.Chrome;
    static string Manual=>BrowserAutomation.Root;
    static string ManualFile=>Path.Combine(Manual,"chromedriver.exe");
    static string ManualDigest=>Path.Combine(Manual,"chromedriver.sha256");
    // Cache the short-lived capability hint only. Every launch verifies the
    // file again, independently of the hint, just before creating the driver.
    static readonly object readinessGate=new();
    static long checkAfter;
    static bool ready;
    internal static bool Ready{
        get{
            lock(readinessGate){
                var now=Environment.TickCount64;
                if(now>=checkAfter){
                    ready=VerifiedFolder()!=null;
                    checkAfter=now+(ready?10000:1000);
                }
                return ready;
            }
        }
    }

    static string? VerifiedFolder(){
        if(!Ordinary(Chrome))return null;
        if(BrowserAutomation.Current is {} p&&Ordinary(Path.Combine(p.Folder,"chromedriver.exe"))&&p.Installed())return p.Folder;
        return HashMatches(ManualFile,ManualDigest)?Manual:null;
    }

    static bool Ordinary(string path){
        try{
            if(!File.Exists(path))return false;
            for(var current=path;current!=null;current=Path.GetDirectoryName(current))
                if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }catch{return false;}
    }
    static bool HashMatches(string driver,string digest){
        try{
            if(!Ordinary(driver)||!Ordinary(digest)||new FileInfo(digest).Length>128)return false;
            var expected=File.ReadAllText(digest).Trim();
            if(expected.Length!=64||!expected.All(Uri.IsHexDigit))return false;
            using var stream=File.OpenRead(driver);
            return string.Equals(Convert.ToHexString(SHA256.HashData(stream)),expected,StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }

    internal static async Task<GuestActionResult> Run(string kind,string value,Func<bool> allowed,CancellationToken ct){
        if(!GuestBrowserCommands.Pilot(kind)||!GuestBrowserCommands.Valid(kind,value)||!Ready||!allowed()||!GuestUiAutomation.GuestDesktop())return new(false,"Пилот браузера недоступен. Обратитесь к администратору.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        bool Guard(){
            if(limit.IsCancellationRequested)return false;
            var check=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(()=>{try{check.TrySetResult(!limit.IsCancellationRequested&&allowed());}catch{check.TrySetResult(false);}});
            try{return check.Task.WaitAsync(TimeSpan.FromSeconds(1),limit.Token).GetAwaiter().GetResult()&&GuestUiAutomation.GuestDesktop()&&!GuestResources.GameRunning();}catch{return false;}
        }
        try{
            var result=await Task.Run(()=>RunPlan(kind,value,Guard,limit.Token),limit.Token);
            if(result==null||limit.IsCancellationRequested||!allowed()||!GuestUiAutomation.GuestDesktop())return new(false,"Действие не подтверждено или разрешение отозвано. Повтор автоматически не выполняется.");
            if(result.Url==null)return new(true,result.Message);
            if(!GuestBrowserCommands.WikiPage(result.Url))return new(false,"Адрес результата не подтверждён.");
            using var process=Process.Start(new ProcessStartInfo(result.Url){UseShellExecute=true});
            return new(true,result.Message+" Адрес передан обычному браузеру; проверьте окно.");
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return new(false,"Поиск через Selenium не подтверждён. Проверьте Chrome, ChromeDriver и политики клуба.");}
    }

    // A visible assistant session owns its driver, temporary profile and window.
    internal static ChromeDriver StartInteractive(Action guard){
        guard();
        if(VerifiedFolder() is not {} folder)throw new InvalidOperationException();
        var service=ChromeDriverService.CreateDefaultService(folder,"chromedriver.exe");
        try{
            service.HideCommandPromptWindow=true;
            service.InitializationTimeout=TimeSpan.FromSeconds(10);
            var options=new ChromeOptions{BinaryLocation=Chrome,PageLoadStrategy=PageLoadStrategy.Eager,UnhandledPromptBehavior=UnhandledPromptBehavior.Ignore};
            options.AddExcludedArgument("disable-popup-blocking");
            options.AddUserProfilePreference("credentials_enable_service",false);
            options.AddUserProfilePreference("profile.password_manager_enabled",false);
            options.AddUserProfilePreference("profile.default_content_setting_values.notifications",2);
            options.AddUserProfilePreference("profile.default_content_setting_values.automatic_downloads",2);
            guard();
            return new ChromeDriver(service,options,TimeSpan.FromSeconds(12));
        }catch{service.Dispose();throw;}
    }

    internal static bool VerifyYouTube(Func<bool> guard){
        if(!guard()||VerifiedFolder() is not {} folder)return false;
        using var service=ChromeDriverService.CreateDefaultService(folder,"chromedriver.exe");
        service.HideCommandPromptWindow=true;
        service.InitializationTimeout=TimeSpan.FromSeconds(10);
        var options=new ChromeOptions{BinaryLocation=Chrome,PageLoadStrategy=PageLoadStrategy.Eager};
        options.AddArgument("--headless=new");
        if(!guard())return false;
        using var browser=new ChromeDriver(service,options,TimeSpan.FromSeconds(15));
        browser.Manage().Timeouts().PageLoad=TimeSpan.FromSeconds(12);
        if(!guard())return false;
        browser.Navigate().GoToUrl("https://www.youtube.com/");
        return guard()&&Uri.TryCreate(browser.Url,UriKind.Absolute,out var page)&&page.Scheme=="https"&&page.IsDefaultPort&&
            page.Host is "www.youtube.com" or "youtube.com"&&browser.Title.Contains("YouTube",StringComparison.OrdinalIgnoreCase);
    }

    static WikiBrowser.PilotResult? RunPlan(string kind,string value,Func<bool> guard,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!guard()||VerifiedFolder() is not {} folder)return null;
        using var service=ChromeDriverService.CreateDefaultService(folder,"chromedriver.exe");
        service.HideCommandPromptWindow=true;
        service.InitializationTimeout=TimeSpan.FromSeconds(10);
        var options=new ChromeOptions{BinaryLocation=Chrome,PageLoadStrategy=PageLoadStrategy.Eager};
        // ChromeDriver создаёт свой временный профиль; не передавать путь профиля гостя.
        options.AddArgument("--headless=new");
        options.AddArgument("--window-size=1440,900");
        if(!guard())return null;
        using var browser=new ChromeDriver(service,options,TimeSpan.FromSeconds(10));
        browser.Manage().Timeouts().PageLoad=TimeSpan.FromSeconds(10);
        browser.Manage().Timeouts().ImplicitWait=TimeSpan.Zero;
        return WikiBrowser.Navigate(browser,kind,value,guard);
    }

    internal static async Task<JobResult> Diagnose(string kind,Func<bool> guard,CancellationToken ct){
        if(!BrowserAutomation.Command(kind)||!guard())return new("declined","Диагностика Chrome недоступна.");
        if(BrowserAutomation.VersionOnDisk() is not {} version)return new("failed","Не найден системный Google Chrome x64.");
        var label="Chrome "+version;
        // The first service heartbeat may still be provisioning the approved driver.
        for(int i=0;i<15&&!Ready&&BrowserAutomation.Current!=null;i++){
            if(!guard())return AgentJobControl.Cancelled();
            await Task.Delay(1000,ct);
        }
        if(VerifiedFolder() is not {} folder)return new("failed",label+(BrowserAutomation.Current==null?
            " · нет проверенного выпуска ChromeDriver для этой сборки. Обновите F5 или установите драйвер и SHA-256 вручную.":
            " · драйвер не установлен или контрольная сумма не совпала. Проверьте службу F5 и доступ к Google."));
        var target=kind switch{
            BrowserAutomation.Steam=>("store.steampowered.com","Steam"),
            BrowserAutomation.Discord=>("discord.com","Discord"),
            BrowserAutomation.YouTube=>("www.youtube.com","YouTube"),
            _=>("","")
        };
        var stage="запуск ChromeDriver и Chrome";
        try{
            if(!guard())return AgentJobControl.Cancelled();
            using var service=ChromeDriverService.CreateDefaultService(folder,"chromedriver.exe");
            service.HideCommandPromptWindow=true;service.InitializationTimeout=TimeSpan.FromSeconds(10);
            var discord=kind==BrowserAutomation.Discord;
            var options=new ChromeOptions{BinaryLocation=Chrome,PageLoadStrategy=discord?PageLoadStrategy.None:PageLoadStrategy.Eager};
            options.AddArgument("--headless=new");
            if(discord)options.AddArgument("--window-size=1440,900");
            options.AddUserProfilePreference("profile.default_content_setting_values.notifications",2);
            options.AddUserProfilePreference("profile.default_content_setting_values.automatic_downloads",2);
            using var browser=new ChromeDriver(service,options,TimeSpan.FromSeconds(18));
            if(!guard())return AgentJobControl.Cancelled();
            browser.Manage().Timeouts().PageLoad=TimeSpan.FromSeconds(12);
            var timer=Stopwatch.StartNew();
            if(kind==BrowserAutomation.Verify){
                browser.Navigate().GoToUrl("data:text/html,<title>F5</title><button id='probe'>F5</button>");
                var passed=browser.Title=="F5"&&browser.FindElement(By.Id("probe")).Displayed;
                return !guard()?AgentJobControl.Cancelled():passed?new("completed",label+" · ChromeDriver и Selenium готовы. Локальная проверка пройдена."):
                    new("failed",label+" · не удалось прочитать тестовую страницу.");
            }
            stage="открытие страницы "+target.Item2;
            browser.Navigate().GoToUrl("https://"+target.Item1+"/");
            if(discord){
                stage="чтение страницы Discord";
                var result=await DiscordBrowserCheck.Wait(()=>DiscordBrowserCheck.Read(browser),guard,timer,ct);
                if(!guard()||result==DiscordBrowserCheck.Status.Cancelled)return AgentJobControl.Cancelled();
                return result==DiscordBrowserCheck.Status.Ready?
                    new("completed","Discord · главная страница открылась за "+timer.ElapsedMilliseconds+" мс. "+label+". Клиент и обновления не проверялись."):
                    new("failed","Discord · "+DiscordBrowserCheck.Explain(result)+" "+label);
            }
            var ok=Uri.TryCreate(browser.Url,UriKind.Absolute,out var page)&&page.Scheme=="https"&&page.IsDefaultPort&&
                page.Host==target.Item1&&browser.Title.Contains(target.Item2,StringComparison.OrdinalIgnoreCase);
            if(!guard())return AgentJobControl.Cancelled();
            return ok?new("completed",target.Item2+" · страница открылась за "+timer.ElapsedMilliseconds+" мс. "+label):
                new("failed",target.Item2+" · сайт или заголовок не подтверждён. Возможна переадресация или проверка доступа.");
        }catch(WebDriverTimeoutException){return new("failed",label+" · превышено время ожидания ("+stage+").");}
        catch(WebDriverException){return new("failed",label+" · ошибка Selenium ("+stage+"). Проверьте ChromeDriver, настройки Chrome и подключение к сайту.");}
    }

    // Не запускает браузер и не использует сеть. Физический пилот отдельный.
    internal static void SelfTest(){
        GuestWebSession.SelfTest();
        DiscordBrowserCheck.SelfTest();
        if(BrowserAutomation.Match(new Version(159,0,8154,1)) is not {} known||
            BrowserAutomation.Match(new Version(159,0,8155,1))!=null||BrowserAutomation.Match(new Version(159,0))!=null)
            throw new InvalidOperationException("Unexpected ChromeDriver compatibility");
        try{known.Read([1,2,3]);throw new InvalidOperationException("Unverified driver package accepted");}
        catch(InvalidDataException){}

        if(WikiBrowser.CleanHeading("  История\n   игры  ")!="История игры"||WikiBrowser.ValidHeading("x","bad\u0001")||WikiBrowser.ValidHeading("", "ok"))throw new InvalidOperationException("Browser headings fixture");
        var root=Directory.CreateTempSubdirectory("f5-browser-hash-");
        try{
            var driver=Path.Combine(root.FullName,"fixture.bin");var digest=Path.Combine(root.FullName,"fixture.sha256");
            File.WriteAllText(driver,"synthetic");
            File.WriteAllText(digest,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(driver))));
            if(!HashMatches(driver,digest))throw new InvalidOperationException("Browser pilot hash fixture");
            File.WriteAllText(driver,"modified");
            if(HashMatches(driver,digest))throw new InvalidOperationException("Browser pilot modified binary accepted");
        }finally{root.Delete(true);}
    }
}
