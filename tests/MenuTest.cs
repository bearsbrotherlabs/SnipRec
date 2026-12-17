using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Reflection;
using System.Threading.Tasks;
class Smoke {
 [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point p);
 [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(int flags,int dx,int dy,int data,IntPtr extra);
 static async Task ClickDelay(){
    var row=(System.Windows.Controls.StackPanel)Get("row");
    foreach(FrameworkElement item in row.Children)if((string)item.ToolTip=="Recording delay"){
       var pt=item.PointToScreen(new Point(item.ActualWidth/2,item.ActualHeight/2));
       var pos=new System.Drawing.Point((int)pt.X,(int)pt.Y);
       System.Windows.Forms.Cursor.Position=pos;
       await Task.Delay(90);
       if(WindowFromPoint(pos)!=new System.Windows.Interop.WindowInteropHelper(bar).Handle || System.Windows.Forms.Cursor.Position!=pos)throw new Exception("Toolbar obscured");
       mouse_event(2,0,0,0,IntPtr.Zero);mouse_event(4,0,0,0,IntPtr.Zero);
       await Task.Delay(180);return;
    }
    throw new Exception("Delay missing");
 }
 static Bar bar;
 static object Get(string name){return typeof(Bar).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(bar);}
 static void Call(string name){typeof(Bar).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(bar,null);}
 static void Log(object msg){File.AppendAllText("menu-test.log",msg+"\n");}
 [STAThread] static void Main(){
    File.WriteAllText("menu-test.log","");
    try{
    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
    var sample=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Left=80,Top=80,Width=540,Height=380,Background=Brushes.Teal,Topmost=true,ShowInTaskbar=false};
    sample.Show();
    bar=new Bar();Recorder.Folder=Path.GetFullPath("test-output");bar.Begin();
    bar.SwitchMode(CaptureMode.Record);
    app.Dispatcher.BeginInvoke(new Action(async ()=>{
    try{
      await Task.Delay(250);
      var sel=(Selection)Get("sel");Log(sel.scale+" "+sel.ActualWidth+" "+Get("excluded"));
      sel.SetMode(SelectionMode.Adjust,new System.Drawing.Rectangle((int)(100*sel.scale),(int)(100*sel.scale),400,240));
      Call("UpdateBox");
      var before=(System.Drawing.Rectangle)Get("captureBox");
      var old=System.Windows.Forms.Cursor.Position;
      try{
        for(int i=0;i<3;i++){
          await ClickDelay();
          Log("opened "+(Get("menu") is DelayMenu));
          await ClickDelay();
          Log("closed "+(Get("menu")==null)+" preserved "+(before==sel.box && before==(System.Drawing.Rectangle)Get("captureBox"))+" visible "+bar.IsVisible+" released "+(System.Windows.Input.Mouse.Captured==null));
        }
      }finally{System.Windows.Forms.Cursor.Position=old;}
    }catch(Exception ex){Log(ex);}
    app.Shutdown();
    }));app.Run();
    }catch(Exception ex){Log(ex);}
 }
}
