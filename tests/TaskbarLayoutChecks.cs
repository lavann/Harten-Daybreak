using System;

namespace Daybreak;

internal static class TaskbarLayoutChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        var full=TaskbarLayout.Fit(5,110,240,48,0);
        expect(!full.Arrows && full.Visible==5 && full.First==0 && full.Hit(110)==0 &&
            full.Hit(109.99)==-1 && full.Hit(350)==-1,"exact taskbar fit and outside edges");
        var scrolled=TaskbarLayout.Fit(8,110,240,48,6);
        expect(scrolled.Arrows && scrolled.First==5 && scrolled.Visible==3 && scrolled.Hit(158)==5 &&
            scrolled.Hit(301.9)==7 && scrolled.Hit(302)==-1,"overflow arrows reserve two slots");
        expect(scrolled.Reveal(2)==2 && scrolled.Reveal(7)==5 &&
            TaskbarLayout.Fit(8,0,240,48,0).Reveal(7)==5,"bring the requested slot into view");
        expect(TaskbarLayout.Fit(1,0,48,48,12).First==0,"removing apps clamps the viewport");
        foreach(int slot in new[]{45,48})
        foreach(int count in new[]{0,1,3,4,16,64,256})
        for(int width=0;width<=2000;width+=13)
        {
            var x=TaskbarLayout.Fit(count,17,width,slot,15);
            if(x.First<0||x.Visible<0||x.First+x.Visible>count ||
               (x.Visible+(x.Arrows?2:0))*slot>width)throw new InvalidOperationException("Invalid taskbar bounds.");
            for(int i=0;i<x.Visible;i++)
                if(x.Hit(x.Left+slot*(i+.5))!=x.First+i)throw new InvalidOperationException("Incorrect item centre.");
        }
        expect(true,"taskbar range and centre checks across both densities");
    }
}
