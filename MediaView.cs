using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace GeoMarket;

internal sealed class MediaView : Border, IDisposable
{
    readonly Window owner;
    readonly Uri uri;
    readonly string alt;
    readonly Func<Uri,CancellationToken,Task<byte[]>> load;
    readonly bool demo;
    readonly Image image = new() { Stretch=Stretch.Uniform };
    readonly TextBlock placeholder = new() { HorizontalAlignment=HorizontalAlignment.Center,
        VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis,
        FontSize=12, Foreground=Brushes.DimGray, Margin=new Thickness(10) };
    bool attached, disposed, failed, zoom;
    Rect viewport;
    CancellationTokenSource? request;
    Bitmap? bitmap;
    byte[]? bytes;
    Size intrinsic = new(160,72);

    internal MediaView(Uri uri,string alt,Func<Uri,CancellationToken,Task<byte[]>> load,Window owner,bool demo=false)
    {
        this.uri=uri;
        this.alt=alt;
        this.load=load;
        this.owner=owner;
        this.demo=demo;
        AutomationProperties.SetName(this,alt);
        if(!demo)
        {
            MaxHeight=360;
            HorizontalAlignment=HorizontalAlignment.Center;
            CornerRadius=new CornerRadius(5);
            BorderBrush=new SolidColorBrush(Color.Parse("#E5E5E5"));
            BorderThickness=new Thickness(1);
        }
        ClipToBounds=true;
        Background=new SolidColorBrush(Color.Parse("#FAFAFA"));
        Child=new Grid { Children={image,placeholder} };
        placeholder.Text=alt;
        AttachedToVisualTree+=(_,_)=>{
            attached=true;
            owner.PropertyChanged+=OwnerChanged;
            Update();
        };
        DetachedFromVisualTree+=(_,_)=>{
            attached=false;
            owner.PropertyChanged-=OwnerChanged;
            Stop();
        };
        PropertyChanged+=(_,e)=>{ if(e.Property==IsVisibleProperty) Update(); };
        EffectiveViewportChanged+=(_,e)=>{ viewport=e.EffectiveViewport; Update(); };
        SizeChanged+=(_,_)=>Update();
        PointerReleased+=(_,e)=>{
            if(e.InitialPressMouseButton==MouseButton.Left) Open();
        };
        KeyDown+=(_,e)=>{
            if(e.Key is Key.Enter or Key.Space) { e.Handled=true; Open(); }
        };
    }

    // Preserve the measured footprint while the off-screen bitmap has been released.
    protected override Size MeasureOverride(Size availableSize)
    {
        var measured=base.MeasureOverride(availableSize);
        if(demo) return measured;
        var scale=Math.Min(1,Math.Min(availableSize.Width/intrinsic.Width,availableSize.Height/intrinsic.Height));
        return intrinsic*scale;
    }

    void OwnerChanged(object? sender,AvaloniaPropertyChangedEventArgs e)
    {
        if(e.Property==Window.WindowStateProperty) Update();
    }

    void Update()
    {
        if(disposed || !attached || zoom || !IsEffectivelyVisible || owner.WindowState==WindowState.Minimized ||
           !viewport.Intersects(new Rect(Bounds.Size)))
        {
            Stop();
            return;
        }
        if(request==null)
        {
            request=new();
            _=LoadAsync(request.Token);
        }
    }

    async Task LoadAsync(CancellationToken token)
    {
        try
        {
            var data=await load(uri,token);
            token.ThrowIfCancellationRequested();
            if(data.Length>16*1024*1024) throw new InvalidDataException();
            bytes=data;
            if(data.AsSpan().StartsWith("GIF8"u8))
                await Task.Run(()=>AnimateAsync(data,token), token);
            else
            {
                var still=await Task.Run(()=>DecodeStill(data),token);
                if(token.IsCancellationRequested) still.Dispose();
                else Present(still);
            }
        }
        catch(Exception ex)
        {
            if(token.IsCancellationRequested) return;
            ClearFrame();
            failed=true;
            placeholder.Text="加载失败，重试";
            ToolTip.SetTip(this,ex.GetBaseException().Message);
            Focusable=true;
            Cursor=new Cursor(StandardCursorType.Hand);
        }
    }

    void Present(Bitmap value)
    {
        bitmap=value;
        intrinsic=new Size(value.PixelSize.Width+2,value.PixelSize.Height+2);
        image.Source=value;
        placeholder.IsVisible=false;
        Focusable=!demo;
        if(!demo) Cursor=new Cursor(StandardCursorType.Hand);
        InvalidateMeasure();
    }

