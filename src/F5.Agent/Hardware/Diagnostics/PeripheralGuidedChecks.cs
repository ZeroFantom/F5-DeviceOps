using System.Runtime.InteropServices;
using System.Text;
namespace F5.AgentInternal;
/// <summary>Local guided checks; no movement paths, global hooks or event history.</summary>
internal sealed class PeripheralGuidedChecks {
    internal record WheelResult(int Expected,int Opposite,int Horizontal);
    internal int Direction{get;private set;}
    int expected,opposite,horizontal;
    internal WheelResult Wheel=>new(expected,opposite,horizontal);
    internal void Start(int sign){if(sign is not (-1 or 1))throw new ArgumentOutOfRangeException(nameof(sign));Direction=sign;expected=opposite=horizontal=0;}
    internal void Stop()=>Direction=0;
    internal void Scroll(double x,double y){
        if(Direction==0||!double.IsFinite(x)||!double.IsFinite(y))return;
        if(x!=0)horizontal=Math.Min(10000,horizontal+1);
        if(y!=0){if(Math.Sign(y)==Direction)expected=Math.Min(10000,expected+1);else opposite=Math.Min(10000,opposite+1);}
    }
    internal static int Corner(double x,double y,double w,double h){
        if(!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(w)||!double.IsFinite(h)||w<=0||h<=0||x<0||y<0||x>=w||y>=h)return 0;
        int col=x<w/3?0:x>=w*2/3?1:-1,row=y<h/3?0:y>=h*2/3?1:-1;
        return col<0||row<0?0:1<<(row*2+col);
    }
    internal static void SelfTest(){
        var x=new PeripheralGuidedChecks();x.Start(1);for(int i=0;i<10;i++)x.Scroll(0,1);x.Scroll(0,-1);x.Scroll(1,0);x.Scroll(double.NaN,1);
        if(x.Wheel!=new WheelResult(10,1,1))throw new Exception("Wheel directional test");
        x.Stop();x.Scroll(0,1);if(x.Wheel.Expected!=10)throw new Exception("Inactive wheel test");
        x.Start(-1);x.Scroll(0,-1);if(x.Wheel!=new WheelResult(1,0,0))throw new Exception("Wheel reset");
        if((Corner(1,1,90,90)|Corner(89,1,90,90)|Corner(1,89,90,90)|Corner(89,89,90,90))!=15||Corner(45,45,90,90)!=0||Corner(-1,0,90,90)!=0)throw new Exception("Movement corners");
        var l=PeripheralChannelTone.Build(true);var r=PeripheralChannelTone.Build(false);
        if(l.Length!=44+6400*4||l.Length!=r.Length||Encoding.ASCII.GetString(l,0,4)!="RIFF"||BitConverter.ToInt16(l,22)!=2)throw new Exception("Stereo WAV");
        bool signal=false;
        for(int i=44;i<l.Length;i+=4){short a=BitConverter.ToInt16(l,i),b=BitConverter.ToInt16(r,i+2);if(a!=b||BitConverter.ToInt16(l,i+2)!=0||BitConverter.ToInt16(r,i)!=0||Math.Abs((int)a)>1000)throw new Exception("Stereo isolation");signal|=a!=0;}
        if(!signal)throw new Exception("Silent fixture");
        Console.WriteLine("PASS: directional wheel, corner traversal and bounded stereo signal");
    }
}
/// <summary>Quiet 400 ms stereo WAV, explicit operator action, no volume changes or recording.</summary>
internal static class PeripheralChannelTone {
    [DllImport("winmm.dll",EntryPoint="PlaySoundW",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]static extern bool PlaySound([In] byte[] sound,IntPtr module,uint flags);
    internal static byte[] Build(bool left){
        const int rate=16000,frames=6400;
        using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
        void Four(string s)=>w.Write(Encoding.ASCII.GetBytes(s));
        Four("RIFF");w.Write(36+frames*4);Four("WAVE");Four("fmt ");w.Write(16);w.Write((short)1);w.Write((short)2);
        w.Write(rate);w.Write(rate*4);w.Write((short)4);w.Write((short)16);Four("data");w.Write(frames*4);
        for(int i=0;i<frames;i++){double envelope=Math.Min(1,Math.Min(i,frames-1-i)/320d);short value=(short)(1000*envelope*Math.Sin(2*Math.PI*440*i/rate));w.Write(left?value:(short)0);w.Write(left?(short)0:value);}
        w.Flush();return stream.ToArray();
    }
    internal static bool Play(bool left)=>OperatingSystem.IsWindows()&&PlaySound(Build(left),IntPtr.Zero,0x0004|0x0002|0x0010);
}
