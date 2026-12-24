using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace F5.AgentInternal;

/// <summary>Original landscapes for the guest game picker, painted in a 360 × 180 viewport.</summary>
internal sealed class GuestGameArt : Control {
    // Reuse vector drawings when the launcher rebuilds its tiles. No assets, timers or I/O.
    static readonly Lazy<DrawingGroup> rooftops=new(()=>Paint(a=>a.Rooftops()));
    static readonly Lazy<DrawingGroup> valley=new(()=>Paint(a=>a.Valley()));
    static readonly Lazy<DrawingGroup> citadel=new(()=>Paint(a=>a.Citadel()));
    static readonly Lazy<DrawingGroup> bay=new(()=>Paint(a=>a.Bay()));
    readonly DrawingGroup scene;

    internal GuestGameArt(string id){
        IsHitTestVisible=false;
        scene=id switch{"cs2"=>rooftops.Value,"minecraft"=>valley.Value,"dota2"=>citadel.Value,"gta6"=>bay.Value,_=>new DrawingGroup()};
    }

    static DrawingGroup Paint(Action<Landscape> draw){
        var result=new DrawingGroup();
        using var paint=result.Open();
        draw(new Landscape(paint));
        return result;
    }

    public override void Render(DrawingContext context){
        base.Render(context);
        var w=Bounds.Width;var h=Bounds.Height;
        if(w<=0||h<=0)return;
        // Uniform cover, so the sun stays circular on both narrow and wide tiles.
        var scale=Math.Max(w/360,h/180);
        using var clip=context.PushClip(new Rect(0,0,w,h));
        using var fit=context.PushTransform(new Matrix(scale,0,0,scale,(w-360*scale)/2,(h-180*scale)/2));
        scene.Draw(context);
    }

    sealed class Landscape(DrawingContext c) {
        readonly Dictionary<string,IBrush> inks=new();
        IBrush Ink(string hex){
            if(!inks.TryGetValue(hex,out var color))inks[hex]=color=Brush.Parse("#"+hex);
            return color;
        }
        void Box(string ink,double x,double y,double w,double h)=>c.FillRectangle(Ink(ink),new Rect(x,y,w,h));
        void Path(string ink,string path)=>c.DrawGeometry(Ink(ink),null,Geometry.Parse(path));
        void Disc(string ink,double x,double y,double r)=>c.DrawEllipse(Ink(ink),null,new Point(x,y),r,r);
        void Stroke(string ink,double width,string path)=>c.DrawGeometry(null,new Pen(Ink(ink),width),Geometry.Parse(path));
        void Fade(double y,double height,string top,string bottom){
            var fill=new LinearGradientBrush{StartPoint=new RelativePoint(0,0,RelativeUnit.Relative),EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
                GradientStops=new GradientStops{new GradientStop(Color.Parse("#"+top),0),new GradientStop(Color.Parse("#"+bottom),1)}};
            c.FillRectangle(fill,new Rect(0,y,360,height));
        }

