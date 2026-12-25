using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Runtime.InteropServices;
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

// One independently repainted part of the selection. Mouse input goes to the window underneath.
class SelectionLayer : FrameworkElement {
    readonly Action<DrawingContext> draw;
    public SelectionLayer(Action<DrawingContext> draw){this.draw=draw;IsHitTestVisible=false;}
    protected override void OnRender(DrawingContext d){draw(d);}
}

class Selection : Window {
    internal bool Excluded;
    public R box;
    public Action changed, cancel, record, dismiss;
    public double scale;
    public bool SnapDrawMode;
    public InkToolState Tool;
    public Color PenColor=Color.FromRgb(255,69,84);
    public Action inkChanged;
    BitmapSource backdrop;
    readonly List<InkStroke> strokes=new List<InkStroke>();
    public void SetBackdrop(BitmapSource image){backdrop=image;RedrawAll();}
    public bool HasStrokes {get{return strokes.Count!=0;}}
    public IList<InkStroke> GetStrokes(){return strokes.AsReadOnly();}
    void InkChanged(){boxLayer.InvalidateVisual();if(inkChanged!=null)inkChanged();}
    public void UndoStroke(){if(HasStrokes&&!IsDragging){strokes.RemoveAt(strokes.Count-1);InkChanged();}}
    public void ClearStrokes(){if(HasStrokes&&!IsDragging){strokes.Clear();InkChanged();}}
    SelectionMode mode;
    SelectionDrag drag;
    public bool IsDragging {get{return drag!=null;}}
    static readonly Brush Shade=Bar.Paint("7606080C"),HitFill=Bar.Paint("01000000");
    // The base stays untouched while a snap box moves; only the box layer and frame repaint.
    readonly SelectionLayer baseLayer,boxLayer;
    void RedrawAll(){baseLayer.InvalidateVisual();boxLayer.InvalidateVisual();}
    readonly Canvas adornments=new Canvas{IsHitTestVisible=false};
    readonly System.Windows.Shapes.Rectangle frame=new System.Windows.Shapes.Rectangle{
        StrokeThickness=2,Stroke=Bar.Mint,RadiusX=12,RadiusY=12};
    static readonly DoubleCollection Dashes=new DoubleCollection{3,2};
    readonly Border[] handles=new Border[8];
    void UpdateFrame(){
        adornments.Visibility=mode==SelectionMode.Select?Visibility.Hidden:Visibility.Visible;
        if(mode==SelectionMode.Select)return;
        Rect b=Local;
        // Redone on every move, glows halve the frame rate and hundreds of dashes drop frames on large boxes.
        bool idle=drag==null;
        frame.Effect=idle?Bar.FrameBloom:null;
        frame.StrokeDashArray=idle?Dashes:null;
        foreach(var handle in handles)handle.Effect=idle?Bar.Bloom:null;
        frame.Visibility=mode==SelectionMode.Adjust?Visibility.Visible:Visibility.Hidden;
        Canvas.SetLeft(frame,b.Left-1);Canvas.SetTop(frame,b.Top-1);
        frame.Width=b.Width+2;frame.Height=b.Height+2;
        int i=0;
        for(int x=0;x<=2;x++)for(int y=0;y<=2;y++)if(x!=1||y!=1){
            Canvas.SetLeft(handles[i],b.Left+b.Width*x/2-5);
            Canvas.SetTop(handles[i++],b.Top+b.Height*y/2-5);
        }
    }
    // Opaque windows skip the slow layered-window path but need a backdrop covering the desktop.
    public Selection(bool opaque){
        baseLayer=new SelectionLayer(DrawBase);boxLayer=new SelectionLayer(DrawBox);
        var layers=new Grid();
        layers.Children.Add(baseLayer);layers.Children.Add(boxLayer);layers.Children.Add(adornments);
        Content=layers;
        adornments.Children.Add(frame);
        for(int i=0;i<handles.Length;i++){
            handles[i]=new Border{Width=10,Height=10,CornerRadius=new CornerRadius(5),Background=Bar.Mint};
            adornments.Children.Add(handles[i]);
        }
        UpdateFrame();
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=!opaque;
        if(!opaque)SourceInitialized+=(s,e)=>Excluded=Bar.ExcludeFromCapture(new WindowInteropHelper(this).Handle);
        Background=opaque?Brushes.Black:Brushes.Transparent;ShowInTaskbar=false;Topmost=true;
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
        UpdateFrame();RedrawAll();
        if(!IsVisible){ShowActivated=next!=SelectionMode.PausedHandles;Show();}
    }
    void DrawBase(DrawingContext d){
        if(mode==SelectionMode.PausedHandles)return;
        var full=new Rect(baseLayer.RenderSize);
        if(backdrop!=null){
            // Independent of the box: DrawBox paints the unshaded crop on top.
            d.DrawImage(backdrop,full);
            d.DrawRectangle(Shade,null,full);
            return;
        }
        var area=new RectangleGeometry(full);
        if(mode==SelectionMode.Select){d.DrawGeometry(Shade,null,area);return;}
        var hole=Local;
        d.DrawGeometry(Shade,null,new CombinedGeometry(GeometryCombineMode.Exclude,area,new RectangleGeometry(hole)));
        d.DrawRectangle(HitFill,null,hole);
    }
    void DrawBox(DrawingContext d){
        if(mode==SelectionMode.Select||(backdrop==null&&!HasStrokes))return;
        d.PushClip(new RectangleGeometry(Local));
        if(backdrop!=null)d.DrawImage(backdrop,new Rect(boxLayer.RenderSize));
        foreach(var stroke in strokes)stroke.Draw(d,scale,Left,Top);
        d.Pop();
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
        return SnapDrawMode&&mode==SelectionMode.Adjust?(Tool.Erasing?DragKind.Erase:DragKind.Draw):DragKind.Move;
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
            strokes.Add(new InkStroke{Color=PenColor,Shape=Tool.Shape});
            Append(drag.Anchor);
        }else if(drag.Kind==DragKind.Erase)EraseAt(drag.Anchor);
    }
    void EraseAt(Point p){
        var pt=new Point((p.X+Left)*scale,(p.Y+Top)*scale);
        if(strokes.RemoveAll(s=>s.HitTest(pt,10.0*scale))>0){
            drag.ErasedAny=true;
            boxLayer.InvalidateVisual();
        }
    }
    void Append(Point p){
        strokes[strokes.Count-1].Add(new Point((p.X+Left)*scale,(p.Y+Top)*scale),(Keyboard.Modifiers&ModifierKeys.Shift)!=0);
        boxLayer.InvalidateVisual();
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
        UpdateFrame();
        if(finished.Kind==DragKind.Draw){
            int last=strokes.Count-1;
            if(strokes[last].TinyShape){strokes.RemoveAt(last);boxLayer.InvalidateVisual();}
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
            else if(kind==DragKind.Draw)Cursor=Tool.Shape==InkShape.Freehand?Cursors.Pen:Cursors.Cross;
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
        UpdateFrame();
        // Without a backdrop the shade itself has the hole, so it must follow the box.
        if(backdrop==null)baseLayer.InvalidateVisual();
        boxLayer.InvalidateVisual();changed();
    }
}

