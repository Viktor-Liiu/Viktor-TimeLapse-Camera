using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
namespace Viktor;
class Settings { public string Language="en-US";public int Theme=1; }
static class Hub {
 public const string Title="TimeLapse"; public static Settings S=new();public static bool VideoBusy=>false;public static void Log(string s){} public static T Load<T>(string k)where T:new()=>new T();public static void Save<T>(string k,T o){} public static string Size(double d)=>d.ToString();
}
public partial class Shell : Window {bool exiting=false;System.Windows.Forms.NotifyIcon? tray=null;void Reveal(){} Task Quit()=>Task.CompletedTask;internal FrameworkElement CardForTest()=>UpdateCard();}
sealed class Mock(Func<HttpRequestMessage,HttpResponseMessage> answer):HttpMessageHandler{
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){token.ThrowIfCancellationRequested();return Task.FromResult(answer(request));}
}
sealed class ProgressSink:IProgress<int> { public int Current;public void Report(int value)=>Current=value; }
static class Program{
 static int passed;
 static void Assert(bool x,string n){if(!x)throw new Exception(n);Console.WriteLine("ok "+n);passed++;}
 static async Task Reject(Func<Task> check,string n){try{await check();}catch(Exception e) when(e is InvalidDataException or HttpRequestException or OperationCanceledException){Assert(true,n);return;}throw new Exception("Unexpected acceptance: "+n);}
 static readonly byte[] data=Encoding.UTF8.GetBytes("SIMULATED content only, not executable");
 static string Feed(string tag="v2.0.0",bool draft=false,bool prerelease=false,string? url=null,string? digest=null,long? size=null,string? assetName=null,bool duplicate=false) {
 string name=assetName??"ViktorTimeLapse-"+tag.TrimStart('v')+"-Setup.exe";
 var asset=new { name, state="uploaded",size=size??data.Length,browser_download_url=url??ReleaseFeed.Releases+"/download/"+tag+"/"+name,digest=digest??"sha256:"+Convert.ToHexString(SHA256.HashData(data))};
 return JsonSerializer.Serialize(new{draft,prerelease,tag_name=tag,html_url=ReleaseFeed.Releases+"/tag/"+tag,assets=duplicate?new[]{asset,asset}:new[]{asset}});}
 static async Task<ReleaseInfo?> Read(string json){using var h=new HttpClient(new Mock(r=> new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json)}));return await ReleaseFeed.LatestAsync(h,CancellationToken.None);}
 static HttpClient Download(string? redirect,byte[] bytes){int counter=0;return new(new Mock(_=>{
 if(redirect!=null && counter++==0){var resp=new HttpResponseMessage(HttpStatusCode.Redirect);resp.Headers.Location=new Uri(redirect);return resp;}
 return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
 }));}
 [STAThread] static void Main(){
 var app=new Application();
 foreach(var language in UI.Codes){
 Hub.S.Language=language;Hub.S.Theme=language=="en-US"?1:2;UI.Apply();
 var card=new Shell().CardForTest();
 card.Measure(new Size(716,double.PositiveInfinity));card.Arrange(new Rect(0,0,716,card.DesiredSize.Height));card.UpdateLayout();
 Assert(card.ActualHeight>75 && card.ActualHeight<=300 && UI.T("up.title")!="up.title","localized settings card "+language);
 }
 SynchronizationContext.SetSynchronizationContext(null);Test().GetAwaiter().GetResult();}
 static async Task Test(){
 using(var h=new HttpClient(new Mock(r=>{
 Assert(r.Headers.UserAgent.ToString()=="ViktorTimeLapse/1.1","public user agent");
 Assert(r.RequestUri!.AbsoluteUri=="https://api.github.com/repos/Viktor-Liiu/Viktor-TimeLapse-Camera/releases/latest","latest API endpoint");
 return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Feed())};})))await ReleaseFeed.LatestAsync(h,CancellationToken.None);
 Assert(ReleaseFeed.Configured && ReleaseFeed.Repository=="Viktor-Liiu/Viktor-TimeLapse-Camera","pinned repo");
 Assert(await Read(Feed("v1.1"))==null,"v1.1 normalized");
 Assert(ReleaseFeed.Label(ReleaseFeed.Installed)=="1.1","display 1.1");
 Assert((await Read(Feed("v1.2")))?.Name=="ViktorTimeLapse-1.2-Setup.exe","next minor v1.2");
 Assert((await Read(Feed("v1.1.1")))?.Name=="ViktorTimeLapse-1.1.1-Setup.exe","patch v1.1.1");
 Assert((await Read(Feed("v1.2.0")))?.Name=="ViktorTimeLapse-1.2.0-Setup.exe","exact three-part asset");
 var info=(await Read(Feed()))!;
 Assert(info.Version.ToString()=="2.0.0","stable release");
 Assert((await Read(Feed("2.0.0")))?.Version==info.Version,"tag without v");
 Assert(await Read(Feed("v1.1.0"))==null,"same version");Assert(await Read(Feed("v1.0.10"))==null,"older version");
 foreach(string bad in new[]{"v2.0.0-beta","v2","v02.0.0","v2.0.0.1","v2.0.0+bad","v2.0.0/extra"})await Reject(()=>Read(Feed(bad)),bad);
 await Reject(()=>Read(Feed(draft:true)),"draft");await Reject(()=>Read(Feed(prerelease:true)),"prerelease");
 await Reject(()=>Read(Feed(url:"https://github.com.evil.com/")),"untrusted URL");
 await Reject(()=>Read(Feed().Replace("https://github.com/","http://github.com/")),"HTTP downgrade");
 await Reject(()=>Read(Feed().Replace("Viktor-Liiu","other-owner")),"owner substitution");
 await Reject(()=>Read(Feed(assetName:"ViktorTimeLapse-1.2.0-Setup.exe")),"wrong asset");
 await Reject(()=>Read(Feed(duplicate:true)),"ambiguous asset");
 await Reject(()=>Read(Feed(digest:"sha256:ABCD")),"invalid digest");
 await Reject(()=>Read(Feed(size:0)),"empty");
 await Reject(()=>Read(Feed(size:long.MaxValue)),"oversized");
 var cache=Path.GetFullPath("test-cache");var progress=new ProgressSink();
 Task<string> Get(HttpClient h,CancellationToken t=default)=>ReleaseFeed.DownloadAsync(h,info,cache,progress,t);
 foreach(var url in new[]{"https://release-assets.githubusercontent.com.evil.org/a","http://release-assets.githubusercontent.com/a","https://github.com@evil.org/a","https://evil@release-assets.githubusercontent.com/a","https://objects.githubusercontent.com:81/a","https://github.com/other/other","file:///C:/Windows/win.ini"})await Reject(()=>Get(Download(url,data)),url);
 await Reject(()=>Get(Download(null,data.Skip(1).ToArray())),"length mismatch");
 var badContent=(byte[])data.Clone();badContent[2]^=1;
 await Reject(()=>Get(Download(null,badContent)),"SHA256 mismatch");
 await Reject(()=>Get(Download(null,data),new CancellationToken(true)),"cancel");
 var path=await Get(Download("https://release-assets.githubusercontent.com/github-production-release-asset/1/id?token=REDACTED",data));
 Assert(progress.Current==100 && File.ReadAllBytes(path).SequenceEqual(data),"verified download");
 using(var guard=await ReleaseFeed.VerifyAsync(path,info,CancellationToken.None)){try{File.WriteAllBytes(path,badContent);throw new Exception("not locked");}catch(IOException){Assert(true,"protected from concurrent writes");}}
 File.WriteAllBytes(path,badContent);await Reject(()=>ReleaseFeed.VerifyAsync(path,info,CancellationToken.None),"post-download tamper");
 var unrelated=Path.Combine(cache,"unrelated.keep");File.WriteAllText(unrelated,"keep");
 ReleaseFeed.CleanCache(cache);Assert(!File.Exists(path)&&File.ReadAllText(unrelated)=="keep","limited cleanup");
 Console.WriteLine($"PASS {passed}");
 }
}
