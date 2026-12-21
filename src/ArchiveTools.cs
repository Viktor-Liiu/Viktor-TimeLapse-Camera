using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;
using static Viktor.UI;

namespace Viktor;

public sealed partial class Settings
{
    public bool NotifyIssues {get;set;}=true;
    public bool NotifySummary {get;set;}
    public DateTime LastReport {get;set;}
}

public partial class Shell
{
    CancellationTokenSource? archiveTask;
    string indexStatus="";
    DateTime checkAfter, reportAfter;
    bool reporting, lowDisk;
    readonly Dictionary<string,string> problems=new();
    readonly Dictionary<string,DateTime> alerted=new();

    void Alert(string key,string title,string body,bool warning)
    {
        Hub.Log(title+" • "+body);
        if(tray==null || !Hub.S.NotifyIssues || (alerted.TryGetValue(key,out var until) && until>DateTime.Now))return;
        alerted[key]=DateTime.Now.AddMinutes(10);
        tray.ShowBalloonTip(6500,title,body,warning?Forms.ToolTipIcon.Warning:Forms.ToolTipIcon.Info);
    }
    void CheckAlerts()
    {
        if(exiting||DateTime.Now<checkAfter)return;
        checkAfter=DateTime.Now.AddSeconds(2);
        foreach(var w in engine.Jobs.Values)
        {
            string key=w.C.Key;
            string issue=w.Health!=""?w.Health:w.State=="fault"?"fault":w.SlowWrite?"slowWrite":"";
            string last=problems.GetValueOrDefault(key,"");
            if(last==issue)continue;
            // Opening and processing are transitional states, not proof of recovery.
            if(issue==""&&w.State is "opening" or "receiving" or "processing" or "saving")continue;
            problems[key]=issue;
            if(issue!="")Alert(key+issue,w.C.Name,T(issue)+(w.Error!=""?"  "+w.Error:""),true);
            else if(w.State is "saved" or "same" or "waiting" or "preview" or "sc.periodic")
                Alert(key+"ok",w.C.Name,T("ix.normal"),false);
        }
        if(!Hub.S.Configured || Hub.Stats is not {} usage)return;
        bool low=usage.Free<Hub.S.ReserveGB*1e9+1e9;
        if(low&&!lowDisk)Alert("disk",Hub.Title,string.Format(T("ix.space"),Hub.Size(usage.Free)),true);
        lowDisk=low;
        if(!reporting && DateTime.Now>=reportAfter && !ArchiveIndex.Busy && !maintenance && Hub.S.LastReport.Date<DateTime.Today)
            _=ReportDay();
    }
    async Task ReportDay()
    {
        reporting=true;
        reportAfter=DateTime.Now.AddMinutes(10);
        try
        {
            var root=Hub.Root;
            var today=DateTime.Today;
            var days=await ArchiveIndex.SummaryAsync(root,"");
            if(root!=Hub.Root||exiting||ArchiveIndex.LastError!="")return;
            var d=days.FirstOrDefault(d=>d.Day==today.AddDays(-1));
            if(d!=null){
                string message=string.Format(T("ix.summary"),d.Day,d.Photos,d.Skipped,Hub.Size(d.Bytes),Hub.Size(d.SavedBytes));
                Hub.Log(message);
                if(Hub.S.NotifySummary)tray?.ShowBalloonTip(8000,Hub.Title,message,Forms.ToolTipIcon.Info);
            }
            Hub.S.LastReport=today;Hub.Save();
        }
        catch(Exception e){Hub.Log(e.Message);}
        finally{reporting=false;}
    }

    FrameworkElement ArchiveTools()
    {
        var status=Text("",13,false,"Muted");
        var analyze=Btn("",async ()=>{
            if(archiveTask!=null){archiveTask.Cancel();return;}
            var root=Hub.Root;
            using var operation=new CancellationTokenSource();
            archiveTask=operation;
            var token=operation.Token;
            try{
                indexStatus=T("ix.scanning");
                await Task.Run(()=>Hub.Scan(),token);
                var days=(await ArchiveIndex.SummaryAsync(root,"",token)).Where(x=>x.Photos>0).OrderByDescending(x=>x.Day).ToArray();
                if(ArchiveIndex.LastError!="")throw new IOException(ArchiveIndex.LastError);
                for(int i=0;i<days.Length;i++){
                    token.ThrowIfCancellationRequested();
                    if(Hub.Root!=root)throw new OperationCanceledException();
                    var day=days[i].Day;
                    int n=i+1;
                    indexStatus=string.Format(T("ix.progress"),n,days.Length,0);
                    var progress=new Progress<int>(p=>{
                        if(archiveTask==operation && n==i+1)indexStatus=string.Format(T("ix.progress"),n,days.Length,p);
                    });
                    await ArchiveIndex.AnalyzeAsync(root,day,"",progress,token);
                }
                indexStatus=T("ix.done");
            }
            catch(OperationCanceledException){indexStatus=T("ix.paused");}
            catch(Exception e){indexStatus=T("ix.problem")+"  "+e.Message;Hub.Log(indexStatus);}
            finally{archiveTask=null;}
        });
        void Render(){
            analyze.Content=T(archiveTask==null?"ix.analyze":"ix.cancel");
            status.Text=indexStatus!=""?indexStatus:ArchiveIndex.LastError!=""?T("ix.problem")+"  "+ArchiveIndex.LastError:
                        ArchiveIndex.Busy?T("ix.scanning"):T("ix.ready");
        }
        Render();
        refresh=Render;
        return Card(Stack(10, Row((Text(T("ix.title"),18,true),1),(analyze,0)),Text(T("ix.hint"),13,false,"Muted"),status));
    }
}
