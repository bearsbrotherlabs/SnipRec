using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using G=System.Drawing;
using R=System.Drawing.Rectangle;
using Forms=System.Windows.Forms;

enum InkShape { Freehand, Arrow, Box, Circle }
enum InkInteraction { PassThrough, Draw, Erase }

// The one description of what the pointer does to ink. Bar owns it; the ink windows only receive copies.
struct InkToolState {
    public readonly InkInteraction Interaction;
    public readonly InkShape Shape;
    public InkToolState(InkInteraction interaction,InkShape shape){Interaction=interaction;Shape=shape;}
    public bool Active {get{return Interaction!=InkInteraction.PassThrough;}}
    public bool Erasing {get{return Interaction==InkInteraction.Erase;}}
    public InkToolState With(InkInteraction next){return new InkToolState(next,Shape);}
}

class InkStroke {
    public InkShape Shape=InkShape.Freehand;
    public Color Color;
    public double Thickness=3.5;
    public readonly List<Point> Points=new List<Point>();
    public bool TinyShape {get;private set;}
    public void Add(Point p,bool shift=false){
        if(Shape==InkShape.Freehand){
            if(Points.Count==0 || Points[Points.Count-1]!=p)Points.Add(p);
            return;
        }
        if(Points.Count==0){Points.Add(p);Points.Add(p);}
        Point start=Points[0];
        Vector delta=p-start;
        TinyShape=delta.LengthSquared<4;
        if(shift){
            if(Shape==InkShape.Arrow){
                double step=Math.PI/4;
                double angle=Math.Round(Math.Atan2(delta.Y,delta.X)/step)*step;
                p=start+delta.Length*new Vector(Math.Cos(angle),Math.Sin(angle));
            }else{
                double side=Math.Max(Math.Abs(delta.X),Math.Abs(delta.Y));
                p=start+new Vector(delta.X<0?-side:side,delta.Y<0?-side:side);
            }
        }
        Points[1]=p;
    }
    // A flat ellipse or rectangle reduces to a single segment.
    internal Rect EllipseBounds(){
        if(Shape!=InkShape.Circle||Points.Count<2)return Rect.Empty;
        var r=new Rect(Points[0],Points[1]);
        return r.Width>0&&r.Height>0?r:Rect.Empty;
    }
    internal IEnumerable<List<Point>> Lines(){
        if(Shape==InkShape.Freehand){yield return Points;yield break;}
        if(Points.Count<2||Points[0]==Points[1])yield break;
        Point a=Points[0],b=Points[1];
        if(Shape==InkShape.Box&&a.X!=b.X&&a.Y!=b.Y){
            yield return new List<Point>{a,new Point(a.X,b.Y),b,new Point(b.X,a.Y),a};
            yield break;
        }
        yield return Points;
        if(Shape==InkShape.Arrow){
            Vector axis=b-a;
            double depth=Math.Min(4*Thickness,axis.Length*0.55);
            axis.Normalize();
            Point root=b-depth*axis;
            Vector wing=depth*0.55*new Vector(-axis.Y,axis.X);
            yield return new List<Point>{root+wing,b,root-wing};
        }
    }
    public bool HitTest(Point p,double radius){
        double limit=radius+Thickness/2.0;
        double limitSq=limit*limit;
        if(Points.Count==0)return false;
        Rect ellipse=EllipseBounds();
        if(!ellipse.IsEmpty)
            return new EllipseGeometry(ellipse).StrokeContains(new Pen(Brushes.Black,2*limit),p,0.05,ToleranceType.Absolute);
        if(Points.Count==1)return (p-Points[0]).LengthSquared<=limitSq;
        foreach(var line in Lines())
        for(int i=1;i<line.Count;i++){
            Point a=line[i-1];
            Vector segment=line[i]-a;
            double lenSq=segment.LengthSquared;
            double t=lenSq==0?0:Math.Max(0,Math.Min(1,Vector.Multiply(p-a,segment)/lenSq));
            if((p-(a+t*segment)).LengthSquared<=limitSq)return true;
        }
        return false;
    }
    public void Draw(DrawingContext d,double scale,double left,double top){
        if(Points.Count==0)return;
        var brush=new SolidColorBrush(Color);
        var pen=new Pen(brush,Thickness/scale){
            StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round
        };
        Rect ellipse=EllipseBounds();
        if(!ellipse.IsEmpty){
            var center=new Point((ellipse.X+ellipse.Width/2)/scale-left,(ellipse.Y+ellipse.Height/2)/scale-top);
            d.DrawEllipse(null,pen,center,ellipse.Width/(2*scale),ellipse.Height/(2*scale));
            return;
        }
        var path=new StreamGeometry();
        using(var ctx=path.Open()){
            foreach(var line in Lines())
            for(int i=0;i<line.Count;i++){
                var p=new Point(line[i].X/scale-left,line[i].Y/scale-top);
                if(line.Count==1){d.DrawEllipse(brush,null,p,pen.Thickness/2,pen.Thickness/2);return;}
                if(i==0)ctx.BeginFigure(p,false,false);
                else ctx.LineTo(p,true,false);
            }
        }
        path.Freeze();
        d.DrawGeometry(null,pen,path);
    }
}

