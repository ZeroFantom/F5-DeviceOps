using System.Diagnostics;
using System.Text.RegularExpressions;
using F5.Shared;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using F5.AgentInternal.Automation;

namespace F5.AgentInternal;

internal static partial class VodkaSetup {
    // Match only the named package group, never "Install all", "Repair",
    // openNR, an unlocker, or a button from the PC recommendations list.
    static bool Package(string expected,string name){
        var suffix=expected=="DLSS 5 Neural Rendering"?@" \(RTX 50, NVIDIA-signed\)":
            expected=="DLSS INT8 Accelerator"?@"(?:-bugfix\d+)?":"";
        return Regex.IsMatch(name,@"\A"+Regex.Escape(expected)+@" \d+(?:\.\d+){1,3}"+suffix+@"\z",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    }

    static bool Review(string latest,string name)=>name=="Update v"+latest||name=="Обновить до v"+latest;
    static bool Heading(string latest,string name){
        var label=name.Split(" · ",2)[0];
        return label==$"VODKA {latest} is available"||label==$"Доступна версия VODKA {latest}";
    }
    static bool UpdateMenu(string latest,string name){
        var parts=name.Split(" · ",2);
        return parts.Length==2&&parts[0].StartsWith("VODKA v",StringComparison.Ordinal)&&
            (Review(latest,parts[1])||parts[1] is "Check for updates" or "Проверить обновления");
    }
    static bool Checksum(string name)=>new[]{"git.gtahub.st","GitHub"}.Any(source=>
        name==$"VODKA will verify the download against the SHA-256 checksum from {source}."||
        name==$"VODKA проверит загруженный файл по контрольной сумме SHA-256 из источника {source}.");

    // Invoked only by the bounded recovery worker. The UIA provider of a
    // Tauri document may be a descendant WebView2 process, not the top HWND.
    internal static bool Invoke(int pid,long started,string plan,Func<bool> guard,CancellationToken ct){
        using var target=Process.GetProcessById(pid);
        if(!ValidPlan(plan)||target.StartTime.ToUniversalTime().Ticks!=started||
            !FreeWindowPolicy.Allowed(target)||LocalGameFiles.Find() is not [var app]||
            !string.Equals(target.MainModule?.FileName,app.Launcher,StringComparison.OrdinalIgnoreCase))return false;
        var rootPath=Path.GetDirectoryName(app.Launcher)!;
        var descendants=new Dictionary<int,DateTime>{{pid,target.StartTime.ToUniversalTime()}};
        using var ui=new UIA3Automation();
        bool menu=false,review=false,system=false,runtimes=false;
        var requested=new HashSet<string>();
        var timer=Stopwatch.StartNew();
        while(timer.Elapsed<TimeSpan.FromSeconds(31)&&!target.HasExited){
            if(ct.WaitHandle.WaitOne(350))return false;
            target.Refresh();
            var hwnd=target.MainWindowHandle;
            if(hwnd==0)continue;
            var root=ui.FromHandle(hwnd);
            if(!FreeWindowPolicy.SafeRoot(root,pid))return false;
            var owners=ProcessTree.Update(descendants);
            var page=root.FindAllDescendants();
            if(page.Length>1200)return false;
            static string Name(AutomationElement item)=>item.Properties.Name.ValueOrDefault?.Trim()??"";
            static bool Actionable(AutomationElement item)=>item.Properties.IsEnabled.ValueOrDefault&&
                !item.Properties.IsPassword.ValueOrDefault&&item.ControlType is ControlType.Button or ControlType.TabItem;
            bool Click(AutomationElement? item){
                if(item==null||!Actionable(item))return false;
                int owner=item.Properties.ProcessId.ValueOrDefault;
                if(!owners.Contains(owner))throw new InvalidDataException();
                if(owner!=pid){
                    using var web=Process.GetProcessById(owner);
                    if(!web.ProcessName.Equals("msedgewebview2",StringComparison.OrdinalIgnoreCase)||
                        web.StartTime.ToUniversalTime()!=descendants[owner])throw new InvalidDataException();
                }
                var name=Name(item);
                ct.ThrowIfCancellationRequested();
                target.Refresh();
                if(!guard()||target.HasExited||target.MainWindowHandle!=hwnd||!FreeWindowPolicy.SafeRoot(root,pid)||
                    !Actionable(item)||Name(item)!=name||!ProcessTree.Update(descendants).Contains(owner))
                    throw new OperationCanceledException();
                if(item.ControlType==ControlType.TabItem&&item.Patterns.SelectionItem.IsSupported)
                    item.Patterns.SelectionItem.Pattern.Select();
                else if(item.Patterns.Invoke.IsSupported)item.Patterns.Invoke.Pattern.Invoke();
                else return false;
                return true;
            }
            // Ambiguity throws and stops this worker. Never click a second
            // candidate or replay a request whose outcome is unknown.
            var buttons=page.Where(e=>e.ControlType==ControlType.Button).ToArray();
            if(plan!=Components){
                if(review){
                    var confirm=buttons.SingleOrDefault(e=>Name(e) is "Update & Restart" or "Обновить и перезапустить");
                    if(confirm==null)continue;
                    var text=page.Where(e=>e.ControlType==ControlType.Text).Select(Name).ToArray();
                    return text.Any(n=>Heading(plan,n))&&text.Any(Checksum)&&Click(confirm);
                }
                var update=buttons.SingleOrDefault(e=>Review(plan,Name(e)));
                if(update!=null){
                    if(Click(update))review=true;
                }else if(!menu){
                    // Opening this popover runs the launcher's update check.
                    var rail=buttons.SingleOrDefault(e=>UiaSupport.OptionalId(e) is "" or "rail-update-btn"&&
                        UpdateMenu(plan,Name(e)));
                    if(Click(rail))menu=true;
                }
                continue;
            }

            var missing=Missing(rootPath,Gpu.Value,true).ToArray();
            if(missing.Length==0)return true;
            if(!system){
                var tab=page.SingleOrDefault(e=>e.ControlType==ControlType.TabItem&&Name(e) is "System" or "Система");
                if(Click(tab))system=true;
                continue;
            }
            if(!runtimes){
                var tab=page.SingleOrDefault(e=>e.ControlType==ControlType.TabItem&&Name(e) is "Runtimes" or "Компоненты");
                if(Click(tab))runtimes=true;
                continue;
            }
            if(buttons.SingleOrDefault(e=>UiaSupport.OptionalId(e)=="verify-runtimes") is not {} verify||
                !verify.Properties.IsEnabled.ValueOrDefault)continue;
            foreach(var package in missing.Where(p=>!requested.Contains(p))){
                var group=page.SingleOrDefault(e=>e.ControlType==ControlType.Group&&Package(package,Name(e)));
                if(group==null)continue;
                var install=group.FindAllDescendants().SingleOrDefault(e=>e.ControlType==ControlType.Button&&
                    Name(e) is "Install" or "Установить");
                if(!Click(install))continue;
                requested.Add(package);
                break;
            }
        }
        return false;
    }
}
