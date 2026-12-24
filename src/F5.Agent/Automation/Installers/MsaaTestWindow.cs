using System.ComponentModel;
using System.Runtime.InteropServices;

namespace F5.AgentInternal.Automation;

// In-process fixture for the MSAA self-test. Only the owner thread touches its controls.
internal sealed class MsaaTestWindow : IDisposable {
    const uint WM_DESTROY=2, WM_CLOSE=0x10, WM_COMMAND=0x111, ConfigureMessage=0x8001;
    const uint NoActivate=0x08000000, ToolWindow=0x80, Caption=0x00C00000, ClipChildren=0x02000000;
    const uint Child=0x40000000, Visible=0x10000000, Disabled=0x08000000;
    static readonly TimeSpan Timeout=TimeSpan.FromSeconds(5);
    readonly Thread thread;
    readonly TaskCompletionSource ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object gate=new();
    volatile bool stopping;
    volatile Action? configure;
    nint first,secondButton;
    int invocations;
    internal nint Handle {get;private set;}
    internal int Invocations=>Volatile.Read(ref invocations);

    internal MsaaTestWindow(){
        thread=new Thread(Run){Name="F5 MSAA test fixture",IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try{ready.Task.WaitAsync(Timeout).GetAwaiter().GetResult();}
        catch{Dispose();throw;}
    }

    internal void Configure(string button,string? second=null,bool enabled=true){
        lock(gate){
            ObjectDisposedException.ThrowIf(stopping||!thread.IsAlive,this);
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            configure=()=>{
                try{
                    if(first!=0)DestroyWindow(first);
                    if(secondButton!=0)DestroyWindow(secondButton);
                    first=secondButton=0;
                    nint Add(string text,int row){
                        var hwnd=CreateWindowExW(0,"BUTTON",text,Child|Visible|(enabled?0:Disabled),
                            10,10+row*40,290,32,Handle,101+row,GetModuleHandleW(null),0);
                        return hwnd!=0?hwnd:throw new Win32Exception();
                    }
                    first=Add(button,0);
                    if(second!=null)secondButton=Add(second,1);
                    done.SetResult();
                }catch(Exception e){done.SetException(e);}
            };
            if(!PostMessageW(Handle,ConfigureMessage,0,0))throw new Win32Exception();
            try{done.Task.WaitAsync(Timeout).GetAwaiter().GetResult();}
            catch(TimeoutException){Dispose();throw;}
        }
    }

    nint WindowProc(nint hwnd,uint msg,nuint wp,nint lp){
        switch(msg){
            case ConfigureMessage:
                var action=configure;
                configure=null;
                action?.Invoke();
                return 0;
            case WM_COMMAND:
                // BN_CLICKED is zero in the high word. Reject other senders and notifications.
                if(wp is 101 or 102&&lp!=0&&(lp==first||lp==secondButton)&&IsWindowEnabled(lp))
                    Interlocked.Increment(ref invocations);
                return 0;
            case WM_DESTROY:
                Handle=0;
                PostQuitMessage(0);
                return 0;
            default:return DefWindowProcW(hwnd,msg,wp,lp);
        }
    }

    void Run(){
        var name="F5MsaaTest"+Guid.NewGuid().ToString("N");
        var wc=new WindowClass{Proc=WindowProc,Name=name,Instance=GetModuleHandleW(null),Background=6};
        bool registered=false;
        try{
            if(RegisterClassW(ref wc)==0)throw new Win32Exception();
            registered=true;
            Handle=CreateWindowExW(NoActivate|ToolWindow,name,"F5 MSAA Test",Caption|ClipChildren,
                24,24,330,145,0,0,wc.Instance,0);
            if(Handle==0)throw new Win32Exception();
            ShowWindow(Handle,4); // SW_SHOWNOACTIVATE
            ready.SetResult();
            while(!stopping&&GetMessageW(out var message,0,0,0)>0)DispatchMessageW(ref message);
        }catch(Exception e){ready.TrySetException(e);}
        finally{
            if(Handle!=0)DestroyWindow(Handle);
            if(registered)UnregisterClassW(name,wc.Instance);
            GC.KeepAlive(wc.Proc);
        }
    }

    public void Dispose(){
        lock(gate){
            if(stopping)return;
            stopping=true;
            if(Handle!=0)PostMessageW(Handle,WM_CLOSE,0,0);
            if(!thread.Join(Timeout))throw new TimeoutException("MSAA fixture did not stop");
        }
    }

    delegate nint WndProc(nint hwnd,uint msg,nuint wp,nint lp);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct WindowClass {
        public uint Style;
        public WndProc Proc;
        public int ClassExtra,WindowExtra;
        public nint Instance,Icon,Cursor,Background,Menu;
        public string Name;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Message {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X,Y;
        public uint Private;
    }
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern nint GetModuleHandleW(string? name);
    [DllImport("user32",SetLastError=true)] static extern ushort RegisterClassW(ref WindowClass wc);
    [DllImport("user32",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern bool UnregisterClassW(string name,nint instance);
    [DllImport("user32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern nint CreateWindowExW(uint exStyle,string name,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] static extern bool ShowWindow(nint hwnd,int how);
    [DllImport("user32")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32")] static extern int GetMessageW(out Message msg,nint hwnd,uint min,uint max);
    [DllImport("user32")] static extern nint DispatchMessageW(ref Message msg);
    [DllImport("user32")] static extern nint DefWindowProcW(nint hwnd,uint msg,nuint wp,nint lp);
    [DllImport("user32",SetLastError=true)] static extern bool PostMessageW(nint hwnd,uint msg,nuint wp,nint lp);
    [DllImport("user32")] static extern void PostQuitMessage(int code);
}