sealed class FrozenScreen:IDisposable {
    readonly R screen=Forms.SystemInformation.VirtualScreen;
    G.Bitmap pixels,pixelsWithCursor;
    BitmapSource bitmapSourceWithCursor;
    const int CURSOR_SHOWING=1,DI_NORMAL=3;
    [StructLayout(LayoutKind.Sequential)]
    struct CURSORINFO {
        public int cbSize,flags;
        public IntPtr hCursor;
        public G.Point ptScreenPos;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO {
        public int fIcon,xHotspot,yHotspot;
        public IntPtr hbmMask,hbmColor;
    }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO pci);
    [DllImport("user32.dll")] static extern IntPtr CopyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr hIcon,out ICONINFO info);
    [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr hdc,int x,int y,IntPtr hIcon,int width,int height,int step,IntPtr brush,int flags);
    public BitmapSource BitmapSource {get;private set;}
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
    static BitmapSource Source(G.Bitmap image){
        var h=image.GetHbitmap();
        try{
            var source=Imaging.CreateBitmapSourceFromHBitmap(h,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }finally{DeleteObject(h);}
    }
    public BitmapSource GetBitmapSource(bool includeCursor){
        if(!includeCursor||pixelsWithCursor==null)return BitmapSource;
        if(bitmapSourceWithCursor==null)bitmapSourceWithCursor=Source(pixelsWithCursor);
        return bitmapSourceWithCursor;
    }
    void CaptureCursor(){
        var pci=new CURSORINFO{cbSize=Marshal.SizeOf(typeof(CURSORINFO))};
        if(!GetCursorInfo(ref pci)||pci.flags!=CURSOR_SHOWING||pci.hCursor==IntPtr.Zero)return;
        IntPtr icon=CopyIcon(pci.hCursor);
        if(icon==IntPtr.Zero)return;
        try{
            ICONINFO info;
            if(!GetIconInfo(icon,out info))return;
            try{
                pixelsWithCursor=(G.Bitmap)pixels.Clone();
                using(var g=G.Graphics.FromImage(pixelsWithCursor)){
                    var dc=g.GetHdc();
                    try{
                        DrawIconEx(dc,pci.ptScreenPos.X-screen.X-info.xHotspot,
                            pci.ptScreenPos.Y-screen.Y-info.yHotspot,icon,0,0,0,IntPtr.Zero,DI_NORMAL);
                    }finally{g.ReleaseHdc(dc);}
                }
            }finally{
                if(info.hbmColor!=IntPtr.Zero)DeleteObject(info.hbmColor);
                if(info.hbmMask!=IntPtr.Zero)DeleteObject(info.hbmMask);
            }
        }finally{DestroyIcon(icon);}
    }
    FrozenScreen(){}
    public static FrozenScreen Capture(){
        return CaptureCore((g,v)=>g.CopyFromScreen(v.Location,G.Point.Empty,v.Size),true);
    }
    internal static FrozenScreen Capture(Action<G.Graphics,R> copy){
        return CaptureCore(copy,false);
    }
    static FrozenScreen CaptureCore(Action<G.Graphics,R> copy,bool captureCursor){
        var shot=new FrozenScreen();
        var v=shot.screen;
        try{
            shot.pixels=new G.Bitmap(v.Width,v.Height,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using(var g=G.Graphics.FromImage(shot.pixels))
                copy(g,v);
            if(captureCursor)shot.CaptureCursor();
            shot.BitmapSource=Source(shot.pixels);
            return shot;
        }catch{shot.Dispose();throw;}
    }
    public G.Bitmap RenderCrop(R box,IList<InkStroke> strokes,bool includeCursor=false){
        var area=box;
        area.Offset(-screen.X,-screen.Y);
        var src=includeCursor&&pixelsWithCursor!=null?pixelsWithCursor:pixels;
        var crop=src.Clone(area,src.PixelFormat);
        try{
            using(var g=G.Graphics.FromImage(crop)){
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.PixelOffsetMode=PixelOffsetMode.Half;
                foreach(var stroke in strokes){
                    var c=stroke.Color;
                    float w=(float)stroke.Thickness;
                    using(var pen=new G.Pen(G.Color.FromArgb(c.A,c.R,c.G,c.B),w)){
                        pen.StartCap=pen.EndCap=LineCap.Round;
                        pen.LineJoin=LineJoin.Round;
                        Rect r=stroke.EllipseBounds();
                        if(!r.IsEmpty){
                            g.DrawEllipse(pen,(float)(r.X-box.X),(float)(r.Y-box.Y),(float)r.Width,(float)r.Height);
                            continue;
                        }
                        foreach(var line in stroke.Lines()){
                            var pts=line.ConvertAll(p=>new G.PointF((float)(p.X-box.X),(float)(p.Y-box.Y)));
                            if(pts.Count>1)g.DrawLines(pen,pts.ToArray());
                            else if(pts.Count==1)using(var brush=new G.SolidBrush(pen.Color))
                                g.FillEllipse(brush,pts[0].X-w/2,pts[0].Y-w/2,w,w);
                        }
                    }
                }
            }
            return crop;
        }catch{crop.Dispose();throw;}
    }
    public BitmapSource RenderImage(R box,IList<InkStroke> strokes,bool includeCursor=false){
        using(var crop=RenderCrop(box,strokes,includeCursor))return Source(crop);
    }
    public string SavePng(string folder,R box,IList<InkStroke> strokes,bool includeCursor=false){
        var dir=Directory.CreateDirectory(folder);
        var file=Path.Combine(dir.FullName,"SnipRec "+DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff",System.Globalization.CultureInfo.InvariantCulture)+".png");
        using(var crop=RenderCrop(box,strokes,includeCursor))crop.Save(file,ImageFormat.Png);
        return file;
    }
    public void Dispose(){
        if(pixels!=null)pixels.Dispose();
        if(pixelsWithCursor!=null)pixelsWithCursor.Dispose();
        pixels=pixelsWithCursor=null;
        BitmapSource=bitmapSourceWithCursor=null;
    }
}

enum ClipboardCopyState { Idle, Copying, CopyPending }

// Copies images one at a time. While another app holds the clipboard it retries on a timer, without pumping input.
// A newer request replaces an unfinished one, whose callback is then dropped, so a stale image never lands last.
sealed class ClipboardCopier {
    class Request {
        public BitmapSource Image;
        public Action<Exception> Done;
    }
    const int MaxAttempts=8;
    readonly Action<BitmapSource> write;
    readonly DispatcherTimer retry=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(35)};
    Request current,pending;
    int attempts;
    public ClipboardCopyState State {get;private set;}
    public ClipboardCopier(Action<BitmapSource> write){
        this.write=write;
        retry.Tick+=(s,e)=>Attempt();
    }
    public static void WriteImage(BitmapSource image){Clipboard.SetImage(image);Clipboard.Flush();}
    // Done receives null on success, normally before Copy returns.
    public void Copy(BitmapSource image,Action<Exception> done){
        var request=new Request{Image=image,Done=done};
        if(State!=ClipboardCopyState.Idle){pending=request;State=ClipboardCopyState.CopyPending;return;}
        current=request;attempts=0;State=ClipboardCopyState.Copying;
        Attempt();
    }
    void Attempt(){
        retry.Stop();
        while(State!=ClipboardCopyState.Idle){
            if(State==ClipboardCopyState.CopyPending){
                current=pending;pending=null;attempts=0;State=ClipboardCopyState.Copying;
            }
            Exception error=null;
            bool busy=false;
            try{write(current.Image);}
            catch(COMException ex){error=ex;busy=true;}
            catch(Exception ex){error=ex;}
            // COM can dispatch input during the write, so a newer request may already be waiting.
            if(State==ClipboardCopyState.CopyPending)continue;
            if(busy&&++attempts<MaxAttempts){retry.Start();return;}
            var done=current.Done;
            current=null;State=ClipboardCopyState.Idle;
            done(error);
            return;
        }
    }
}

class LiveInkOverlay:Window {
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h,int index,int value);
    readonly List<InkStroke> strokes=new List<InkStroke>();
    InkStroke current;
    bool erasingDrag,erasedAny;
    public InkToolState Tool {get;private set;}
    Color color=Color.FromRgb(255,69,84);
    double scale;
    R box;
    public bool HasStrokes {get{return strokes.Count!=0;}}
    public Action inkChanged;
    public LiveInkOverlay(){
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;
        Background=Brushes.Transparent;Topmost=true;ShowInTaskbar=false;ShowActivated=false;
        SourceInitialized+=(s,e)=>SetTool(Tool);
    }
    public void SetBox(R next,double dpiScale){
        box=next;scale=dpiScale;
        Left=box.X/scale;Top=box.Y/scale;Width=box.Width/scale;Height=box.Height/scale;
        InvalidateVisual();
    }
    public void SetTool(InkToolState next){
        Tool=next;
        if(!next.Active && IsMouseCaptured)ReleaseMouseCapture();
        Cursor=!next.Active?Cursors.Arrow:next.Erasing||next.Shape!=InkShape.Freehand?Cursors.Cross:Cursors.Pen;
        var h=new WindowInteropHelper(this).Handle;
        if(h!=IntPtr.Zero){
            const int exStyle=-20,transparent=0x20,toolWindow=0x80,noActivate=0x08000000;
            int style=GetWindowLong(h,exStyle)|toolWindow|noActivate;
            SetWindowLong(h,exStyle,next.Active?style&~transparent:style|transparent);
        }
        InvalidateVisual();
    }
    void StartErase(Point p){
        erasingDrag=true;erasedAny=false;
        EraseAt(p);
    }
    void EraseAt(Point p){
        var pt=new Point(box.X+p.X*scale,box.Y+p.Y*scale);
        if(strokes.RemoveAll(s=>s.HitTest(pt,10.0*scale))>0){
            erasedAny=true;
            InvalidateVisual();
        }
    }
    public void SetColor(Color c){color=c;}
    void Changed(){InvalidateVisual();if(inkChanged!=null)inkChanged();}
    public void Undo(){if(HasStrokes){current=null;strokes.RemoveAt(strokes.Count-1);Changed();}}
    public void Clear(){current=null;strokes.Clear();Changed();}
    protected override void OnRender(DrawingContext d){
        base.OnRender(d);
        // Fully transparent pixels on a layered HWND cannot receive mouse input.
        if(Tool.Active)d.DrawRectangle(new SolidColorBrush(Color.FromArgb(1,0,0,0)),null,new Rect(RenderSize));
        foreach(var stroke in strokes)stroke.Draw(d,scale,box.X/scale,box.Y/scale);
    }
    void Append(Point p){
        current.Add(new Point(box.X+p.X*scale,box.Y+p.Y*scale),(Keyboard.Modifiers&ModifierKeys.Shift)!=0);
        InvalidateVisual();
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){
        if(!Tool.Active||!CaptureMouse())return;
        if(Tool.Erasing){StartErase(e.GetPosition(this));return;}
        current=new InkStroke{Color=color,Shape=Tool.Shape};
        strokes.Add(current);Append(e.GetPosition(this));
    }
    protected override void OnMouseMove(MouseEventArgs e){
        if(erasingDrag)EraseAt(e.GetPosition(this));
        else if(current!=null)Append(e.GetPosition(this));
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){
        if(erasingDrag)EraseAt(e.GetPosition(this));
        else if(current!=null)Append(e.GetPosition(this));
        if(IsMouseCaptured)ReleaseMouseCapture();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){
        base.OnLostMouseCapture(e);
        if(erasingDrag){
            erasingDrag=false;
            if(erasedAny){erasedAny=false;Changed();}
        }else if(current!=null){
            var finished=current;current=null;
            if(finished.TinyShape){strokes.Remove(finished);InvalidateVisual();}
            else Changed();
        }
    }
}

