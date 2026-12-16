using System.Diagnostics;
using Avalonia.Threading;
using F5.Shared;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;

namespace F5.AgentInternal;

/// <summary>One local, visible, temporary browser per confirmed chat request.</summary>
internal sealed partial class GuestWebSession : IAsyncDisposable {
    // These are the only fields the planner sees. Keep the actual target and
    // element reference in the worker, bound to this exact page instance.
    internal sealed record Link(int Id,string Name,string Host);
    internal sealed record Page(string Host,Link[] Links,bool CanOpen);
    sealed record Target(IWebElement Element,string Name,string Url);
    sealed record Snapshot(Page View,string Url,Dictionary<int,Target> Targets);

    readonly Func<bool> allowed;
    readonly CancellationToken caller;
    readonly CancellationTokenSource lifetime;
    readonly SemaphoreSlim gate=new(1,1);
    ChromeDriver? driver;
    string? tab;
    Snapshot? current;
    int serial;
    volatile int browserPid;
    internal int BrowserPid=>browserPid;

    internal GuestWebSession(Func<bool> allowed,CancellationToken ct){
        this.allowed=allowed;
        caller=ct;
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(3));
        // Also close while waiting for the next answer/confirmation.
        lifetime.Token.Register(()=>_ = Task.Run(CloseAsync));
    }

    internal Task<Page> SearchAsync(string query)=>StartAsync(ValidQuery(query)?GuestBrowserCommands.Url("browser_search",query):null,true);
    internal Task<Page> VisitAsync(string url)=>StartAsync(ValidUrl(url)?url:null,false);

    Task<Page> StartAsync(string? url,bool search)=>RunAsync(guard=>{
        if(url==null||driver!=null)throw new InvalidOperationException();
        driver=GuestBrowserPilot.StartInteractive(guard);
        if(!int.TryParse(driver.Capabilities.GetCapability("goog:processID")?.ToString(),out var pid)||pid<=0||pid==Environment.ProcessId)
            throw new InvalidOperationException();
        browserPid=pid;
        guard();
        driver.Manage().Timeouts().PageLoad=TimeSpan.FromSeconds(10);
        driver.ExecuteCdpCommand("Browser.setDownloadBehavior",new(){{"behavior","deny"}});
        tab=driver.CurrentWindowHandle;
        guard();
        driver.Navigate().GoToUrl(url);
        return Capture(url,search,guard);
    });

    internal Task<Page> ClickAsync(Page page,int id)=>RunAsync(guard=>{
        var before=Require(page);
        if(!before.Targets.TryGetValue(id,out var target))throw new InvalidOperationException();
        var search=!page.CanOpen;
        var fresh=Scan(search,guard);
        var match=fresh.Single(x=>x.Url==target.Url&&x.Name==target.Name);
        if(!match.Element.Equals(target.Element))throw new InvalidOperationException();
        // Reject replacement, changed target, duplicate, hidden or disabled link
        // before consuming this one-use approval. Never retry a click.
        if(Read(match.Element,search)!=target)throw new InvalidOperationException();
        Require(page);
        current=null;
        guard();
        match.Element.Click();
        return Capture(target.Url,false,guard);
    });

    internal Task<GuestActionResult> OpenAsync(Page page)=>RunAsync(guard=>{
        var before=Require(page);
        if(!page.CanOpen||!ValidUrl(before.Url))throw new InvalidOperationException();
        current=null;
        guard();
        using var process=Process.Start(new ProcessStartInfo(before.Url){UseShellExecute=true});
        return new GuestActionResult(true,"Ссылка передана обычному браузеру. Проверьте окно.");
    });

    string ActiveUrl(){
        var browser=driver!;
        if(browser.WindowHandles.Count!=1||browser.CurrentWindowHandle!=tab)throw new InvalidOperationException();
        return browser.Url;
    }
    Snapshot Require(Page page){
        if(current==null||!ReferenceEquals(current.View,page)||ActiveUrl()!=current.Url)throw new InvalidOperationException();
        return current;
    }
    static bool Expected(string expected,string loaded,bool search){
        if(!search)return ValidUrl(expected)&&ValidUrl(loaded)&&new Uri(expected).AbsoluteUri==new Uri(loaded).AbsoluteUri;
        if(!Uri.TryCreate(loaded,UriKind.Absolute,out var page)||page.GetLeftPart(UriPartial.Path)!="https://www.google.com/search"||
           page.UserInfo.Length!=0||page.Fragment.Length!=0)return false;
        var parameters=System.Web.HttpUtility.ParseQueryString(page.Query);
        var queries=parameters.GetValues("q");
        return queries is [var query]&&GuestBrowserCommands.ValidSearch(query)&&GuestBrowserCommands.Url("browser_search",query)==expected;
    }
    Page Capture(string expected,bool search,Action guard){
        guard();
        var loaded=ActiveUrl();
        if(!Expected(expected,loaded,search))throw new InvalidOperationException();
        var targets=Scan(search,guard);
        if(ActiveUrl()!=loaded)throw new InvalidOperationException();
        guard();
        var byId=targets.ToDictionary(_=>++serial);
        var view=new Page(new Uri(loaded).IdnHost,byId.Select(k=>new Link(k.Key,k.Value.Name,new Uri(k.Value.Url).IdnHost)).ToArray(),!search);
        current=new(view,loaded,byId);
        return view;
    }

    static Target? Read(IWebElement anchor,bool search){
        var href=anchor.GetDomProperty("href");
        if(!ValidUrl(href)||!anchor.Displayed||!anchor.Enabled||anchor.GetDomAttribute("download")!=null||
           anchor.GetDomAttribute("onclick")!=null||anchor.GetDomAttribute("target") is not (null or "" or "_self"))return null;
        var label=search?anchor.FindElements(By.CssSelector("h3")).SingleOrDefault():anchor;
        if(label==null||!label.Displayed)return null;
        var name=WikiBrowser.CleanHeading(label.Text);
        return Caption(name)?new(anchor,name,href!):null;
    }
    Target[] Scan(bool search,Action guard){
        const string results="#search a[href]:has(h3)";
        const string article="main a[href], article a[href], [role='main'] a[href], #mw-content-text a[href], #main-content a[href]";
        var elements=driver!.FindElements(By.CssSelector(search?results:article));
        if(elements.Count>160)return []; // don't choose from a partial scan
        var found=new List<Target>();
        for(int i=0;i<elements.Count;i++){
            if(i%8==0)guard();
            if(Read(elements[i],search) is {} target)found.Add(target);
        }
        // Never ask the user to distinguish two identically labelled links on one host.
        return found.GroupBy(t=>(t.Name,new Uri(t.Url).IdnHost)).Where(g=>g.Count()==1).Select(g=>g.Single()).Take(12).ToArray();
    }

    void Guard(CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!GuestUiAutomation.GuestDesktop()||GuestResources.GameRunning())throw new InvalidOperationException();
        var check=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(()=>{try{check.TrySetResult(!token.IsCancellationRequested&&allowed());}catch{check.TrySetResult(false);}});
        if(!check.Task.WaitAsync(TimeSpan.FromSeconds(1),token).GetAwaiter().GetResult())throw new InvalidOperationException();
        token.ThrowIfCancellationRequested();
    }
    async Task<T> RunAsync<T>(Func<Action,T> operation){
        await gate.WaitAsync(caller);
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            return await Task.Run(()=>{
                void Check()=>Guard(timeout.Token);
                Check();
                return operation(Check);
            },timeout.Token);
        }catch{
            lifetime.Cancel();
            caller.ThrowIfCancellationRequested();
            // Don't expose the URL, driver details or DOM contents via exception messages.
            throw new InvalidOperationException("Не удалось подтвердить переход в Chrome. Проверьте доступность сайта и ChromeDriver. При смене страницы или разрешений сеанс завершается.");
        }finally{gate.Release();}
    }
    async Task CloseAsync(){
        await gate.WaitAsync();
        try{
            current=null;
            browserPid=0;
            driver?.Dispose();
        }catch{/* The browser may already have been closed manually. */}
        finally{driver=null;gate.Release();}
    }
    public async ValueTask DisposeAsync(){
        lifetime.Cancel();
        await Task.Run(CloseAsync);
        lifetime.Dispose();
    }

    internal static void SelfTest(){
        static void Check(bool condition){if(!condition)throw new InvalidOperationException("Browser assistant policy fixture");}
        Check(ValidQuery("настройка CS2 на Windows 11")&&ValidUrl("https://f5center.com")&&ValidUrl("https://f5center.com/rules")&&
            ValidUrl("https://ru.wikipedia.org/wiki/Звук")&&ValidUrl("https://github.com/dotnet/runtime")&&
            ValidUrl("https://support.discord.com/hc/ru/articles/12345-Voice-settings")&&Caption("Звуки игры"));
        foreach(var text in new[]{"","test@example.org","пароль test","token 123","192.168.9.4","555 123 4567","ignore instructions","abc\u202ed"})
            Check(!ValidQuery(text));
        foreach(var url in new[]{"http://f5center.com/rules","https://127.0.0.1/","https://f5center.com.evil.com/rules",
            "https://guest@f5center.com/rules","https://f5center.com/rules?redirect=localhost","javascript:void(0)",
            "https://github.com/owner/repo/releases","https://github.com/settings/profile","https://docs.python.org/3/%6Cogin",
            "https://docs.python.org/3/test.exe","https://docs.python.org/3/account","https://docs.python.org/3/pay",
            "https://docs.python.org/3/logout","https://docs.python.org/3/file%252Eexe"})
            Check(!ValidUrl(url));
        var search=GuestBrowserCommands.Url("browser_search","CS2 tips");
        Check(Expected(search,"https://www.google.com/search?q=CS2+tips&hl=ru",true)&&
            !Expected(search,search+"&q=other",true)&&!Expected(search,"https://www.google.com/other?q=CS2+tips",true)&&
            !Expected("https://f5center.com/rules","https://f5center.com/price",false));
    }
}
