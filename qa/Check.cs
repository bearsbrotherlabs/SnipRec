using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.IO;
class Check {
 [STAThread] static void Main(){
 Recorder.Folder=Path.GetFullPath("test-output");
 string path=Environment.GetEnvironmentVariable("PATH");
 try{
 Environment.SetEnvironmentVariable("PATH","");
 try{new Recorder().Start(new Rectangle(20,20,100,100),30,false,false,false);throw new Exception("Expected missing encoder");}
 catch(FileNotFoundException e){Console.WriteLine(e.Message);if(!e.Message.Contains("ffmpeg.exe"))throw;}
 }finally{Environment.SetEnvironmentVariable("PATH",path);}
 var f=new Form{TopMost=true,FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(20,20,200,200),BackColor=Color.Black};
 f.Show();Application.DoEvents();
 var tone=new System.Media.SoundPlayer("qa-tone.wav");tone.Load();tone.PlaySync();
 foreach(bool mic in new[]{false,true}){
 var r=new Recorder();
 for(int i=0;i<2;i++){
 r.Start(new Rectangle(40,40,120,120),30,false,true,mic);
 Thread.Sleep(800);
 for(int j=0;j<4;j++){
 Application.DoEvents();tone.Play();f.BackColor=Color.White;f.Refresh();Thread.Sleep(260);
 f.BackColor=Color.Black;f.Refresh();Thread.Sleep(1740);Application.DoEvents();
 }
 r.End();Thread.Sleep(400);
 }
 Console.WriteLine(r.Save());
 }
 }
}