        public void Rooftops(){
            Fade(0,180,"862949","FFC05F");
            Fade(0,104,"00FB5720","FFF588");
            Disc("21FFD167",226,63,79);
            Disc("40FFE496",226,63,57);
            Disc("FFF5BD",226,63,40);
            Path("8AFFAC62","M0 26L26 27 49 34 71 34 96 40 158 45 95 44 117 48 0 42Z M261 35L300 28 314 21 360 17V37H310L323 33Z");
            Path("E8FFCC78","M95 63L122 58 133 54 154 56 160 60 196 63Z M224 77L297 67 310 61 360 61V75Z");
            // Mountain haze and the old district on the other side of the valley.
            Path("DE7953","M0 61L72 79 87 76 129 91 161 83 180 89 197 85 213 87 235 77 259 74 280 60 292 64 321 48 360 42V180H0Z");
            Path("C45646","M0 89H78V81H92V92H107V85H136V93H144V90H153V102H169V97H196V100H211V88H223V86H238V95H244V81H264V76H310V93H360V180H0Z");
            Path("A44243","M0 128V96H120V103H153V109H172V98H179V69H177V66H179L183 56 187 66H189V69H187V99H203V112H238V103H266V93H360V180H0Z");
            Box("FCAB60",184,70,3,28);
            Fade(87,48,"00FFAD55","E8FF9A46");
            // Terracotta sunlit facades and the arcade.
            Path("7A3040","M0 81H66V74H78V81H93V97H110V92H137V83Q147 65 157 83V93H161V121H182V126H218V107H236V96H249V89H272V74H360V180H0Z");
            Path("ED7642","M91 96L111 102V120L91 117Z M137 93H157V83Q145 72 143 84Z M137 96H160V123H137Z M182 126H219V132H182Z");
            Path("4E243A","M0 0H43V38H59V66L76 74V106L119 115V107H130V112L167 123V134L190 136V180H0Z M360 59L285 69V84H263V121L237 125V140H212V180H360Z");
            Path("AB4241","M18 45L61 62V67L18 53Z M26 62L64 76V105L26 99Z M80 110L108 115V137L80 135Z M219 125L249 120V100L270 95V140H219Z M285 81L338 73V95L285 102Z");
            Path("F58F48","M0 41L62 60V63L0 46Z M76 105L118 113V116L76 109Z M246 98L276 92V96L246 102Z M283 73L360 60V65L283 77Z M113 119L167 128V132L113 123Z");
            for(int i=0;i<5;i++){
                Box("401D34",255+i*16,108-i*2,6,11);
                Box("E67546",255+i*16,117-i*2,5,2);
            }
            Path("30182F","M0 83L26 87V106L74 113V129L123 139V180H0Z M198 180L205 150 273 140V128L360 116V180Z");
            Path("CF5140","M0 105L72 117V124L0 112Z M211 149L324 133V139L211 153Z");
            Path("211629","M0 116L52 125V130H62V150L98 156V148H109V153L159 165V180H0Z M247 180V158L296 151V142L360 131V180Z");
            Path("28152C","M169 180V158A10 13 0 0 1 189 158V180Z M13 102V78A6 8 0 0 1 25 78V103Z M42 105V83A6 8 0 0 1 54 83V107Z M91 132V121L100 123V134Z M121 107V97H127V107Z M146 114V103H154V114Z");
            Path("FED275","M48 96V86H54V96Z M146 103H152V110H146Z M91 129L99 131V134L91 132Z M0 134L24 140V143L0 138Z M236 117H245V125H236Z");
            // Aerials, overhead wires and birds against the sun.
            Stroke("57263C",1.3,"M116 94V57M106 68H126M106 63H126M243 102V81M239 86H252M104 79L116 72 125 76");
            Stroke("361A31",1.2,"M-5 25Q53 85 116 62 M-4 30Q57 78 116 68 M317 48Q267 102 161 100");
            Path("3B1A2E","M174 51Q180 48 184 51Q187 46 195 46Q188 48 185 54Q181 51 174 51ZM203 66Q208 63 211 66Q216 62 221 64Q216 64 211 69Q208 66 203 66ZM208 40Q212 38 214 40Q217 37 221 37L215 42Z");
            Palm(302,46,1.08);
            Palm(72,73,-.72);
            Fade(148,32,"00151026","A0151026");
        }

        void Palm(double x,double y,double size){
            using var fit=c.PushTransform(new Matrix(size,0,0,Math.Abs(size),x,y));
            Path("28152C","M0 0Q-1 48 25 115H35Q6 60 3 0Z");
            Path("28152C","M0 0Q-42 -24 -65 8L-48 1 -48 4 -39 0 -41 4 -30 0 -31 3 -18 0Z M1 0Q-37 -2 -39 37L-30 25 -31 31 -21 18 -23 24 -14 12 -15 17Z M0 1Q-15 -28 -38 -24L-25 -18 -29 -16 -18 -14 -21 -12 -10 -8 -14 -7Z M0 0Q8 -39 38 -34L23 -26 28 -26 17 -18 22 -18 14 -14 17 -11Z M0 0Q40 -30 62 5L47 -4 49 1 36 -4 39 1 23 -4 23 -1Z M0 0Q43 -6 39 41L31 28 30 33 23 19 23 24 12 10 14 16Z M0 0Q-22 8 -8 39L-7 24 -5 28 -2 14 -1 18 5 0Z");
        }

