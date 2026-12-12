using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Threading;
using F5.Shared;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;

namespace F5.AgentInternal;

/// <summary>Ограниченный эксперимент: один поиск в публичной Википедии. Нет произвольного DOM, скриптов или существующего профиля.</summary>
internal static class GuestBrowserPilot {
    const string Home="https://ru.wikipedia.org/wiki/Заглавная_страница";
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

    internal static async Task<GuestActionResult> Run(string query,Func<bool> allowed,CancellationToken ct){
        if(!GuestBrowserCommands.ValidSearch(query)||!Ready||!allowed()||!GuestUiAutomation.GuestDesktop())return new(false,"Пилот браузера недоступен. Обратитесь к администратору.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        bool Guard(){
            if(limit.IsCancellationRequested)return false;
            var check=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(()=>{try{check.TrySetResult(!limit.IsCancellationRequested&&allowed());}catch{check.TrySetResult(false);}});
            try{return check.Task.WaitAsync(TimeSpan.FromSeconds(1),limit.Token).GetAwaiter().GetResult()&&GuestUiAutomation.GuestDesktop()&&!GuestResources.GameRunning();}catch{return false;}
        }
        try{
            var url=await Task.Run(()=>Search(query,Guard,limit.Token),limit.Token);
            if(url==null||limit.IsCancellationRequested||!allowed()||!GuestUiAutomation.GuestDesktop()||!GuestBrowserCommands.WikiPage(url))return new(false,"Поиск не подтверждён или разрешение отозвано. Повтор автоматически не выполняется.");
            using var process=Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
            return new(true,"Поиск в Википедии выполнен в отдельном временном сеансе Chrome. Адрес результата передан обычному браузеру; проверьте окно.");
        }catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return new(false,"Поиск через Selenium не подтверждён. Проверьте Chrome, ChromeDriver и политики клуба.");}
    }

    static string? Search(string query,Func<bool> guard,CancellationToken ct){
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
        if(!guard())return null;
        using var browser=new ChromeDriver(service,options,TimeSpan.FromSeconds(10));
        browser.Manage().Timeouts().PageLoad=TimeSpan.FromSeconds(10);
        browser.Manage().Timeouts().ImplicitWait=TimeSpan.Zero;
        if(!guard())return null;
        browser.Navigate().GoToUrl(Home);
        if(!guard()||!GuestBrowserCommands.WikiPage(browser.Url))return null;
        var before=browser.Url;
        var fields=browser.FindElements(By.CssSelector("input[name='search']")).Where(x=>x.Displayed&&x.Enabled&&x.GetDomAttribute("type") is ("search" or "text")).Take(2).ToArray();
        if(fields.Length!=1||!guard())return null;
        fields[0].Clear();
        if(!guard())return null;
        fields[0].SendKeys(query);
        if(!guard()||browser.Url!=before)return null;
        fields[0].SendKeys(Keys.Enter);
        if(!guard())return null;
        var after=browser.Url;
        return after!=before&&GuestBrowserCommands.WikiPage(after)?after:null;
    }

    // Не запускает браузер и не использует сеть. Физический пилот отдельный.
    internal static void SelfTest(){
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
