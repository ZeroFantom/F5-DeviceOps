using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Target=F5.AgentInternal.Automation.MsaaInstallerWorker.Target;

namespace F5.AgentInternal.Automation;

internal static partial class Program {
    static partial class NvidiaExtraction {
        // The package has no target-version field. Only this observed resource layout
        // can substitute Win32 visibility for missing top-level UIA properties.
        const string NativeTitle="NVIDIA Display Driver v621.47 - International Package";
        const string Wait="Game Ready · распаковка · ";
        [DllImport("user32.dll")] static extern nint GetWindow(nint window,uint relation);
        [DllImport("user32.dll")] static extern nint GetParent(nint window);
        [DllImport("user32.dll")] static extern int GetDlgCtrlID(nint window);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint window,StringBuilder text,int limit);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int Style(nint window,int index);
        static string WindowClass(nint hwnd){
            var name=new StringBuilder(64);
            return GetClassName(hwnd,name,name.Capacity)>0?name.ToString():"";
        }
        static bool RootMatches(int pid,string file,DateTime startedUtc){
            try{
                using var root=Process.GetProcessById(pid);
                using var self=Process.GetCurrentProcess();
                return root.StartTime.ToUniversalTime()==startedUtc&&root.SessionId==self.SessionId&&self.SessionId>0&&
                    Path.GetFileName(file).Equals("installer.exe",StringComparison.OrdinalIgnoreCase)&&
                    string.Equals(root.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase)&&!root.HasExited;
            }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
        }
        static bool NativeScope(List<Target> windows,int root)=>windows is [var target]&&
            target.Pid==root&&root>0&&target.Window!=0&&target.Title==NativeTitle;