        public void Bay(){
            Fade(0,116,"382D83","FF6B98");
            Fade(45,74,"00FF6594","FFFFAD6B");
            Disc("45FC7699",197,70,68);
            Disc("F5FFD79E",197,70,46);
            Disc("FFF4C0",197,70,40);
            Path("E8FC88A0","M136 66H265L263 68H147Z M133 75H241V78H139Z M152 86H243V90H153Z");
            Path("90FFC6BF","M6 38L59 32 78 35 89 34 134 39Z M237 30L285 24 303 26 321 22 360 28Z");
            // Sunset across the residential towers and the causeway.
            Path("B0558D","M0 81H80V75H106V87H130V62H145V83H153V93H174V86H189V101H242V79H265V90H360V122H0Z");
            Path("543474","M0 90H48V78H61V52H69V40H79V52H85V98H93V66H121V92H128V104H159V95H169V106H214V90H226V59H248V82H259V37H277V45H285V99H360V120H0Z");
            Box("262450",100,66,21,49);
            Box("262450",226,59,15,51);
            Box("382563",259,37,8,66);
            Box("EF76B1",266,39,2,64);
            for(int y=0;y<7;y++){
                Box("68E7DA",98,69+y*5,21,1.3);
                Box("F69FB1",227,62+y*5,15,1);
                Box("FCA09B",67,54+y*6,14,1.7);
            }
            Fade(108,72,"7965B4","173D6D");
            Path("91FC94B5","M142 109H247L230 113H177L204 116H161L201 121H151L190 124H222L206 128H248L204 132H179L166 135H215L191 140H150L195 132H168L188 125H153L160 119H144L170 113Z");
            Path("2F194D","M0 103H64V111H102Q190 94 310 105V109Q214 100 109 116H0Z M155 108H160V119H155Z M214 104H219V115H214Z");
            for(int i=0;i<15;i++)Box("FDE392",123+i*11,103+Math.Pow((i-9)/4.3,2),2,1.6);
            Path("302055","M0 93L52 114 118 130 102 132 124 142 154 147 133 156 185 180H0Z M360 97L302 114 247 131 293 130 258 145 226 153 247 160 209 180H360Z");
            Path("181C39","M0 110L35 126 86 136 64 140 134 159 175 180H0Z M360 124L304 140 318 146 222 180H360Z");
            Palm(76,45,-1.05);
            Palm(31,83,-.65);
            Palm(302,61,.89);
            Fade(147,33,"00141A32","B011112D");
        }

        public void Valley(){
            Fade(0,180,"104878","95F6C8");
            Fade(0,96,"001BA7AF","D1BDFFD6");
            Box("23F4FFAA",78,10,88,84);
            Box("40FFF7A2",91,23,62,60);
            Box("FFFAC2",101,33,42,42);
            Path("C6D9FFEB","M0 24H36V18H60V21H74V26H82V30H0Z M62 52H79V46H98V50H115V53H62Z M187 39H207V33H225V26H245V34H273V42H187Z M294 18H318V13H359V24H294Z");
            Path("4EADA8","M0 49H24V58H38V65H60V72H81V65H91V57H109V66H126V79H155V63H174V53H198V42H214V52H223V69H267V44H291V60H327V67H360V119H0Z");
            Path("B3F9DD","M161 67H169V56H185V47H197V39H215V49H228V62H243V74H213V67H195V56H189V66H175V78H161Z");
            Path("388F8A","M174 95V75H186V66H198V54H211V65H220V71H227V62H233V74H246V94H265V118H174Z M0 64H32V82H61V93H85V84H112V91H133V99H165V115H0Z");
            Path("226778","M0 70H44V81H60V100H81V105H127V115H0Z M209 90H235V76H251V63H280V42H325V55H360V119H209Z");
            // Reflection, broken up into short bands of light.
            Fade(109,71,"69DFD6","09617B");
            Box("B0FAD7",87,111,86,3);
            Box("D1FFD4",109,118,46,3);
            Box("B6F7D6",93,126,37,2);
            Box("8CEDE1",150,132,20,2);
            Box("85E8DB",116,143,61,3);
            Box("47B0AE",179,119,51,2);
            Box("7BD0B1",165,151,35,3);
            // Tree line and layered grass terraces.
            for(int i=0;i<5;i++){
                Tree(17+i*17,82+(i%3)*7,.55-i*.045);
                Tree(226+i*15,91-i*7,.39+i*.06);
            }
            Block(241,80,40,34,13,"83DA60","41865E","31645A");
            Block(215,92,42,33,11,"9FEE66","4D8663","22505A");
            Block(182,104,51,20,9,"A1E868","367765","235558");
            Block(259,64,76,65,21,"BEF370","446661","123D52");
            Block(280,97,68,35,21,"94E554","458941","143F45");
            Path("AAF8FD","M264 63H276V109H273V120H258V114H264Z");
            Path("31C5DB","M267 69H276V111H273V117H269V110H267Z");
            Path("CAFFF4","M239 124V119H248V115H257V111H261V118H276V125Z");
            Block(38,89,50,31,16,"A3E460","234957","33706B");
            Block(74,108,36,21,11,"9CD85B","174D50","2F7971");
            Block(-12,60,55,72,16,"BCF373","1D3C4B","316153");
            Tree(25,63,.93);
            Tree(58,90,.8);
            Tree(307,65,1.08);
            Tree(334,75,.8);
            // Foreground banks frame the lake.
            Block(250,126,74,60,21,"7ED347","26714A","124449");
            Block(301,108,63,80,16,"A7E859","297747","133541");
            Block(218,150,78,40,22,"53B149","215341","0A3446");
            Block(289,157,72,33,19,"468949","18473D","092E40");
            Block(105,158,43,33,13,"6BC54C","0B3452","184151");
            Block(43,133,67,62,18,"87D64F","143546","16554F");
            Block(-10,111,71,81,18,"69BB4E","0B3041","16434D");
            Tree(23,129,1.4);
            Tree(325,150,1.35);
            Box("F9B652",81,134,5,5);
            Box("FF8760",93,129,6,6);
            Box("FFE578",260,125,5,6);
            Box("FBE859",280,130,4,4);
            Fade(151,29,"00102D43","A610253A");
        }