class UpdateResult {
    public string Status;
    public bool Shutdown;
}

static class Updater {
    const string Repo="bearsbrotherlabs/SnipRec";
    class Release {
        public string tag_name {get;set;}
        public Asset[] assets {get;set;}
        public Asset Executable {get{return assets==null?null:assets.FirstOrDefault(a=>a!=null&&a.name=="SnipRec.exe");}}
    }
    class Asset {
        public string name {get;set;}
        public string browser_download_url {get;set;}
    }
    internal static Version ParseReleaseTag(string tag){
        Version v;
        if(string.IsNullOrWhiteSpace(tag)||!Version.TryParse(tag.TrimStart('v','V'),out v))
            throw new IOException("Release returned an invalid version tag: "+(tag??"(empty)"));
        return v;
    }
    public static bool IsNewer(string current,string remote){
        Version a,b;
        return Version.TryParse((current??"").TrimStart('v','V'),out a)
            && Version.TryParse((remote??"").TrimStart('v','V'),out b) && b>a;
    }
    public static void CleanupOld(string exePath){
        string old=exePath+".old";
        if(!File.Exists(old))return;
        File.Delete(old);
    }
    static string DownloadRelease(WebClient client){
        ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
        client.Headers[HttpRequestHeader.UserAgent]="SnipRec";
        return client.DownloadString("https://api.github.com/repos/"+Repo+"/releases/latest");
    }
    static Release NewerRelease(string currentVersion,string json){
        var release=new JavaScriptSerializer().Deserialize<Release>(json);
        if(release==null)throw new IOException("GitHub returned an empty release payload.");
        release.tag_name="v"+ParseReleaseTag(release.tag_name);
        return IsNewer(currentVersion,release.tag_name)?release:null;
    }
    internal static string AvailableVersion(string currentVersion,string json){
        var release=NewerRelease(currentVersion,json);
        return release!=null&&release.Executable!=null?release.tag_name:null;
    }
    internal static Task<string> CheckLatestVersionAsync(string currentVersion){
        return Task.Run(()=>{
            using(var client=new WebClient())return AvailableVersion(currentVersion,DownloadRelease(client));
        });
    }
    internal static Task<UpdateResult> CheckAndApplyAsync(string currentVersion,string exePath,IProgress<BackgroundOperation> progress){
        return Task.Run(()=>{
            using(var client=new WebClient()){
                var release=NewerRelease(currentVersion,DownloadRelease(client));
                if(release==null)return new UpdateResult{Status="Up to date (v"+currentVersion+")"};
                var asset=release.Executable;
                if(asset==null)throw new IOException("Release is missing SnipRec.exe.");
                progress.Report(BackgroundOperation.ApplyingUpdate);
                string next=exePath+".new",old=exePath+".old";
                try{
                    if(string.IsNullOrEmpty(asset.browser_download_url)||!asset.browser_download_url.StartsWith("https://github.com/"+Repo+"/releases/download/",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Unexpected release URL.");
                    client.DownloadFile(asset.browser_download_url,next);
                    if(System.Reflection.AssemblyName.GetAssemblyName(next).Name!="SnipRec")
                        throw new IOException("Unexpected update executable.");
                    CleanupOld(exePath);
                    File.Move(exePath,old);
                    try{
                        File.Move(next,exePath);
                        var start=new ProcessStartInfo(exePath,"--tray"){UseShellExecute=false};
                        using(var self=Process.GetCurrentProcess())start.EnvironmentVariables["SNIPREC_UPDATE_PID"]=self.Id.ToString();
                        using(var child=Process.Start(start)){
                            if(child==null)throw new IOException("Unable to restart SnipRec.");
                        }
                    }catch(Exception ex){
                        try{
                            if(File.Exists(exePath))File.Move(exePath,next);
                            File.Move(old,exePath);
                        }catch(Exception rollbackEx){
                            throw new AggregateException("Update failed and rollback also failed.",ex,rollbackEx);
                        }
                        throw;
                    }
                }catch(Exception failure){
                    try{File.Delete(next);}
                    catch(Exception cleanupEx){throw new AggregateException(failure.Message,failure,cleanupEx);}
                    throw;
                }
                return new UpdateResult{Status="Updating…",Shutdown=true};
            }
        });
    }
    public static void WaitForPrevious(){
        int pid;
        if(!int.TryParse(Environment.GetEnvironmentVariable("SNIPREC_UPDATE_PID"),out pid))return;
        Environment.SetEnvironmentVariable("SNIPREC_UPDATE_PID",null);
        try{
            using(var parent=Process.GetProcessById(pid))
                if(!parent.WaitForExit(10000))throw new TimeoutException("The previous SnipRec instance did not exit within 10 seconds. Close it and restart SnipRec.");
        }catch(ArgumentException){}
    }
}
