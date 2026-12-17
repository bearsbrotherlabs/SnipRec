using System;
using System.Reflection;
class Test {
 [STAThread] static void Main(string[] args){
 var t=typeof(Bar);
 var b=System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
 var flags=BindingFlags.NonPublic|BindingFlags.Instance;
 t.GetField("settingsFile",flags).SetValue(b,System.IO.Path.GetFullPath("test-output/preferences.txt"));
 var keys=new[]{"mic","system","cursor","fps","delay"};
 if(args.Length>0){
 object[] values={true,true,false,60,5};
 for(int i=0;i<5;i++)t.GetField(keys[i],flags).SetValue(b,values[i]);
 t.GetMethod("SaveSettings",flags).Invoke(b,null);
 }else{
 t.GetMethod("LoadSettings",flags).Invoke(b,null);
 foreach(var key in keys)Console.WriteLine(key+" "+t.GetField(key,flags).GetValue(b));
 }
 }
}