        // 621.47 creates its progress bar before extraction. Track its handle,
        // but never treat this hidden, noninteractive child as an action.
        static bool ExpectedChild(int id,string cls,bool visible,int style)=>id switch{
            1201 or 1202 or 1205=>visible&&cls=="Static",
            1203 or 1204 or 1207=>visible&&cls=="Button",
            1206=>visible&&cls=="Edit",
            1208=>!visible&&cls=="msctls_progress32"&&style==0x40000000,
            _=>false
        };
        // Reject extra children, duplicate IDs, nested controls, foreign owners
        // and password fields before reading any value.
        static nint[]? Handles(Target dialog){
            if(!MsaaInstallerWorker.Valid(dialog)||WindowClass(dialog.Window)!="#32770")return null;
            var handles=new nint[8];
            for(var child=GetWindow(dialog.Window,5);child!=0;child=GetWindow(child,2)){
                var id=GetDlgCtrlID(child);
                if(id is <1201 or >1208||handles[id-1201]!=0||GetParent(child)!=dialog.Window||GetWindow(child,5)!=0||
                   GetWindowThreadProcessId(child,out var pid)==0||pid!=dialog.Pid||
                   !ExpectedChild(id,WindowClass(child),IsWindowVisible(child),Style(child,-16)))return null;
                if(id is 1203 or 1204 or 1206){
                    int style=Style(child,-16);
                    if(!IsWindowEnabled(child)||style==0||(id==1206?(style&0x20)!=0:(style&0xf)>1))return null;
                }
                handles[id-1201]=child;
            }
            return handles.AsSpan(0,7).Contains((nint)0)?null:handles;
        }
        static Result NativeControls(int pid,Item[] items){
            if(items.Any(i=>InstallerConsent.Required(i.Name,i.Id)))return Result.Consent;
            if(items is not [
                {Type:ControlType.Text,Id:"1202",Name:Prompt},
                {Type:ControlType.Button,Id:"1203",Name:"OK"},
                {Type:ControlType.Button,Id:"1204",Name:"Отмена" or "Cancel"},
                {Type:ControlType.Text,Id:"1205",Name:Label},
                {Type:ControlType.Edit,Id:"1206"},
                {Type:ControlType.Button,Id:"1207",Name:""}])return Result.Review;
            return Check(NativeTitle,pid,items,out _,out _);
        }
        sealed record NativeChoice(nint[] Handles,AutomationElement Button,AutomationElement Edit,string Path);
        static Result ReadNative(UIA3Automation automation,Target dialog,string file,DateTime startedUtc,
            out NativeChoice? choice,out string hint){
            choice=null;
            hint=Wait+"не удалось подтвердить процесс и окно пакета 621.47";
            if(!DesktopReady()||!RootMatches(dialog.Pid,file,startedUtc)||!MsaaInstallerWorker.Valid(dialog))return Result.Review;
            var window=automation.FromHandle(dialog.Window);
            if(window.Properties.Name.TryGetValue(out var title)&&!string.IsNullOrEmpty(title)&&title!=NativeTitle||
               window.Properties.ProcessId.TryGetValue(out var owner)&&owner!=dialog.Pid||
               window.Properties.NativeWindowHandle.TryGetValue(out var hwnd)&&(nint)hwnd!=dialog.Window||
               window.Properties.IsOffscreen.TryGetValue(out var hidden)&&hidden||
               window.Properties.IsEnabled.TryGetValue(out var enabled)&&!enabled)return Result.Review;
            hint=Wait+"не подтверждён состав окна выбора папки";
            if(Handles(dialog) is not {} handles)return Result.Review;
            var controls=new AutomationElement[6];
            var items=new Item[6];
            for(int i=0;i<items.Length;i++){
                int id=1202+i;
                var control=controls[i]=automation.FromHandle(handles[i+1]);
                var p=control.Properties;
                if(!p.ProcessId.TryGetValue(out var pid)||pid!=dialog.Pid||
                   !p.NativeWindowHandle.TryGetValue(out var h)||(nint)h!=handles[i+1]||
                   !p.ControlType.TryGetValue(out var type)||p.IsOffscreen.TryGetValue(out var off)&&off)return Result.Review;
                var key=id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if(UiaSupport.OptionalId(control) is {Length:>0} known&&known!=key)return Result.Review;
                string? name="";
                if(id!=1206&&!p.Name.TryGetValue(out name)&&id!=1207)return Result.Review;
                items[i]=new(type,name??"",key,pid,p.IsEnabled.ValueOrDefault);
            }
            hint=Wait+"проверьте текст диалога и кнопки выбора папки";
            var state=NativeControls(dialog.Pid,items);
            if(state!=Result.Ready)return state;
            var edit=controls[4];var button=controls[1];
            hint=Wait+"FlaUI не подтвердил доступ к полю пути или кнопке OK";
            if(!button.Patterns.Invoke.IsSupported||!edit.Patterns.Value.IsSupported||
               edit.Properties.IsPassword.TryGetValue(out var secret)&&secret||
               !edit.Patterns.Value.Pattern.Value.TryGetValue(out var path))return Result.Review;
            hint=Wait+"проверьте временную папку Windows для распаковки";
            if(Path.GetDirectoryName(Environment.SystemDirectory) is not {} windows||!SafeDirectory(windows,path,startedUtc))return Result.Review;
            choice=new(handles,button,edit,path);
            return Result.Ready;
        }

