using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace F5.AgentInternal;

/// <summary>Только дескрипторы подключённых HID; ни подписки на ввод, ни чтения/записи HID reports.</summary>
internal static class PeripheralDescriptorProbe {
    internal record Descriptor(string Kind,ushort Vendor,ushort Product,ushort Revision,string? SerialCandidate,string? Model);
    internal record Report(Descriptor[] Items,bool Incomplete);
    [StructLayout(LayoutKind.Sequential)]struct Attributes {
        public uint Size;public ushort VendorId,ProductId,VersionNumber;
    }
    [StructLayout(LayoutKind.Sequential)]struct Caps {
        public ushort Usage,UsagePage,InputReportByteLength,OutputReportByteLength,FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=17)]public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes,NumberInputButtonCaps,NumberInputValueCaps,NumberInputDataIndices,NumberOutputButtonCaps,NumberOutputValueCaps,NumberOutputDataIndices,NumberFeatureButtonCaps,NumberFeatureValueCaps,NumberFeatureDataIndices;
    }
    [DllImport("hid.dll",ExactSpelling=true)]static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]static extern uint CM_Get_Device_Interface_List_SizeW(out uint length,ref Guid guid,string? deviceId,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]static extern uint CM_Get_Device_Interface_ListW(ref Guid guid,string? deviceId,[Out,MarshalAs(UnmanagedType.LPArray,ArraySubType=UnmanagedType.U2,SizeParamIndex=3)]char[] buffer,uint length,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]static extern bool HidD_GetAttributes(SafeFileHandle h,ref Attributes attributes);
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]static extern bool HidD_GetPreparsedData(SafeFileHandle h,out IntPtr data);
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll",ExactSpelling=true)]static extern int HidP_GetCaps(IntPtr data,out Caps caps);
    [DllImport("hid.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.U1)]static extern bool HidD_GetSerialNumberString(SafeFileHandle h,[Out] byte[] buffer,uint length);

    internal static string? Fingerprint(string provider,string vendor,string model,string? serial){
        if(string.IsNullOrWhiteSpace(serial)||serial.Length>256||serial.Any(char.IsControl))return null;
        var normalized=serial.Trim().ToUpperInvariant();
        if(normalized.Length<4||normalized is "UNKNOWN" or "NONE" or "DEFAULT" or "N/A" or "123456" or "12345678" or "0123456789"||
            normalized.All(c=>c==normalized[0]))return null;
        // A candidate only; receivers, firmware and vendors can expose shared or fabricated serials.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new[]{provider,vendor.ToUpperInvariant(),model.ToUpperInvariant(),normalized}))));
    }
    internal static string? Kind(ushort page,ushort usage)=>page==1?usage switch{2=>"mouse",6=>"keyboard",_=>null}:null;
    internal static string[] Paths(char[] data)=>new string(data).Split('\0',StringSplitOptions.RemoveEmptyEntries);
    internal static Report Read(){
        if(!OperatingSystem.IsWindows())return new([],true);
        HidD_GetHidGuid(out var guid);
        // CM_GET_DEVICE_INTERFACE_LIST_PRESENT = 0. Bounded, no device ID from user input.
        char[]? buffer=null;
        for(int attempt=0;attempt<2;attempt++){
            if(CM_Get_Device_Interface_List_SizeW(out uint length,ref guid,null,0)!=0||length is <1 or >262144)return new([],true);
            var candidate=new char[(int)length];if(CM_Get_Device_Interface_ListW(ref guid,null,candidate,length,0)==0){buffer=candidate;break;}
        }
        if(buffer==null)return new([],true);
        var paths=Paths(buffer);var rows=new List<Descriptor>();bool incomplete=paths.Length>128;
        foreach(var path in paths.Take(128)){
            if(!path.StartsWith(@"\\?\",StringComparison.Ordinal)||path.Length>1024){incomplete=true;continue;}
            // Zero desired access: query metadata without opening a read/write stream.
            using var handle=CreateFileW(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
            if(handle.IsInvalid){incomplete=true;continue;}
            if(!HidD_GetPreparsedData(handle,out var preparsed)){incomplete=true;continue;}
            string? kind;
            try{
                if(HidP_GetCaps(preparsed,out var caps)!=0x00110000){incomplete=true;continue;}
                kind=Kind(caps.UsagePage,caps.Usage);
            }finally{HidD_FreePreparsedData(preparsed);}
            if(kind==null)continue; // no inferred headset mapping from consumer-control collections
            if(F5.Shared.PeripheralNames.AuxiliaryHid(kind,path))continue;
            var attributes=new Attributes{Size=(uint)Marshal.SizeOf<Attributes>()};
            if(!HidD_GetAttributes(handle,ref attributes)||attributes.VendorId==0||attributes.ProductId==0){incomplete=true;continue;}
            string? serial=null;var bytes=new byte[512];
            if(HidD_GetSerialNumberString(handle,bytes,(uint)bytes.Length))serial=Encoding.Unicode.GetString(bytes).Split('\0')[0];
            rows.Add(new(kind,attributes.VendorId,attributes.ProductId,attributes.VersionNumber,Fingerprint("hid",attributes.VendorId.ToString("X4"),attributes.ProductId.ToString("X4"),serial),F5.Shared.PeripheralNames.ReadHidModel(handle)));
        }
        // Do not collapse identical collections or treat a duplicated serial as a unique physical identity.
        return new(rows.ToArray(),incomplete);
    }
    internal static void SelfTest(){
        if(Marshal.SizeOf<Attributes>()!=12||Marshal.SizeOf<Caps>()!=64||Kind(1,2)!="mouse"||Kind(1,6)!="keyboard"||Kind(12,1)!=null||
            Fingerprint("hid","046D","1234","000000")!=null||Fingerprint("hid","046D","1234","unknown")!=null||
            Fingerprint("hid","046D","1234","abc12345") is not {Length:64} key||
            key!=Fingerprint("hid","046d","1234"," ABC12345 ")||key==Fingerprint("hid","046D","1235","abc12345")||
            !Paths("a\0b\0\0".ToCharArray()).SequenceEqual(new[]{"a","b"}))throw new Exception("Peripheral descriptor projection");
        Console.WriteLine("PASS: HID metadata ABI, collection types and serial candidate normalization");
    }
}
