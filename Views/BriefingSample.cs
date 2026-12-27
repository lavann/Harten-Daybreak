using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

internal sealed partial class BriefingWindow
{
    // Render only fictional observations. No provider discovery or disk-backed history.
    internal static void RenderSample(string path)
    {
        var now=new DateTimeOffset(new DateTime(2026,10,13,8,24,0,DateTimeKind.Local));
        var agents=new AgentEntry[]
        {
            new("00000000-0000-4000-8000-000000000001","Studio · Print layout","Active","Checking crop marks.",now.AddMinutes(-3))
                {Questions=[new("format",now.AddHours(-8),"The proofs are ready. Should I prepare the A4 or the A3 set for the printer?",true)]},
            new("vscode:all","Website · Build","Error","The web build stopped because the cover image is missing.",now.AddMinutes(-52)),
            new("00000000-0000-4000-8000-000000000002","Editorial · Autumn catalogue","Idle","All 16 product descriptions are ready for review.",now.AddHours(-2)){Completed=true},
            new("claude:studio","Studio · Image export","Active","Exporting the remaining illustrations.",now.AddMinutes(-8))
        };
        var profile=new Profile { PulseThreads=agents.Select(a=>a.Id).ToArray() };
        var pulse=new PulseSnapshot(agents,now,null);
        var inbox=new AttentionInbox(null).Build(pulse,profile);
        var history=new BriefingHistory(null);
        history.Configure(profile.PulseThreads,false);
        history.Observe(pulse);
        var window=new BriefingWindow(false,history,r=>DailyBriefing.Build(pulse,inbox,profile.PulseThreads,false,history,r),
            ()=>"Autumn catalogue   /   Design   /   Last session · 3 windows and 2 Files tabs",_=>{},(_,_)=>false,()=>{},()=>{});
        var scene=(FrameworkElement)window.Content;
        var size=new Size(816,870);
        scene.Measure(size);
        scene.Arrange(new Rect(size));
        scene.UpdateLayout();
        var image=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
        var draw=new DrawingVisual();
        using (var g=draw.RenderOpen()) g.DrawRectangle(Theme.Surface,null,new Rect(size));
        image.Render(draw);
        image.Render(scene);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        png.Save(file);
    }
}