        internal static Result ConfirmNative(UIA3Automation automation,HashSet<int> living,Dictionary<int,DateTime> tracked,
            int root,string file,DateTime startedUtc,Action beforeStep,out string hint){
            hint=Wait+"проверьте, что открыт только диалог распаковки пакета 621.47";
            var all=MsaaInstallerWorker.Visible(living);
            if(!all.Any(t=>t.Title==NativeTitle))return Result.Absent;
            if(!NativeScope(all,root)||!tracked.TryGetValue(root,out var time)||time!=startedUtc)return Result.Review;
            var dialog=all[0];
            bool Current(){
                var fresh=MsaaInstallerWorker.Visible(ProcessTree.Update(tracked));
                return NativeScope(fresh,root)&&fresh[0]==dialog&&MsaaInstallerWorker.Valid(dialog)&&DesktopReady();
            }
            bool invoking=false;
            try{
                var state=ReadNative(automation,dialog,file,startedUtc,out var first,out hint);
                if(state!=Result.Ready||first==null)return state;
                beforeStep();
                hint=Wait+"окно изменилось перед подтверждением папки";
                if(!Current())return Result.Review;
                state=ReadNative(automation,dialog,file,startedUtc,out var second,out hint);
                if(state!=Result.Ready||second==null)return state;
                hint=Wait+"папка или кнопка OK изменились перед подтверждением";
                if(!first.Handles.SequenceEqual(second.Handles)||first.Path!=second.Path||
                   !automation.Compare(first.Button,second.Button)||!automation.Compare(first.Edit,second.Edit))return Result.Review;
                var invoke=second.Button.Patterns.Invoke.Pattern;
                beforeStep();
                if(!Current()||Handles(dialog) is not {} final||!second.Handles.SequenceEqual(final)||
                   !RootMatches(root,file,startedUtc)||
                   !second.Button.Properties.Name.TryGetValue(out var name)||name!="OK"||
                   !second.Button.Properties.IsEnabled.ValueOrDefault||
                   second.Button.Properties.IsOffscreen.TryGetValue(out var off)&&off||
                   !second.Edit.Patterns.Value.Pattern.Value.TryGetValue(out var path)||path!=second.Path||
                   !SafeDirectory(Path.GetDirectoryName(Environment.SystemDirectory)!,path,startedUtc)||!DesktopReady())return Result.Review;
                invoking=true;
                invoke.Invoke();
                return Result.Invoked;
            }catch(Exception e) when(!invoking&&(UiaSupport.Unsupported(e)||e is COMException)){
                hint=Wait+"FlaUI не смог проверить элементы окна распаковки";
                return Result.Review;
            }
        }

        static void NativeDialogSelfTest(){
            if(!ExpectedChild(1208,"msctls_progress32",false,0x40000000)||
               ExpectedChild(1208,"msctls_progress32",true,0x40000000)||
               ExpectedChild(1208,"msctls_progress32",false,0x50000000)||
               ExpectedChild(1208,"Button",false,0x40000000)||
               ExpectedChild(1209,"msctls_progress32",false,0x40000000)||
               ExpectedChild(1203,"Button",false,0)||ExpectedChild(1206,"Static",true,0))
                throw new InvalidOperationException("Unexpected NVIDIA extraction control");
            Target target=new(1,17,NativeTitle);
            Item[] controls=[new(ControlType.Text,Prompt,"1202",17,true),new(ControlType.Button,"OK","1203",17,true),
                new(ControlType.Button,"Отмена","1204",17,true),new(ControlType.Text,Label,"1205",17,true),
                new(ControlType.Edit,"","1206",17,true),new(ControlType.Button,"","1207",17,true)];
            if(!NativeScope([target],17)||NativeScope([target],18)||NativeScope([target,target],17)||
               NativeScope([target with{Title=NativeTitle.Replace("621.47","621.48")}],17)||
               NativeControls(17,controls)!=Result.Ready||NativeControls(17,[..controls,controls[1]])!=Result.Review||
               NativeControls(17,[controls[0],controls[1] with{Name="Accept"},..controls[2..]])!=Result.Consent)
                throw new InvalidOperationException("NVIDIA extractor HWND scope");
            foreach(var change in new[]{controls[1] with{Pid=18},controls[1] with{Id="1207"},controls[1] with{Enabled=false},
                    controls[1] with{Type=ControlType.CheckBox},controls[1] with{Name="Next"}})
                if(NativeControls(17,[controls[0],change,..controls[2..]])==Result.Ready)
                    throw new InvalidOperationException("NVIDIA extractor ambiguous OK");
        }
    }
}
