using System.Runtime.InteropServices;
using System.Text;

namespace F5.AgentInternal.Automation;

// Runs inside the existing job's watchdog process. Never takes a selector, PID or
// arbitrary action from the command line. Only the caller can attest the image.
internal sealed class MsaaInstallerWorker
{
    internal readonly record struct Target(nint Window,int Pid,string Title);
    internal enum Outcome { Waiting, Review, Consent, Invoked }
    private sealed record Match(IAccessible Control,int Child,nint Owner,string Label,string Step);

    const uint Client=0xfffffffc, Root=2;
    const int PushButton=0x2b, CheckButton=0x2c, RadioButton=0x2d, Editable=0x2a;
    const int Unavailable=1, Invisible=0x8000, Offscreen=0x10000, Protected=0x20000000;
    // oleacc.h IAccessible, ordered vtable after IDispatch. Unused slots are never called.
    [ComImport,Guid("618736E0-3C3D-11CF-810C-00AA00389B71"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IAccessible
    {
        void Parent();
        int ChildCount();
        void Child();
        [return:MarshalAs(UnmanagedType.BStr)] string? Name([MarshalAs(UnmanagedType.Struct)] object child);
        void Value(); void Description();
        [return:MarshalAs(UnmanagedType.Struct)] object Role([MarshalAs(UnmanagedType.Struct)] object child);
        [return:MarshalAs(UnmanagedType.Struct)] object State([MarshalAs(UnmanagedType.Struct)] object child);
        void Help(); void Topic(); void Shortcut(); void Focus(); void Selection(); void DefaultAction();
        void Select(); void Location(); void Navigate(); void HitTest();
        [PreserveSig] int DoDefaultAction([MarshalAs(UnmanagedType.Struct)] object child);
    }
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(nint window,uint id,in Guid iid,out IAccessible value);
    [DllImport("oleacc.dll")] static extern int WindowFromAccessibleObject(IAccessible control,out nint owner);
    [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible parent,int start,int count,
        [Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2,ArraySubType=UnmanagedType.Struct)] object[] children,out int obtained);
    delegate bool Visit(nint hwnd,nint context);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit,nint context);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out int pid);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window,uint kind);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint window,StringBuilder buffer,int size);
    static string Title(nint window){
        var text=new StringBuilder(140);
        return GetWindowText(window,text,text.Capacity)>0?text.ToString():"";
    }
    internal static List<Target> Visible(HashSet<int> living){
        if(living.Count==0)return [];
        var matches=new List<Target>();
        if(!EnumWindows((hwnd,_)=>{
            if(GetWindowThreadProcessId(hwnd,out int pid)!=0&&living.Contains(pid)&&IsWindowVisible(hwnd))
                matches.Add(new(hwnd,pid,Title(hwnd)));
            return true;
        },0))throw new IOException("Window enumeration failed");
        return matches;
    }
    internal static bool Valid(Target target)=>target.Pid>0&&target.Window!=0&&
        GetWindowThreadProcessId(target.Window,out var pid)!=0&&pid==target.Pid&&
        GetAncestor(target.Window,Root)==target.Window&&IsWindowVisible(target.Window)&&
        !IsIconic(target.Window)&&IsWindowEnabled(target.Window)&&Title(target.Window)==target.Title;
    static bool Owned(Target target,IAccessible obj,out nint hwnd)=>
        WindowFromAccessibleObject(obj,out hwnd)==0&&hwnd!=0&&
        GetWindowThreadProcessId(hwnd,out var pid)!=0&&pid==target.Pid&&GetAncestor(hwnd,Root)==target.Window;

    static Match? Inspect(Target target,Func<string,string?> select,out Outcome outcome){
        outcome=Outcome.Review;
        bool consent=false;
        if(!Valid(target)||AccessibleObjectFromWindow(target.Window,Client,typeof(IAccessible).GUID,out var root)!=0||root==null)return null;
        Match? found=null;
        int remaining=384;
        bool Walk(IAccessible node,int id,int depth){
            if(--remaining<0||depth>18||!Owned(target,node,out var hwnd)||
                node.State(id) is not int state||node.Role(id) is not int role)return false;
            if((state&Invisible)!=0)return true;
            if((state&Protected)!=0||role is Editable or CheckButton or RadioButton)return false;
            string label=(node.Name(id)??"").Trim().Replace("&","");
            if(InstallerConsent.Required(label,null)){consent=true;return false;}
            if(role==PushButton){
                if((state&(Unavailable|Offscreen))!=0)return true;
                if(select(label) is { } step){
                    if(found!=null||!IsWindowVisible(hwnd)||!IsWindowEnabled(hwnd))return false;
                    found=new(node,id,hwnd,label,step);
                }else if(!Neutral(label))return false;
            }
            if(id!=0)return true;
            int count=node.ChildCount();
            if(count==0)return true;
            if(count<0||count>remaining)return false;
            object[] children=new object[count];
            if(AccessibleChildren(node,0,count,children,out int n)!=0||n!=count)return false;
            foreach(var item in children){
                if(item is IAccessible obj){if(!Walk(obj,0,depth+1))return false;}
                else if(item is int child&&child>0){if(!Walk(node,child,depth+1))return false;}
                else return false;
            }
            return true;
        }
        if(!Walk(root,0,0)){
            if(consent)outcome=Outcome.Consent;
            return null;
        }
        outcome=Outcome.Waiting;
        return found;
    }

    static bool Neutral(string label)=>label.ToUpperInvariant() is "CANCEL" or "ОТМЕНА" or "BACK" or "НАЗАД"
        or "MINIMIZE" or "СВЕРНУТЬ" or "MAXIMIZE" or "РАЗВЕРНУТЬ" or "RESTORE" or "ВОССТАНОВИТЬ";

    // Two complete observations. Refuse non-unique or changing actions, unexpected
    // dialogs, input fields or choices. Mark the action spent BEFORE crossing COM.
    readonly HashSet<string> attempted=new();
    internal Outcome TryStep(Target target,Func<string,string?> select,Func<bool> authorize,Action beforeStep,out string? step){
        step=null;
        if(!authorize())return Outcome.Review;
        var first=Inspect(target,select,out var review);
        if(first==null)return review;
        if(attempted.Contains(first.Step))return Outcome.Review;
        beforeStep();
        var second=Inspect(target,select,out review);
        if(second==null||second.Owner!=first.Owner||second.Child!=first.Child||second.Step!=first.Step||
            second.Label!=first.Label||!authorize()||!Valid(target)||
            !Owned(target,second.Control,out var owner)||owner!=second.Owner||
            second.Control.Role(second.Child) is not PushButton||second.Control.State(second.Child) is not int state||
            (state&(Unavailable|Invisible|Offscreen|Protected))!=0||
            second.Control.Name(second.Child)?.Trim().Replace("&","")!=second.Label)return Outcome.Review;
        beforeStep();
        if(!attempted.Add(second.Step))return Outcome.Review;
        if(second.Control.DoDefaultAction(second.Child)!=0)throw new IOException("MSAA action was not confirmed");
        step=second.Step;
        return Outcome.Invoked;
    }
}
