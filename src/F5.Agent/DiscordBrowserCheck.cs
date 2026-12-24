using System.Diagnostics;
using System.Text.RegularExpressions;
using OpenQA.Selenium.Chrome;

namespace F5.AgentInternal;

internal static class DiscordBrowserCheck {
    internal enum Status { Pending, Untrusted, HttpError, Incomplete, Ready, Cancelled }
    static readonly TimeSpan Budget=TimeSpan.FromSeconds(30);

    // DOMContentLoaded can be delayed by deferred third-party scripts. Take a single
    // read-only snapshot of the top document so redirects cannot mix two pages.
    internal static Status Read(ChromeDriver browser)=>Inspect(browser.ExecuteScript("""
        if (location.protocol === 'data:' || location.protocol === 'about:') return null;
        if (location.origin !== 'https://discord.com') return ['other', '0', '', '', false];
        const nav = performance.getEntriesByType('navigation')[0];
        const action = Array.from(document.links).some(a =>
            a.origin === location.origin && /^\/(?:[a-z]{2}(?:-[a-z]{2})?\/)?(?:login|download|app)\/?$/i.test(a.pathname)
            && a.checkVisibility({visibilityProperty:true, opacityProperty:true})
            && a.offsetWidth > 0 && a.offsetHeight > 0);
        const content = action && document.body?.innerText.trim().length >= 80 &&
            !document.querySelector('#challenge-form, #challenge-running, #cf-error-details, #main-frame-error');
        return [location.origin + location.pathname, String(nav?.responseStatus ?? 0),
                document.readyState, document.title.slice(0,128), content];
        """));

    static Status Inspect(object? snapshot){
        if(snapshot is not IReadOnlyList<object> fields||
           fields is not [string address,string status,string state,string title,bool content])return Status.Pending;
        if(!Uri.TryCreate(address,UriKind.Absolute,out var url)||url.Scheme!="https"||!url.IsDefaultPort||
           url.Host!="discord.com"||url.UserInfo!=""||!Regex.IsMatch(url.AbsolutePath,@"^/(?:[a-z]{2}(?:-[a-zA-Z]{2})?/?)?$"))
            return Status.Untrusted;
        if(status=="0")return Status.Pending;
        if(status!="200")return Status.HttpError;
        return state is "interactive" or "complete"&&content&&title.Contains("Discord",StringComparison.OrdinalIgnoreCase)
            ?Status.Ready:Status.Incomplete;
    }

    internal static async Task<Status> Wait(Func<Status> read,Func<bool> guard,Stopwatch timer,CancellationToken ct){
        var result=Status.Pending;
        while(timer.Elapsed<Budget){
            ct.ThrowIfCancellationRequested();
            if(!guard())return Status.Cancelled;
            result=read();
            if(result is Status.Ready or Status.Untrusted or Status.HttpError)return result;
            await Task.Delay(350,ct);
        }
        return result;
    }

    internal static string Explain(Status status)=>status switch{
        Status.Untrusted=>"Адрес главной страницы не подтверждён. Возможна переадресация или ошибка Chrome.",
        Status.HttpError=>"Сервер не вернул HTTP 200 для главной страницы.",
        Status.Incomplete=>"Получен HTTP 200, но за 30 с не подтверждены заголовок и содержимое главной страницы.",
        _=>"За 30 с не получен подтверждённый ответ страницы в Chrome."
    };

    internal static void SelfTest(){
        static Status Sample(string url="https://discord.com/",string code="200",string state="interactive",string title="Discord",bool body=true)
            =>Inspect(new object[]{url,code,state,title,body});
        if(Sample()!=Status.Ready||Sample("https://discord.com/ru",state:"complete")!=Status.Ready||
           Sample("https://discord.com.example/")!=Status.Untrusted||Sample("http://discord.com/")!=Status.Untrusted||
           Sample("https://discord.com:444/")!=Status.Untrusted||Sample("https://discord.com/login")!=Status.Untrusted||
           Sample(code:"403")!=Status.HttpError||Sample(code:"0")!=Status.Pending||Inspect(null)!=Status.Pending||
           Sample(title:"Just a moment")!=Status.Incomplete||Sample(body:false)!=Status.Incomplete||Sample(state:"loading")!=Status.Incomplete||
           Wait(()=>throw new InvalidOperationException(),()=>false,Stopwatch.StartNew(),default).GetAwaiter().GetResult()!=Status.Cancelled)
            throw new InvalidOperationException("Discord page diagnosis fixture");
    }
}
