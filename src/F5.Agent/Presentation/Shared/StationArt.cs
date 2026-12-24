using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace F5.AgentInternal;

// Scales as one unit at Windows display scales including fractional DPI. All artwork is
// decorative; station identity and status always remain selectable UI text outside it.
internal sealed class StationArt : Control {
    static readonly IBrush Violet=Brush.Parse("#CAB8FF"),Blue=Brush.Parse("#72DBF7");
    static readonly Pen Edge=new(Brush.Parse("#8178A6"),1.2);
    static readonly IBrush Grate=Brush.Parse("#111328");
    static readonly Geometry Top=Geometry.Parse("M139 25 L194 11 277 27 226 44 Z");
    static readonly Geometry Glass=Geometry.Parse("M139 25 L226 44 226 149 139 126 Z");
    static readonly Geometry Front=Geometry.Parse("M226 44 L277 27 277 127 226 149 Z");
    static readonly Geometry Panel=Geometry.Parse("M144 32 L221 49 221 141 144 121 Z");
    static readonly Geometry Deck=Geometry.Parse("M145 99 L221 117 221 141 145 121 Z");
    static readonly Geometry Monitor=Geometry.Parse("M16 60 L130 39 130 111 16 136 Z");
    static readonly Geometry Screen=Geometry.Parse("M21 64 L125 45 125 105 21 129 Z");
    static readonly Geometry Ribbon=Geometry.Parse("M21 112 L57 78 71 90 91 61 125 75 125 105 21 129 Z");
    static readonly Geometry Shade=Geometry.Parse("M21 118 L69 90 82 92 125 65 125 105 21 129 Z");
    static readonly Geometry Horizon=Geometry.Parse("M42 146 L103 131 120 137 60 152 Z");
    static readonly Geometry Slot=Geometry.Parse("M150 83 L213 97 213 108 150 94 Z");

    IBrush? accent;
    bool board,ram,mouse,keyboard;
    internal void Preview(IBrush? color,bool board,bool ram,bool mouse,bool keyboard=false){
        accent=color;this.board=board;this.ram=ram;this.mouse=mouse;this.keyboard=keyboard;InvalidateVisual();
    }

    static void KeyboardPreview(DrawingContext c,IBrush tone){
        c.DrawRectangle(Grate,Edge,new Rect(12,23,276,118),10,10);
        var glow=new Pen(tone,1.6);
        var cap=Brush.Parse("#34334B");
        void Key(double x,int row,double units=1){
            var key=new Rect(23+x*16,32+row*16+(row>0?5:0),units*16-2.5,13.5);
            c.DrawRectangle(cap,glow,key,2,2);
            c.DrawLine(glow,new Point(key.Center.X-2,key.Center.Y),new Point(key.Center.X+2,key.Center.Y));
        }
        Key(0,0);
        for(int i=0;i<12;i++)Key(1.5+i+.35*(i/4),0);
        Key(14,0);
        c.DrawEllipse(cap,glow,new Point(270,39),7,7);
        for(int i=0;i<13;i++)Key(i,1);
        Key(13,1,2);
        Key(0,2,1.5);for(int i=0;i<12;i++)Key(1.5+i,2);Key(13.5,2,1.5);
        Key(0,3,1.75);for(int i=0;i<11;i++)Key(1.75+i,3);Key(12.75,3,2.25);
        Key(0,4,2.25);for(int i=0;i<10;i++)Key(2.25+i,4);Key(12.25,4,1.75);Key(14,4);
        for(int row=1;row<=3;row++)Key(15,row);
        for(int i=0;i<3;i++)Key(i*1.25,5,1.25);
        Key(3.75,5,6.25);for(int i=10;i<16;i++)Key(i,5);
    }

    public override void Render(DrawingContext c){
        base.Render(c);
        if(keyboard){KeyboardPreview(c,accent??Edge.Brush!);return;}
        void Line(IBrush brush,double x,double y,double x2,double y2,double thickness=1)=>
            c.DrawLine(new Pen(brush,thickness),new(x,y),new(x2,y2));
        void Ring(double x,double y,double w,double h,IBrush tone){
            var pt=new Point(x,y);
            c.DrawEllipse(Grate,new Pen(Brush.Parse("#625A8F"),1),pt,w+2,h+2);
            c.DrawEllipse(NeonUi.Gradient("#504B8A","#111327"),new Pen(tone,1.8),pt,w,h);
            for(int i=0;i<8;i++){
                var a=i*Math.PI/4;
                Line(Brush.Parse("#7670AD"),x+.32*w*Math.Cos(a),y+.32*h*Math.Sin(a),
                    x+.82*w*Math.Cos(a+.5),y+.82*h*Math.Sin(a+.5),2.1);
            }
            c.DrawEllipse(tone,null,pt,w*.25,h*.25);
        }
        c.DrawEllipse(Brush.Parse("#50000000"),null,new Point(200,143),101,15);
        c.DrawGeometry(NeonUi.Gradient("#8D89A8","#34344F"),null,Horizon);
        Line(Brush.Parse("#605D81"),75,113,75,141,12);
        c.DrawGeometry(Grate,Edge,Monitor);
        c.DrawGeometry(NeonUi.Gradient("#594DA1","#24214F"),null,Screen);
        c.DrawGeometry(NeonUi.Gradient("#C9AAF7","#776BFC"),null,Ribbon);
        c.DrawGeometry(NeonUi.Gradient("#605AC8","#353268"),null,Shade);
        c.DrawEllipse(Brush.Parse("#EEE6FF"),null,new Point(47,76),7,7);
        c.DrawGeometry(NeonUi.Gradient("#7A7797","#33304D"),Edge,Top);
        for(int i=0;i<13;i++)Line(Grate,154+i*5,25+i,194+i*5,15+i,1.4);
        c.DrawGeometry(NeonUi.Gradient("#342F56","#17182C"),Edge,Glass);
        c.DrawGeometry(NeonUi.Gradient("#423761","#181523"),Edge,Panel);
        c.DrawGeometry(NeonUi.Gradient("#332E55","#12121D"),Edge,Front);
        c.DrawGeometry(NeonUi.Gradient("#302E44","#121122"),null,Deck);
        c.DrawGeometry(Grate,Edge,Slot);
        var dim=Brush.Parse("#635F78");
        var fan=board&&accent!=null?accent:accent==null?Violet:dim;
        var strip=board&&accent!=null?accent:accent==null?Blue:dim;
        var memory=ram&&accent!=null?accent:accent==null?Violet:dim;
        Line(strip,152,91,210,104,2);
        Line(fan,147,118,219,136,1.8);
        Ring(162,57,12,13,strip!);
        Line(memory,187,57,187,85,3);
        Line(accent==null?Blue:memory,194,59,194,87,3);
        Line(memory,201,60,201,88,3);
        Ring(250,55,14,13,fan!);Ring(250,87,14,13,strip!);Ring(250,119,14,13,fan!);
        Line(strip,229,47,229,144,1.3);
        if(accent!=null){
            c.DrawEllipse(Grate,new Pen(mouse?accent:dim,1.8),new Point(123,143),10,14);
            Line(mouse?accent:dim,123,136,123,141,2.4);
            Line(mouse?accent:dim,119,148,127,148,2);
        }
    }
    internal static Viewbox Illustration()=>new(){
        Stretch=Stretch.Uniform,Child=new StationArt{Width=300,Height=164,IsHitTestVisible=false},
        IsHitTestVisible=false
    };
}
