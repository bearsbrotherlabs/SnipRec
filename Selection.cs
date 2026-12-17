using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using R=System.Drawing.Rectangle;
using Forms=System.Windows.Forms;

enum SelectionMode { Select, Adjust, PausedHandles }
[Flags] enum ResizeEdges { None=0, Left=1, Right=2, Top=4, Bottom=8 }
enum DragKind { Create, Move, Resize, Draw, Erase }
class SelectionDrag {
    public Point Anchor;
    public R Original;
    public DragKind Kind;
    public ResizeEdges Edges;
    public bool ThresholdCrossed,ErasedAny;
}

class Selection : Window {
    public R box;
    public Action changed, cancel, record, dismiss;
    public double scale;
    public bool SnapDrawMode,EraserMode;
    public InkShape PenShape {get;set;}
    public Color PenColor=Color.FromRgb(255,69,84);
    public Action inkChanged;
    BitmapSource backdrop;
    readonly List<InkStroke> strokes=new List<InkStroke>();
    public void SetBackdrop(BitmapSource image){backdrop=image;InvalidateVisual();}
    public bool HasStrokes {get{return strokes.Count!=0;}}
    public IList<InkStroke> GetStrokes(){return strokes.AsReadOnly();}
    void InkChanged(){InvalidateVisual();if(inkChanged!=null)inkChanged();}
    public void UndoStroke(){if(HasStrokes&&!IsDragging){strokes.RemoveAt(strokes.Count-1);InkChanged();}}
    public void ClearStrokes(){if(HasStrokes&&!IsDragging){strokes.Clear();InkChanged();}}
    SelectionMode mode;
    SelectionDrag drag;
    public bool IsDragging {get{return drag!=null;}}
    public Selection(){
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;
        Background=Brushes.Transparent;ShowInTaskbar=false;Topmost=true;
        var v=Forms.SystemInformation.VirtualScreen;
        using(var g=System.Drawing.Graphics.FromHwnd(IntPtr.Zero))scale=g.DpiX/96;
        Left=v.X/scale;Top=v.Y/scale;Width=v.Width/scale;Height=v.Height/scale;
        Cursor=Cursors.Cross;
        KeyDown+=(s,e)=>{if(e.Key==Key.Escape)cancel();if(e.Key==Key.Enter&&mode!=SelectionMode.Select)record();};
        MouseRightButtonDown+=(s,e)=>cancel();
    }
    Rect Local {get{return new Rect(box.X/scale-Left,box.Y/scale-Top,box.Width/scale,box.Height/scale);}}
    public void SetMode(SelectionMode next,R currentBox){
        if(drag!=null){drag=null;ReleaseMouseCapture();}
        mode=next;
        box=next==SelectionMode.Select?R.Empty:currentBox;
        InvalidateVisual();
        if(!IsVisible){ShowActivated=next!=SelectionMode.PausedHandles;Show();}
    }
    protected override void OnRender(DrawingContext d){
        base.OnRender(d);
        Rect b=Local;
        if(mode!=SelectionMode.PausedHandles){
            if(backdrop!=null)d.DrawImage(backdrop,new Rect(RenderSize));
            var area=new RectangleGeometry(new Rect(RenderSize));
            d.DrawGeometry(new SolidColorBrush(Color.FromArgb(118,5,10,19)),null,
                mode==SelectionMode.Select?(Geometry)area:new CombinedGeometry(GeometryCombineMode.Exclude,area,new RectangleGeometry(b)));
            if(mode==SelectionMode.Adjust)d.DrawRectangle(new SolidColorBrush(Color.FromArgb(1,0,0,0)),new Pen(Bar.Mint,2),b);
        }
        if(mode==SelectionMode.Select)return;
        if(HasStrokes){
            d.PushClip(new RectangleGeometry(b));
            foreach(var stroke in strokes)stroke.Draw(d,scale,Left,Top);
            d.Pop();
        }
        for(int x=0;x<=2;x++)for(int y=0;y<=2;y++)if(x!=1||y!=1)
            d.DrawRoundedRectangle(Brushes.White,new Pen(Bar.Dark,1),new Rect(b.Left+b.Width*x/2-4,b.Top+b.Height*y/2-4,8,8),2,2);
    }
    DragKind Hit(Point p,out ResizeEdges edges){
        edges=ResizeEdges.None;
        var b=Local;b.Inflate(9,9);
        if(mode==SelectionMode.Select||!b.Contains(p))return DragKind.Create;
        b=Local;
        edges=(Math.Abs(p.X-b.Left)<9?ResizeEdges.Left:Math.Abs(p.X-b.Right)<9?ResizeEdges.Right:ResizeEdges.None)|
              (Math.Abs(p.Y-b.Top)<9?ResizeEdges.Top:Math.Abs(p.Y-b.Bottom)<9?ResizeEdges.Bottom:ResizeEdges.None);
        if(edges!=ResizeEdges.None)return DragKind.Resize;
        if(!b.Contains(p))return DragKind.Create;
        return SnapDrawMode&&mode==SelectionMode.Adjust?(EraserMode?DragKind.Erase:DragKind.Draw):DragKind.Move;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){
        BeginDrag(e.GetPosition(this));
    }
    void BeginDrag(Point p){
        var pending=CreateDrag(p);
        if(pending!=null && CaptureMouse())StartDrag(pending);
    }
    internal void StartDrag(SelectionDrag pending){
        drag=pending;
        if(drag.Kind==DragKind.Draw){
            strokes.Add(new InkStroke{Color=PenColor,Shape=PenShape});
            Append(drag.Anchor);
        }else if(drag.Kind==DragKind.Erase)EraseAt(drag.Anchor);
    }
    void EraseAt(Point p){
        var pt=new Point((p.X+Left)*scale,(p.Y+Top)*scale);
        if(strokes.RemoveAll(s=>s.HitTest(pt,10.0*scale))>0){
            drag.ErasedAny=true;
            InvalidateVisual();
        }
    }
    void Append(Point p){
        strokes[strokes.Count-1].Add(new Point((p.X+Left)*scale,(p.Y+Top)*scale),(Keyboard.Modifiers&ModifierKeys.Shift)!=0);
        InvalidateVisual();
    }
    internal SelectionDrag CreateDrag(Point p){
        ResizeEdges edges;
        var kind=Hit(p,out edges);
        if(mode==SelectionMode.PausedHandles && kind!=DragKind.Resize)return null;
        return new SelectionDrag{Anchor=p,Original=box,Kind=kind,Edges=edges};
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){
        if(drag!=null && drag.Kind==DragKind.Draw)Append(e.GetPosition(this));
        if(drag!=null && drag.Kind==DragKind.Erase)EraseAt(e.GetPosition(this));
        if(drag!=null)ReleaseMouseCapture();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e){
        var finished=drag;
        drag=null;
        base.OnLostMouseCapture(e);
        if(finished==null)return;
        if(finished.Kind==DragKind.Draw){
            int last=strokes.Count-1;
            if(strokes[last].TinyShape){strokes.RemoveAt(last);InvalidateVisual();}
            else InkChanged();
        }
        else if(finished.Kind==DragKind.Erase){
            if(finished.ErasedAny)InkChanged();
        }else if(finished.Kind==DragKind.Create&&!finished.ThresholdCrossed&&SnapDrawMode&&dismiss!=null){
            // A plain click outside a finished snap means "done": keep the copied ink and leave.
            dismiss();
        }else changed();
    }
    protected override void OnMouseMove(MouseEventArgs e){
        UpdateDrag(e.GetPosition(this));
    }
    void UpdateDrag(Point p){
        if(drag==null){
            ResizeEdges edges;
            var kind=Hit(p,out edges);
            if(kind==DragKind.Create||kind==DragKind.Erase)Cursor=Cursors.Cross;
            else if(kind==DragKind.Draw)Cursor=PenShape==InkShape.Freehand?Cursors.Pen:Cursors.Cross;
            else if(kind==DragKind.Move)Cursor=Cursors.SizeAll;
            else switch(edges){
                case ResizeEdges.Left:case ResizeEdges.Right:Cursor=Cursors.SizeWE;break;
                case ResizeEdges.Top:case ResizeEdges.Bottom:Cursor=Cursors.SizeNS;break;
                case ResizeEdges.Left|ResizeEdges.Top:
                case ResizeEdges.Right|ResizeEdges.Bottom:Cursor=Cursors.SizeNWSE;break;
                default:Cursor=Cursors.SizeNESW;break;
            }
            return;
        }
        if(drag.Kind==DragKind.Erase){EraseAt(p);return;}
        if(drag.Kind==DragKind.Draw){Append(p);return;}
        var anchor=drag.Anchor;
        var original=drag.Original;
        if(!drag.ThresholdCrossed && Math.Abs(p.X-anchor.X)<SystemParameters.MinimumHorizontalDragDistance &&
           Math.Abs(p.Y-anchor.Y)<SystemParameters.MinimumVerticalDragDistance)return;
        drag.ThresholdCrossed=true;
        R v=Forms.SystemInformation.VirtualScreen;
        int x=Math.Max(v.Left,Math.Min(v.Right,(int)Math.Round((p.X+Left)*scale)));
        int y=Math.Max(v.Top,Math.Min(v.Bottom,(int)Math.Round((p.Y+Top)*scale)));
        int ax=(int)Math.Round((anchor.X+Left)*scale),ay=(int)Math.Round((anchor.Y+Top)*scale);
        if(drag.Kind==DragKind.Move){
            box.X=Math.Max(v.Left,Math.Min(v.Right-box.Width,original.X+x-ax));
            box.Y=Math.Max(v.Top,Math.Min(v.Bottom-box.Height,original.Y+y-ay));
        }else{
            bool create=drag.Kind==DragKind.Create;
            int l=create?ax:(drag.Edges&ResizeEdges.Left)!=0?x:original.Left,r=create||(drag.Edges&ResizeEdges.Right)!=0?x:original.Right;
            int t=create?ay:(drag.Edges&ResizeEdges.Top)!=0?y:original.Top,b=create||(drag.Edges&ResizeEdges.Bottom)!=0?y:original.Bottom;
            int w=Math.Abs(l-r)&~1,h=Math.Abs(t-b)&~1;
            box=w<16||h<16?original:new R(Math.Min(l,r),Math.Min(t,b),w,h);
            // Only a real new crop discards ink; a slip or tiny drag keeps it.
            if(create&&box!=original&&HasStrokes)strokes.Clear();
        }
        if(mode!=SelectionMode.PausedHandles)mode=box.IsEmpty?SelectionMode.Select:SelectionMode.Adjust;
        InvalidateVisual();changed();
    }
}

