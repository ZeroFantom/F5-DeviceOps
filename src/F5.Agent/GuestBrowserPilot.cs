using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Threading;
using F5.Shared;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;

namespace F5.AgentInternal;

/// <summary>Установленный администратором драйвер для изолированных сеансов Chrome.</summary>
internal static class GuestBrowserPilot {
    static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"F5","BrowserPilot");
    static string Driver=>Path.Combine(Root,"chromedriver.exe");
    static string Digest=>Path.Combine(Root,"chromedriver.sha256");
    static string Chrome=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Google","Chrome","Application","chrome.exe");
    internal static bool Ready=>File.Exists(Driver)&&File.Exists(Digest)&&File.Exists(Chrome);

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
        if(!Ready||!HashMatches(Driver,Digest)||!Ordinary(Chrome))throw new InvalidOperationException();
        var service=ChromeDriverService.CreateDefaultService(Root,"chromedriver.exe");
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
        if(!guard()||!Ready||!HashMatches(Driver,Digest)||!Ordinary(Chrome))return false;
        using var service=ChromeDriverService.CreateDefaultService(Root,"chromedriver.exe");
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
        // Администратор вручную размещает проверенный драйвер и хеш в защищённом Program Files.
        // Не скачивать бинарники, не использовать Selenium Manager, не подключаться к существующим Chrome.
        if(!guard()||!HashMatches(Driver,Digest)||!Ordinary(Chrome))return null;
        using var service=ChromeDriverService.CreateDefaultService(Root,"chromedriver.exe");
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

    // Не запускает браузер и не использует сеть. Физический пилот отдельный.
    internal static void SelfTest(){
        GuestWebSession.SelfTest();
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