        void Block(double x,double y,double width,double height,double depth,string top,string left,string right){
            var d=depth/2;
            using var fit=c.PushTransform(new Matrix(1,0,0,1,x,y));
            c.DrawGeometry(Ink(top),null,Geometry.Parse(FormattableString.Invariant($"M0 0l{depth} {-d}h{width}l{-depth} {d}Z")));
            Box(left,0,0,width,height);
            c.DrawGeometry(Ink(right),null,Geometry.Parse(FormattableString.Invariant($"M{width} 0l{depth} {-d}v{height}l{-depth} {d}Z")));
            Box("65ACDF47",0,0,width,5);
            Box("35CCFA53",5,4,9,5);
            Box("310C243A",width-13,5,8,7);
            Box("30041C32",width-24,15,7,5);
        }

        void Tree(double x,double y,double scale){
            using var fit=c.PushTransform(new Matrix(scale,0,0,scale,x,y));
            Box("413044",-4,-22,8,23);
            Box("826143",0,-22,4,23);
            Path("104947","M-19 -13V-32H-12V-48H-8V-57H7V-49H13V-34H19V-13Z");
            Path("23775B","M-6 -13V-31H-10V-43H-5V-54H7V-47H13V-32H19V-17H8V-13Z");
            Path("52BD56","M-8 -57H7V-49H2V-52H-8Z M-12 -48H4V-43H-12Z M-6 -33H19V-29H5V-26H-6Z");
        }

