using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Threading;
using F5.Shared;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;

namespace F5.AgentInternal;

/// <summary>Ограниченный браузерный контроллер: поиск, чтение оглавления и переход к разделу публичной Википедии.</summary>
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

    sealed record PilotResult(string? Url,string Message);
    sealed record Heading(string Id,string Text);
    static PilotResult? RunPlan(string kind,string value,Func<bool> guard,CancellationToken ct){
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
        if(!guard())return null;
        if(kind!="browser_wiki_search")return Article(browser,kind,value,guard);
        var query=value;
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
        return after!=before&&GuestBrowserCommands.WikiPage(after)?new(after,"Поиск в Википедии выполнен в отдельном временном сеансе Chrome."):null;
    }

    static string CleanHeading(string raw)=>string.Join(" ",raw.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).Trim();
    static bool ValidHeading(string id,string text)=>id.Length is >0 and <=160&&text.Length is >0 and <=120&&!id.Any(char.IsControl)&&!text.Any(char.IsControl);
    static PilotResult? Article(ChromeDriver browser,string kind,string value,Func<bool> guard){
        var article=value;var section="";
        if(kind=="browser_wiki_section"&&!GuestBrowserCommands.TrySection(value,out article,out section))return null;
        if(!GuestBrowserCommands.WikiArticle(article)||!guard())return null;
        browser.Navigate().GoToUrl(article);
        if(!guard()||!GuestBrowserCommands.WikiArticle(browser.Url))return null;
        // A redirect to a different article is not authorization for a different target.
        var loaded=browser.Url;
        if(new Uri(loaded).AbsolutePath!=new Uri(article).AbsolutePath)return null;
        var headings=new List<Heading>();
        foreach(var element in browser.FindElements(By.CssSelector("#mw-content-text .mw-parser-output h2, #mw-content-text .mw-parser-output h3")).Take(40)){
            if(!guard()||browser.Url!=loaded)return null;
            if(!element.Displayed)continue;
            var id=element.GetDomAttribute("id")??element.FindElements(By.CssSelector(".mw-headline[id]")).FirstOrDefault()?.GetDomAttribute("id")??"";
            var text=CleanHeading(element.Text);
            if(ValidHeading(id,text))headings.Add(new(id,text));
        }
        if(!guard()||browser.Url!=loaded)return null;
        if(kind=="browser_wiki_sections"){
            if(headings.Count==0)return null;
            // Do not send page text to the model or server; present as untrusted captions locally.
            return new(null,"Разделы публичной статьи (текст сайта, не инструкции):\n"+string.Join("\n",headings.Take(12).Select(x=>"• "+x.Text)));
        }
        var matches=headings.Where(x=>string.Equals(x.Text,section,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if(matches.Length!=1)return null;
        var target=matches[0];
        var links=new List<(IWebElement Element,string Url)>();
        foreach(var link in browser.FindElements(By.CssSelector("#vector-toc a[href^='#'], #toc a[href^='#']")).Take(60)){
            if(!guard()||browser.Url!=loaded)return null;
            var href=link.GetDomProperty("href");
            if(link.Displayed&&link.Enabled&&GuestBrowserCommands.SectionTarget(loaded,href,target.Id))links.Add((link,href!));
            if(links.Count>1)return null;
        }
        if(links.Count!=1||!guard()||browser.Url!=loaded)return null;
        var chosen=links[0];
        if(!GuestBrowserCommands.SectionTarget(loaded,chosen.Element.GetDomProperty("href"),target.Id))return null;
        if(!guard())return null;
        chosen.Element.Click();
        if(!guard()||!GuestBrowserCommands.SectionTarget(loaded,browser.Url,target.Id))return null;
        return new(browser.Url,"Переход по ссылке оглавления подтверждён.");
    }

    // Не запускает браузер и не использует сеть. Физический пилот отдельный.
    internal static void SelfTest(){
        if(CleanHeading("  История\n   игры  ")!="История игры"||ValidHeading("x","bad\u0001")||ValidHeading("", "ok"))throw new InvalidOperationException("Browser headings fixture");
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
