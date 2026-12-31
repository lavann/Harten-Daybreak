using Microsoft.Win32.SafeHandles;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

// Invoked only for an explicit comparison of two different byte streams.
// Compare colour in a 16x16 grid. Scores guide review and never grant a write.
internal static class ReconcileMedia
{
    internal sealed record Sample(double Aspect,byte[] Colours);
    internal static Comparison? Compare(FileItem a,FileItem b,SafeFileHandle one,SafeFileHandle two,CancellationToken token)
    {
        static string Type(FileItem item)=>Path.GetExtension(item.Name).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".png" or ".bmp"=>"picture",
            ".mov" or ".mpg" or ".mpeg" or ".mp4" or ".m4v"=>"video",_=>""
        };
        string kind=Type(a);
        if(kind=="" || kind!=Type(b))return null;
        try
        {
            if(kind=="picture")
            {
                var left=Picture(one,a.Size,token);
                var right=Picture(two,b.Size,token);
                double score=Score(left,right);
                return new(score>=.95?"Visually similar images":"Different images",
                    $"Visual similarity   {score:P1}\n\nBased on a small colour grid. Resizing and compression can change the score. The file contents differ.");
            }
            var x=VideoSamples.Read(a.Path,token);
            var y=VideoSamples.Read(b.Path,token);
            double[] scores=x.Frames.Zip(y.Frames,Score).ToArray();
            bool duration=Math.Abs(x.Seconds-y.Seconds)<=Math.Max(.4,Math.Min(x.Seconds,y.Seconds)*.02);
            bool similar=duration && scores.Average()>=.93 && scores.Min()>=.84;
            bool possible=duration && scores.Average()>=.83 && scores.Min()>=.75;
            return new(similar?"Similar video samples":possible?"Possible visual match · review":"Video samples or durations differ",
                $"Duration   A {x.Seconds:N2} s   ·   B {y.Seconds:N2} s\nVisual similarity   {scores.Average():P1} across {scores.Length} frames\n"+
                $"Lowest sampled similarity   {scores.Min():P1}\n\nOnly sampled pictures were compared. Audio, subtitles and edits between samples may differ.");
        }
        catch(Exception e) when(e is not OutOfMemoryException and not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return new("Different file contents",kind=="video"?
                "Windows couldn’t decode comparable frames from both videos. No visual match was inferred.":
                "One or both images could not be decoded within the image limits. No visual match was inferred.");
        }
    }

    private static double Score(Sample a,Sample b)=>FileReconcile.VisualScore(a.Colours,b.Colours)*
        Math.Min(a.Aspect,b.Aspect)/Math.Max(a.Aspect,b.Aspect);

    private static Sample Picture(SafeFileHandle handle,long size,CancellationToken token)
    {
        if(size is <1 or >16*1024*1024)throw new InvalidDataException();
        byte[] data=new byte[(int)size];
        for(int pos=0;pos<size;)
        {
            token.ThrowIfCancellationRequested();
            int n=RandomAccess.Read(handle,data.AsSpan(pos,Math.Min(65536,data.Length-pos)),pos);
            if(n<=0)throw new EndOfStreamException();
            pos+=n;
        }
        using var input=new MemoryStream(data,false);
        var frame=BitmapFrame.Create(input,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
        int w=frame.PixelWidth,h=frame.PixelHeight;
        if(w<1 || h<1 || w>32000 || h>32000 || (long)w*h>50_000_000)throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        using var stream=new MemoryStream(data,false);
        var bitmap=new BitmapImage();
        bitmap.BeginInit();
        bitmap.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
        bitmap.CacheOption=BitmapCacheOption.OnLoad;
        bitmap.StreamSource=stream;
        if(w>=h)bitmap.DecodePixelWidth=Math.Min(128,w);
        else bitmap.DecodePixelHeight=Math.Min(128,h);
        bitmap.EndInit();
        var pixels=new FormatConvertedBitmap(bitmap,PixelFormats.Bgr32,null,0);
        int stride=pixels.PixelWidth*4;
        var decoded=new byte[stride*pixels.PixelHeight];
        pixels.CopyPixels(decoded,stride,0);
        return Grid(decoded,pixels.PixelWidth,pixels.PixelHeight,stride) with {Aspect=(double)w/h};
    }

    internal static Sample Grid(ReadOnlySpan<byte> bgr,int width,int height,int stride)
    {
        if(width is <1 or >16384 || height is <1 or >16384 || stride==int.MinValue ||
           Math.Abs(stride)<width*4 || Math.Abs((long)stride)*(height-1)+width*4>bgr.Length)throw new InvalidDataException();
        var colours=new byte[16*16*3];
        for(int row=0;row<16;row++)
            for(int col=0;col<16;col++)
            {
                int blue=0,green=0,red=0;
                for(int i=0;i<4;i++)
                    for(int j=0;j<4;j++)
                    {
                        int x=(col*8+2*i+1)*width/128,y=(row*8+2*j+1)*height/128;
                        int offset=(stride>0?y:height-1-y)*Math.Abs(stride)+x*4;
                        blue+=bgr[offset];green+=bgr[offset+1];red+=bgr[offset+2];
                    }
                int p=(row*16+col)*3;
                colours[p]=(byte)(blue/16);colours[p+1]=(byte)(green/16);colours[p+2]=(byte)(red/16);
            }
        return new((double)width/height,colours);
    }
}
