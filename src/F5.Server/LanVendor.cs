using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

// A hint for the local inventory only. An IEEE assignment identifies the address
// block holder, not the device model, its role or permission to operate on it.
internal static class LanVendor {
    const ushort Ipv4=2;
    const int Reachable=5; // NL_NEIGHBOR_STATE.NlnsReachable
    const int UnreachableFlag=2;
    const ulong MacMask=0xFFFF_FFFF_FFFF;
    static readonly object Gate=new();
    static Dictionary<uint,string> brands=[];
    static long nextRead=long.MinValue;

    // Windows x64 netioapi.h: MIB_IPNET_TABLE2.Table begins after four bytes of
    // alignment padding. SOCKADDR_INET is 28 bytes. No native pointers in a row.
    const int TableOffset=8,RowSize=88;
    [StructLayout(LayoutKind.Explicit,Size=RowSize)]
    struct Row {
        [FieldOffset(0)] public ushort Family;
        [FieldOffset(4)] public uint Address;
        [FieldOffset(28)] public uint InterfaceIndex;
        [FieldOffset(40)] public ulong PhysicalAddress; // mask off the two unused bytes
        [FieldOffset(72)] public uint PhysicalAddressLength;
        [FieldOffset(76)] public int State;
        [FieldOffset(80)] public byte Flags;
    }
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint GetIpNetTable2(ushort family,out IntPtr table);
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern void FreeMibTable(IntPtr table);