class RecordingOutline : Forms.Form {
    const int BorderWidth=2;

    public RecordingOutline(R box){
        AutoScaleMode=Forms.AutoScaleMode.None;
        FormBorderStyle=Forms.FormBorderStyle.None;
        ShowInTaskbar=false;
        TopMost=true;
        StartPosition=Forms.FormStartPosition.Manual;
        BackColor=System.Drawing.Color.FromArgb(104,230,195);
        SetBox(box);
    }

    public void SetBox(R box){
        // Put every visible pixel outside FFmpeg's capture rectangle.
        var outer=box;
        outer.Inflate(BorderWidth,BorderWidth);
        if(Region!=null&&Size==outer.Size){Location=outer.Location;return;}
        Bounds=outer;
        var ring=new System.Drawing.Region(new R(0,0,outer.Width,outer.Height));
        ring.Exclude(new R(BorderWidth,BorderWidth,box.Width,box.Height));
        Region=ring;
    }

    protected override bool ShowWithoutActivation {get{return true;}}

    protected override Forms.CreateParams CreateParams {
        get {
            const int transparent=0x20,toolWindow=0x80,noActivate=0x08000000;
            var parameters=base.CreateParams;
            parameters.ExStyle|=transparent|toolWindow|noActivate;
            return parameters;
        }
    }
}

