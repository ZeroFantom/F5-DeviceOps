using OpenQA.Selenium;
using F5.AgentInternal;
using OpenQA.Selenium.Chrome;
using System.Diagnostics;

if(args.Length!=2)throw new ArgumentException("Expected Chrome and ChromeDriver paths");
const string article="https://ru.wikipedia.org/wiki/Test";
const string landing="""<title>Discord</title><h1>Discord</h1><p>Test public page with a visible navigation control and enough text to exercise the real Chrome DOM.</p><a href="/login">Login</a>""";
const string contents="""<div id="vector-toc"><a href="#History">History</a></div><div id="mw-content-text"><div class="mw-parser-output"><h2 id="History">History</h2><h3><span class="mw-headline" id="Legacy">Legacy</span></h3></div></div>""";
ChromeOptions Options(PageLoadStrategy strategy){
    var options=new ChromeOptions{BinaryLocation=Path.GetFullPath(args[0]),PageLoadStrategy=strategy};
    options.AddArguments("--headless=new","--disable-dev-shm-usage","--disable-background-networking");
    if(OperatingSystem.IsLinux())options.AddArgument("--no-sandbox"); // Disposable CI browser, local fixture only.
    return options;
}
using var service=ChromeDriverService.CreateDefaultService(Path.GetDirectoryName(Path.GetFullPath(args[1]))!,Path.GetFileName(args[1]));
using var browser=new ChromeDriver(service,Options(PageLoadStrategy.Eager),TimeSpan.FromSeconds(12));
var network=browser.Manage().Network;
// Fulfil every web request inside Chrome, preserving the real address bar, DOM and WebDriver interactions.
var fixtures=new NetworkRequestHandler{
    RequestMatcher=_=>true,
    ResponseSupplier=req=>{
        var path=new Uri(req.Url!).AbsolutePath;
        var html=path switch{
            "/" or "/ru" or "/de" or "/login"=>landing,
            "/en"=>landing.Replace("<a ","<a hidden ")+"""<script>setTimeout(()=>document.links[0].hidden=false,850)</script>""",
            "/fr"=>landing.Replace("<a ","<a hidden "),
            "/es"=>landing.Replace("<h1>","<form id='challenge-form'></form><h1>"),
            "/wiki/Test"=>contents,
            "/wiki/Duplicate"=>contents.Replace("</h2>","</h2><h2 id='Other'>History</h2>"),
            _=>"""<form action="/wiki/Test"><input name="search" type="search"></form>"""
        };
        var response=new HttpResponseData{StatusCode=path=="/de"?403:200,Content=new HttpResponseContent(html)};
        response.Headers["Content-Type"]="text/html; charset=utf-8";
        return response;
    }
};
network.AddRequestHandler(fixtures);
await network.StartMonitoring();
var search=WikiBrowser.Navigate(browser,"browser_wiki_search","Example",()=>true);
if(search?.Url!=article+"?search=Example")throw new Exception("Search navigation");
var sections=WikiBrowser.Navigate(browser,"browser_wiki_sections",article,()=>true);
if(sections?.Url!=null||sections?.Message.Contains("• History\n• Legacy")!=true)throw new Exception("Article headings");
var link=WikiBrowser.Navigate(browser,"browser_wiki_section",article+" | History",()=>true);
if(link?.Url!=article+"#History")throw new Exception("Section navigation");
if(WikiBrowser.Navigate(browser,"browser_wiki_section","https://ru.wikipedia.org/wiki/Duplicate | History",()=>true)!=null||
    WikiBrowser.Navigate(browser,"browser_wiki_sections",article,()=>false)!=null||
    WikiBrowser.Navigate(browser,"browser_wiki_sections","https://example.com/wiki/Test",()=>true)!=null)
    throw new Exception("Ambiguous, revoked or off-origin operation accepted");
Console.WriteLine("PASS: Selenium search, headings, section navigation and rejected requests with fixture responses");

DiscordBrowserCheck.SelfTest();
foreach(var (path,expected) in new[]{
    ("/",DiscordBrowserCheck.Status.Ready),("/ru",DiscordBrowserCheck.Status.Ready),
    ("/de",DiscordBrowserCheck.Status.HttpError),("/fr",DiscordBrowserCheck.Status.Incomplete),
    ("/es",DiscordBrowserCheck.Status.Incomplete),("/login",DiscordBrowserCheck.Status.Untrusted)
}){
    browser.Navigate().GoToUrl("https://discord.com"+path);
    var observed=DiscordBrowserCheck.Read(browser);
    if(observed!=expected)throw new Exception($"Discord fixture {path}: {observed}, expected {expected}");
}
browser.Quit();
// Use the agent's non-blocking navigation strategy on a fresh temporary profile.
using var discordService=ChromeDriverService.CreateDefaultService(Path.GetDirectoryName(Path.GetFullPath(args[1]))!,Path.GetFileName(args[1]));
using var discord=new ChromeDriver(discordService,Options(PageLoadStrategy.None),TimeSpan.FromSeconds(18));
var discordNetwork=discord.Manage().Network;
discordNetwork.AddRequestHandler(fixtures);
await discordNetwork.StartMonitoring();
discord.Manage().Timeouts().PageLoad=TimeSpan.FromSeconds(12);
var timer=Stopwatch.StartNew();
discord.Navigate().GoToUrl("https://discord.com/en");
var delayed=await DiscordBrowserCheck.Wait(()=>DiscordBrowserCheck.Read(discord),()=>true,timer,default);
if(delayed!=DiscordBrowserCheck.Status.Ready)throw new Exception($"Discord delayed page readiness: {delayed}");
Console.WriteLine("PASS: Selenium Discord landing page, delayed DOM, blocked requests and redirects");
