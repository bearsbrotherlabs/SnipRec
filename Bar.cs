using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading.Tasks;
using Forms=System.Windows.Forms;
using R=System.Drawing.Rectangle;
using Path=System.IO.Path;

enum CaptureMode { Snap, Record }
enum SaveLocationKind { Snaps, Downloads, Custom }
enum AppState { Idle, Selecting, Ready, Delay, Live, Pausing, Paused, Moving, Saving }
enum BackgroundOperation { None, CheckingUpdate, ApplyingUpdate, InstallingFfmpeg }
enum MovePhase { StoppingSegment, Previewing }
enum PostMoveAction { Pause, Resume, Stop }

class MoveSession {
    public MovePhase Phase {get;private set;}
    public PostMoveAction AfterMove {get;private set;}
    public R Target;
    public readonly TaskCompletionSource<R> Drop=new TaskCompletionSource<R>();
    public MoveSession(R box,bool live){
        Target=box;
        Phase=live?MovePhase.StoppingSegment:MovePhase.Previewing;
        AfterMove=live?PostMoveAction.Resume:PostMoveAction.Pause;
    }
    public void BeginPreview(){Phase=MovePhase.Previewing;}
    public void TogglePause(){
        if(AfterMove!=PostMoveAction.Stop)
            AfterMove=AfterMove==PostMoveAction.Resume?PostMoveAction.Pause:PostMoveAction.Resume;
    }
    public void RequestStop(){AfterMove=PostMoveAction.Stop;}
}

enum MenuState { Open, Dismissing }
class DelayMenu:Window {
    MenuState state=MenuState.Open;
    public DelayMenu(Window owner,Action dismiss){
        Owner=owner;
        // Keep the entire dismissal click away from the selection and toolbar.
        PreviewMouseDown+=(s,e)=>{
            var face=(Border)Content;
            if(!new Rect(face.RenderSize).Contains(e.GetPosition(face)))state=MenuState.Dismissing;
            if(state==MenuState.Dismissing)e.Handled=true;
        };
        PreviewMouseUp+=(s,e)=>{
            if(state==MenuState.Dismissing){e.Handled=true;dismiss();}
        };
        Deactivated+=(s,e)=>dismiss();
        KeyDown+=(s,e)=>{if(e.Key==Key.Escape)dismiss();};
    }
    // Anchors and gaps refer to visible faces, not the padded HWNDs.
    public void OpenAt(double anchorLeft,double scale){
        var area=Forms.Screen.FromHandle(new WindowInteropHelper(Owner).Handle).WorkingArea;
        var size=Bar.FaceSize(this);
        Left=Math.Max(area.Left/scale,Math.Min(anchorLeft,area.Right/scale-size.Width))-Bar.Halo;
        Top=Bar.PopoverTop(Owner,size.Height,area,scale);
        Show();UpdateLayout();
        Mouse.Capture(this,System.Windows.Input.CaptureMode.SubTree);
    }
    public void Dismiss(){
        state=MenuState.Dismissing;
        if(IsMouseCaptured)ReleaseMouseCapture();
        Close();
    }
}

sealed class ColorPickerPopover:Window {
    const double Span=224,MapHeight=140;
    readonly Action<Color> changed;
    readonly Border svThumb=Thumb(16),hueThumb=Thumb(20),preview=new Border();
    readonly GradientStop pure=new GradientStop(Colors.Red,1);
    readonly TextBox hex=new TextBox();
    readonly StackPanel swatches=new StackPanel{Orientation=Orientation.Horizontal};
    double hue,sat,val;
    bool writing;

    static double Clamp(double n){return Math.Max(0,Math.Min(1,n));}
    static byte Channel(double n){return (byte)Math.Round(255*Clamp(n));}
    public static Color FromHsv(double h,double s,double v){
        // Hue is measured in turns, with red at both ends of the track.
        double sector=6*Clamp(h),c=v*s,m=v-c,x=c*(1-Math.Abs(sector%2-1));
        byte hi=Channel(v),mid=Channel(m+x),lo=Channel(m);
        switch((int)sector){
            case 0:return Color.FromRgb(hi,mid,lo);
            case 1:return Color.FromRgb(mid,hi,lo);
            case 2:return Color.FromRgb(lo,hi,mid);
            case 3:return Color.FromRgb(lo,mid,hi);
            case 4:return Color.FromRgb(mid,lo,hi);
            default:return Color.FromRgb(hi,lo,mid);
        }
    }
    public static void ToHsv(Color color,out double h,out double s,out double v){
        double r=color.R,g=color.G,b=color.B,max=Math.Max(r,Math.Max(g,b));
        double range=max-Math.Min(r,Math.Min(g,b));
        v=max/255;s=max==0?0:range/max;
        h=range==0?0:(max==r?(g-b)/range:max==g?2+(b-r)/range:4+(r-g)/range)/6;
        if(h<0)h++;
    }
    public static bool TryHex(string text,out Color color){
        color=Colors.Transparent;
        if(string.IsNullOrEmpty(text))return false;
        if(text[0]=='#')text=text.Substring(1);
        if(text.Length!=6)return false;
        int rgb=0;
        foreach(char ch in text){
            int digit="0123456789ABCDEF".IndexOf(char.ToUpperInvariant(ch));
            if(digit<0)return false;
            rgb=rgb*16+digit;
        }
        color=Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
        return true;
    }
    static Border Thumb(int size){
        return new Border{Width=size,Height=size,CornerRadius=new CornerRadius(size/2),
            IsHitTestVisible=false,BorderBrush=Bar.Mint,BorderThickness=new Thickness(2),
            Child=new Border{CornerRadius=new CornerRadius(size/2-2),BorderBrush=Bar.Dark,BorderThickness=new Thickness(1)}};
    }
    static Canvas Track(Border fill,Border thumb,Action<double,double> move){
        var track=new Canvas{Width=Span,Height=fill.Height,Background=Brushes.Transparent,Cursor=Cursors.Cross};
        fill.Width=Span;
        track.Children.Add(fill);track.Children.Add(thumb);
        Action<MouseEventArgs> drag=e=>{
            Point p=e.GetPosition(track);
            move(Clamp(p.X/Span),Clamp(p.Y/track.Height));
            e.Handled=true;
        };
        track.MouseLeftButtonDown+=(s,e)=>{track.CaptureMouse();drag(e);};
        track.MouseMove+=(s,e)=>{if(track.IsMouseCaptured)drag(e);};
        track.MouseLeftButtonUp+=(s,e)=>{if(track.IsMouseCaptured){track.ReleaseMouseCapture();drag(e);}};
        return track;
    }
    static LinearGradientBrush Horizontal(){
        return new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,0)};
    }
    public ColorPickerPopover(Color initial,Action<Color> change,Action revert){
        changed=change;
        WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;
        Topmost=true;ShowInTaskbar=false;ResizeMode=ResizeMode.NoResize;SizeToContent=SizeToContent.WidthAndHeight;
        FontFamily=new FontFamily("Segoe UI");FontSize=14;UseLayoutRounding=true;
        var stack=new StackPanel();
        Content=new Border{Margin=new Thickness(Bar.Halo),Effect=Bar.SurfaceBloom,CornerRadius=new CornerRadius(14),Background=Bar.Surface,
            BorderThickness=new Thickness(1),BorderBrush=Bar.Edge,Padding=new Thickness(15),Child=stack};
        Bar.StyleToolTips(this);
        Bar.PassThroughShadow(this,(Border)Content);
        var tint=Horizontal();
        tint.GradientStops.Add(new GradientStop(Colors.White,0));tint.GradientStops.Add(pure);
        var map=new Border{Height=MapHeight,CornerRadius=new CornerRadius(8),Background=tint,
            Child=new Border{CornerRadius=new CornerRadius(8),Background=new LinearGradientBrush(
                Color.FromArgb(0,0,0,0),Colors.Black,90)}};
        stack.Children.Add(Track(map,svThumb,(x,y)=>{sat=x;val=1-y;Refresh(true,true);}));
        var spectrum=Horizontal();
        for(int i=0;i<=6;i++)spectrum.GradientStops.Add(new GradientStop(FromHsv(i/6.0,1,1),i/6.0));
        var slider=Track(new Border{Height=16,CornerRadius=new CornerRadius(8),Background=spectrum},
            hueThumb,(x,y)=>{hue=x;Refresh(true,true);});
        slider.Margin=new Thickness(0,16,0,16);stack.Children.Add(slider);
        foreach(string code in new[]{"E0F2FE","FABC36","FB923C","A855F7","EC4899","22D3EE","84CC16","FFFFFF"}){
            Color color;
            TryHex(code,out color);
            var dot=new Border{Width=21,Height=21,CornerRadius=new CornerRadius(11),Background=new SolidColorBrush(color),
                Cursor=Cursors.Hand,ToolTip="#"+code,Margin=new Thickness(swatches.Children.Count==0?0:8,0,0,0)};
            dot.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;SetRgb(color,true,true);};
            swatches.Children.Add(dot);
        }
        stack.Children.Add(swatches);
        var row=new StackPanel{Orientation=Orientation.Horizontal,Height=34,Margin=new Thickness(0,15,0,0)};
        preview.Width=38;preview.CornerRadius=new CornerRadius(8);
        row.Children.Add(preview);
        var field=new Border{Width=108,Margin=new Thickness(8,0,8,0),Background=Bar.Inset,
            BorderBrush=Bar.Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Child=hex};
        hex.Background=Brushes.Transparent;hex.BorderThickness=new Thickness(0);hex.Foreground=Bar.Primary;
        hex.VerticalContentAlignment=VerticalAlignment.Center;hex.TextAlignment=TextAlignment.Center;
        hex.CaretBrush=Bar.Mint;hex.SelectionBrush=Bar.Sky;
        hex.GotKeyboardFocus+=(s,e)=>{field.BorderBrush=Bar.Sky;hex.SelectAll();};
        hex.LostKeyboardFocus+=(s,e)=>{field.BorderBrush=Bar.Edge;Refresh(true,false);};
        hex.TextChanged+=(s,e)=>{
            Color c;
            if(!writing&&TryHex(hex.Text,out c))SetRgb(c,false,true);
        };
        row.Children.Add(field);
        var done=new Border{Width=62,Background=Bar.Mint,Effect=Bar.Bloom,CornerRadius=new CornerRadius(8),Cursor=Cursors.Hand,
            Child=new TextBlock{Text="Done",Foreground=Bar.Dark,FontWeight=FontWeights.SemiBold,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
        done.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;Close();};
        row.Children.Add(done);stack.Children.Add(row);
        SetRgb(initial,true,false);
        PreviewKeyDown+=(s,e)=>{
            if(e.Key!=Key.Escape&&e.Key!=Key.Enter)return;
            e.Handled=true;
            Close();
            if(e.Key==Key.Escape)revert();
        };
    }
    void SetRgb(Color c,bool format,bool notify){
        ToHsv(c,out hue,out sat,out val);
        Refresh(format,notify);
    }
    void Refresh(bool format,bool notify){
        Color c=FromHsv(hue,sat,val);
        pure.Color=FromHsv(hue,1,1);
        Canvas.SetLeft(svThumb,sat*Span-svThumb.Width/2);
        Canvas.SetTop(svThumb,(1-val)*MapHeight-svThumb.Height/2);
        Canvas.SetLeft(hueThumb,hue*Span-hueThumb.Width/2);Canvas.SetTop(hueThumb,-2);
        preview.Background=new SolidColorBrush(c);
        if(format){
            writing=true;hex.Text=string.Format("#{0:X2}{1:X2}{2:X2}",c.R,c.G,c.B);writing=false;
        }
        if(notify)changed(c);
    }
    public void Open(Window owner,FrameworkElement anchor,double scale){
        Owner=owner;
        var size=Bar.FaceSize(this);
        Point center=anchor.PointToScreen(new Point(anchor.ActualWidth/2,anchor.ActualHeight/2));
        var area=Forms.Screen.FromPoint(new System.Drawing.Point((int)center.X,(int)center.Y)).WorkingArea;
        Left=Math.Max(area.Left/scale,Math.Min(center.X/scale-size.Width/2,area.Right/scale-size.Width))-Bar.Halo;
        Top=Bar.PopoverTop(owner,size.Height,area,scale);
        Show();Activate();
    }
}