        public void Citadel(){
            Fade(0,180,"261534","B71744");
            Fade(10,109,"00D62A5B","FFFF7E51");
            Disc("23FF4563",194,80,114);
            Disc("44FF793E",194,80,86);
            Disc("82FF7045",194,80,62);
            Disc("FFAF69",194,80,51);
            Disc("FFDF91",194,80,47);
            Disc("FE704A",194,81,43);
            Disc("D93743",194,84,38);
            Path("8A591340","M0 0H82L71 9 101 15 42 13 92 31 19 24 61 48 0 42Z M360 0H273L324 12 283 16 302 24 232 38 298 34 264 50 360 28Z");
            Path("B3FD4B49","M0 17L76 30 55 31 116 49 169 53 89 53 38 43 56 48 0 45Z M360 40L281 49 245 62 206 70 282 63 343 51Z");
            Path("FE8659","M0 60L113 72 75 62 162 78 114 77 161 84 54 74Z M243 45L312 36 281 44Z");
            // Distant ridges, gatehouses and lava-lit bastions.
            Path("982345","M0 61L45 80 50 72 75 89 82 66 86 82 102 90 114 71 117 87 134 101 147 91 169 112 202 118 226 92 239 97 252 73 254 86 271 71 284 76 304 49 348 71 360 63V180H0Z");
            Path("7C1B3B","M0 80L74 96 76 89 108 116H146L149 104 163 99 180 130 208 101 226 105 245 114 263 92 276 95 306 65 360 50V180H0Z");
            Spire(92,112,.53);
            Spire(273,109,.72);
            Spire(293,109,.49);
            Spire(131,121,.43);
            Fade(68,56,"00D7224D","D7FF8556");
            Path("57203D","M83 146L143 115 151 87 162 107 181 94 196 80 214 86 230 104 247 121 260 121 279 150V180H83Z");
            Spire(162,122,.77);
            Spire(218,109,.84);
            Spire(186,112,1.08);
            Spire(239,131,.58);
            Spire(136,144,.6);
            Path("24142F","M90 180L113 138 143 129 156 112 174 106 192 82 211 107 223 104 241 129 268 135 284 180Z");
            Path("541A35","M149 130L172 108 192 85 191 99 182 110 188 109 173 121Z M224 111L227 122 236 126 222 124 211 113Z");
            Path("FB503D","M177 137L181 118 192 104 203 118 207 137Z M160 132L163 121 166 130Z M217 128L220 119 223 128Z");
            Path("FFCC76","M185 138L187 120 192 110 197 120 199 138Z M191 97L193 93 195 97 193 101Z");
            Fade(108,43,"00F70936","EDFA4247");
            Path("52112D","M0 70L47 105 79 113 99 134 163 151 146 180H0Z M360 87L310 91 293 119 259 123 241 137 202 149 210 180H360Z");
            // Glowing path winding down the ravine.
            Path("EF373D","M92 180L124 164 161 156 148 148 184 131H204L221 147 199 156 245 180Z");
            Path("FF915A","M191 132L187 139 200 146 171 153 197 154 151 169 105 180 167 180 217 159 191 153 207 146 196 139 197 132Z");
            Path("361231","M0 21L36 45 38 31 55 61 58 54 74 99 92 119 115 130 158 142 154 149 114 148 166 161 101 180H0Z M360 0L337 50 324 36 309 84 300 69 296 108 268 128 244 131 203 148 244 153 211 157 281 180H360Z");
            Path("A3213D","M62 65L74 99 89 117 69 108Z M102 128L157 142 126 139Z M316 69L310 105 282 117 302 101Z M218 145L242 135 288 121 250 137Z");
            Path("160F25","M0 72L44 124 57 98 69 127 78 130 117 144 76 142 119 168 171 180H0Z M360 77L331 100 331 87 301 135 264 148 226 156 253 162 214 180H360Z");
            Path("591831","M28 105L50 124 55 107 63 134 87 150 56 140 42 127Z M309 132L326 111 319 132 289 146 270 146Z");
            // Fixed seed keeps the embers still across redraws and reconnects.
            var random=new Random(31);
            for(int i=0;i<50;i++){
                var x=random.Next(2,358);
                var y=random.Next(30,178);
                if(x>119&&x<255)continue;
                using var offset=c.PushTransform(Matrix.CreateTranslation(x,y));
                Path(i%3==0?"FFD98A":"FF6344",i%4==0?"M0 0L3 -5 2 0 -2 2Z":"M0 0L1 -2 1 1 -1 1Z");
            }
        }

        void Spire(double x,double y,double size){
            using var fit=c.PushTransform(new Matrix(size,0,0,size,x,y));
            Path("31132F","M-19 6L-13 -21 -16 -46 -7 -36 -11 -65 -5 -57 0 -88 6 -55 11 -70 9 -34 17 -49 13 -23 21 5Z");
            Path("761B36","M-11 -61L-3 -48 0 -84 0 -44 -8 -34Z M-15 -43L-3 -27 -14 -29Z M13 -39L4 -25 12 -23Z");
            Path("FB6C46","M0 -47L2 -41 0 -34 -2 -41Z M-2 -28L0 -33 2 -28 0 -15Z M-7 -24L-5 -21 -5 -13 -7 -16Z M7 -24L5 -21 5 -13 7 -16Z");
        }
    }
}
