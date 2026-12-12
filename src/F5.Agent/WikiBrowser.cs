using System.Diagnostics;
using F5.Shared;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;

namespace F5.AgentInternal;

internal static class WikiBrowser {
    const string Home="https://ru.wikipedia.org/wiki/Заглавная_страница";
    internal sealed record PilotResult(string? Url,string Message);
    sealed record Heading(string Id,string Text);

    internal static PilotResult? Navigate(ChromeDriver browser,string kind,string value,Func<bool> guard){
        if(!GuestBrowserCommands.Pilot(kind)||!GuestBrowserCommands.Valid(kind,value))return null;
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
        var wait=Stopwatch.StartNew();
        var after=browser.Url;
        while(after==before&&wait.Elapsed<TimeSpan.FromSeconds(4)){
            if(!guard())return null;
            Thread.Sleep(100);
            after=browser.Url;
        }
        return guard()&&after!=before&&GuestBrowserCommands.WikiPage(after)?new(after,"Поиск в Википедии выполнен в отдельном временном сеансе Chrome."):null;
    }

    internal static string CleanHeading(string raw)=>string.Join(" ",raw.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).Trim();
    internal static bool ValidHeading(string id,string text)=>id.Length is >0 and <=160&&text.Length is >0 and <=120&&!id.Any(char.IsControl)&&!text.Any(char.IsControl);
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

}