class Bar:Window,Forms.IWin32Window {
    ColorPickerPopover picker;
    Border customRing;
    bool dismissingPicker;
    public const string AppVersion="0.99";
    IntPtr Forms.IWin32Window.Handle {get{return hwnd;}}
    CaptureMode mode;
    FrozenScreen frozen;
    bool snapCursor;
    InkToolState tool=new InkToolState(InkInteraction.Draw,InkShape.Freehand);
    ClipboardCopier clipboard=new ClipboardCopier(ClipboardCopier.WriteImage);
    Border shapesButton;
    LiveInkOverlay liveInk;
    SaveLocationKind saveLocationKind;
    string customSaveFolder="";
    uint hotkeyMods=6,hotkeyVk=0x20;
    bool binding,dialogOpen;
    BackgroundOperation background;
    string availableUpdateVersion;
    int manualUpdateChecks;
    Border settingsGear,updateDot,updateButton;
    TextBlock updateLabel;
    string updateStatus="Check for updates";
    Color penColor=Color.FromRgb(255,69,84),customColor=Color.FromRgb(250,188,54);
    bool customSelected;
    Border undoButton,clearButton;
    string ShortcutText {get{return FormatHotkey(hotkeyMods,hotkeyVk);}}
    internal static string FormatHotkey(uint mods,uint vk){
        var parts=new List<string>();
        if((mods&2)!=0)parts.Add("Ctrl");
        if((mods&4)!=0)parts.Add("Shift");
        if((mods&1)!=0)parts.Add("Alt");
        if((mods&8)!=0)parts.Add("Win");
        parts.Add(new KeyConverter().ConvertToString(KeyInterop.KeyFromVirtualKey((int)vk)));
        return string.Join(" + ",parts);
    }
    void UpdateTray(){
        tray.Text="SnapJaw · "+ShortcutText;
        tray.ContextMenuStrip.Items[0].Text="Capture / Stop   "+ShortcutText;
    }
    void RestoreHotkey(){
        if(!RegisterHotKey(hwnd,1,hotkeyMods|0x4000,hotkeyVk))
            Warn(ShortcutText+" could not be restored because another app is using it.");
    }
    bool RebindHotkey(uint newMods,uint newVk){
        UnregisterHotKey(hwnd,1);
        if(!RegisterHotKey(hwnd,1,newMods|0x4000,newVk)){
            RestoreHotkey();
            return false;
        }
        hotkeyMods=newMods;hotkeyVk=newVk;
        SaveSettings();UpdateTray();Build();
        return true;
    }
    string GetSaveFolder(){
        if(saveLocationKind==SaveLocationKind.Custom&&!string.IsNullOrWhiteSpace(customSaveFolder))return customSaveFolder;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            saveLocationKind==SaveLocationKind.Downloads?"Downloads":"Snaps");
    }
    public static Brush Paint(string hex){var brush=(Brush)new BrushConverter().ConvertFromString("#"+hex);brush.Freeze();return brush;}
    public static readonly Brush Surface=Paint("06080C"),Inset=Paint("0D1118"),Edge=Paint("2A3548");
    public static readonly Brush Primary=Paint("F1F5F9"),Pale=Paint("E2E8F0"),Muted=Paint("94A3B8");
    public static readonly Brush Mint=Paint("E0F2FE"),Dark=Paint("05070B"),Sky=Paint("38BDF8"),Frost=Paint("93C5FD");
    public static readonly Brush Coral=Paint("FF4554"),AlertDot=Paint("EF4444");
    public const double Halo=20;
    static readonly Brush Hover=Paint("151C28"),HoverEdge=Paint("3B4A63"),RecordFill=Paint("29FF4554"),RecordInk=Paint("FFE4E6");
    public static readonly DropShadowEffect SurfaceBloom=CreateBloom(Frost,Halo,0.28),
        Bloom=CreateBloom(Frost,14,0.55),ToolBloom=CreateBloom(Frost,10,0.35),
        FrameBloom=CreateBloom(Frost,16,0.35),RecordBloom=CreateBloom(Coral,14,0.55),
        OutlineBloom=CreateBloom(Coral,8,0.35),AlertBloom=CreateBloom(AlertDot,8,0.85);
    static DropShadowEffect CreateBloom(Brush brush,double radius,double opacity){
        var glow=new DropShadowEffect{Color=((SolidColorBrush)brush).Color,ShadowDepth=0,BlurRadius=radius,Opacity=opacity};
        glow.Freeze();
        return glow;
    }
    StackPanel row=new StackPanel{Orientation=Orientation.Horizontal,MinHeight=32};
    Selection sel;
    RecordingOutline outline;
    RecordingGrip grip;
    MoveSession move;
    R captureBox;
    // Where the toolbar was last placed, so rebuilding it in the same situation keeps its left edge.
    AppState placedState=AppState.Idle;
    R placedBox,placedScreen;
    double placedX;
    double dpiScale;
    Forms.NotifyIcon tray;
    DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
    DispatcherTimer meterTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(45)};
    Recorder rec;
    bool mic,system,cursor=true,showTray=true;
    string micId="";
    int delay,fps=30;
    AppState state=AppState.Idle;
    bool Choosing {get{return state==AppState.Selecting||state==AppState.Ready;}}
    bool SessionActive {get{return state!=AppState.Idle&&!Choosing&&state!=AppState.Delay;}}
    // An open dialog owns input, but must never stand in the way of stopping a recording.
    bool InputBlocked {get{return dialogOpen&&!SessionActive;}}
    bool CanExit {get{return !SessionActive&&!dialogOpen&&background!=BackgroundOperation.ApplyingUpdate;}}
    string last,openMenu;
    DateTime until;
    TextBlock time,dimensions;
    DelayMenu menu;
    Border micAnchor,micBarFill,micToggle;
    MicProbe barProbe;
    string barProbeId;
    double barLevel;
    readonly List<MicProbe> menuProbes=new List<MicProbe>();
    readonly List<Action> meterUpdates=new List<Action>();
    IntPtr hwnd;
    bool excluded,switchingMode;
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h,uint mode);
    internal static bool ExcludeFromCapture(IntPtr h){
        return SetWindowDisplayAffinity(h,0x11); // WDA_EXCLUDEFROMCAPTURE
    }
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int cx,int cy,uint flags);
    // Selection is a full-screen topmost window; activating it (clicking to draw) lifts it above the bar and toast.
    void RaiseBar(){
        const uint flags=0x0001|0x0002|0x0010; // SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE
        var top=new IntPtr(-1); // HWND_TOPMOST
        if(IsVisible)SetWindowPos(hwnd,top,0,0,0,0,flags);
        if(copyToast!=null&&copyToast.IsVisible)SetWindowPos(new WindowInteropHelper(copyToast).Handle,top,0,0,0,0,flags);
        if(picker!=null&&picker.IsVisible)SetWindowPos(new WindowInteropHelper(picker).Handle,top,0,0,0,0,flags);
    }
    // Called from Program.Main once the embedded NAudio resolver is in place.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static void Run(){
        try{Updater.WaitForPrevious();}
        catch(TimeoutException ex){MessageBox.Show(ex.Message,"SnapJaw",MessageBoxButton.OK,MessageBoxImage.Warning);return;}
        string cleanupError=null;
        try{Updater.CleanupOld(Forms.Application.ExecutablePath);}
        catch(Exception ex){cleanupError="Could not remove the previous SnapJaw executable: "+ex.Message;}
        bool first;
        using(var mutex=new System.Threading.Mutex(true,"Local\\SnapJawApp",out first))
        using(var signal=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,"Local\\SnapJawShow")){
            if(!first){signal.Set();return;}
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var bar=new Bar();
            var updateTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(20)};
            updateTimer.Tick+=(s,e)=>{
                updateTimer.Interval=TimeSpan.FromHours(24);
                bar.CheckUpdatesSilently();
            };
            updateTimer.Start();
            if(cleanupError!=null)bar.Warn(cleanupError);
            System.Threading.ThreadPool.RegisterWaitForSingleObject(signal,(o,b)=>bar.Dispatcher.BeginInvoke(new Action(bar.Begin)),null,-1,false);
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"--tray")<0)bar.Begin();
            app.Run();
        }
    }
    // Layered windows receive native clicks even on faint shadow pixels.
    internal static void PassThroughShadow(Window window,FrameworkElement face){
        window.SourceInitialized+=(s,e)=>{
            var source=HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
            source.AddHook(delegate(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled){
                if(msg==0x84&&face.IsLoaded){ // WM_NCHITTEST
                    int packed=unchecked((int)l.ToInt64());
                    var point=face.PointFromScreen(new Point((short)packed,(short)(packed>>16)));
                    if(!new Rect(face.RenderSize).Contains(point)){handled=true;return new IntPtr(-1);}
                }
                return IntPtr.Zero;
            });
        };
    }
    internal static Size FaceSize(Window window){
        var face=(Border)window.Content;
        // Rebuilt children don't mark the face dirty until layout runs, and Measure would return its cached size.
        face.InvalidateMeasure();
        face.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        return new Size(face.DesiredSize.Width-2*Halo,face.DesiredSize.Height-2*Halo);
    }
    internal static double PopoverTop(Window owner,double height,System.Drawing.Rectangle area,double scale){
        double y=owner.Top+owner.ActualHeight-Halo+6;
        if(y+height>area.Bottom/scale)y=owner.Top+Halo-height-6;
        return Math.Max(area.Top/scale,Math.Min(y,area.Bottom/scale-height))-Halo;
    }
    internal static void StyleToolTips(Window window){
        // WPF reads hover timing from the owner before creating the popup.
        var owners=new Style(typeof(Border));
        owners.Setters.Add(new Setter(ToolTipService.InitialShowDelayProperty,250));
        owners.Setters.Add(new Setter(ToolTipService.BetweenShowDelayProperty,100));
        window.Resources[typeof(Border)]=owners;

        var app=Application.Current;
        var resources=app==null?window.Resources:app.Resources;
        if(resources.Contains(typeof(ToolTip)))return;
        var face=new FrameworkElementFactory(typeof(Border));
        face.SetValue(Border.BackgroundProperty,Surface);
        face.SetValue(Border.BorderBrushProperty,Edge);
        face.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        face.SetValue(Border.CornerRadiusProperty,new CornerRadius(8));
        face.SetValue(Border.PaddingProperty,new Thickness(8,5,8,5));
        face.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var tip=new Style(typeof(ToolTip));
        tip.Setters.Add(new Setter(Control.ForegroundProperty,Pale));
        tip.Setters.Add(new Setter(Control.FontSizeProperty,12.0));
        tip.Setters.Add(new Setter(Control.TemplateProperty,new ControlTemplate(typeof(ToolTip)){VisualTree=face}));
        resources[typeof(ToolTip)]=tip;
    }
    static void StyleWindow(Window w,StackPanel content){
        StyleToolTips(w);
        w.WindowStyle=WindowStyle.None;w.AllowsTransparency=true;w.Background=Brushes.Transparent;
        w.ShowInTaskbar=false;w.Topmost=true;w.ResizeMode=ResizeMode.NoResize;w.SizeToContent=SizeToContent.WidthAndHeight;
        w.Content=new Border{Margin=new Thickness(Halo),Effect=SurfaceBloom,Child=content,Background=Surface,CornerRadius=new CornerRadius(16),BorderBrush=Edge,BorderThickness=new Thickness(1),Padding=w is Bar?new Thickness(12,8,12,8):new Thickness(8)};
        PassThroughShadow(w,(Border)w.Content);
        w.FontFamily=new FontFamily("Segoe UI");w.FontSize=14;
    }
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    static bool GetStartup(){
        bool enabled;
        string error;
        return TryGetStartup(out enabled,out error)&&enabled;
    }
    static bool TryGetStartup(out bool enabled,out string error){
        enabled=false;
        error=null;
        try{
            using(var k=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey,false))
                enabled=k!=null && k.GetValue("SnapJaw")!=null;
            return true;
        }catch(Exception ex){error=ex.Message;return false;}
    }
    void SetStartup(bool on){
        try{
            using(var k=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey)){
                if(on)k.SetValue("SnapJaw","\""+Forms.Application.ExecutablePath+"\" --tray");
                else k.DeleteValue("SnapJaw",false);
            }
        }catch(Exception ex){Warn("Could not update Windows startup: "+ex.Message);}
    }
    string settingsFile=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SnapJaw","settings.txt");
    string startupWarning;
    void LoadSettings(){
        startupWarning=null;snapCursor=false;
        mic=system=false;cursor=showTray=true;fps=30;delay=0;micId="";
        saveLocationKind=SaveLocationKind.Snaps;customSaveFolder="";
        hotkeyMods=6;hotkeyVk=0x20;
        try{
            var lines=System.IO.File.ReadAllLines(settingsFile);
            var values=(lines.Length==0?"":lines[0]).Split(',');
            SaveLocationKind location=SaveLocationKind.Snaps;
            uint mods=6,key=0x20;
            bool m,s,c,t=true,sc=false;
            int rate,seconds;
            if((values.Length<5 || (values.Length>7 && values.Length!=10 && values.Length!=11)) || !bool.TryParse(values[0],out m) || !bool.TryParse(values[1],out s)
                || !bool.TryParse(values[2],out c) || !int.TryParse(values[3],out rate)
                || (rate!=30 && rate!=60) || !int.TryParse(values[4],out seconds)
                || seconds<0 || seconds>300
                || (values.Length>=6 && !bool.TryParse(values[5],out t))
                || (values.Length==11 && !bool.TryParse(values[10],out sc))
                || (values.Length>=10 && (!Enum.TryParse(values[7],out location)||!Enum.IsDefined(typeof(SaveLocationKind),location)
                    || !uint.TryParse(values[8],out mods)||mods>15||!uint.TryParse(values[9],out key)||key==0||key>=255
                    || (mods==0&&(key<112||key>123))))){
                startupWarning="Invalid settings.txt. Using defaults. ";
                try{
                    System.IO.File.Copy(settingsFile,settingsFile+".bak",true);
                    startupWarning+="Backed up to "+settingsFile+".bak";
                }catch(System.IO.IOException ex){startupWarning+="Backup failed: "+ex.Message;}
                catch(UnauthorizedAccessException ex){startupWarning+="Backup failed: "+ex.Message;}
                return;
            }
            mic=m;system=s;cursor=c;snapCursor=sc;fps=rate;delay=seconds;showTray=t;
            micId=values.Length>=7?values[6].Trim():"";
            saveLocationKind=location;customSaveFolder=values.Length>=10&&lines.Length>1?lines[1]:"";
            hotkeyMods=mods;hotkeyVk=key;
        }catch(System.IO.FileNotFoundException){return;}
        catch(System.IO.DirectoryNotFoundException){return;}
        catch(System.IO.IOException ex){startupWarning="Could not read settings.txt. Using defaults. "+ex.Message;}
        catch(UnauthorizedAccessException ex){startupWarning="Could not read settings.txt. Using defaults. "+ex.Message;}
        finally{Recorder.Folder=GetSaveFolder();}
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool MoveFileEx(string source,string destination,int flags);
    void SaveSettings(){
        try{
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(settingsFile));
            string temp=settingsFile+".tmp";
            string safeMic=(micId??"").Replace(",","").Replace("\r","").Replace("\n","");
            System.IO.File.WriteAllText(temp,string.Join(",",mic,system,cursor,fps,delay,showTray,safeMic,saveLocationKind,hotkeyVk==0?6u:hotkeyMods,hotkeyVk==0?32u:hotkeyVk,snapCursor)
                +Environment.NewLine+customSaveFolder);
            const int replaceExisting=1;
            if(!MoveFileEx(temp,settingsFile,replaceExisting))throw new System.IO.IOException(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
        }catch(System.IO.IOException ex){Warn("Settings could not be saved: "+ex.Message);}
        catch(UnauthorizedAccessException ex){Warn("Settings could not be saved: "+ex.Message);}
    }
    readonly Func<FrozenScreen> capture;
    public Bar():this(FrozenScreen.Capture){}
    internal Bar(Func<FrozenScreen> capture){
        this.capture=capture;
        LoadSettings();
        StyleWindow(this,row);
        hwnd=new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(hwnd).AddHook(Hook);
        excluded=ExcludeFromCapture(hwnd);
        tray=new Forms.NotifyIcon{Icon=System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath),Text="SnapJaw",Visible=showTray};
        tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left)Shortcut();};
        tray.BalloonTipClicked+=(s,e)=>Open();
        var m=new Forms.ContextMenuStrip();
        m.Items.Add("Capture / Stop",null,(s,e)=>Shortcut());
        m.Items.Add("Pause / Resume",null,(s,e)=>Pause());
        m.Items.Add("Open save folder",null,(s,e)=>Open());
        m.Items.Add("Exit SnapJaw",null,(s,e)=>RequestExit());
        tray.ContextMenuStrip=m;UpdateTray();
        Application.Current.Exit+=(s,e)=>{HideCopyToast();if(copyToast!=null)copyToast.Close();StopMenuProbes();StopBarProbe();ReleaseFrozen();CloseOutline();
            for(int id=1;id<=3;id++)UnregisterHotKey(hwnd,id);
            var icon=tray.Icon;tray.Dispose();m.Dispose();if(icon!=null)icon.Dispose();};
        if(startupWarning!=null)Warn(startupWarning);
        var busy=new List<string>();
        if(!RegisterHotKey(hwnd,1,hotkeyMods|0x4000,hotkeyVk))busy.Add(ShortcutText);
        if(!RegisterHotKey(hwnd,3,0x4006,0x44))busy.Add("Ctrl+Shift+D");
        if(!RegisterHotKey(hwnd,2,0x4006,0x50))busy.Add("Ctrl+Shift+P");
        if(busy.Count>0)Warn("Shortcuts already in use: "+string.Join(", ",busy));
        timer.Tick+=(s,e)=>Tick();timer.Start();
        meterTimer.Tick+=(s,e)=>TickMeters();
        PreviewKeyDown+=CaptureKeys;
    }
    void RequestExit(){
        if(CanExit)Application.Current.Shutdown();
        else if(dialogOpen)return;
        else if(background==BackgroundOperation.ApplyingUpdate)Notify("SnapJaw is updating and will restart by itself.");
        else Modal(()=>MessageBox.Show("Stop and save your recording before exiting."));
    }
    T Modal<T>(Func<T> show){
        bool outer=dialogOpen;
        dialogOpen=true;
        try{return show();}
        finally{dialogOpen=outer;}
    }
    void CaptureKeys(object sender,KeyEventArgs e){
        if(InputBlocked){e.Handled=true;return;}
        if(e.Key==Key.Escape)Cancel();
        else if(e.Key==Key.Enter)ConfirmSelection();
        else if(state==AppState.Ready&&mode==CaptureMode.Snap&&Keyboard.Modifiers==ModifierKeys.Control){
            if(e.Key==Key.S)SaveSnap();
            else if(e.Key==Key.Z)UndoSnap();
            else if(e.Key==Key.C)CopyAndDismiss();
            else return;
        }else return;
        e.Handled=true;
    }
    IntPtr Hook(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled){
        if(msg!=0x312)return IntPtr.Zero;
        handled=true;
        if(!binding)Dispatcher.BeginInvoke(new Action(()=>{
            if(w.ToInt32()==1)Shortcut();
            else if(w.ToInt32()==2)Pause();
            else ToggleDraw();
        }));
        return IntPtr.Zero;
    }
    void ErrorNote(StackPanel items,string message){
        var note=Label(message,Coral,13);
        note.MaxWidth=310;note.TextWrapping=TextWrapping.Wrap;
        items.Children.Add(note);
    }
    void Warn(string msg){
        if(tray!=null&&tray.Visible)tray.ShowBalloonTip(4500,"SnapJaw",msg,Forms.ToolTipIcon.Warning);
        else if(hwnd!=IntPtr.Zero)Modal(()=>MessageBox.Show(msg,"SnapJaw",MessageBoxButton.OK,MessageBoxImage.Warning));
    }
    void Notify(string msg){if(tray!=null&&tray.Visible)tray.ShowBalloonTip(3500,"SnapJaw",msg,Forms.ToolTipIcon.Info);}
    void Open(){
        if(InputBlocked)return;
        if(Choosing)Cancel();
        System.IO.Directory.CreateDirectory(Recorder.Folder);
        Process.Start("explorer.exe",System.IO.File.Exists(last)?"/select,\""+last+"\"":"\""+Recorder.Folder+"\"");
    }
    void Shortcut(){if(InputBlocked)return;if(state==AppState.Idle)Begin();else if(state==AppState.Live||state==AppState.Paused||state==AppState.Moving)Stop();else Cancel();}
    public void Begin(){
        if(state!=AppState.Idle||InputBlocked)return;
        if(background==BackgroundOperation.ApplyingUpdate){Notify("SnapJaw is updating and will restart by itself.");return;}
        HideCopyToast();
        SetTool(tool.With(InkInteraction.Draw));
        mode=CaptureMode.Snap;
        try{frozen=capture();}catch(Exception e){Fail(e);return;}
        state=AppState.Selecting;
        ShowSelection(SelectionMode.Select);
        sel.Activate();Build();
    }
    void ShowSelection(SelectionMode mode){
        // WPF fixes transparency at creation. Keep the old window until its replacement is shown.
        var outgoing=sel;
        bool transparent=frozen==null;
        if(sel==null||sel.AllowsTransparency!=transparent){
            var incoming=new Selection(!transparent){changed=UpdateBox,cancel=Cancel,record=ConfirmSelection,inkChanged=OnSnapInkChanged,PenColor=penColor};
            incoming.dismiss=()=>Dispatcher.BeginInvoke(new Action(DismissSnap));
            incoming.PreviewKeyDown+=CaptureKeys;
            incoming.PreviewMouseLeftButtonDown+=(s,e)=>HideCopyToast();
            incoming.Activated+=(s,e)=>RaiseBar();
            try{
                if(frozen!=null)incoming.SetBackdrop(frozen.GetBitmapSource(snapCursor));
                incoming.Tool=tool;
                incoming.SetMode(mode,captureBox);
            }catch{incoming.Close();throw;}
            sel=incoming;
            RaiseBar();
            if(outgoing!=null)outgoing.Close();
        }else{
            sel.Tool=tool;
            sel.SetMode(mode,captureBox);
        }
        dpiScale=sel.scale;
    }
    void ReleaseFrozen(){
        if(frozen!=null){frozen.Dispose();frozen=null;}
    }
    internal void SwitchMode(CaptureMode next){
        if(switchingMode||!Choosing||mode==next||sel==null||sel.IsDragging)return;
        switchingMode=true;
        try{
            bool keepVisible=excluded&&sel.Excluded&&menu==null&&picker==null
                &&(copyToast==null||!copyToast.IsVisible);
            CloseMenu();HideCopyToast();
            if(next==CaptureMode.Record)ReleaseFrozen();
            else{
                if(!keepVisible){Hide();sel.Hide();DwmFlush();}
                frozen=capture();
            }
            mode=next;
            ShowSelection(captureBox.IsEmpty?SelectionMode.Select:SelectionMode.Adjust);
            sel.SnapDrawMode=next==CaptureMode.Snap&&!captureBox.IsEmpty;
            sel.Activate();
            Build();
            if(sel.SnapDrawMode){
                var incoming=sel;
                var box=captureBox;
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    if(sel==incoming&&captureBox==box)CopySnapToClipboard();
                }));
            }
        }catch(Exception e){Fail(e);}
        finally{switchingMode=false;}
    }
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h,int index,int value);
    Window copyToast;
    readonly DispatcherTimer copyTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1600)};
    void HideCopyToast(){
        if(copyTimer!=null)copyTimer.Stop();
        if(copyToast!=null&&copyToast.IsVisible)copyToast.Hide();
    }
    // Places the toast next to the toolbar but never over the selected snap area.
    Point ToastPosition(double w,double hgt){
        var area=Forms.Screen.FromHandle(hwnd).WorkingArea;
        double k=dpiScale,gap=8;
        var work=new Rect(area.Left/k,area.Top/k,area.Width/k,area.Height/k);
        var box=captureBox.IsEmpty?Rect.Empty:new Rect(captureBox.X/k,captureBox.Y/k,captureBox.Width/k,captureBox.Height/k);
        var bar=new Rect(Left+Halo,Top+Halo,ActualWidth-2*Halo,ActualHeight-2*Halo);
        double cx=bar.Left+(bar.Width-w)/2,cy=bar.Top+(bar.Height-hgt)/2;
        bool barBelow=box.IsEmpty||bar.Top>=box.Top+box.Height/2;
        var tries=new List<Point>();
        // Far side of the toolbar first (away from the box), then beside it, then outside the box itself.
        if(barBelow){tries.Add(new Point(cx,bar.Bottom+gap));tries.Add(new Point(cx,bar.Top-hgt-gap));}
        else{tries.Add(new Point(cx,bar.Top-hgt-gap));tries.Add(new Point(cx,bar.Bottom+gap));}
        tries.Add(new Point(bar.Right+gap,cy));
        tries.Add(new Point(bar.Left-w-gap,cy));
        if(!box.IsEmpty){
            double bx=box.Left+(box.Width-w)/2;
            tries.Add(new Point(bx,box.Top-hgt-gap));
            tries.Add(new Point(bx,box.Bottom+gap));
            tries.Add(new Point(box.Right+gap,box.Top+(box.Height-hgt)/2));
            tries.Add(new Point(box.Left-w-gap,box.Top+(box.Height-hgt)/2));
        }
        foreach(var p in tries){
            var r=new Rect(p.X,p.Y,w,hgt);
            if(work.Contains(r)&&!r.IntersectsWith(bar)&&(box.IsEmpty||!r.IntersectsWith(box)))return p;
        }
        // Box fills the screen: settle for not covering the toolbar.
        var fallback=tries[0];
        return new Point(Math.Max(work.Left,Math.Min(fallback.X,work.Right-w)),Math.Max(work.Top,Math.Min(fallback.Y,work.Bottom-hgt)));
    }
    void ShowCopyToast(){
        if(hwnd==IntPtr.Zero||!IsVisible)return;
        if(copyToast==null){
            var panel=new StackPanel{Orientation=Orientation.Horizontal};
            panel.Children.Add(new Border{Width=8,Height=8,Background=Mint,Effect=Bloom,
                CornerRadius=new CornerRadius(4),Margin=new Thickness(6,0,0,0)});
            panel.Children.Add(Label("Copied to clipboard",Primary,13));
            copyToast=new Window{ShowActivated=false,IsHitTestVisible=false,Focusable=false};
            StyleWindow(copyToast,panel);
            ((Border)copyToast.Content).CornerRadius=new CornerRadius(20);
            copyToast.SourceInitialized+=(s,e)=>{
                const int exStyle=-20,transparent=0x20,toolWindow=0x80,noActivate=0x08000000;
                var h=new WindowInteropHelper(copyToast).Handle;
                SetWindowLong(h,exStyle,GetWindowLong(h,exStyle)|transparent|toolWindow|noActivate);
            };
            copyTimer.Tick+=(s,e)=>HideCopyToast();
        }
        var size=FaceSize(copyToast);
        var pos=ToastPosition(size.Width,size.Height);
        copyToast.Left=pos.X-Halo;copyToast.Top=pos.Y-Halo;
        if(!copyToast.IsVisible)copyToast.Show();
        copyTimer.Stop();copyTimer.Start();
    }
    void CopyAndDismiss(){CopySnapToClipboard(true,true);}
    // True when recording can go ahead. Otherwise offers a one-time winget install of FFmpeg,
    // but only when no ffmpeg.exe exists anywhere SnapJaw can find it (PATH, winget folders, next to the exe).
    bool EnsureFfmpeg(){
        if(Recorder.FindFfmpeg()!=null)return true;
        if(background==BackgroundOperation.InstallingFfmpeg){Notify("FFmpeg is still installing. Try again when it finishes.");return false;}
        string winget=FindWinget();
        if(winget==null){
            Modal(()=>MessageBox.Show(this,"Video recording needs FFmpeg, a free tool that isn't installed yet, and Windows Package Manager (winget) wasn't found to install it automatically.\n\nInstall FFmpeg from ffmpeg.org and add it to PATH, then try again. Snaps work without it.","SnapJaw",MessageBoxButton.OK,MessageBoxImage.Information));
            return false;
        }
        var answer=Modal(()=>MessageBox.Show(this,"Video recording needs FFmpeg, a free tool that isn't installed yet.\n\nInstall it now? A window will open and show the progress (about 100 MB). Snaps work without it.","SnapJaw",MessageBoxButton.YesNo,MessageBoxImage.Question));
        if(answer!=MessageBoxResult.Yes)return false;
        Cancel(); // get the full-screen selection out of the way so the install window is visible
        InstallFfmpeg(winget);
        return false;
    }
    async void InstallFfmpeg(string winget){
        background=BackgroundOperation.InstallingFfmpeg;
        try{
            var info=new ProcessStartInfo(winget,"install --id Gyan.FFmpeg --exact --source winget --accept-package-agreements --accept-source-agreements"){UseShellExecute=false};
            using(var p=Process.Start(info))await Task.Run(()=>p.WaitForExit());
        }catch(Exception e){background=BackgroundOperation.None;Warn("Could not start the FFmpeg install: "+e.Message);return;}
        background=BackgroundOperation.None;
        if(Recorder.FindFfmpeg()!=null)Notify("FFmpeg is installed. You can record video now.");
        else Warn("FFmpeg didn't finish installing. Try recording again to retry, or install it from ffmpeg.org.");
    }
    static string FindWinget(){
        string alias=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Microsoft\WindowsApps\winget.exe");
        return System.IO.File.Exists(alias)?alias:null;
    }
    // Click outside the box: leave with the marked-up snap still on the clipboard.
    void DismissSnap(){
        if(sel==null||state!=AppState.Ready||mode!=CaptureMode.Snap||InputBlocked)return;
        HideCopyToast();
        CopySnapToClipboard(false,true);
    }
    // The copy may finish later if another app holds the clipboard. The frozen screen identifies the capture
    // session, so a late result can't show a toast over, or dismiss, whatever the user has moved on to.
    void CopySnapToClipboard(bool showToast=true,bool dismiss=false){
        if(frozen==null||state!=AppState.Ready||sel==null||sel.IsDragging)return;
        var session=frozen;
        Action<Exception> done=error=>{
            bool sameSession=frozen==session&&state==AppState.Ready;
            if(error!=null){
                if(sameSession)HideCopyToast();
                Warn("Could not copy snap: "+error.Message);
                return;
            }
            if(!sameSession)return;
            if(showToast)ShowCopyToast();
            if(dismiss&&!sel.IsDragging&&!InputBlocked)Reset();
        };
        System.Windows.Media.Imaging.BitmapSource image;
        try{image=session.RenderImage(captureBox,sel.GetStrokes(),snapCursor);}
        catch(Exception e){done(e);return;}
        clipboard.Copy(image,done);
    }
    void OnSnapInkChanged(){
        if(mode!=CaptureMode.Snap)return;
        CopySnapToClipboard();RefreshInk();RaiseBar();
    }
    void UndoSnap(){sel.UndoStroke();}
    void SaveSnap(){
        if(frozen==null||state!=AppState.Ready||sel.IsDragging)return;
        try{last=frozen.SavePng(GetSaveFolder(),captureBox,sel.GetStrokes(),snapCursor);}
        catch(Exception e){Modal(()=>MessageBox.Show(this,e.Message,"Could not save snap"));return;}
        HideCopyToast();CopySnapToClipboard(false);Reset();
        Notify("Saved snap to "+Path.GetFileName(GetSaveFolder())+". Click to show.");
    }
    void CloseSelection(){
        var window=sel;
        sel=null;
        if(window!=null)window.Close();
    }
    void Cancel(){
        if(InputBlocked)return;
        HideCopyToast();
        if(Choosing||state==AppState.Delay)Reset();
    }
    TextBlock Label(string t,Brush c,double size=14){
        return new TextBlock{Text=t,Foreground=c,FontSize=size,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,8,0),FontWeight=FontWeights.SemiBold};
    }
    Border Button(string icon,string title,string tip,Action click,Brush bg=null,Brush fg=null,Panel parent=null){
        var line=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        var ink=fg??Pale;
        bool toolbar=parent==null,record=bg==RecordFill,active=toolbar&&fg==Mint;
        if(icon=="pointer"||icon=="folder"){
            var shape=new System.Windows.Shapes.Path{Width=17,Height=17,Stretch=Stretch.Uniform,Margin=new Thickness(7,0,7,0),Stroke=ink,StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,StrokeEndLineCap=PenLineCap.Round};
            shape.Data=Geometry.Parse(icon=="folder"?"M2,5 L8,5 10,7 20,7 20,18 2,18 Z M2,9 L20,9":"M3,2 L18,11 11,12 7,18 Z");
            line.Children.Add(shape);
        }else if(icon!=""){
            var glyph=Label(icon,record?Coral:ink,16);glyph.FontFamily=new FontFamily("Segoe MDL2 Assets");
            if(record)glyph.Effect=RecordBloom;
            line.Children.Add(glyph);
        }
        if(title!=""){var titleBlock=Label(title,ink);if(icon!="")titleBlock.Margin=new Thickness(0,0,8,0);line.Children.Add(titleBlock);}
        var normal=bg??(toolbar?Inset:Brushes.Transparent);
        var edge=record?Coral:active?Mint:Edge;
        var b=new Border{CornerRadius=new CornerRadius(toolbar?12:9),Background=normal,Child=line,
            Height=toolbar?32:38,MinWidth=toolbar?32:38,Padding=new Thickness(3,0,3,0),
            Margin=new Thickness(toolbar?4:2,0,toolbar?4:2,0),Cursor=Cursors.Hand,ToolTip=tip};
        if(toolbar){
            b.BorderThickness=new Thickness(1);b.BorderBrush=edge;
            b.Padding=new Thickness(2,0,2,0);
        }else if(record){b.BorderThickness=new Thickness(1);b.BorderBrush=edge;}
        b.Effect=record?RecordBloom:active?ToolBloom:bg==Mint?Bloom:null;
        b.MouseEnter+=(s,e)=>{
            if(b.Background==Mint||record||b.Background==Coral)return;
            b.Background=Hover;
            if(toolbar&&!active)b.BorderBrush=HoverEdge;
        };
        b.MouseLeave+=(s,e)=>{
            if(b.Background==Hover)b.Background=normal;
            if(toolbar)b.BorderBrush=edge;
        };
        b.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;click();};
        (parent??row).Children.Add(b);return b;
    }
    void Divider(){row.Children.Add(new Border{Background=Edge,Width=1,Height=22,Margin=new Thickness(5,0,5,0)});}
    void Toggle(string icon,string name,bool on,Action change){
        Button(icon,"",name+(on?" on":" off"),()=>{change();SaveSettings();Build();},null,on?Mint:Pale);
    }
    readonly List<Task> pendingProbeDisposals=new List<Task>();
    void DisposeProbe(MicProbe probe){
        probe.Dispose();
        pendingProbeDisposals.RemoveAll(t=>t.IsCompleted);
        if(probe.Disposing!=null&&!probe.Disposing.IsCompleted)pendingProbeDisposals.Add(probe.Disposing);
    }
    void StopMenuProbes(){
        meterUpdates.Clear();
        foreach(var p in menuProbes)DisposeProbe(p);
        menuProbes.Clear();
        if(barProbe==null)meterTimer.Stop();
    }
    void StopBarProbe(){
        if(barProbe!=null){DisposeProbe(barProbe);barProbe=null;}
        barProbeId=null;barLevel=0;
        if(micBarFill!=null)micBarFill.Height=0;
        if(menuProbes.Count==0)meterTimer.Stop();
    }
    void SyncBarProbe(){
        bool want=mode==CaptureMode.Record && state==AppState.Ready && mic && openMenu!="mic";
        if(!want){StopBarProbe();return;}
        string key=micId??"";
        if(barProbe==null || barProbeId!=key){
            StopBarProbe();
            barProbeId=key;
            barProbe=new MicProbe(key);
        }
        if(!meterTimer.IsEnabled)meterTimer.Start();
    }
    void TickMeters(){
        if(meterUpdates.Count>0){
            foreach(var update in meterUpdates)update();
        }
        if(barProbe!=null && micBarFill!=null){
            if(barProbe.Failed){
                micBarFill.Height=18;micBarFill.Background=Coral;
                micToggle.ToolTip="Microphone unavailable: "+(barProbe.Error??"Unknown error");
                return;
            }
            double raw=AudioDevices.ToMeterLevel(barProbe.ConsumePeak());
            barLevel=Math.Max(raw,barLevel*0.72);
            if(barLevel<0.01)barLevel=0;
            micBarFill.Height=barLevel*18.0;
            micBarFill.Background=barLevel>0.9?Coral:Sky;
        }
    }
    void CloseMenu(){
        if(picker!=null){var p=picker;picker=null;p.Close();}
        if(binding){binding=false;RestoreHotkey();}
        openMenu=null;updateLabel=null;updateButton=null;
        StopMenuProbes();
        if(menu!=null){var m=menu;menu=null;m.Dismiss();}
        SyncBarProbe();
    }
    void MicControl(){
        var ink=mic?Mint:Pale;
        var leftContent=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        if(mic){
            var glyph=Label("\uE720",ink,16);glyph.FontFamily=new FontFamily("Segoe MDL2 Assets");glyph.Margin=new Thickness(7,0,5,0);glyph.Width=16;
            leftContent.Children.Add(glyph);
            micBarFill=new Border{Width=4,Height=0,CornerRadius=new CornerRadius(2),Background=Sky,VerticalAlignment=VerticalAlignment.Bottom};
            var track=new Border{Width=4,Height=18,CornerRadius=new CornerRadius(2),Background=Inset,Child=micBarFill,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
            leftContent.Children.Add(track);
        }else{
            micBarFill=null;
            var shape=new System.Windows.Shapes.Path{Width=17,Height=17,Stretch=Stretch.Uniform,Margin=new Thickness(7,0,7,0),Stroke=ink,StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,StrokeEndLineCap=PenLineCap.Round};
            shape.Data=Geometry.Parse("M7,8 L7,5 A3,3 0 0 1 13,5 L13,10 M12,12 Q7,14 7,9 M4,9 A6,6 0 0 0 14,14 M16,10 L16,9 M10,15 L10,19 M7,19 L13,19 M2,2 L18,18");
            leftContent.Children.Add(shape);
        }
        var toggleBtn=new Border{
            CornerRadius=new CornerRadius(9,0,0,9),Background=Brushes.Transparent,Child=leftContent,
            Height=30,MinWidth=41,Padding=new Thickness(2,0,1,0),Cursor=Cursors.Hand,
            ToolTip="Microphone "+(mic?"on":"off")
        };
        micToggle=toggleBtn;
        toggleBtn.MouseEnter+=(s,e)=>toggleBtn.Background=Hover;
        toggleBtn.MouseLeave+=(s,e)=>toggleBtn.Background=Brushes.Transparent;
        toggleBtn.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;mic=!mic;SaveSettings();Build();};

        var sep=new Border{Width=1,Height=20,Background=Edge,VerticalAlignment=VerticalAlignment.Center};

        var arrow=new TextBlock{Text="▾",Foreground=ink,FontSize=11,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        var pickBtn=new Border{
            CornerRadius=new CornerRadius(0,9,9,0),Background=Brushes.Transparent,Child=arrow,
            Height=30,Width=22,Cursor=Cursors.Hand,ToolTip="Choose microphone"
        };
        pickBtn.MouseEnter+=(s,e)=>pickBtn.Background=Hover;
        pickBtn.MouseLeave+=(s,e)=>pickBtn.Background=Brushes.Transparent;
        pickBtn.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;MicMenu();};

        var split=new StackPanel{Orientation=Orientation.Horizontal};
        split.Children.Add(toggleBtn);split.Children.Add(sep);split.Children.Add(pickBtn);
        micAnchor=new Border{CornerRadius=new CornerRadius(9),Background=Inset,BorderThickness=new Thickness(1),BorderBrush=mic?Mint:Edge,Effect=mic?ToolBloom:null,Child=split,Height=32,Margin=new Thickness(2,0,2,0)};
        row.Children.Add(micAnchor);
    }
    void MicMenu(){
        bool was=openMenu=="mic";CloseMenu();if(was)return;
        openMenu="mic";
        StopBarProbe();
        var items=new StackPanel{MinWidth=315};
        menu=new DelayMenu(this,CloseMenu);StyleWindow(menu,items);

        var header=new Grid{Margin=new Thickness(10,4,10,6)};
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        header.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var hTitle=new TextBlock{Text="Microphone",Foreground=Pale,FontSize=12,FontWeight=FontWeights.SemiBold};
        var hLive=new TextBlock{Text="Live level",Foreground=Muted,FontSize=11,VerticalAlignment=VerticalAlignment.Center};
        Grid.SetColumn(hTitle,0);Grid.SetColumn(hLive,1);
        header.Children.Add(hTitle);header.Children.Add(hLive);
        items.Children.Add(header);
        items.Children.Add(new Border{Background=Edge,Height=1,Margin=new Thickness(8,0,8,4)});

        List<MicDevice> mics=null;
        try{mics=AudioDevices.ListMics();}
        catch(Exception ex){ErrorNote(items,"Could not list microphones: "+ex.Message);}
        if(mics!=null&&mics.Count==0){
            var empty=Label("No active microphones found",Pale,13);
            empty.Margin=new Thickness(12,10,12,10);
            items.Children.Add(empty);
        }else if(mics!=null){
            var probes=new Dictionary<string,MicProbe>();
            var sharedPeaks=new Dictionary<string,float>();
            foreach(var d in mics){
                var p=new MicProbe(d.Id);
                probes[d.Id]=p;
                menuProbes.Add(p);
                sharedPeaks[d.Id]=0f;
            }
            // Sample each physical probe once per tick so Default + matching device share the same peak.
            meterUpdates.Add(()=>{
                foreach(var kv in probes)sharedPeaks[kv.Key]=kv.Value.Failed?0f:kv.Value.ConsumePeak();
            });
            MicDevice def=mics.Find(x=>x.IsDefault);
            if(def==null)items.Children.Add(Label("No default microphone set",Muted,13));
            else{
                bool matchesActive=!string.IsNullOrEmpty(micId) && mics.Exists(x=>x.Id==micId);
                string defSub=(!string.IsNullOrEmpty(micId) && !matchesActive)?"Unplugged · using "+def.Name:def.Name;
                MicMenuRowShared(items,"Default microphone",defSub,"",!matchesActive,probes[def.Id],()=>sharedPeaks[def.Id]);
            }
            items.Children.Add(new Border{Background=Edge,Height=1,Margin=new Thickness(8,4,8,4)});
            foreach(var d in mics){
                string devId=d.Id;
                MicMenuRowShared(items,d.Name,null,devId,micId==devId,probes[devId],()=>sharedPeaks[devId]);
            }
            meterTimer.Start();
        }
        double anchorLeft=micAnchor!=null?Left+micAnchor.TranslatePoint(new Point(0,0),this).X:Left;
        menu.OpenAt(anchorLeft,dpiScale);
    }
    void MicMenuRowShared(StackPanel parent,string title,string subtitle,string id,bool selected,MicProbe probe,Func<float> readPeak){
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(24)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});

        var check=new TextBlock{
            Text=selected?"\uE73E":"",Foreground=Mint,FontFamily=new FontFamily("Segoe MDL2 Assets"),
            FontSize=13,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center
        };
        Grid.SetColumn(check,0);grid.Children.Add(check);

        var textStack=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(2,0,10,0)};
        var titleBlock=new TextBlock{
            Text=title,Foreground=selected?Mint:Pale,FontSize=13.5,FontWeight=FontWeights.SemiBold,
            MaxWidth=215,TextTrimming=TextTrimming.CharacterEllipsis
        };
        textStack.Children.Add(titleBlock);
        if(!string.IsNullOrEmpty(subtitle)){
            textStack.Children.Add(new TextBlock{
                Text=subtitle,Foreground=Muted,FontSize=11,
                MaxWidth=215,TextTrimming=TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(textStack,1);grid.Children.Add(textStack);

        var meterHost=new Grid{Width=66,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,6,0)};
        var fill=new Border{Width=0,Height=7,CornerRadius=new CornerRadius(3.5),Background=Mint,HorizontalAlignment=HorizontalAlignment.Left};
        var track=new Border{Width=66,Height=7,CornerRadius=new CornerRadius(3.5),Background=Inset,Child=fill};
        var unavailable=new TextBlock{Text="Unavailable",Foreground=Coral,FontSize=10.5,HorizontalAlignment=HorizontalAlignment.Right,Visibility=Visibility.Collapsed};
        meterHost.Children.Add(track);meterHost.Children.Add(unavailable);
        Grid.SetColumn(meterHost,2);grid.Children.Add(meterHost);

        double level=0;
        meterUpdates.Add(()=>{
            if(probe.Failed){
                track.Visibility=Visibility.Collapsed;
                unavailable.ToolTip=probe.Error??"Unavailable";
                unavailable.Visibility=Visibility.Visible;
                return;
            }
            double raw=AudioDevices.ToMeterLevel(readPeak());
            level=Math.Max(raw,level*0.72);
            if(level<0.01)level=0;
            fill.Width=level*66.0;
            fill.Background=level>0.9?Coral:Mint;
        });

        var b=new Border{
            CornerRadius=new CornerRadius(9),Background=Brushes.Transparent,Child=grid,
            MinHeight=string.IsNullOrEmpty(subtitle)?36:44,Padding=new Thickness(4,4,4,4),
            Margin=new Thickness(2,1,2,1),Cursor=Cursors.Hand,
            ToolTip=string.IsNullOrEmpty(subtitle)?title:title+" ("+subtitle+")"
        };
        b.MouseEnter+=(s,e)=>b.Background=Inset;
        b.MouseLeave+=(s,e)=>b.Background=Brushes.Transparent;
        b.MouseLeftButtonUp+=(s,e)=>{
            e.Handled=true;
            micId=id;mic=true;
            SaveSettings();CloseMenu();Build();
        };
        parent.Children.Add(b);
    }
    void AddCustomDelayRow(StackPanel items,bool forSnap,int initial,Action<int> apply){
        bool isCustom=!forSnap && Array.IndexOf(new[]{0,1,3,5,10},delay)<0;
        string triggerText=isCustom?"Custom ("+delay+"s)":"Custom\u2026";
        int min=forSnap?1:0;
        string hint="Enter a custom delay ("+min+"-300s)";
        items.MinWidth=148;
        items.Children.Add(new Border{Height=1,Background=Edge,Margin=new Thickness(6,4,6,4)});
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,
            Visibility=Visibility.Collapsed,Margin=new Thickness(4,3,4,3)};
        var host=new FrameworkElementFactory(typeof(ScrollViewer),"PART_ContentHost");
        var box=new TextBox{
            Template=new ControlTemplate(typeof(TextBox)){VisualTree=host},
            Text=initial.ToString(),Width=40,Background=Brushes.Transparent,Foreground=Primary,
            BorderThickness=new Thickness(0),CaretBrush=Primary,FontSize=14,FontWeight=FontWeights.SemiBold,
            TextAlignment=TextAlignment.Center,FocusVisualStyle=null,AllowDrop=false,
            VerticalContentAlignment=VerticalAlignment.Center,MaxLength=3
        };
        var content=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        content.Children.Add(box);
        var unit=Label("sec",Muted,12);unit.Margin=new Thickness(2,0,0,0);
        content.Children.Add(unit);
        var field=new Border{Child=content,Background=Inset,BorderBrush=Edge,BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(8),Height=32,Padding=new Thickness(4,0,10,0),ToolTip=hint,Cursor=Cursors.IBeam};
        field.MouseLeftButtonDown+=(s,e)=>box.Focus();
        var go=new Border{Child=Label(forSnap?"Go":"Set",Dark,13),Background=Mint,CornerRadius=new CornerRadius(8),
            Height=32,Width=50,Margin=new Thickness(8,0,0,0),Cursor=Cursors.Hand,Focusable=true};
        ((TextBlock)go.Child).HorizontalAlignment=HorizontalAlignment.Center;
        go.MouseEnter+=(s,e)=>go.Effect=ToolBloom;
        go.MouseLeave+=(s,e)=>go.Effect=null;
        Func<string,bool> digits=text=>{
            foreach(char c in text)if(c<'0'||c>'9')return false;
            return text.Length>0;
        };
        Func<int> seconds=()=>{
            int value;
            return digits(box.Text)&&int.TryParse(box.Text,out value)&&value>=min&&value<=300?value:-1;
        };
        Action refresh=()=>field.BorderBrush=seconds()<0?Coral:box.IsKeyboardFocused?Sky:Edge;
        box.TextChanged+=(s,e)=>refresh();
        box.IsKeyboardFocusedChanged+=(s,e)=>refresh();
        Action submit=()=>{
            int value=seconds();
            if(value<0){box.Focus();box.SelectAll();return;}
            apply(value);
        };
        go.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;submit();};
        box.PreviewTextInput+=(s,e)=>e.Handled=!digits(e.Text);
        DataObject.AddPastingHandler(box,(s,e)=>{
            string text=e.DataObject.GetData(DataFormats.UnicodeText) as string;
            if(text==null||!digits(text)||box.Text.Length-box.SelectionLength+text.Length>3)e.CancelCommand();
            else e.FormatToApply=DataFormats.UnicodeText;
        });
        row.PreviewKeyDown+=(s,e)=>{
            if(e.Key==Key.Enter||(e.Key==Key.Space&&go.IsKeyboardFocused)){e.Handled=true;submit();}
            else if(e.Key==Key.Escape){e.Handled=true;CloseMenu();}
            else if(e.Key==Key.Space)e.Handled=true;
        };
        row.Children.Add(field);row.Children.Add(go);
        Border trigger=null;
        trigger=Button(isCustom?"\uE73E":"",triggerText,hint,()=>{
            trigger.Visibility=Visibility.Collapsed;
            row.Visibility=Visibility.Visible;
            Dispatcher.BeginInvoke(new Action(()=>{box.Focus();box.SelectAll();}),DispatcherPriority.Input);
        },null,isCustom?Mint:Pale,items);
        items.Children.Add(row);
    }
    void SnapDelayMenu(){
        bool was=openMenu=="snapDelay";CloseMenu();if(was)return;
        openMenu="snapDelay";
        var items=new StackPanel();menu=new DelayMenu(this,CloseMenu);StyleWindow(menu,items);
        foreach(int value in new[]{1,3,5,10}){
            string text=value==1?"1 second":value+" seconds";
            Button("",text,text,()=>StartSnapDelay(value),null,Pale,items);
        }
        AddCustomDelayRow(items,true,15,StartSnapDelay);
        menu.OpenAt(Left+ActualWidth-Halo-235,dpiScale);
    }
    void Options(){
        bool was=openMenu=="delay";CloseMenu();if(was)return;
        openMenu="delay";
        var items=new StackPanel();menu=new DelayMenu(this,CloseMenu);StyleWindow(menu,items);
        foreach(int value in new[]{0,1,3,5,10}){
            string text=value==0?"No delay":value==1?"1 second":value+" seconds";
            Button(value==delay?"\uE73E":"",text,text,()=>{delay=value;SaveSettings();CloseMenu();Build();},null,value==delay?Mint:Pale,items);
        }
        AddCustomDelayRow(items,false,delay>0?delay:15,v=>{delay=v;SaveSettings();CloseMenu();Build();});
        menu.OpenAt(Left+ActualWidth-Halo-235,dpiScale);
    }
    void SettingRow(StackPanel parent,string title,string tip,Func<bool> get,Action<bool> set){
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var text=Label(title,Pale);
        var knob=new Border{Width=14,Height=14,CornerRadius=new CornerRadius(7),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,0,3,0)};
        var track=new Border{Width=36,Height=20,CornerRadius=new CornerRadius(10),Child=knob,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(16,0,4,0)};
        Grid.SetColumn(text,0);Grid.SetColumn(track,1);
        grid.Children.Add(text);grid.Children.Add(track);
        Action sync=()=>{
            bool on=get();
            text.Foreground=on?Primary:Pale;
            track.Background=on?Mint:Edge;track.Effect=on?Bloom:null;
            knob.Background=on?Dark:Pale;
            knob.HorizontalAlignment=on?HorizontalAlignment.Right:HorizontalAlignment.Left;
        };
        sync();
        var b=new Border{CornerRadius=new CornerRadius(9),Background=Brushes.Transparent,Child=grid,Height=38,Padding=new Thickness(4,0,6,0),Margin=new Thickness(2,1,2,1),Cursor=Cursors.Hand,ToolTip=tip};
        b.MouseEnter+=(s,e)=>b.Background=Inset;
        b.MouseLeave+=(s,e)=>b.Background=Brushes.Transparent;
        b.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;set(!get());sync();};
        parent.Children.Add(b);
    }
    bool Pick(Forms.CommonDialog dialog){
        return Modal(()=>dialog.ShowDialog(this))==Forms.DialogResult.OK;
    }
    void ChooseFolder(SaveLocationKind kind){
        CloseMenu();
        if(kind==SaveLocationKind.Custom){
            using(var picker=new Forms.FolderBrowserDialog{Description="Save snaps and recordings in",SelectedPath=GetSaveFolder()}){
                if(!Pick(picker))return;
                customSaveFolder=picker.SelectedPath;
            }
        }
        saveLocationKind=kind;Recorder.Folder=GetSaveFolder();
        last=null;SaveSettings();
    }
    void ShortcutRow(StackPanel items){
        var line=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(6,2,6,2)};
        items.Children.Add(line);
        line.Children.Add(Label("Capture shortcut",Pale));
        var text=Label(ShortcutText,Mint,13);
        var pill=new Border{Background=Inset,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Height=32,
            Child=text,Cursor=Cursors.Hand,Margin=new Thickness(10,0,0,0)};
        line.Children.Add(pill);
        pill.MouseLeftButtonUp+=(s,e)=>{
            e.Handled=true;
            if(binding){binding=false;RestoreHotkey();text.Text=ShortcutText;return;}
            binding=true;
            UnregisterHotKey(hwnd,1);
            menu.Focusable=true;menu.Activate();Keyboard.Focus(menu);
            text.Text="Press keys…";
        };
        menu.PreviewKeyDown+=(s,e)=>{
            if(!binding)return;
            e.Handled=true;
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(key==Key.Escape){binding=false;RestoreHotkey();text.Text=ShortcutText;return;}
            if(key==Key.None||key==Key.DeadCharProcessed||key==Key.ImeProcessed||
               key==Key.LeftCtrl||key==Key.RightCtrl||key==Key.LeftShift||key==Key.RightShift||
               key==Key.LeftAlt||key==Key.RightAlt||key==Key.LWin||key==Key.RWin)return;
            uint mods=0;
            if(Keyboard.IsKeyDown(Key.LeftAlt)||Keyboard.IsKeyDown(Key.RightAlt))mods|=1;
            if(Keyboard.IsKeyDown(Key.LeftCtrl)||Keyboard.IsKeyDown(Key.RightCtrl))mods|=2;
            if(Keyboard.IsKeyDown(Key.LeftShift)||Keyboard.IsKeyDown(Key.RightShift))mods|=4;
            if(Keyboard.IsKeyDown(Key.LWin)||Keyboard.IsKeyDown(Key.RWin))mods|=8;
            uint vk=(uint)KeyInterop.VirtualKeyFromKey(key);
            if(vk==0||(mods==0&&(key<Key.F1||key>Key.F12)))return;
            binding=false;
            if(mods==6&&(vk==0x50||vk==0x44)){
                RestoreHotkey();
                Warn(FormatHotkey(mods,vk)+" is reserved for SnapJaw.");
            }else if(!RebindHotkey(mods,vk))Warn(FormatHotkey(mods,vk)+" is already in use.");
            text.Text=ShortcutText;
        };
    }
    async void CheckUpdatesSilently(){
        if(background!=BackgroundOperation.None||availableUpdateVersion!=null)return;
        int generation=manualUpdateChecks;
        string version;
        try{version=await Updater.CheckLatestVersionAsync(AppVersion);}
        catch(Exception){return;} // A failed automatic check can wait until tomorrow.
        // A manual check may have completed while the request was in flight.
        if(generation!=manualUpdateChecks||background!=BackgroundOperation.None||version==null)return;
        availableUpdateVersion=version;
        RefreshUpdateControls();
    }
    void RefreshUpdateControls(){
        bool available=availableUpdateVersion!=null;
        if(settingsGear!=null){
            settingsGear.ToolTip=available?"Settings ("+availableUpdateVersion+" available)":"Settings";
            updateDot.Visibility=available?Visibility.Visible:Visibility.Collapsed;
        }
        if(updateButton!=null){
            bool offer=available&&background!=BackgroundOperation.CheckingUpdate&&background!=BackgroundOperation.ApplyingUpdate;
            updateLabel.Text=offer?"Update to "+availableUpdateVersion:updateStatus;
            updateLabel.Foreground=offer?Dark:Mint;
            updateButton.Background=offer?Mint:Inset;
            updateButton.BorderBrush=offer?Mint:Edge;updateButton.BorderThickness=new Thickness(1);
            updateButton.Effect=offer?Bloom:null;
        }
    }
    void UpdateStatus(string message){
        updateStatus=message;
        RefreshUpdateControls();
    }
    async void CheckUpdates(){
        if(background==BackgroundOperation.InstallingFfmpeg)Notify("Wait for the FFmpeg install to finish before updating.");
        if(background!=BackgroundOperation.None)return;
        manualUpdateChecks++;
        background=BackgroundOperation.CheckingUpdate;UpdateStatus("Checking…");
        try{
            var progress=new Progress<BackgroundOperation>(next=>{background=next;availableUpdateVersion=null;UpdateStatus("Updating…");});
            var result=await Updater.CheckAndApplyAsync(AppVersion,Forms.Application.ExecutablePath,progress);
            availableUpdateVersion=null;
            UpdateStatus(result.Status);
            if(result.Shutdown)Application.Current.Shutdown();
        }catch(Exception e){UpdateStatus(e.Message);}
        finally{background=BackgroundOperation.None;RefreshUpdateControls();}
    }
    void HelpRow(Grid grid,int rowIndex,string keys,string desc){
        grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        var key=new Border{Background=Inset,CornerRadius=new CornerRadius(5),Padding=new Thickness(6,2,6,2),
            Margin=new Thickness(0,2,10,2),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center,
            Child=new TextBlock{Text=keys,Foreground=Mint,FontSize=11,FontWeight=FontWeights.SemiBold}};
        var text=new TextBlock{Text=desc,Foreground=Pale,FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,2,0,2)};
        Grid.SetRow(key,rowIndex);Grid.SetColumn(key,0);
        Grid.SetRow(text,rowIndex);Grid.SetColumn(text,1);
        grid.Children.Add(key);grid.Children.Add(text);
    }
    StackPanel BuildHelpBody(){
        var help=new StackPanel{MaxWidth=310,Margin=new Thickness(10,2,10,6)};
        var how=Label("How it works",Frost,12);how.Margin=new Thickness(2,2,2,4);
        help.Children.Add(how);
        var snapInfo=new TextBlock{Foreground=Pale,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,0,2,6)};
        snapInfo.Inlines.Add(new Run("Snap: "){Foreground=Primary,FontWeight=FontWeights.SemiBold});
        snapInfo.Inlines.Add("Drag to capture (auto-copies). Markup, click outside to dismiss, or use Delay to re-freeze after a countdown.");
        help.Children.Add(snapInfo);
        var recInfo=new TextBlock{Foreground=Pale,FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,0,2,6)};
        recInfo.Inlines.Add(new Run("Record: "){Foreground=Primary,FontWeight=FontWeights.SemiBold});
        recInfo.Inlines.Add("Drag a region, pick audio/FPS/countdown, then press Start.");
        help.Children.Add(recInfo);
        help.Children.Add(new Border{Background=Edge,Height=1,Margin=new Thickness(0,2,0,6)});
        var keysTitle=Label("Shortcuts",Frost,12);keysTitle.Margin=new Thickness(2,0,2,4);
        help.Children.Add(keysTitle);
        var grid=new Grid{Margin=new Thickness(2,0,2,2)};
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        HelpRow(grid,0,ShortcutText,"Open SnapJaw / Stop recording");
        HelpRow(grid,1,"Enter","Save Snap / Start recording");
        HelpRow(grid,2,"Ctrl + S","Save Snap as PNG");
        HelpRow(grid,3,"Ctrl + Z","Undo last stroke");
        HelpRow(grid,4,"Shift + Drag","Straight arrow, square, or circle");
        HelpRow(grid,5,"Ctrl + Shift + D","Toggle Draw while recording");
        HelpRow(grid,6,"Ctrl + Shift + P","Pause / Resume recording");
        HelpRow(grid,7,"Esc","Cancel / Close");
        help.Children.Add(grid);
        return help;
    }
    void Settings(){
        bool was=openMenu=="settings";CloseMenu();if(was)return;
        openMenu="settings";
        var items=new StackPanel{MinWidth=250};menu=new DelayMenu(this,CloseMenu);StyleWindow(menu,items);
        var tabs=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=2};
        var settingsBody=new StackPanel();
        var helpBody=BuildHelpBody();
        helpBody.Visibility=Visibility.Hidden;
        Border tabSettings=null,tabHelp=null;
        Action<bool> selectTab=showHelp=>{
            settingsBody.Visibility=showHelp?Visibility.Hidden:Visibility.Visible;
            helpBody.Visibility=showHelp?Visibility.Visible:Visibility.Hidden;
            tabSettings.Background=showHelp?Brushes.Transparent:Mint;
            tabSettings.Effect=showHelp?null:Bloom;
            ((TextBlock)((StackPanel)tabSettings.Child).Children[0]).Foreground=showHelp?Pale:Dark;
            tabHelp.Background=showHelp?Mint:Brushes.Transparent;
            tabHelp.Effect=showHelp?Bloom:null;
            ((TextBlock)((StackPanel)tabHelp.Child).Children[0]).Foreground=showHelp?Dark:Pale;
        };
        tabSettings=Button("","Settings","App settings",()=>selectTab(false),Mint,Dark,tabs);
        tabSettings.Height=28;tabSettings.CornerRadius=new CornerRadius(10);
        tabHelp=Button("","Help","How to use & shortcuts",()=>selectTab(true),Brushes.Transparent,Pale,tabs);
        tabHelp.Height=28;tabHelp.CornerRadius=new CornerRadius(10);
        items.Children.Add(new Border{Background=Inset,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(2),
            Margin=new Thickness(10,4,10,6),Child=tabs});
        items.Children.Add(new Border{Background=Edge,Height=1,Margin=new Thickness(8,0,8,4)});
        bool enabled;
        string error;
        if(!TryGetStartup(out enabled,out error))ErrorNote(settingsBody,"Could not read Windows startup: "+error);
        else SettingRow(settingsBody,"Start with Windows","Launch SnapJaw in the background when you sign in",GetStartup,SetStartup);
        SettingRow(settingsBody,"Show in system tray","Show the SnapJaw icon in the taskbar notification area",()=>showTray,on=>{showTray=on;if(tray!=null)tray.Visible=on;SaveSettings();});
        ShortcutRow(settingsBody);
        settingsBody.Children.Add(Label("Save folder",Mint,12));
        foreach(var kind in new[]{SaveLocationKind.Snaps,SaveLocationKind.Downloads,SaveLocationKind.Custom}){
            bool selected=kind==saveLocationKind;
            string title=kind==SaveLocationKind.Snaps?"Snaps folder":kind==SaveLocationKind.Downloads?"Downloads":"Custom folder…";
            string tip=kind==SaveLocationKind.Custom?customSaveFolder:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),kind.ToString());
            var item=Button(selected?"\uE73E":"",title,string.IsNullOrEmpty(tip)?title:tip,()=>ChooseFolder(kind),null,selected?Mint:Pale,settingsBody);
            item.HorizontalAlignment=HorizontalAlignment.Left;
            if(!selected)item.Margin=new Thickness(26,0,2,0);
        }
        settingsBody.Children.Add(new Border{Background=Edge,Height=1,Margin=new Thickness(8,4,8,4)});
        var updates=new StackPanel{Orientation=Orientation.Horizontal};
        updates.Children.Add(Label("Version "+AppVersion,Pale,12));
        var status=updateLabel=Label(updateStatus,Mint,13);
        status.MaxWidth=210;status.TextWrapping=TextWrapping.Wrap;
        var check=updateButton=new Border{CornerRadius=new CornerRadius(9),MinHeight=34,Child=status,Cursor=Cursors.Hand};
        RefreshUpdateControls();
        check.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;CheckUpdates();};
        updates.Children.Add(check);settingsBody.Children.Add(updates);
        // Both tabs share one cell so the popup always fits the larger one.
        var bodies=new Grid();
        bodies.Children.Add(settingsBody);bodies.Children.Add(helpBody);
        items.Children.Add(bodies);
        menu.OpenAt(Left+ActualWidth-Halo-360,dpiScale);
    }
    void ModePill(){
        var group=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var next in new[]{CaptureMode.Snap,CaptureMode.Record}){
            bool selected=next==mode,repeat=false;
            Border b;
            if(next==CaptureMode.Record&&selected&&state==AppState.Ready){
                // Start appears under the pointer that just chose Rec, so a double-click must not begin recording.
                b=Button("\uE768","Start","Start recording  ·  Enter",()=>{if(!repeat)Countdown();},RecordFill,RecordInk,group);
                b.PreviewMouseLeftButtonDown+=(s,e)=>repeat=e.ClickCount>1;
            }else b=Button("",next==CaptureMode.Record?"Rec":"Snap",next+" · "+ShortcutText,()=>SwitchMode(next),selected?Mint:null,selected?Dark:Pale,group);
            if(next==CaptureMode.Record)b.MinWidth=80; // fits Start
            b.Height=26;b.CornerRadius=new CornerRadius(8);
        }
        row.Children.Add(new Border{Background=Inset,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(2),
            VerticalAlignment=VerticalAlignment.Center,Child=group,Margin=new Thickness(0,0,5,0)});
    }
    void SetPen(Color color){
        penColor=color;
        if(sel!=null)sel.PenColor=color;
        if(liveInk!=null)liveInk.SetColor(color);
    }
    void SetTool(InkToolState next){
        tool=next;
        if(sel!=null)sel.Tool=next;
        if(liveInk!=null)liveInk.SetTool(next);
    }
    void StopErasing(){if(tool.Erasing)SetTool(tool.With(InkInteraction.Draw));}
    void TogglePicker(){
        bool was=picker!=null;
        CloseMenu();
        if(was)return;
        Color saved=customColor,previous=penColor;
        bool selected=customSelected;
        var previousTool=tool;
        if(!selected||tool.Erasing){
            customSelected=true;
            SetPen(customColor);StopErasing();Build();
        }
        var anchor=customRing;
        var dot=(Border)anchor.Child;
        var pop=new ColorPickerPopover(customColor,c=>{
            customColor=c;SetPen(c);
            dot.Background=new SolidColorBrush(c);
            ((TextBlock)dot.Child).Foreground=c.R+c.G+c.B>390?Dark:Primary;
        },()=>{
            customColor=saved;customSelected=selected;
            SetPen(previous);SetTool(previousTool);Build();
        });
        picker=pop;openMenu="color";
        pop.Closing+=(s,e)=>{if(picker==pop){picker=null;openMenu=null;}};
        pop.Deactivated+=(s,e)=>{
            if(picker!=pop)return;
            // Activation changes before the toolbar receives the matching button-up.
            if((Mouse.LeftButton==MouseButtonState.Pressed||Mouse.RightButton==MouseButtonState.Pressed)
                &&new Rect(anchor.RenderSize).Contains(Mouse.GetPosition(anchor)))dismissingPicker=true;
            CloseMenu();
        };
        pop.Open(this,anchor,dpiScale);
    }
    void Swatch(string name,Color color,bool custom=false){
        bool selected=!tool.Erasing&&customSelected==custom&&penColor==color;
        var dot=new Border{Background=new SolidColorBrush(color),Width=21,Height=21,CornerRadius=new CornerRadius(11),
            BorderThickness=new Thickness(1),BorderBrush=Muted};
        if(custom)dot.Child=new TextBlock{Text="+",Foreground=color.R+color.G+color.B>390?Dark:Primary,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.Bold};
        var ring=new Border{Width=31,Height=31,CornerRadius=new CornerRadius(16),BorderThickness=new Thickness(2),
            BorderBrush=selected?Sky:Brushes.Transparent,Background=Brushes.Transparent,Child=dot,
            Margin=new Thickness(2,0,2,0),Cursor=Cursors.Hand,ToolTip=custom?"Custom · Click again to choose a color":name};
        if(custom){
            customRing=ring;
            ring.MouseLeave+=(s,e)=>dismissingPicker=false;
            ring.MouseRightButtonUp+=(s,e)=>{
                e.Handled=true;
                if(dismissingPicker){dismissingPicker=false;return;}
                TogglePicker();
            };
        }
        ring.MouseLeftButtonUp+=(s,e)=>{
            e.Handled=true;
            if(custom&&dismissingPicker){dismissingPicker=false;return;}
            if(custom&&selected){TogglePicker();return;}
            CloseMenu();
            customSelected=custom;SetPen(custom?customColor:color);
            StopErasing();
            Build();
        };
        row.Children.Add(ring);
    }
    void ToggleEraser(){
        SetTool(tool.With(tool.Erasing?InkInteraction.Draw:InkInteraction.Erase));Build();
    }
    void SelectShape(InkShape shape){
        CloseMenu();
        SetTool(new InkToolState(InkInteraction.Draw,shape));
        Build();
    }
    static Canvas ShapeIcon(InkShape shape,Color color){
        Geometry data;
        switch(shape){
            case InkShape.Arrow:data=Geometry.Parse("M2,16 L16,2 M6,2 H16 V12");break;
            case InkShape.Box:data=new RectangleGeometry(new Rect(2,3,14,12));break;
            case InkShape.Circle:data=new EllipseGeometry(new Point(9,9),7,7);break;
            default:data=Geometry.Parse("M2,13 C5,13 5,3 8,3 S8,15 11,15 S14,6 16,6");break;
        }
        var icon=new Canvas{Width=18,Height=18,VerticalAlignment=VerticalAlignment.Center};
        // Give dark inks a narrow light rim against the menu surface.
        Action<Brush,double> stroke=(ink,width)=>icon.Children.Add(new System.Windows.Shapes.Path{
            Data=data,Stroke=ink,StrokeThickness=width,StrokeLineJoin=PenLineJoin.Round,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
        if(0.213*color.R+0.715*color.G+0.072*color.B<85)stroke(Muted,3.5);
        stroke(new SolidColorBrush(color),2);
        return icon;
    }
    void ShapesMenu(){
        bool was=openMenu=="shapes";CloseMenu();if(was)return;
        openMenu="shapes";
        var items=new StackPanel();menu=new DelayMenu(this,CloseMenu);StyleWindow(menu,items);
        foreach(InkShape shape in Enum.GetValues(typeof(InkShape))){
            bool selected=shape==tool.Shape;
            string title=shape==InkShape.Freehand?"Freehand (Pen)":shape.ToString();
            var item=Button("","",title,()=>SelectShape(shape),null,null,items);
            var line=new DockPanel{Margin=new Thickness(9,0,9,0)};
            line.Children.Add(ShapeIcon(shape,penColor));
            var check=Label("\uE73E",Mint,14);
            check.FontFamily=new FontFamily("Segoe MDL2 Assets");
            check.Visibility=selected?Visibility.Visible:Visibility.Hidden;
            check.Margin=new Thickness(0);
            DockPanel.SetDock(check,Dock.Right);line.Children.Add(check);
            var label=Label(title,selected?Mint:Pale);
            label.Margin=new Thickness(12,0,18,0);line.Children.Add(label);
            item.Child=line;
        }
        double x=Left+shapesButton.TranslatePoint(new Point(),this).X;
        menu.OpenAt(x,dpiScale);
    }
    void InkTools(){
        Swatch("Red",Color.FromRgb(255,69,84));Swatch("Blue",Color.FromRgb(59,130,246));
        Swatch("Black",Color.FromRgb(20,22,27));Swatch("Custom",customColor,true);
        bool armed=!tool.Erasing&&tool.Shape!=InkShape.Freehand;
        shapesButton=Button("",(tool.Shape==InkShape.Freehand?"Shapes":tool.Shape.ToString())+" \u25BE","Shapes · Hold Shift to constrain",ShapesMenu,
            null,armed?Mint:Pale);
        shapesButton.MinWidth=84; // fits "Shapes ▾"
        Button("\uE75C","","Erase lines",ToggleEraser,null,tool.Erasing?Mint:Pale);
        undoButton=Button("\uE7A7","",Choosing?"Undo · Ctrl+Z":"Undo",()=>{if(Choosing)UndoSnap();else liveInk.Undo();});
        clearButton=Button("\uE74D","","Clear",()=>{if(Choosing)sel.ClearStrokes();else liveInk.Clear();});
        RefreshInk();
    }
    void RefreshInk(){
        bool enabled=Choosing?sel!=null&&sel.HasStrokes:liveInk!=null&&liveInk.HasStrokes;
        foreach(var b in new[]{undoButton,clearButton})if(b!=null){b.IsEnabled=enabled;b.Opacity=enabled?1:0.4;}
    }
    void ToggleDraw(){
        if(liveInk==null||(state!=AppState.Live&&state!=AppState.Paused))return;
        SetTool(tool.With(tool.Active?InkInteraction.PassThrough:InkInteraction.Draw));Build();
    }
    void SnapOptions(){
        Button("pointer","","Show pointer"+(snapCursor?" on":" off"),ToggleSnapCursor,
            null,snapCursor?Mint:Pale);
        Button("\uE916","Delay  \u25BE","Delayed snap",SnapDelayMenu);
    }
    void RecordOptions(){
        Toggle(system?"\uE767":"\uE74F","System audio",system,()=>system=!system);
        MicControl();
        Toggle("pointer","Show pointer",cursor,()=>cursor=!cursor);
        Button("",fps+" fps","Switch frame rate",()=>{fps=90-fps;SaveSettings();Build();});
        Button("\uE916",(delay==0?"Off":delay+"s")+"  ▾","Countdown before recording",Options).MinWidth=88; // fits "Off  ▾" and "10s  ▾"
    }
    void ToggleSnapCursor(){
        snapCursor=!snapCursor;SaveSettings();
        if(sel!=null&&frozen!=null)sel.SetBackdrop(frozen.GetBitmapSource(snapCursor));
        Build();
        if(state==AppState.Ready&&mode==CaptureMode.Snap)CopySnapToClipboard();
    }
    void Build(){
        // A shortcut can rebuild the toolbar without deactivating the picker.
        if(picker!=null)CloseMenu();
        customRing=null;dismissingPicker=false;
        row.Children.Clear();
        settingsGear=updateDot=null;
        micAnchor=null;micBarFill=null;
        if(Choosing){
            ModePill();
            if(state==AppState.Selecting){
                if(mode==CaptureMode.Snap){
                    row.Children.Add(Label("SnapJaw",Mint,16));Divider();
                    row.Children.Add(Label("Drag to select an area",Primary));
                    Divider();SnapOptions();
                }else{
                    row.Children.Add(Label("Drag to select an area",Primary));
                    Divider();RecordOptions();
                }
                Divider();
            }else if(mode==CaptureMode.Snap){
                Button("\uE74E","Save","Save PNG · Enter / Ctrl+S",SaveSnap);
                dimensions=Label("",Pale,12);row.Children.Add(dimensions);Divider();
                InkTools();Divider();SnapOptions();Divider();
            }else{
                dimensions=Label("",Pale,12);row.Children.Add(dimensions);Divider();
                RecordOptions();
                Divider();
            }
            Button("folder","","Open save folder",Open);
            settingsGear=Button("\uE713","","Settings",Settings);
            var icon=settingsGear.Child;
            var overlay=new Grid();
            settingsGear.Child=overlay;
            overlay.Children.Add(icon);
            updateDot=new Border{Width=8,Height=8,CornerRadius=new CornerRadius(4),Background=AlertDot,Effect=AlertBloom,IsHitTestVisible=false,
                HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,4,2,0)};
            overlay.Children.Add(updateDot);
            RefreshUpdateControls();
            Button("\uE711","","Cancel  ·  Esc",Cancel);
        }else{
            time=Label("",Primary,15);row.Children.Add(time);
            // Fits the widest text of each state: "Snap in 10s", "Starting in 10s" or "Paused  00:00:00".
            if(state==AppState.Delay)time.MinWidth=mode==CaptureMode.Snap?78:98;
            else if(state==AppState.Live||state==AppState.Paused)time.MinWidth=116;
            if(state==AppState.Delay)Button("\uE711","Cancel","Cancel countdown",Cancel);
            if(state==AppState.Live||state==AppState.Paused){
                bool live=state==AppState.Live;
                Button(live?"\uE769":"\uE768",live?"Pause":"Resume","Ctrl + Shift + P",Pause,null,Mint).MinWidth=98; // fits Resume
                Button("\uE71A","Stop","Save  ·  "+ShortcutText,Stop,Coral,Dark);Divider();
                bool drawing=tool.Active;
                Button("\uE70F","Draw","Ctrl + Shift + D",ToggleDraw,null,drawing?Mint:Pale);
                InkTools();
            }
            UpdateTime();
        }
        Place();
        SyncBarProbe();
    }
    void UpdateBox(){
        if(sel==null || (!Choosing && state!=AppState.Paused))return;
        captureBox=sel.box;
        if(Choosing)state=captureBox.IsEmpty?AppState.Selecting:AppState.Ready;
        else UpdateRecordingGuide();
        if(sel.IsDragging){HideCopyToast();Hide();return;}
        if(Choosing){
            sel.SnapDrawMode=mode==CaptureMode.Snap&&!captureBox.IsEmpty;
        }
        Build();
        if(Choosing&&sel.SnapDrawMode)CopySnapToClipboard();
    }
    void Place(){
        var r=state==AppState.Delay&&mode==CaptureMode.Snap?R.Empty:captureBox;
        if(state==AppState.Ready)dimensions.Text=r.Width+" × "+r.Height;
        double k=dpiScale;
        var screen=(r.IsEmpty?Forms.Screen.FromPoint(Forms.Cursor.Position):Forms.Screen.FromRectangle(r)).WorkingArea;
        var size=FaceSize(this);
        double w=size.Width,h=size.Height;
        var anchor=state==AppState.Paused?AppState.Live:state;
        bool keep=placedState==anchor&&placedBox==r&&placedScreen==screen;
        double x=keep?placedX:(r.IsEmpty?screen.Left+screen.Width/2:r.Left+r.Width/2)/k-w/2;
        double left=Math.Max(screen.Left/k,Math.Min(x,screen.Right/k-w));
        bool protectCapture=!excluded&&(state==AppState.Live||state==AppState.Saving);
        double gap=protectCapture?Halo+1:12;
        double y=r.IsEmpty?screen.Top/k+40:r.Bottom/k+gap;
        if(y+h>screen.Bottom/k)y=r.Top/k-h-gap;
        if(y<screen.Top/k){
            y=screen.Bottom/k-h-12;
            if(state==AppState.Ready&&mode==CaptureMode.Record&&!excluded){
                var hint=Label(ShortcutText+" to stop",Mint,12);
                row.Children.Add(hint);
                w=FaceSize(this).Width;
                left=Math.Max(screen.Left/k,Math.Min(x,screen.Right/k-w));
            }
        }
        placedState=anchor;placedBox=r;placedScreen=screen;placedX=left;
        if(protectCapture&&r.IntersectsWith(new R((int)((left-Halo)*k),(int)((y-Halo)*k),(int)((w+2*Halo)*k),(int)((h+2*Halo)*k)))){Hide();return;}
        Left=left-Halo;Top=y-Halo;
        if(!IsVisible)Show();
        if(Choosing)RaiseBar();
        UpdateLayout();
    }
    void StartSnapDelay(int seconds){
        if(!Choosing||mode!=CaptureMode.Snap||(sel!=null&&sel.IsDragging))return;
        CloseMenu();HideCopyToast();CloseSelection();ReleaseFrozen();
        state=AppState.Delay;until=DateTime.UtcNow.AddSeconds(seconds);
        Hide();ShowActivated=false;
        Build();
    }
    void FinishSnapDelay(){
        if(state!=AppState.Delay||mode!=CaptureMode.Snap)return;
        Hide();
        try{DwmFlush();frozen=capture();}catch(Exception e){Fail(e);return;}
        ShowActivated=true;
        bool hasBox=!captureBox.IsEmpty;
        state=hasBox?AppState.Ready:AppState.Selecting;
        ShowSelection(hasBox?SelectionMode.Adjust:SelectionMode.Select);
        sel.SnapDrawMode=hasBox;
        sel.Activate();Build();
        if(hasBox)CopySnapToClipboard();
    }
    void Countdown(){
        if(state!=AppState.Ready||mode!=CaptureMode.Record||sel.IsDragging)return;
        if(background==BackgroundOperation.CheckingUpdate||background==BackgroundOperation.ApplyingUpdate){Notify("Wait for the update check to finish before recording.");return;}
        if(!EnsureFfmpeg())return;
        CloseMenu();StopBarProbe();state=AppState.Delay;CloseSelection();until=DateTime.UtcNow.AddSeconds(delay);Build();Activate();
    }
    void ConfirmSelection(){
        if(InputBlocked)return;
        if(state==AppState.Paused)ResumeSegment();
        else if(Choosing){if(mode==CaptureMode.Snap)SaveSnap();else Countdown();}
    }
    void UpdateTime(){
        if(state==AppState.Delay&&mode==CaptureMode.Snap)time.Text="Snap in "+Math.Max(1,Math.Ceiling((until-DateTime.UtcNow).TotalSeconds))+"s";
        else if(state==AppState.Delay&&delay==0)time.Text="Starting…";else if(state==AppState.Delay)time.Text="Starting in "+Math.Max(1,Math.Ceiling((until-DateTime.UtcNow).TotalSeconds))+"s";
        else if(state==AppState.Live||state==AppState.Paused)time.Text=(state==AppState.Live?"●  ":"Paused  ")+rec.Elapsed.ToString(@"hh\:mm\:ss");
        else if(state==AppState.Saving)time.Text="Saving…";
    }
    void Tick(){
        if(state==AppState.Delay&&DateTime.UtcNow>=until){
            if(mode==CaptureMode.Snap)FinishSnapDelay();
            else StartSession();
            return;
        }
        if(state==AppState.Live&&rec.Exited){Stop();return;}
        if(state==AppState.Live||state==AppState.Delay)UpdateTime();
    }
    void StartSession(){
        if(state!=AppState.Delay)return;
        try{
            rec=new Recorder();
            liveInk=new LiveInkOverlay{inkChanged=RefreshInk};
            liveInk.SetColor(penColor);
            // Clicks go to the recorded app until the user picks a tool.
            SetTool(tool.With(InkInteraction.PassThrough));
            liveInk.SetBox(captureBox,dpiScale);
            // Keep the toolbar above the drawing surface even for full-screen recordings.
            Hide();liveInk.Show();
            grip=new RecordingGrip(BeginMove,PreviewMove,box=>{if(move!=null)move.Drop.TrySetResult(box);});
            outline=new RecordingOutline(captureBox);
            outline.Show();
            grip.MoveTo(captureBox);
            StartSegment();
        }catch(Exception e){Fail(e);}
    }
    void ResumeSegment(){
        if(state!=AppState.Paused)return;
        try{
            CloseSelection();
            StartSegment();
        }catch(Exception e){Fail(e);}
    }
    void StartSegment(){
        state=AppState.Live;
        Build();
        string tip="SnapJaw · Recording · "+ShortcutText+" to stop";
        tray.Text=tip.Length<=63?tip:"Recording · "+ShortcutText;
        pendingProbeDisposals.RemoveAll(t=>t.IsCompleted);
        if(pendingProbeDisposals.Count>0)Task.WaitAll(pendingProbeDisposals.ToArray(),500);
        rec.Start(captureBox,fps,cursor,system,mic,micId);
        if(rec.StartWarning!=null)Warn(rec.StartWarning);
    }
    async void Pause(){
        if(state==AppState.Moving){move.TogglePause();return;}
        if(state==AppState.Paused){ResumeSegment();return;}
        if(state!=AppState.Live)return;
        state=AppState.Pausing;
        try{await Task.Run(()=>rec.End());ShowPaused();}catch(Exception e){Fail(e);}
    }
    async void Stop(){
        if(state==AppState.Moving){
            move.RequestStop();
            grip.FinishDrag();
            return;
        }
        bool live=state==AppState.Live;
        if(!live&&state!=AppState.Paused)return;
        CloseSelection();
        CloseOutline();
        state=AppState.Saving;if(IsVisible){Build();row.IsEnabled=false;}
        try{
            last=await Task.Run(()=>{if(live)rec.End();return rec.Save();});
            string warning=rec.CleanupWarning;
            Reset();
            if(warning!=null)Warn(warning);
            else Notify("Saved to "+Path.GetFileName(Recorder.Folder)+". Click to show the MP4.");
        }catch(Exception e){Fail(e);}
    }
    void ShowPaused(){
        state=AppState.Paused;
        tray.Text="SnapJaw · Paused";
        ShowSelection(SelectionMode.PausedHandles);
        Build();
    }
    void UpdateRecordingGuide(){
        liveInk.SetBox(captureBox,dpiScale);
        outline.SetBox(captureBox);
        grip.MoveTo(captureBox);
    }
    bool BeginMove(){
        if(state!=AppState.Live&&state!=AppState.Paused)return false;
        CloseMenu();
        move=new MoveSession(captureBox,state==AppState.Live);
        state=AppState.Moving;
        Hide();
        FinishMove(move);
        return true;
    }
    void PreviewMove(R box){
        move.Target=box;
        if(move.Phase==MovePhase.Previewing)SetCapturePosition(box);
    }
    void SetCapturePosition(R box){
        if(captureBox==box)return;
        captureBox=box;
        if(sel!=null)sel.SetMode(SelectionMode.PausedHandles,box);
        UpdateRecordingGuide();
    }
    async void FinishMove(MoveSession session){
        try{
            // End desktop capture before the moving guide can cross the old frame.
            if(session.Phase==MovePhase.StoppingSegment)await Task.Run(()=>rec.End());
            session.BeginPreview();
            SetCapturePosition(session.Target);
            SetCapturePosition(await session.Drop.Task);
            move=null;
            state=AppState.Paused;
            if(session.AfterMove==PostMoveAction.Stop)Stop();
            else if(session.AfterMove==PostMoveAction.Resume)ResumeSegment();
            else ShowPaused();
        }catch(Exception e){Fail(e);}
    }
    void CloseOutline(){
        if(liveInk!=null){liveInk.inkChanged=null;liveInk.Close();liveInk=null;}
        if(grip!=null){grip.Dispose();grip=null;}
        if(outline!=null){outline.Dispose();outline=null;}
    }
    void Reset(){
        ShowActivated=true;
        CloseMenu();
        StopBarProbe();
        CloseOutline();
        CloseSelection();
        SetTool(tool.With(InkInteraction.Draw));
        ReleaseFrozen();
        move=null;rec=null;captureBox=R.Empty;
        row.IsEnabled=true;UpdateTray();state=placedState=AppState.Idle;
        Hide();
    }
    void Fail(Exception e){
        string message=e.Message+(rec==null?"":"\n\nSession folder\n"+rec.dir);
        Reset();Modal(()=>MessageBox.Show(message,"SnapJaw",MessageBoxButton.OK,MessageBoxImage.Warning));
    }
}