enum GripState { Idle, PendingThreshold, Dragging }
class RecordingGrip : Forms.Form {
    const int GripWidth=34,GripHeight=16,Gap=2;
    readonly Forms.Timer dragTimer=new Forms.Timer{Interval=15};
    readonly Func<bool> beginDrag;
    readonly Action<R> move,drop;
    System.Drawing.Point anchor;
    R currentBox,dragBox;
    GripState state;
    void SetGripState(GripState next){
        state=next;
        if(next==GripState.Idle)dragTimer.Stop();
        else dragTimer.Start();
    }

    public RecordingGrip(Func<bool> beginDrag,Action<R> move,Action<R> drop){
        this.beginDrag=beginDrag;this.move=move;this.drop=drop;
        AutoScaleMode=Forms.AutoScaleMode.None;
        FormBorderStyle=Forms.FormBorderStyle.None;
        ShowInTaskbar=false;
        TopMost=true;
        StartPosition=Forms.FormStartPosition.Manual;
        Size=new System.Drawing.Size(GripWidth,GripHeight);
        BackColor=System.Drawing.Color.FromArgb(104,230,195);
        Cursor=Forms.Cursors.SizeAll;

        using(var pill=new System.Drawing.Drawing2D.GraphicsPath()){
            pill.AddArc(0,0,GripHeight,GripHeight,90,180);
            pill.AddArc(GripWidth-GripHeight,0,GripHeight,GripHeight,270,180);
            pill.CloseFigure();
            Region=new System.Drawing.Region(pill);
        }
        dragTimer.Tick+=(s,e)=>TrackDrag();
    }

