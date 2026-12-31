using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

internal sealed partial class TaskbarSurface
{
    private BarItem? _quota;
    private long _quotaDue;
    private int _quotaIcon = -2;
    private static Task<CodexQuota?>? _quotaRead;
    private static long _nextQuotaRead;

    // All taskbars use the application dispatcher and share one background
    // read. The existing clock drives refreshes, including while auto-hidden.
    internal async void UpdateQuota(bool enabled)
    {
        if (!enabled)
        {
            if (_quota == null) return;
            if (Hover == _quota) Track(null);
            Trailing.Remove(_quota);
            _quota.Detach();
            _quota = null;
            _quotaDue = 0;
            _quotaIcon = -2;
            Sync();
            InvalidateBar();
            return;
        }
        long tick = Environment.TickCount64;
        if (!IsLoaded || tick < _quotaDue) return;
        _quotaDue = tick + 30000;
        if (_quota == null)
        {
            var button = new BarItem("codex-quota","Codex quota",width:40) { MinWidth=640 };
            button.Click += (_,_) => button.OpenMenu(true);
            _quota = button;
            Trailing.Insert(0,button);
            Sync();
        }
        var item = _quota;
        if (_quotaRead == null || (_quotaRead.IsCompleted && tick >= _nextQuotaRead))
        {
            _nextQuotaRead = tick + 29000;
            _quotaRead = Task.Run(() => CodexQuota.Read(AgentPulse.LocalHome,DateTimeOffset.UtcNow));
        }
        CodexQuota? sample;
        try { sample = await _quotaRead; }
        catch (Exception e) when (e is not OutOfMemoryException) { sample = null; }
        if (_quota != item || !IsLoaded) return;
        ShowQuota(item,sample,DateTimeOffset.UtcNow);
    }

    internal void ShowQuota(BarItem item,CodexQuota? sample,DateTimeOffset now)
    {
        var windows = sample?.Active(now).ToArray() ?? [];
        var limiting = windows.FirstOrDefault();
        string detail = limiting == null ? "Awaiting a fresh Codex usage update" :
            string.Join("\n\n",windows.Select(w=>w.Description)) +
            $"\n\nReported {sample!.Reported.LocalDateTime:ddd d MMM, HH:mm}";
        string tip = "Codex quota\n" + detail;
        int icon = limiting == null ? -1 : (int)Math.Round(limiting.Remaining * 10);
        if (_quotaIcon != icon)
        {
            item.Icon = QuotaRing(icon/10d);
            _quotaIcon = icon;
            InvalidateBar();
        }
        if (item.ToolTip == tip) return;
        item.Name = limiting == null ? "Codex quota unavailable" : $"Codex quota · {limiting.Remaining:0.#}% left";
        item.ToolTip = tip;
        item.Help = detail;
        if (Hover == item) ToolTip = tip;
        var body = new StackPanel { Margin=new Thickness(12,8,12,8) };
        body.Children.Add(new TextBlock {Text="Codex quota",FontSize=16,FontWeight=FontWeights.SemiBold,Foreground=Theme.Ink});
        body.Children.Add(new TextBlock {Text=detail,FontSize=14,Margin=new Thickness(0,8,0,0),Foreground=Theme.Ink});
        if (item.ContextMenu == null)
            item.ContextMenu = new ContextMenu { Background=Theme.Card,Foreground=Theme.Ink,BorderBrush=Theme.Line };
        item.ContextMenu.Items.Clear();
        item.ContextMenu.Items.Add(new MenuItem {Header=body,Focusable=false,IsHitTestVisible=false});
    }

    // A premultiplied icon can be drawn unchanged by both Direct2D and WPF.
    private static BitmapSource QuotaRing(double left)
    {
        const int size=96;
        var pixels=new byte[size*size*4];
        var accent = left < 0 ? Colors.Transparent : left <= 10 ? Color.FromRgb(255,112,109) :
            left <= 25 ? Color.FromRgb(255,187,80) : Color.FromRgb(112,224,193);
        for (int y=0;y<size;y++)
        for (int x=0;x<size;x++)
        {
            double dx=x+0.5-size/2, dy=y+0.5-size/2;
            double radius=Math.Sqrt(dx*dx+dy*dy);
            double turn=(Math.Atan2(dx,-dy)/Math.Tau+1)%1;
            Color colour;
            if (Math.Abs(radius-42)<=3.5)
                colour = left>0 && turn < left/100 ? accent : Color.FromArgb(72,218,228,235);
            else if (Math.Abs(dx)+Math.Abs(dy)<19)
                colour = left==0 ? accent : Color.FromArgb(left<0?(byte)80:(byte)186,204,217,224);
            else continue;
            int i=4*(y*size+x);
            pixels[i]=(byte)(colour.B*colour.A/255);
            pixels[i+1]=(byte)(colour.G*colour.A/255);
            pixels[i+2]=(byte)(colour.R*colour.A/255);
            pixels[i+3]=colour.A;
        }
        var result=BitmapSource.Create(size,size,96,96,PixelFormats.Pbgra32,null,pixels,4*size);
        result.Freeze();
        return result;
    }
}
