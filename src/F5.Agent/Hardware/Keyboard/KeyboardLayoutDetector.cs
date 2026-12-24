using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using static F5.AgentInternal.KeyboardSize;
using Descriptor=F5.AgentInternal.PeripheralDescriptorProbe.Descriptor;

namespace F5.AgentInternal;

internal enum KeyboardSize { Full,Tkl,Compact75,Compact65,Compact60,Compact96,Unknown }

/// <summary>Estimate the keyboard form factor from present HID product descriptors only.</summary>
internal static class KeyboardLayoutDetector {
    internal static (KeyboardSize Size,string? Model) Detect(){
        try{return Choose(PeripheralDescriptorProbe.Read());}
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or ExternalException or
            IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            return (Unknown,null);
        }
    }

    // One physical device can export several identical keyboard collections. A serial candidate
    // can disprove a match but cannot establish one. Never return it or count HID button usages.
    internal static (KeyboardSize Size,string? Model) Choose(PeripheralDescriptorProbe.Report report){
        if(report.Incomplete)return (Unknown,null);
        Descriptor? first=null;
        foreach(var item in report.Items){
            if(item.Kind!="keyboard")continue;
            // Some virtual paths lack a hardware ID but still expose the vendor/product descriptor.
            if(item is {Vendor:0x046D,Product:0xC231 or 0xC232} or {Vendor:0x3554,Product:0xFA09})continue;
            // An additional keyboard collection on a G403 HERO mouse is not a second keyboard.
            // Require its matching mouse collection instead of guessing for an unknown interface.
            if(item is {Vendor:0x046D,Product:0xC08F}&&report.Items.Any(d=>d.Kind=="mouse"&&
                d.Vendor==item.Vendor&&d.Product==item.Product&&d.Revision==item.Revision))continue;
            var model=item.Model;
            if(model is {Length:>100}||model?.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)==true)
                return (Unknown,null);
            var text=Normalize(model);
            if(Regex.IsMatch(text,@"\b(VIRTUAL|ВИРТУАЛЬНАЯ|VIRTUALKEYBOARD)\b"))continue;
            if(Regex.IsMatch(text,@"\b(MOUSE|HEADSET|МЫШЬ|ГАРНИТУРА)\b")&&!Regex.IsMatch(text,@"\b(KEYBOARD|КЛАВИАТУРА)\b"))continue;
            // A receiver may be plugged in with its paired keyboard switched off.
            if(Regex.IsMatch(text,@"\b(RECEIVER|DONGLE|UNIFYING|ПРИ[ЕЁ]МНИК)\b"))return (Unknown,null);
            if(first!=null&&(item.Vendor!=first.Vendor||item.Product!=first.Product||item.Revision!=first.Revision||
                item.SerialCandidate!=first.SerialCandidate||text!=Normalize(first.Model)))return (Unknown,null);
            first=item;
        }
        if(first==null)return (Unknown,null);
        var known=Lookup(first.Vendor,first.Product);
        var label=Normalize(first.Model);
        // HID product strings frequently omit the manufacturer. Qualify Logitech's
        // model codes only with a matching vendor, never a generic keyboard VID/PID.
        if(first.Vendor==0x046D&&!label.Contains("LOGITECH",StringComparison.Ordinal))label="LOGITECH "+label;
        var size=known.Size;
        foreach(var (layout,pattern) in Labels){
            if(!pattern.IsMatch(label))continue;
            if(size!=Unknown&&size!=layout)return (Unknown,null);
            size=layout;
        }
        if(size==Unknown)return (Unknown,null);
        return (size,known.Model??first.Model?.Trim());
    }

    static string Normalize(string? value){
        var text=Regex.Replace((value??"").ToUpperInvariant(),@"[^\p{L}\d%]+"," ").Trim();
        // Compact USB product strings include G915TKL, G915XTKL and G413TKL.
        return Regex.Replace(text,@"\b(G ?(?:413|515|915X?|913))TKL\b","$1 TKL");
    }

    // Require explicit format designations or specific models. For instance, K65 by itself
    // is not a size: different Corsair K65 variants use 60%, 65%, 75% and TKL layouts.
    static readonly (KeyboardSize Size,Regex Pattern)[] Labels=[
        // Redragon UCAL K673 PRO and UCAL MAX K673 both have 81 keys. Neither
        // "Gaming Keyboard" nor the shared 258A:010C identifies this family.
        (Compact75,new(@"\b(?:UCAL ?PRO|UCAL (?:MAX )?K ?673|K ?673(?:W? ?RGB)? ?PRO|REDRAGON K ?673)\b")),
        // MSI VIGOR GK50 Low Profile has full and TKL editions. Bare GK50 and
        // FORGE GK600 are ambiguous, so require the variant or an explicit size.
        (Full,new(@"\b(?:(?:MSI(?: VIGOR)?|VIGOR) GK ?(?:20|30|41|50 ELITE|60|71 SONIC|80)|(?:MSI(?: FORGE)?|FORGE) GK ?100)\b")),
        (Full,new(@"^(?!.*\b(?:TKL|TEN ?KEY ?LESS)\b).*\b(?:MSI(?: VIGOR)?|VIGOR) GK ?50 LOW ?PROFILE\b")),
        (Tkl,new(@"\bLOGITECH (?:G )?G ?(?:515|713|715)\b")),
        (Full,new(@"\bLOGITECH (?:G )?G ?815\b")),
        (Full,new(@"^(?!.*\b(?:TKL|TEN ?KEY ?LESS)\b).*\bLOGITECH (?:G )?G ?(?:413 ?SE|915X?)\b")),
        (Full,new(@"\b(?:FULL ?SIZE[D]?|ПОЛНОРАЗМЕРНАЯ|10[45] ?(?:KEYS?|КЛАВИШИ?)|LOGITECH (?:K120|G213|G512|G513|G810|G910)|HYPERX ALLOY (?:ELITE|FPS RGB)|WOOTING TWO|KEYCHRON (?:K10|V6|Q6)|DARK PROJECT KD104A?)\b|(?:^| )100 ?%(?:$| (?:KEYBOARD|LAYOUT)\b)")),
        (Tkl,new(@"\b(?:TKL|TEN ?KEY ?LESS|8[78] ?(?:KEYS?|КЛАВИШ)|HYPERX ALLOY (?:ORIGINS CORE|FPS PRO)|LOGITECH G (?:PRO|PRO X) (?:GAMING )?KEYBOARD|RAZER HUNTSMAN (?:TE|TOURNAMENT EDITION)|WOOTING ONE|KEYCHRON (?:K1|K8|Q3|V3)|DARK PROJECT KD87A?|AULA F87(?: PRO)?|REDRAGON (?:KUMARA|K552)|RK87)\b|(?:^| )80 ?%(?: |$)")),
        (Compact75,new(@"\b(?:KEYCHRON (?:K2|K3|Q1|V1)|AULA F75|AJAZZ AK820|DARK PROJECT KD83A?|RK84|AKKO (?:5075[BS]?|3084[BS]?))\b|(?:^| )75 ?%(?: |$)")),
        (Compact65,new(@"\b(?:KEYCHRON (?:K6|K7|Q2|V2)|DARK PROJECT KD68B?|RK68|AKKO 3068[BS]?|HYPERX (?:ALLOY )?ORIGINS (?:2 )?65|RAZER BLACKWIDOW V[34] MINI|DUCKY ONE [23] SF)\b|(?:^| )65 ?%(?: |$)")),
        (Compact60,new(@"\b(?:WOOTING 60 ?HE(?:V2)?|LOGITECH (?:G )?PRO X 60|HYPERX ALLOY ORIGINS 60|RAZER HUNTSMAN (?:V3 PRO )?MINI|STEELSERIES APEX (?:9|PRO) MINI|KEYCHRON (?:K12|Q4|V4)|DUCKY ONE [23] MINI|RK61)\b|(?:^| )60 ?%(?: |$)")),
        (Compact96,new(@"\b(?:KEYCHRON (?:K4|Q5|V5)|AULA F98|AKKO 3098[BS]?|RK100|1800 COMPACT)\b|(?:^| )96 ?%(?: |$)"))
    ];

    // Hardware IDs cross-checked against usbids/usbids, MatMoul/g810-led Keyboard.h,
    // openrazer/driver/razerkbd_driver.h and OpenRGB's HyperX, SteelSeries and Wooting
    // controller device lists. Only product IDs identifying a particular layout are used.
    static (KeyboardSize Size,string? Model) Lookup(ushort vendor,ushort product)=>(vendor,product) switch{
        (0x046D,0xC31C)=>(Full,"Logitech K120"),
        (0x046D,0xC336)=>(Full,"Logitech G213"),
        (0x046D,0xC330)=>(Tkl,"Logitech G410"),
        (0x046D,0xC33A)=>(Full,"Logitech G413"),
        (0x046D,0xC342)=>(Full,"Logitech G512"),
        (0x046D,0xC33C)=>(Full,"Logitech G513"),
        (0x046D,0xC333 or 0xC338)=>(Full,"Logitech G610"),
        (0x046D,0xC331 or 0xC337)=>(Full,"Logitech G810"),
        (0x046D,0xC33F)=>(Full,"Logitech G815"),
        (0x046D,0xC32B or 0xC335)=>(Full,"Logitech G910"),
        (0x046D,0xC339)=>(Tkl,"Logitech G PRO"),
        (0x0951,0x16D2)=>(Tkl,"HyperX Alloy FPS Pro"),
        (0x0951,0x16DC)=>(Full,"HyperX Alloy FPS RGB"),
        (0x0951,0x16BE)=>(Full,"HyperX Alloy Elite RGB"),
        (0x0951,0x1711) or (0x03F0,0x058F)=>(Full,"HyperX Alloy Elite 2"),
        (0x0951,0x16E5) or (0x03F0,0x0591)=>(Full,"HyperX Alloy Origins"),
        (0x0951,0x16E6) or (0x03F0,0x098F)=>(Tkl,"HyperX Alloy Origins Core"),
        (0x0951,0x1734) or (0x03F0,0x0C8E)=>(Compact60,"HyperX Alloy Origins 60"),
        (0x03F0,0x038F)=>(Compact65,"HyperX Alloy Origins 65"),
        (0x03F0,0x0CC2)=>(Compact65,"HyperX Origins 2 65"),
        (0x1532,0x0226)=>(Full,"Razer Huntsman Elite"),
        (0x1532,0x0243)=>(Tkl,"Razer Huntsman Tournament Edition"),
        (0x1532,0x0257 or 0x0269)=>(Compact60,"Razer Huntsman Mini"),
        (0x1532,0x0258)=>(Compact65,"Razer BlackWidow V3 Mini"),
        (0x1532,0x026B)=>(Tkl,"Razer Huntsman V2 TKL"),
        (0x1532,0x026C)=>(Full,"Razer Huntsman V2"),
        (0x1532,0x0282)=>(Compact60,"Razer Huntsman Mini Analog"),
        (0x1532,0x0287)=>(Full,"Razer BlackWidow V4"),
        (0x1532,0x02A5)=>(Compact75,"Razer BlackWidow V4 75%"),
        (0x1532,0x02A6)=>(Full,"Razer Huntsman V3 Pro"),
        (0x1532,0x02A7)=>(Tkl,"Razer Huntsman V3 Pro TKL"),
        (0x1532,0x02B0)=>(Compact60,"Razer Huntsman V3 Pro Mini"),
        (0x1532,0x02B9)=>(Compact65,"Razer BlackWidow V4 Mini"),
        (0x1038,0x161A)=>(Full,"SteelSeries Apex 3"),
        (0x1038,0x1622)=>(Tkl,"SteelSeries Apex 3 TKL"),
        (0x1038,0x161C)=>(Full,"SteelSeries Apex 5"),
        (0x1038,0x1612)=>(Full,"SteelSeries Apex 7"),
        (0x1038,0x1618)=>(Tkl,"SteelSeries Apex 7 TKL"),
        (0x1038,0x1634)=>(Tkl,"SteelSeries Apex 9 TKL"),
        (0x1038,0x1620)=>(Compact60,"SteelSeries Apex 9 Mini"),
        (0x1038,0x1610 or 0x1640)=>(Full,"SteelSeries Apex Pro"),
        (0x1038,0x1614 or 0x1628 or 0x1642)=>(Tkl,"SteelSeries Apex Pro TKL"),
        (0x03EB,0xFF01) or (0x31E3,>=0x1100 and <=0x1102)=>(Tkl,"Wooting One"),
        (0x03EB,0xFF02) or (0x31E3,>=0x1200 and <=0x1202)=>(Full,"Wooting Two"),
        (0x31E3,>=0x1220 and <=0x1222 or >=0x1230 and <=0x1232)=>(Full,"Wooting Two HE"),
        (0x31E3,>=0x1300 and <=0x1302 or >=0x1310 and <=0x1312 or >=0x1320 and <=0x1322 or >=0x1340 and <=0x1342)=>(Compact60,"Wooting 60HE"),
        _=>(Unknown,null)
    };

    internal static void SelfTest(){
        static Descriptor K(string? model,ushort v=0xEEEE,ushort p=1)=>new("keyboard",v,p,1,null,model);
        static void Expect(KeyboardSize expected,params Descriptor[] items){
            var (actual,model)=Choose(new(items,false));
            if(actual!=expected||(model==null)!=(expected==Unknown))throw new InvalidOperationException($"Keyboard layout {actual}, expected {expected}");
        }
        var hyper=K("Gaming Keyboard",0x03F0,0x098F);
        var virtualKeyboard=K(null,0x046D,0xC232);
        Expect(Tkl,hyper,K("2.4G Wireless Receiver",0x3554,0xFA09),K(null,0x046D,0xC231));
        Expect(Unknown,K("Gaming Keyboard",0x258A,0x010C));
        var ucal=K("Redragon UCAL K673 PRO",0x258A,0x010C);
        var mouse=K("USB HID Device",0x046D,0xC08F);
        Expect(Compact75,ucal,ucal,mouse,mouse with{Kind="mouse"},virtualKeyboard);
        Expect(Unknown,ucal,mouse);
        Expect(Compact75,K("Ucal-Pro"));
        Expect(Compact75,K("K673RGB_PRO"));
        Expect(Compact75,K("K-673PRO"));
        Expect(Compact75,K("Redragon K673"));
        Expect(Compact75,K("UCAL MAX K673"),K("VirtualKeyboard"));
        Expect(Unknown,K("K6730 PRO"));
        Expect(Unknown,K("UCAL PRO TKL"));
        Expect(Unknown,K("UCAL Pro Wireless Receiver"));
        Expect(Unknown,K("K673 Pro",0x046D,0xC342));
        Expect(Unknown,K("Gaming Keyboard",0x258A,0x010C),ucal);
        Expect(Unknown,ucal,K("MSI Vigor GK30"));
        Expect(Full,K("MSI VIGOR GK30 GAMING KEYBOARD"));
        Expect(Full,K("MSI GK-41"));
        Expect(Full,K("VIGOR GK50 LOW PROFILE"));
        Expect(Full,K("MSI FORGE GK100"));
        Expect(Tkl,K("MSI VIGOR GK50 Low Profile TKL"));
        Expect(Tkl,K("MSI FORGE GK600 TKL WIRELESS"));
        Expect(Unknown,K("MSI GK50"));
        Expect(Unknown,K("MSI GK600"));
        Expect(Unknown,K("MSI GK30 65%"));
        Expect(Tkl,K("Logitech G413TKL SE"));
        Expect(Full,K("Logitech G413 SE"));
        Expect(Tkl,K("Logitech G715"));
        Expect(Tkl,K("G713",0x046D,0xEEEE));
        Expect(Unknown,K("G713"));
        Expect(Full,K("G915 Wireless RGB Mechanical Gaming Keyboard",0x046D,0xEEEE));
        Expect(Tkl,K("Logitech G915XTKL"));
        Expect(Tkl,K("Logitech G915 X LIGHTSPEED TKL"));
        Expect(Unknown,K("Logitech G915 X Wireless Receiver"));
        Expect(Tkl,hyper,hyper,virtualKeyboard,K("Logitech G403 HERO Gaming Mouse"));
        Expect(Tkl,K("Logitech G PRO Gaming Keyboard"));
        Expect(Tkl,K("Ten-key-less RGB Keyboard"));
        Expect(Full,K(null,0x046D,0xC342));
        Expect(Full,K("104-key keyboard"));
        Expect(Compact75,K("AULA F75 Pro"));
        Expect(Compact75,K("Keyboard 75 %"));
        Expect(Compact65,K("HyperX Alloy Origins 65"));
        Expect(Compact60,K(null,0x31E3,0x1322));
        Expect(Compact60,K("RAZER HUNTSMAN MINI"));
        Expect(Compact96,K("Keychron K4 Max"));
        Expect(Compact96,K("96% Keyboard"));
        Expect(Unknown);
        Expect(Unknown,virtualKeyboard);
        Expect(Unknown,K("Gaming Keyboard"));
        Expect(Unknown,K("100% Anti-Ghosting Keyboard"));
        Expect(Unknown,K("K65"));
        Expect(Unknown,K("TKL 60%"));
        Expect(Unknown,K("TKL",0x046D,0xC342));
        Expect(Unknown,K("TKL Keyboard") with{Kind="mouse"});
        Expect(Unknown,K("Wireless Receiver TKL"));
        Expect(Unknown,hyper,K("USB Keyboard"));
        Expect(Unknown,hyper,K("TKL"));
        Expect(Unknown,hyper,hyper with{SerialCandidate="different"});
        if(Choose(new([hyper],true))!=(Unknown,null))throw new InvalidOperationException("Incomplete HID inventory");
        Console.WriteLine("PASS: HID keyboard form factors, virtual and composite devices, conflicting and missing metadata");
    }
}
