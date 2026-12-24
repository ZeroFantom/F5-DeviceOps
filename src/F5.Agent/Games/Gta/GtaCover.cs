using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace F5.AgentInternal;

// Decode the bundled cover once, on the UI thread. The title stays native
// and readable independently of the illustration and of network connectivity.
internal static class GtaCover {
    static readonly Lazy<Bitmap> City=new(()=>{
        using var stream=typeof(GtaCover).Assembly.GetManifestResourceStream("F5.Agent.GtaCity.jpg")
            ??throw new InvalidDataException();
        return Bitmap.DecodeToWidth(stream,1100);
    });
    internal static Border Banner(){
        var title=new TextBlock{Text="GTA 6",FontSize=38,FontWeight=FontWeight.Black,FontStyle=FontStyle.Italic,
            Foreground=Brushes.White};
        var brand=new TextBlock{Text="F5   /   VODKA",FontSize=11,FontWeight=FontWeight.Bold,
            Foreground=Brush.Parse("#FFACCB"),LetterSpacing=1.5};
        return new Border{Height=122,Padding=new(20,0),CornerRadius=new(14,14,0,0),
            Background=new ImageBrush(City.Value){Stretch=Stretch.UniformToFill},
            Child=new StackPanel{Spacing=2,VerticalAlignment=VerticalAlignment.Center,Children={brand,title}}};
    }
}