    internal static string? CachedBrand(IPAddress ip){
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess||!BitConverter.IsLittleEndian||
           ip.AddressFamily!=AddressFamily.InterNetwork)return null;
        var address=BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
        if(!Private(address))return null;
        lock(Gate){
            var now=Environment.TickCount64;
            if(now>=nextRead){
                // Coalesce lookups across a batch. Keep no MAC addresses or stale results on failure.
                try{brands=Snapshot();}
                catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){brands=[];}
                nextRead=now+3000;
            }
            return brands.GetValueOrDefault(address);
        }
    }

    static bool Private(uint address)=>address>>24==10||address>>20==0xAC1||address>>16==0xC0A8;
    static Dictionary<uint,string> Snapshot(){
        // GetIpNetTable2 reads the OS cache. Never resolve a missing neighbor.
        if(GetIpNetTable2(Ipv4,out var table)!=0||table==IntPtr.Zero)return [];
        try{
            int count=Marshal.ReadInt32(table);
            if(count is <=0 or >65536)return [];
            return Select(Enumerable.Range(0,count).Select(i=>Marshal.PtrToStructure<Row>(table+TableOffset+i*RowSize)));
        }finally{FreeMibTable(table);}
    }
    static Dictionary<uint,string> Select(IEnumerable<Row> rows){
        var seen=new HashSet<uint>();
        var candidates=new Dictionary<uint,(ulong Mac,string Name)>();
        var macs=new HashSet<ulong>();
        var duplicate=new HashSet<ulong>();
        foreach(var row in rows){
            if(row.Family!=Ipv4)continue;
            uint address=BinaryPrimitives.ReverseEndianness(row.Address);
            bool unique=seen.Add(address);
            if(!unique)candidates.Remove(address); // overlapping interfaces
            if(row.PhysicalAddressLength!=6)continue;
            ulong mac=row.PhysicalAddress&MacMask;
            if((mac&3)!=0)continue; // multicast or locally administered
            if(!macs.Add(mac))duplicate.Add(mac); // e.g. a proxy ARP gateway
            if(!unique||!Private(address)||row.InterfaceIndex==0||row.State!=Reachable||(row.Flags&UnreachableFlag)!=0)continue;
            var oui=(int)(BinaryPrimitives.ReverseEndianness((uint)mac)>>8);
            if(Brand(oui) is {} brand)candidates.Add(address,(mac,brand));
        }
        return candidates.Where(p=>!duplicate.Contains(p.Value.Mac)).ToDictionary(p=>p.Key,p=>p.Value.Name);
    }

    static string? Brand(int oui)=>MikroTik.Contains(oui)?"MikroTik":TpLink.Contains(oui)?"TP-Link":
        Hikvision.Contains(oui)?"Hikvision":Tiandy.Contains(oui)?"Tiandy":null;

    internal static void SelfTest(){
        static Row Sample(uint ip,int prefix)=>new(){
            Family=Ipv4,Address=BinaryPrimitives.ReverseEndianness(ip),InterfaceIndex=1,State=Reachable,
            PhysicalAddress=BinaryPrimitives.ReverseEndianness((uint)prefix<<8)|0x030201000000UL,PhysicalAddressLength=6
        };
        const uint ip=0xC0A80105;
        var router=Sample(ip,0x4C5E0C);
        var other=Sample(ip,0xC025E9);
        if(Marshal.SizeOf<Row>()!=RowSize||Select([router]).GetValueOrDefault(ip)!="MikroTik"||
           Select([other]).GetValueOrDefault(ip)!="TP-Link"||Select([Sample(ip,0x0C75D2)]).GetValueOrDefault(ip)!="Hikvision"||
           Select([Sample(ip,0x3CDA6D)]).GetValueOrDefault(ip)!="Tiandy"||
           Select([router,other]).Count!=0||Select([router,Sample(ip+1,0x4C5E0C)]).Count!=0)
            throw new InvalidOperationException("Neighbor vendor attribution");
        foreach(var row in new[]{router with{State=4},router with{State=6},router with{Flags=2},router with{Family=23},
            router with{PhysicalAddressLength=8},Sample(ip,0x4E5E0C),Sample(ip,0x4D5E0C),Sample(ip,0xFFFFFF),
            Sample(ip,0x001AEB),Sample(0x7F000001,0x4C5E0C),Sample(0xCB007101,0x4C5E0C)})
            if(Select([row]).Count!=0)throw new InvalidOperationException("Unreliable neighbor was attributed");
        var all=MikroTik.ToArray().Concat(TpLink.ToArray()).Concat(Hikvision.ToArray()).Concat(Tiandy.ToArray()).ToArray();
        if(all.Length!=all.Distinct().Count()||all.Any(x=>(x&0x030000)!=0))throw new InvalidOperationException("Invalid OUI set");
    }

    // Selected numeric MA-L assignment facts from IEEE Registration Authority, 2026-12-15.
    // https://standards-oui.ieee.org/oui/oui.csv
    // Source SHA-256 3193c1c239e5f24f28efd39d03b84321757d792e74f54df3006d189cf214d5b4
    // Routerboard.com (Mikrotikls), TP-Link Technologies / TP-Link Systems,
    // Hangzhou Hikvision Digital Technology, Tiandy Technologies. No runtime feed.
    static ReadOnlySpan<int> MikroTik=>[
        0x000C42,0x04F41C,0x085531,0x18FD74,0x24D976,0x2CC81B,0x38327A,0x488F5A,0x48A98A,0x4C5E0C,
        0x64D154,0x6C3B6B,0x744D28,0x789A18,0xB869F4,0xC4AD34,0xCC2DE0,0xD0EA11,0xD401C3,0xD4CA6D,
        0xDC2C6E,0xE48D8C,0xF41E57,
    ];
    static ReadOnlySpan<int> TpLink=>[
        0x000AEB,0x001478,0x0019E0,0x001D0F,0x002127,0x0023CD,0x002586,0x002719,0x003192,0x005F67,
        0x040F66,0x04C845,0x04F9F8,0x081F71,0x085700,0x0C4B54,0x0C722C,0x0C8063,0x0C8268,0x0CEF15,
        0x1027F5,0x105A95,0x10FEED,0x147590,0x148692,0x14CC20,0x14CF92,0x14D864,0x14E6E4,0x14EBB6,
        0x186945,0x18A6F7,0x18D6C7,0x18F22C,0x1C3BF3,0x1C4419,0x1C61B4,0x1CF3A3,0x1CFA68,0x202351,
        0x203626,0x206BE7,0x20DCE6,0x20E15D,0x242FD0,0x245A5F,0x246968,0x282CB2,0x2887BA,0x289104,
        0x28EE52,0x2C79BE,0x306893,0x30B49E,0x30B5C2,0x30DE4B,0x30FC68,0x3460F9,0x349672,0x34B126,
        0x34BCC3,0x34E894,0x34F716,0x388345,0x3C06A7,0x3C46D8,0x3C52A1,0x3C64CF,0x3C6A48,0x3C6AD2,
        0x3C7895,0x3C846A,0x40169F,0x403F8C,0x409595,0x40AE30,0x40C03A,0x40ED00,0x446690,0x44B32D,
        0x480EEC,0x482254,0x485F08,0x487D2E,0x48C381,0x4C10D5,0x503DD1,0x503EAA,0x5091E3,0x50BD5F,
        0x50C7BF,0x50D4F7,0x50FA84,0x547595,0x54A703,0x54AF97,0x54C80F,0x54D299,0x54E6FC,0x54EB06,
        0x58044F,0x584120,0x58D812,0x5C628B,0x5C63BF,0x5C899A,0x5CA64F,0x5CA6E6,0x5CE931,0x60156F,
        0x60292B,0x6032B1,0x603A7C,0x6083E7,0x60A3E3,0x60A4B7,0x60E327,0x645601,0x6466B3,0x646E97,
        0x647002,0x687724,0x687FF0,0x68BAE6,0x68DDB7,0x68FF7B,0x6C4CBC,0x6C5AB0,0x6CB158,0x6CE873,
        0x704F57,0x7405A5,0x743989,0x74DA88,0x74EA3A,0x74FECE,0x782051,0x7844FD,0x78605B,0x788CB5,
        0x78A106,0x78C05A,0x7C8BCA,0x7CB59B,0x7CC2C6,0x7CF17E,0x803C04,0x808917,0x808F1D,0x80AE54,
        0x80EA07,0x8416F9,0x84B890,0x84D81B,0x882593,0x889986,0x8C210A,0x8C86DD,0x8C902D,0x8CA6DF,
        0x901F94,0x909A4A,0x90AE1B,0x90F652,0x940C6D,0x94D9B3,0x94EF50,0x98038E,0x98254A,0x984827,
        0x9897CC,0x98BA5F,0x98DAC4,0x98DED0,0x9C216A,0x9C4782,0x9C5322,0x9CA2F4,0x9CA615,0xA0F3C1,
        0xA41A3A,0xA42BB0,0xA8154D,0xA82948,0xA829DC,0xA842A1,0xA8574E,0xA86E84,0xAC15A2,0xAC84C6,
        0xACA7F1,0xB01921,0xB0487A,0xB04E26,0xB09575,0xB0958E,0xB0A7B9,0xB0BE76,0xB0D4E6,0xB45BD1,
        0xB4B024,0xB4C0C3,0xB8F883,0xB8FBB3,0xBC071D,0xBC4699,0xBCD177,0xBCD849,0xC006C3,0xC025E9,
        0xC03A55,0xC04A00,0xC06118,0xC076B3,0xC0C9E3,0xC0E42D,0xC46E1F,0xC47154,0xC4E984,0xCC08FB,
        0xCC32E5,0xCC3429,0xCC68B6,0xCCBABD,0xD02791,0xD03745,0xD05D01,0xD076E7,0xD0C7C0,0xD4016D,
        0xD46E0E,0xD4D6DF,0xD807B6,0xD80D17,0xD8150D,0xD84489,0xD84732,0xD85D4C,0xD8F12E,0xDC0077,
        0xDC6279,0xDCFE18,0xE005C5,0xE0280A,0xE0D362,0xE443CF,0xE4C32A,0xE4D332,0xE4FAC4,0xE848B8,
        0xE894F6,0xE8DE27,0xEC086B,0xEC172F,0xEC26CA,0xEC6073,0xEC750C,0xEC888F,0xECB931,0xF0090D,
        0xF0A731,0xF0F336,0xF42A7D,0xF42ADC,0xF46D2F,0xF483CD,0xF4848D,0xF4EC38,0xF4F26D,0xF4F50B,
        0xF81A67,0xF86FB0,0xF88C21,0xF8C903,0xF8CE21,0xF8D111,0xFCD733,
    ];
    static ReadOnlySpan<int> Hikvision=>[
        0x00BC99,0x040312,0x04EECD,0x083BC1,0x085411,0x08A189,0x08CC81,0x0C75D2,0x1012FB,0x1868CB,
        0x188025,0x240F9B,0x2428FD,0x2432AE,0x244845,0x2857BE,0x2CA59C,0x340962,0x3C1BF8,0x40ACBF,
        0x40B570,0x4419B6,0x4447CC,0x44A642,0x48785B,0x4C1F86,0x4C62DF,0x4CBD8F,0x4CF5DC,0x50E538,
        0x548C81,0x54C415,0x5803FB,0x5850ED,0x5C345B,0x64DB8B,0x686DBC,0x743FC2,0x80489F,0x807C62,
        0x80BEAF,0x80F5AE,0x849459,0x849A40,0x88DE39,0x8C22D2,0x8CE748,0x94E1AC,0x988B0A,0x989DE5,
        0x98DF82,0x98F112,0xA0FF0C,0xA41437,0xA42902,0xA44BD9,0xA4A459,0xA4D5C2,0xACB92F,0xACCB51,
        0xB0FF0D,0xB4A382,0xBC5E33,0xBC9B5E,0xBCAD28,0xBCBAC2,0xC0517E,0xC056E3,0xC06DED,0xC42F90,
        0xC8A702,0xCC13F3,0xD4E853,0xDC07F8,0xDCD26A,0xE0BAAD,0xE0CA3C,0xE0DF13,0xE4D58B,0xE8A0ED,
        0xECA971,0xECC89C,0xF84DFC,0xFC9FFD,
    ];
    static ReadOnlySpan<int> Tiandy=>[
        0x3CDA6D,0xBC516C,0xE4E66C,
    ];
}
