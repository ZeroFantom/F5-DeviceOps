using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Read-only NBNS node status: no login, no SMB authentication, no broadcast.
static class LanIdentity {
    internal static bool ValidName(string? name)=>name is {Length:>0 and <=253}&&!IPAddress.TryParse(name,out _)&&Regex.IsMatch(name,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,62}(?:\.[A-Za-z0-9-]+)*\z");
    internal static string Classify(string? name,string[] ports,bool netbios){
        var label=name?.Split('.')[0]??"";
        if(Regex.IsMatch(label,@"\A(?:server|srv|nas|router|gateway|switch|relay|ups|printer|truenas|mikrotik|pdu)(?:[0-9_-]|$)",RegexOptions.IgnoreCase))return "infrastructure";
        if(ports.Contains("RPC / WMI")&&ports.Contains("SMB")&&(netbios||ports.Contains("RDP")||ports.Contains("WinRM HTTPS")||ports.Contains("WinRM HTTP")))return "windows-candidate";
        return "unknown";
    }
    static ushort Read(byte[] data,int pos)=>BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos,2));
    static int SkipName(byte[] data,int pos){
        while(pos<data.Length){int len=data[pos++];if(len==0)return pos;if((len&0xC0)==0xC0)return pos<data.Length?pos+1:-1;if(len>63||pos+len>data.Length)return -1;pos+=len;}return -1;
    }
    internal static string? Parse(byte[] data,ushort id){
        if(data.Length<12||Read(data,0)!=id||(Read(data,2)&0x800F)!=0x8000||Read(data,4)>1||Read(data,6)==0)return null;
        int pos=12;
        for(int i=0;i<Read(data,4);i++){pos=SkipName(data,pos);if(pos<0||pos+4>data.Length)return null;pos+=4;}
        for(int i=0;i<Read(data,6)&&i<16;i++){
            pos=SkipName(data,pos);if(pos<0||pos+10>data.Length)return null;
            int type=Read(data,pos),cls=Read(data,pos+2),length=Read(data,pos+8);pos+=10;
            if(pos+length>data.Length)return null;
            if(type==0x21&&cls==1&&length>=1){
                int count=data[pos];if(1+18*count>length)return null;
                for(int n=0;n<count;n++){int at=pos+1+n*18;var flags=Read(data,at+16);if(data[at+15]!=0||(flags&0x8000)!=0||(flags&0x0400)==0)continue;var name=Encoding.ASCII.GetString(data,at,15).TrimEnd(' ','\0');if(name.Length<=15&&ValidName(name)&&!name.Contains('.'))return name;}
            }
            pos+=length;
        }
        return null;
    }
    internal static async Task<string?> NodeName(IPAddress ip,CancellationToken stop,IPAddress? source=null){
        ushort id=(ushort)RandomNumberGenerator.GetInt32(1,65536);var query=new byte[50];BinaryPrimitives.WriteUInt16BigEndian(query.AsSpan(0,2),id);query[5]=1;query[12]=32;
        for(int i=0;i<16;i++){int b=i==0?42:0;query[13+i*2]=(byte)('A'+(b>>4));query[14+i*2]=(byte)('A'+(b&15));}
        query[47]=0x21;query[49]=1;
        using var udp=source==null?new UdpClient(AddressFamily.InterNetwork):new UdpClient(new IPEndPoint(source,0));using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);timeout.CancelAfter(650);
        try{udp.Connect(ip,137);await udp.SendAsync(query.AsMemory(),timeout.Token);var reply=await udp.ReceiveAsync(timeout.Token);return Parse(reply.Buffer,id);}catch(SocketException){return null;}catch(OperationCanceledException) when(!stop.IsCancellationRequested){return null;}
    }
    internal static void SelfTest(){
        if(Classify(null,[],false)!="unknown"||Classify("NAS-01",["RPC / WMI","SMB","RDP"],true)!="infrastructure"||Classify(null,["RPC / WMI","SMB","RDP"],false)!="windows-candidate"||Classify("PC-01",["SMB"],true)!="unknown"||ValidName("192.0.2.1"))throw new Exception("LAN type classification");
        var data=new byte[42];data[0]=0x12;data[1]=0x34;data[2]=0x80;data[7]=1;data[12]=0;data[14]=0x21;data[16]=1;data[22]=19;data[23]=1;
        Encoding.ASCII.GetBytes("PC-01          ").CopyTo(data,24);data[40]=4;
        if(Parse(data,0x1234)!="PC-01"||Parse(data,0x1235)!=null||Parse(data[..30],0x1234)!=null)throw new Exception("NBNS response parsing");
        data[40]=0x84;if(Parse(data,0x1234)!=null)throw new Exception("NBNS group is not machine name");
        Console.WriteLine("PASS: LAN identity classification and bounded NBNS parser");
    }
}
