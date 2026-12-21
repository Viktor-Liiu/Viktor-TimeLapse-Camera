using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static Viktor.UI;
namespace Viktor;
public sealed partial class ExportPage
{
    string jobStamp="";
    readonly List<Action> renderers=new();
    void ToggleQueue(){
        bool show=queueView.Visibility!=Visibility.Visible;
        if(show)preview.PausePreview();
        preview.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        queueView.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        jobStamp="";UpdateQueue();
    }
    void UpdateQueue()
    {
        UpdateStatus();
        bool show=queueView.Visibility==Visibility.Visible;
        int n=jobs.Count(x=>x.Active);
        queueButton.Content=show?T("sp.title"):T("st.queue")+"  "+n;
        if(!show)return;
        firstJob=Math.Clamp(firstJob,0,Math.Max(0,jobs.Count-1)/12*12);
        var page=jobs.Skip(firstJob).Take(12).ToArray();
        var stamp=firstJob+"/"+jobs.Count+":"+string.Join(',',page.Select(j=>(int)j.State))+"-"+client?.Paused;
        if(jobStamp==stamp){
            foreach(var refresh in renderers)refresh();
            return;
        }
        jobStamp=stamp;renderers.Clear();queueList.Children.Clear();
        var clean=Btn(T("st.clear"),()=>{jobs.RemoveAll(j=>!j.Active);UpdateQueue();});
        clean.IsEnabled=jobs.Any(j=>!j.Active);
        queueList.Children.Add(Row((Text(T("st.queue"),17,true),1),(clean,0)));
        if(jobs.Count==0){queueList.Children.Add(Text(T("st.noJobs"),14,false,"Muted"));return;}
        if(jobs.Count>12){
            var back=Btn("‹",()=>{firstJob-=12;UpdateQueue();});
            var next=Btn("›",()=>{firstJob+=12;UpdateQueue();});
            back.IsEnabled=firstJob>0;next.IsEnabled=firstJob+12<jobs.Count;
            queueList.Children.Add(Row((Text($"{firstJob+1} – {firstJob+page.Length} / {jobs.Count}",13),1),(back,0),(next,0)));
        }
        foreach(var job in page){
            var title=Text(Path.GetFileName(job.Target),13,true);
            title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;title.ToolTip=job.Target;
            var caption=Text("",12,false,job.State==JobState.Failed?"Warn":"Muted");
            var body=Stack(6,title,caption);
            string label=T(job.State switch{JobState.Completed=>"ex.saved",JobState.Failed=>"ex.fail",JobState.Waiting=>"st.waiting",
                JobState.Running=>"ex.working",_=>"ex.canceled"});
            caption.Text=label+"  "+job.Info;
            if(job.State==JobState.Running){
                var bar=new ProgressBar{Height=4,Maximum=1};
                body.Children.Add(bar);
                void RefreshBar(){bar.Value=job.Percent;caption.Text=(client?.Paused==true?T("st.paused"):label)+"  "+job.Percent.ToString("P0");}
                renderers.Add(RefreshBar);RefreshBar();
                var pause=Btn(T(client?.Paused==true?"st.resume":"st.pause"),()=>{
                    if(active!=job||client==null)return;
                    client.Pause(!client.Paused);
                    if(client.Paused)job.Clock.Stop();else job.Clock.Start();
                    UpdateQueue();
                });
                body.Children.Add(Row((pause,1),(Btn(T("ex.cancel"),()=>{if(active==job)current?.Cancel();}),1)));
            }
            else if(job.State==JobState.Waiting)body.Children.Add(Btn(T("ex.cancel"),()=>{
                if(job.State!=JobState.Waiting)return;
                job.State=JobState.Canceled;job.Completion.TrySetResult(false);UpdateQueue();
            }));
            else if(job.State!=JobState.Completed)body.Children.Add(Btn(T("st.retry"),()=>{
                try{
                    // Retrying later must not overwrite a file silently.
                    bool replace=File.Exists(job.Target);
                    if(replace&&MessageBox.Show(Window.GetWindow(this),T("st.overwrite")+"\n"+job.Target,Hub.Title,MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
                    AddJobs(new[]{new Entry(job.Request,job.Target,replace)});
                }catch(Exception e){Report(e);}
            }));
            var tile=Card(body,10);tile.Margin=new Thickness(0,10,0,0);
            queueList.Children.Add(tile);
        }
    }
}
