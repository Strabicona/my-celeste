// Checks the launcher's cloud logic against a LOCAL copy of the storage
// (wrangler pages dev). Never point it at the real site.
//   dotnet run -- http://127.0.0.1:8799 <password> <pack.tar>
using System;using System.IO;using System.Linq;using System.Text;using System.Collections.Generic;using System.Threading;using MyCeleste;
var api=args[0]; if(!api.Contains("127.0.0.1")) throw new Exception("local only");
int bad=0; void Ok(bool c,string w){ Console.WriteLine((c?"ok   ":"FAIL ")+w); if(!c) bad++; }
var tmp=Path.Combine(Path.GetTempPath(),"pct"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(tmp);
var c=new Cloud(api,null);
try{ c.List(); Ok(false,"locked without key"); }catch(LockedException){ Ok(true,"locked without key"); }
Ok(!c.Unlock("nope"),"wrong password refused"); Ok(c.Unlock(args[1]),"password accepted");
var P="all~"; byte[] B(string s)=>Encoding.UTF8.GetBytes(s);
string F(string d,string n)=>Path.Combine(d,"Saves",n);
void W(string d,string n,string s){ File.WriteAllText(F(d,n),s); }
string R(string d,string n)=>File.Exists(F(d,n))?File.ReadAllText(F(d,n)):null;
string CG(string n){ return Encoding.UTF8.GetString(c.Get(P+n)); }
Func<bool> yes=()=>true;
c.Put("sj~0.celeste",B("OTHER PREFIX"));
c.Put(P+"0.celeste",B("save 1")); c.Put(P+"0-modsave-Monika's D-Sides.celeste",B("ds")); 
var set="<Settings><Fullscreen>true</Fullscreen><WindowScale>3</WindowScale><VSync>true</VSync><Language>english</Language></Settings>";
c.Put(P+"settings.celeste",B(set));
var big=new byte[3000000]; new Random(1).NextBytes(big); c.Put(P+"0-modsave-Big.celeste",big);
Ok(c.Get(P+"0-modsave-Big.celeste").SequenceEqual(big),"3 MB save in parts comes back identical");
var a=Path.Combine(tmp,"a"); Directory.CreateDirectory(a); File.WriteAllText(Path.Combine(a,"screen.json"),"{\"Fullscreen\":\"false\",\"WindowScale\":\"6\"}");
var s=new SaveSync(c,P,a); s.Pull();
Ok(R(a,"0.celeste")=="save 1"&&R(a,"0-modsave-Monika's D-Sides.celeste")=="ds"&&Directory.GetFiles(Path.Combine(a,"Saves")).Length==4,"first pull brings only this save");
Ok(R(a,"settings.celeste").Contains("<Fullscreen>false")&&R(a,"settings.celeste").Contains("<VSync>true"),"screen settings are the PC's");
Ok(s.Push(false,yes)==0,"nothing to send after a pull");
W(a,"0.celeste","save 2"); Ok(s.Push(true,yes)==0,"first look waits"); Ok(s.Push(true,yes)==1&&CG("0.celeste")=="save 2","second look sends");
Ok(s.Push(true,yes)==0,"sent only once");
W(a,"settings.celeste",R(a,"settings.celeste").Replace("english","french").Replace("<WindowScale>6","<WindowScale>4")); s.Push(false,yes);
Ok(CG("settings.celeste")==set.Replace("english","french"),"settings go up without the PC's screen values");
W(a,"0.celeste","blocked"); Ok(s.Push(false,()=>false)==0&&CG("0.celeste")=="save 2","another computer plays: nothing sent"); W(a,"0.celeste","save 2");
// web plays
Thread.Sleep(20); c.Put(P+"0.celeste",B("web 3")); s=new SaveSync(c,P,a); s.Pull(); Ok(R(a,"0.celeste")=="web 3","newer web save comes down");
Ok(R(a,"settings.celeste").Contains("<WindowScale>4"),"new window size remembered");
// both changed, PC newer
c.Put(P+"0.celeste",B("web 4")); c.Put(P+"0-modsave-Monika's D-Sides.celeste",B("ds web 4")); Thread.Sleep(1500);
W(a,"0.celeste","pc 4"); File.SetLastWriteTimeUtc(F(a,"0.celeste"),DateTime.UtcNow.AddSeconds(5));
s=new SaveSync(c,P,a); s.Pull(); s.Push(false,yes);
Ok(CG("0.celeste")=="pc 4"&&CG("0-modsave-Monika's D-Sides.celeste")=="ds","both changed, PC newer: PC's whole save wins");
Ok(Directory.GetFiles(Path.Combine(a,"Kept"),"*",SearchOption.AllDirectories).Any(f=>File.ReadAllText(f)=="web 4"),"cloud's version kept");
// both changed, web newer
W(a,"0.celeste","pc 5"); W(a,"9.celeste","pc only"); foreach(var n in new[]{"0.celeste","9.celeste"}) File.SetLastWriteTimeUtc(F(a,n),DateTime.UtcNow.AddMinutes(-5));
c.Put(P+"0.celeste",B("web 5")); s=new SaveSync(c,P,a); s.Pull();
Ok(R(a,"0.celeste")=="web 5"&&R(a,"9.celeste")==null,"both changed, web newer: web wins");
Ok(Directory.GetFiles(Path.Combine(a,"Kept"),"*",SearchOption.AllDirectories).Any(f=>File.ReadAllText(f)=="pc 5"),"PC's version kept");
// crash before sending: unsent save goes up next start
W(a,"0.celeste","pc 6"); s=new SaveSync(c,P,a); s.Pull(); s.Push(false,yes); Ok(CG("0.celeste")=="pc 6","save left over from a crash goes up");
var ev="AutoUpdateModsOnStartup: true\r\nLazyLoading_Yes_I_Know_This_Can_Cause_Bugs: true\r\nX: 1\r\n"; c.Put(P+"modsettings-Everest.celeste",B(ev)); s=new SaveSync(c,P,a); s.Pull(); var here=R(a,"modsettings-Everest.celeste");
Ok(here.Contains("AutoUpdateModsOnStartup: false\r\n")&&here.Contains("Bugs: false")&&here.Contains("FastTextureLoading: true")&&here.Contains("X: 1"),"PC's Everest settings in place");
W(a,"modsettings-Everest.celeste",here.Replace("X: 1","X: 2")); s.Push(false,yes); Ok(CG("modsettings-Everest.celeste")==ev.Replace("X: 1","X: 2"),"web's Everest settings unchanged in the cloud");
Ok(Encoding.UTF8.GetString(c.Get("sj~0.celeste"))=="OTHER PREFIX","other saves untouched");
// session
var s1=new Session(c,true); var s2=new Session(c,true); s1.Claim(); Ok(s1.Still(),"session held"); s2.Claim(); Ok(!s1.Still()&&s2.Still()&&s1.LostTo.Contains("PC (Celeste app)"),"other computer noticed: "+s1.LostTo);
var real=new Session(c,false); real.Claim(); Ok(s2.Still(),"test slot separate from the real one");
// test seeding
var t=Path.Combine(tmp,"t"); Directory.CreateDirectory(t); var ts=new SaveSync(c,"pctest~",t); ts.Pull("all~"); ts.Push(false,yes);
Ok(Encoding.UTF8.GetString(c.Get("pctest~0.celeste"))=="pc 6"&&CG("0.celeste")=="pc 6","test save starts as a copy");
// packs
var tar=File.ReadAllBytes(args[2]);
void Up(string v,byte[] d){ int n=(d.Length+Cloud.PIECE-1)/Cloud.PIECE; c.Call("POST","pack/mods-ds/start","{}"); for(int i=0;i<n;i++) c.Call("PUT","pack/mods-ds/piece/"+v+"/"+i,Convert.ToBase64String(d,i*Cloud.PIECE,Math.Min(Cloud.PIECE,d.Length-i*Cloud.PIECE)),"text/plain"); c.Call("POST","pack/mods-ds/commit",Json.Write(new Dictionary<string,object>{{"version",v},{"pieces",n},{"size",d.Length}})); }
Up("v0001",tar); Install.Pack(c,tmp,"mods-ds",(x,y)=>{}); var m=Path.Combine(tmp,"Packs","mods-ds","Mods");
Ok(new FileInfo(Path.Combine(m,"Big.zip")).Length>3000000&&Directory.GetFiles(m).Length==2,"pack unpacked, real mod replaces its stand-in, bad names skipped");
File.WriteAllText(Path.Combine(m,"Own.zip"),"mine"); bool dl=false; Install.Pack(c,tmp,"mods-ds",(x,y)=>dl=true); Ok(!dl,"same version: no download");
Up("v0002",File.ReadAllBytes(args[3])); Install.Pack(c,tmp,"mods-ds",(x,y)=>{}); Ok(!File.Exists(Path.Combine(m,"Big.zip"))&&File.Exists(Path.Combine(m,"Small.zip"))&&File.Exists(Path.Combine(m,"Own.zip")),"update removes old mods, keeps his own");
var orig=new List<object>{new Dictionary<string,object>{{"file","Small.zip"},{"url",args[4]},{"sha256",args[5]}}}; Install.Originals(c,tmp,"mods-ds",orig,(x,y)=>{}); Ok(Util.ShaFile(Path.Combine(m,"Small.zip"))==args[5],"original mod replaces the browser's copy"); dl=false; Install.Pack(c,tmp,"mods-ds",(x,y)=>dl=true); Ok(!dl,"and does not trigger a new pack download");
Directory.Delete(tmp,true); Console.WriteLine(bad==0?"ALL OK":bad+" FAILED"); return bad;