// Recording overlays use physical screen coordinates. Clip the parent after
// rendering the child's effect so even the blur stays outside FFmpeg's input.
abstract class RecordingOverlay : Window,IDisposable {
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h,int index,int value);
    protected readonly Canvas layer=new Canvas();
    protected readonly double scale;
    protected RecordingOverlay(bool clickThrough){
        using(var g=System.Drawing.Graphics.FromHwnd(IntPtr.Zero))scale=g.DpiX/96;
        WindowStyle=WindowStyle.None;AllowsTransparency=true;ResizeMode=ResizeMode.NoResize;
        ShowActivated=false;Topmost=true;ShowInTaskbar=false;Background=Brushes.Transparent;
        Content=layer;
        SourceInitialized+=(s,e)=>{
            const int exStyle=-20,noActivate=0x08000000,toolWindow=0x80,transparent=0x20;
            var h=new WindowInteropHelper(this).Handle;
            SetWindowLong(h,exStyle,GetWindowLong(h,exStyle)|noActivate|toolWindow|(clickThrough?transparent:0));
        };
    }
    protected void Place(Border face,R bounds,R box,int margin){
        int pad=(int)Math.Ceiling(margin*scale);
        var outer=bounds;outer.Inflate(pad,pad);
        Left=outer.Left/scale;Top=outer.Top/scale;
        Width=outer.Width/scale;Height=outer.Height/scale;
        Canvas.SetLeft(face,pad/scale);Canvas.SetTop(face,pad/scale);
        face.Width=bounds.Width/scale;face.Height=bounds.Height/scale;
        var hole=new Rect((box.Left-outer.Left)/scale,(box.Top-outer.Top)/scale,box.Width/scale,box.Height/scale);
        layer.Clip=new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(0,0,Width,Height)),new RectangleGeometry(hole));
    }
    public virtual void Dispose(){Close();}
}

class RecordingOutline : RecordingOverlay {
    readonly Border ring=new Border{BorderBrush=Bar.Coral,Effect=Bar.OutlineBloom};
    public RecordingOutline(R box):base(true){
        layer.Children.Add(ring);
        ring.BorderThickness=new Thickness(2/scale);
        SetBox(box);
    }
    public void SetBox(R box){
        var bounds=box;bounds.Inflate(2,2);
        Place(ring,bounds,box,8);
    }
}

enum GripState { Idle, PendingThreshold, Dragging }
class RecordingGrip : RecordingOverlay {
    readonly Border pill=new Border{Background=Bar.Mint,Effect=Bar.Bloom,CornerRadius=new CornerRadius(8),Cursor=Cursors.SizeAll};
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

    public RecordingGrip(Func<bool> beginDrag,Action<R> move,Action<R> drop):base(false){
        this.beginDrag=beginDrag;this.move=move;this.drop=drop;
        var dots=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Center};
        for(int i=0;i<3;i++)dots.Children.Add(new Border{Width=4,Height=4,Background=Bar.Dark,
            CornerRadius=new CornerRadius(2),Margin=new Thickness(1,0,1,0)});
        pill.Child=dots;layer.Children.Add(pill);
        Bar.PassThroughShadow(this,pill);
        pill.MouseLeftButtonDown+=(s,e)=>BeginPress();
        dragTimer.Tick+=(s,e)=>TrackDrag();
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
            Place(pill,bounds,box,14);
            if(!IsVisible)Show();
            return;
        }
        Hide();
    }

    void BeginPress(){
        if(state!=GripState.Idle)return;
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
        if((Forms.Control.MouseButtons&Forms.MouseButtons.Left)==0){FinishDrag();return;}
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

    public override void Dispose(){
        dragTimer.Dispose();
        base.Dispose();
    }
}