    protected override bool ShowWithoutActivation {get{return true;}}

    protected override Forms.CreateParams CreateParams {
        get {
            const int toolWindow=0x80,noActivate=0x08000000;
            var parameters=base.CreateParams;
            parameters.ExStyle|=toolWindow|noActivate;
            return parameters;
        }
    }

    public void MoveTo(R box){
        currentBox=box;
        var screen=Forms.Screen.FromRectangle(box).Bounds;
        int x=Math.Max(screen.Left,Math.Min(screen.Right-GripWidth,box.Left+(box.Width-GripWidth)/2));
        int y=Math.Max(screen.Top,Math.Min(screen.Bottom-GripHeight,box.Top+(box.Height-GripHeight)/2));
        var positions=new[]{
            new R(x,box.Top-Gap-GripHeight,GripWidth,GripHeight),
            new R(x,box.Bottom+Gap,GripWidth,GripHeight),
            new R(box.Left-Gap-GripWidth,y,GripWidth,GripHeight),
            new R(box.Right+Gap,y,GripWidth,GripHeight)
        };
        foreach(var bounds in positions){
            if(!screen.Contains(bounds))continue;
            Location=bounds.Location;
            if(!Visible)Show();
            return;
        }
        Hide();
    }

    protected override void OnPaint(Forms.PaintEventArgs e){
        base.OnPaint(e);
        e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        for(int x=9;x<=21;x+=6)e.Graphics.FillEllipse(System.Drawing.Brushes.DarkSlateGray,x,6,4,4);
    }

    protected override void OnMouseDown(Forms.MouseEventArgs e){
        base.OnMouseDown(e);
        if(e.Button!=Forms.MouseButtons.Left||state!=GripState.Idle)return;
        anchor=Forms.Cursor.Position;
        dragBox=currentBox;
        SetGripState(GripState.PendingThreshold);
    }

    R Target(System.Drawing.Point point){
        var bounds=Forms.SystemInformation.VirtualScreen;
        var box=dragBox;
        box.X=Math.Max(bounds.Left,Math.Min(bounds.Right-box.Width,box.X+point.X-anchor.X));
        box.Y=Math.Max(bounds.Top,Math.Min(bounds.Bottom-box.Height,box.Y+point.Y-anchor.Y));
        return box;
    }

    void TrackDrag(){
        if((MouseButtons&Forms.MouseButtons.Left)==0){FinishDrag();return;}
        var point=Forms.Cursor.Position;
        TrackPoint(point);
    }
    void TrackPoint(System.Drawing.Point point){
        if(state==GripState.Idle)return;
        if(state==GripState.PendingThreshold){
            var threshold=Forms.SystemInformation.DragSize;
            if(Math.Abs(point.X-anchor.X)<threshold.Width&&Math.Abs(point.Y-anchor.Y)<threshold.Height)return;
            SetGripState(beginDrag()?GripState.Dragging:GripState.Idle);
            if(state==GripState.Idle)return;
        }
        move(Target(point));
    }

    public void FinishDrag(){
        var previous=state;
        SetGripState(GripState.Idle);
        if(previous!=GripState.Dragging)return;
        drop(Target(Forms.Cursor.Position));
    }

    protected override void Dispose(bool disposing){
        if(disposing)dragTimer.Dispose();
        base.Dispose(disposing);
    }
}
