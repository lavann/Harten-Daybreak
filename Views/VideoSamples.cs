using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

// On-demand Windows Media Foundation Source Reader. Use a file byte stream
// rather than a URL resolver. Never play the file or create an audio output.
internal static unsafe class VideoSamples
{
    private const uint All=0xfffffffe,Video=0xfffffffc,Source=0xffffffff;
    private static readonly Guid Processing=new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid Duration=new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    private static readonly Guid Major=new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid VideoType=new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid Subtype=new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid Rgb32=new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid FrameSize=new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid Stride=new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid DisplayArea=new("d7388766-18fe-48c6-a177-ee894867c8c4");
    private static readonly Guid GeometricArea=new("66758743-7e5f-400d-980a-aa8596c85696");

    [StructLayout(LayoutKind.Explicit,Size=24)]
    private struct Variant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal long Value;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Area
    {
        internal ushort FractionX;
        internal short X;
        internal ushort FractionY;
        internal short Y;
        internal int Width,Height;
    }
    private static bool AreaOf(nint type,Guid key,Area* area)
    {
        uint length=0;
        return ((delegate* unmanaged[Stdcall]<nint,Guid*,Area*,uint,uint*,int>)Slot(type,15))
            (type,&key,area,(uint)sizeof(Area),&length)>=0 && length==sizeof(Area);
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out nint value,uint capacity);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint type);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("mfplat.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern int MFCreateFile(int access,int open,int flags,string path,out nint stream);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("mfreadwrite.dll")]
    private static extern int MFCreateSourceReaderFromByteStream(nint stream,nint attributes,out nint reader);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Variant value);
    private static nint Slot(nint instance,int slot)=>instance!=0?(*(nint**)instance)[slot]:throw new InvalidDataException();
    private static void Check(int hr){if(hr<0)Marshal.ThrowExceptionForHR(hr);}
    private static void Drop(nint value){if(value!=0)Marshal.Release(value);}
    private static void SetGuid(nint attributes,Guid key,Guid value)=>
        Check(((delegate* unmanaged[Stdcall]<nint,Guid*,Guid*,int>)Slot(attributes,24))(attributes,&key,&value));

    internal static (double Seconds,ReconcileMedia.Sample[] Frames) Read(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        nint attributes=0,reader=0,stream=0,requested=0;
        Check(MFStartup(0x20070,1));
        try
        {
            Check(MFCreateFile(1,0,0,path,out stream));
            Check(MFCreateAttributes(out attributes,1));
            var processing=Processing;
            Check(((delegate* unmanaged[Stdcall]<nint,Guid*,uint,int>)Slot(attributes,21))(attributes,&processing,1));
            Check(MFCreateSourceReaderFromByteStream(stream,attributes,out reader));
            var select=(delegate* unmanaged[Stdcall]<nint,uint,int,int>)Slot(reader,4);
            Check(select(reader,All,0));
            Check(select(reader,Video,1));
            Check(MFCreateMediaType(out requested));
            SetGuid(requested,Major,VideoType);
            SetGuid(requested,Subtype,Rgb32);
            Check(((delegate* unmanaged[Stdcall]<nint,uint,nint,nint,int>)Slot(reader,7))(reader,Video,0,requested));
            var duration=Duration;
            Variant length=default;
            long ticks;
            try
            {
                Check(((delegate* unmanaged[Stdcall]<nint,uint,Guid*,Variant*,int>)Slot(reader,12))(reader,Source,&duration,&length));
                if(length.Type is not (20 or 21) || length.Value<=0)throw new InvalidDataException();
                ticks=length.Value;
            }
            finally{PropVariantClear(ref length);}
            var frames=new ReconcileMedia.Sample[5];
            for(int i=0;i<frames.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                frames[i]=Frame(reader,ticks/10*(i*2+1),token);
            }
            return (ticks/10_000_000d,frames);
        }
        finally
        {
            Drop(requested);Drop(reader);Drop(attributes);Drop(stream);
            MFShutdown();
        }
    }

    private static ReconcileMedia.Sample Frame(nint reader,long at,CancellationToken token)
    {
        var unit=Guid.Empty;
        // Decode from a little earlier. Some MPEG sources seek to the next
        // keyframe, giving a blank or considerably later first sample.
        var position=new Variant{Type=20,Value=Math.Max(0,at-10_000_000)};
        Check(((delegate* unmanaged[Stdcall]<nint,Guid*,Variant*,int>)Slot(reader,8))(reader,&unit,&position));
        var read=(delegate* unmanaged[Stdcall]<nint,uint,uint,uint*,uint*,long*,nint*,int>)Slot(reader,9);
        for(int i=0;i<240;i++)
        {
            token.ThrowIfCancellationRequested();
            nint sample=0,type=0,buffer=0;
            try
            {
                uint flags=0;
                long time=0;
                Check(read(reader,Video,0,null,&flags,&time,&sample));
                if((flags&3)!=0)break;
                if(sample==0 || time<at-250000)continue;
                if(time>at+5000000)throw new InvalidDataException();
                Check(((delegate* unmanaged[Stdcall]<nint,uint,nint*,int>)Slot(reader,6))(reader,Video,&type));
                Guid sizeKey=FrameSize,strideKey=Stride,subKey=Subtype,format=default;
                Check(((delegate* unmanaged[Stdcall]<nint,Guid*,Guid*,int>)Slot(type,10))(type,&subKey,&format));
                if(format!=Rgb32)throw new InvalidDataException();
                ulong size=0;
                Check(((delegate* unmanaged[Stdcall]<nint,Guid*,ulong*,int>)Slot(type,8))(type,&sizeKey,&size));
                int width=(int)(size>>32),height=(int)size;
                if(width<1 || height<1 || (long)width*height>34_000_000)throw new InvalidDataException();
                int stride=0;
                if(((delegate* unmanaged[Stdcall]<nint,Guid*,int*,int>)Slot(type,7))(type,&strideKey,&stride)<0)
                    stride=checked(width*4);
                Check(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Slot(sample,41))(sample,&buffer));
                byte* pixels=null;
                uint capacity=0,used=0;
                Check(((delegate* unmanaged[Stdcall]<nint,byte**,uint*,uint*,int>)Slot(buffer,3))(buffer,&pixels,&capacity,&used));
                try
                {
                    if(pixels==null || used>capacity || used>int.MaxValue)throw new InvalidDataException();
                    // Decoders may pad a 180-line image to a 192-line surface.
                    // Ignore those rows when sampling and comparing aspect ratios.
                    var area=new Area{Width=width,Height=height};
                    Area display=default;
                    if(AreaOf(type,DisplayArea,&display) || AreaOf(type,GeometricArea,&display))
                    {
                        if(display.X<0 || display.Y<0 || display.Width<=0 || display.Height<=0 ||
                           display.Width>width-display.X || display.Height>height-display.Y)throw new InvalidDataException();
                        area=display;
                    }
                    int row=stride>0?area.Y:height-area.Height-area.Y;
                    int offset=checked(row*Math.Abs(stride)+area.X*4);
                    return ReconcileMedia.Grid(new ReadOnlySpan<byte>(pixels,(int)used)[offset..],area.Width,area.Height,stride);
                }
                finally{((delegate* unmanaged[Stdcall]<nint,int>)Slot(buffer,4))(buffer);}
            }
            finally{Drop(buffer);Drop(type);Drop(sample);}
        }
        throw new InvalidDataException("No video sample available.");
    }
}