    // Read just the dimensions before the platform codec allocates a full-size image.
    static Bitmap DecodeStill(byte[] data)
    {
        ReadOnlySpan<byte> b=data;
        if(b.Length>=24 && b[0]==0x89 && b[1..8].SequenceEqual("PNG\r\n\u001a\n"u8) && b[12..16].SequenceEqual("IHDR"u8))
            Dimensions(BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));
        else if(b.Length>4 && b[0]==255 && b[1]==216)
        {
            int p=2;
            while(true)
            {
                if(p+9>b.Length || b[p++]!=255) throw new InvalidDataException();
                if(b[p]==255) continue;
                int mark=b[p++];
                if(mark is >=0xc0 and <=0xcf and not (0xc4 or 0xc8 or 0xcc)) break;
                int length=BinaryPrimitives.ReadUInt16BigEndian(b[p..]);
                if(length<2 || mark is 0xda or 0xd9) throw new InvalidDataException();
                p+=length;
            }
            Dimensions(BinaryPrimitives.ReadUInt16BigEndian(b[(p+5)..]),BinaryPrimitives.ReadUInt16BigEndian(b[(p+3)..]));
        }
        else throw new InvalidDataException();
        using var stream=new MemoryStream(data,false);
        return new Bitmap(stream);

        static void Dimensions(int w,int h)
        {
            if(w<=0 || h<=0 || w>16384 || h>16384 || (long)w*h>12_000_000) throw new InvalidDataException("图片尺寸超限");
        }
    }

    async Task AnimateAsync(byte[] data,CancellationToken token)
    {
        var gif=new Gif(data);
        while(gif.Next(token))
        {
            await Dispatcher.UIThread.InvokeAsync(()=>{
                if(token.IsCancellationRequested) return;
                if(bitmap==null) Present(new WriteableBitmap(new PixelSize(gif.Width,gif.Height),
                    new Vector(96,96), PixelFormat.Bgra8888, AlphaFormat.Premul));
                using(var frame=((WriteableBitmap)bitmap!).Lock())
                {
                    if(frame.RowBytes==gif.Width*4)
                        Marshal.Copy(gif.Canvas,0,frame.Address,gif.Canvas.Length);
                    else for(int y=0;y<gif.Height;y++)
                        Marshal.Copy(gif.Canvas,y*gif.Width,frame.Address+y*frame.RowBytes,gif.Width);
                }
                image.InvalidateVisual();
            },DispatcherPriority.Render,token);
            await Task.Delay(gif.Delay,token).ConfigureAwait(false);
        }
    }

    async void Open()
    {
        if(failed){Stop(); Update(); return;}
        if(demo || zoom || bitmap==null || bytes is not { } current) return;
        zoom=true;
        Stop();
        try
        {
            var screen=owner.Screens.ScreenFromWindow(owner);
            var width=(screen?.WorkingArea.Width??1200)/(screen?.Scaling??1)-48;
            var height=(screen?.WorkingArea.Height??800)/(screen?.Scaling??1)-82;
            var dialog=new Window { Title=alt,Width=Math.Min(width,Math.Max(420,intrinsic.Width)),
                Height=Math.Min(height,Math.Max(300,intrinsic.Height)),WindowStartupLocation=WindowStartupLocation.CenterOwner };
            using var content=new MediaView(uri,alt,(_,_)=>Task.FromResult(current),dialog,true);
            dialog.Content=content;
            dialog.KeyDown+=(_,e)=>{if(e.Key==Key.Escape) dialog.Close();};
            await dialog.ShowDialog(owner);
        }
        finally { zoom=false; Update(); }
    }

    void ClearFrame()
    {
        bytes=null;
        image.Source=null;
        bitmap?.Dispose();
        bitmap=null;
        placeholder.IsVisible=true;
    }

    void Stop()
    {
        var old=request;
        if(old==null) return;
        request=null;
        old.Cancel();
        old.Dispose();
        ClearFrame();
        placeholder.Text=alt;
        if(failed) ToolTip.SetTip(this,null);
        failed=false;
        Cursor=null;
    }

    public void Dispose()
    {
        disposed=true;
        owner.PropertyChanged-=OwnerChanged;
        Stop();
    }


    // The plugin contract does not allow loading native codecs. Decode GIF89a
    // incrementally into one BGRA canvas, never a list of full-size bitmaps.
    internal sealed class Gif
    {
        readonly byte[] data;
        readonly int start,background;
        readonly int[]? global;
        readonly ushort[] prefix=new ushort[4096];
        readonly byte[] suffix=new byte[4096],stack=new byte[4097];
        int[]? restore;
        int pos,frames,loops,cycles;
        int disposal,x,y,w,h,clearTo;
        internal int Width {get;}
        internal int Height {get;}
        internal int[] Canvas {get;}
        internal int Delay {get;private set;}

        internal Gif(byte[] input)
        {
            if(!input.AsSpan().StartsWith("GIF89a"u8) && !input.AsSpan().StartsWith("GIF87a"u8))
                throw new InvalidDataException();
            data=input;
            pos=6;
            Width=Word(); Height=Word();
            if(Width is 0 or >8192 || Height is 0 or >8192 || (long)Width*Height>4_194_304)
                throw new InvalidDataException("动图尺寸超限");
            var flags=Read();
            int bg=Read(); Read();
            global=Palette(flags);
            background=global!=null && bg<global.Length ? global[bg] : 0;
            start=pos;
            Canvas=new int[Width*Height];
        }

        int Read()=>pos<data.Length ? data[pos++] : throw new EndOfStreamException();
        int Word()=>Read()|(Read()<<8);
        ReadOnlySpan<byte> Block()
        {
            var length=Read();
            if(length>data.Length-pos) throw new EndOfStreamException();
            pos+=length;
            return data.AsSpan(pos-length,length);
        }
        void SkipBlocks()
        {
            while(!Block().IsEmpty) { }
        }

        int[]? Palette(int flags)
        {
            if((flags&128)==0) return null;
            var colors=new int[2<<(flags&7)];
            for(int i=0;i<colors.Length;i++)
                colors[i]=unchecked((int)0xff000000)|(Read()<<16)|(Read()<<8)|Read();
            return colors;
        }

        internal bool Next(CancellationToken token)
        {
            int transparent=-1,nextDisposal=0;
            Delay=100;
            while(true)
            {
                token.ThrowIfCancellationRequested();
                int marker=Read();
                if(marker==0x3b)
                {
                    if(frames==0) throw new InvalidDataException();
                    if(frames==1 || (loops>=0 && cycles>=loops))return false;
                    cycles++; frames=0; pos=start; disposal=0;
                    continue;
                }
                if(marker==0x21)
                {
                    int kind=Read();
                    if(kind==0xf9)
                    {
                        if(Read()!=4) throw new InvalidDataException();
                        int flags=Read();
                        nextDisposal=(flags>>2)&7;
                        Delay=Math.Max(30,Word()*10);
                        int color=Read();
                        transparent=(flags&1)!=0 ?color:-1;
                        if(Read()!=0)throw new InvalidDataException();
                    }
                    else if(kind==0xff)
                    {
                        var app=Block();
                        if(app.IsEmpty)throw new InvalidDataException();
                        if(app.SequenceEqual("NETSCAPE2.0"u8) || app.SequenceEqual("ANIMEXTS1.0"u8))
                        {
                            var count=Block();
                            if(count.Length!=3 || count[0]!=1)throw new InvalidDataException();
                            loops=BinaryPrimitives.ReadUInt16LittleEndian(count[1..]);
                            if(loops==0)loops=-1;
                        }
                        SkipBlocks();
                    }
                    else SkipBlocks();
                    continue;
                }
                if(marker!=0x2c)throw new InvalidDataException();
                break;
            }

            if(disposal==2)
                for(int row=y;row<y+h;row++) Array.Fill(Canvas,clearTo,row*Width+x,w);
            else if(disposal==3) restore!.CopyTo(Canvas,0);

            x=Word(); y=Word(); w=Word(); h=Word();
            if(w==0 || h==0 || x+w>Width || y+h>Height)throw new InvalidDataException();
            int format=Read();
            var colors=Palette(format)??global??throw new InvalidDataException();
            disposal=nextDisposal;
            clearTo=transparent>=0?0:background;
            if(frames++==0)Array.Fill(Canvas,clearTo);
            if(disposal==3)Canvas.CopyTo(restore??=new int[Canvas.Length],0);
            Decode(colors,transparent,(format&64)!=0,token);
            return true;
        }

        void Decode(int[] colors,int transparent,bool interlaced,CancellationToken token)
        {
            int bits=Read();
            if(bits is <2 or >8)throw new InvalidDataException();
            int clear=1<<bits, end=clear+1, free=end+1, size=bits+1;
            int packed=0,have=0,remaining=0,prev=-1,first=0;
            int row=0,col=0,pass=0,pixels=0;
            ReadOnlySpan<int> steps=[8,8,4,2],starts=[0,4,2,1];
            while(true)
            {
                if((pixels&4095)==0)token.ThrowIfCancellationRequested();
                while(have<size)
                {
                    if(remaining==0 && (remaining=Read())==0)throw new InvalidDataException();
                    packed|=Read()<<have; have+=8; remaining--;
                }
                int code=packed&((1<<size)-1);
                packed>>=size; have-=size;
                if(code==clear){free=end+1;size=bits+1;prev=-1;continue;}
                if(code==end) break;
                if(code>free || code==free && prev<0) throw new InvalidDataException();
                int n=0,k=code;
                if(k==free){ stack[n++]=(byte)first; k=prev; }
                while(k>=clear)
                {
                    stack[n++]=suffix[k];
                    k=prefix[k];
                }
                first=k;
                stack[n++]=(byte)first;
                if(prev>=0 && free<4096)
                {
                    prefix[free]=(ushort)prev;
                    suffix[free++]=(byte)first;
                    if(free==(1<<size) && size<12)size++;
                }
                prev=code;

                if(n>w*h-pixels)throw new InvalidDataException();
                while(n>0)
                {
                    int color=stack[--n];
                    if(color!=transparent)
                    {
                        if(color>=colors.Length)throw new InvalidDataException();
                        Canvas[(y+row)*Width+x+col]=colors[color];
                    }
                    pixels++;
                    if(++col<w) continue;
                    col=0;
                    if(!interlaced)row++;
                    else
                    {
                        row+=steps[pass];
                        while(row>=h && pass<3)row=starts[++pass];
                    }
                }
            }
            if(pixels!=w*h || remaining>data.Length-pos)throw new InvalidDataException();
            pos+=remaining;
            SkipBlocks();
        }
    }
}
