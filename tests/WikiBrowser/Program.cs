using OpenQA.Selenium;
using F5.AgentInternal;
using OpenQA.Selenium.Chrome;

if(args.Length!=2)throw new ArgumentException("Expected Chrome and ChromeDriver paths");
const string article="https://ru.wikipedia.org/wiki/Test";
const string contents="""<div id="vector-toc"><a href="#History">History</a></div><div id="mw-content-text"><div class="mw-parser-output"><h2 id="History">History</h2><h3><span class="mw-headline" id="Legacy">Legacy</span></h3></div></div>""";
var options=new ChromeOptions{BinaryLocation=Path.GetFullPath(args[0]),PageLoadStrategy=PageLoadStrategy.Eager};
options.AddArguments("--headless=new","--disable-dev-shm-usage","--disable-background-networking");
if(OperatingSystem.IsLinux())options.AddArgument("--no-sandbox"); // Disposable CI browser, local fixture only.
using var service=ChromeDriverService.CreateDefaultService(Path.GetDirectoryName(Path.GetFullPath(args[1]))!,Path.GetFileName(args[1]));
using var browser=new ChromeDriver(service,options,TimeSpan.FromSeconds(12));
var network=browser.Manage().Network;
// Fulfil every web request inside Chrome, preserving the real address bar, DOM and WebDriver interactions.
network.AddRequestHandler(new NetworkRequestHandler{
    RequestMatcher=_=>true,
    ResponseSupplier=req=>{
        var path=new Uri(req.Url!).AbsolutePath;
        var html=path switch{
            "/wiki/Test"=>contents,
            "/wiki/Duplicate"=>contents.Replace("</h2>","</h2><h2 id='Other'>History</h2>"),
            _=>"""<form action="/wiki/Test"><input name="search" type="search"></form>"""
        };
        var response=new HttpResponseData{StatusCode=200,Content=new HttpResponseContent(html)};
        response.Headers["Content-Type"]="text/html; charset=utf-8";
        return response;
    }
});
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
