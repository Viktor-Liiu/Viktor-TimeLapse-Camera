using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Viktor.UI;

namespace Viktor;

public partial class Shell
{
    readonly List<string> multiOrder = new();
    readonly HashSet<string> multiHidden = new();
    static readonly SemaphoreSlim multiDecoders = new(2);
    int multiCount = 4, multiPage;

    static async Task<BitmapSource?> ReadMultiPhoto(string path, CancellationToken token)
    {
        await multiDecoders.WaitAsync(token);
        try
        {
            return await FrameProcessing.DecodeAsync(path,480,token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        { return null; }
        finally { multiDecoders.Release(); }
    }

    FrameworkElement MultiViewPage()
    {
        int[] layouts = {1,2,4,9};
        var lifetime = new CancellationTokenSource();
        var renderers = new List<Action>();
        var requested = new Dictionary<string,DateTime>();
        var latest = new Dictionary<string,Shot>();
        var cached = new Dictionary<string,(Shot Shot,BitmapSource Image)>();
        string archive = Hub.Root, roster = "";
        long revision = -1;
        DateTime nextQuery = default;
        bool reading = false;
        int arrangement = 0;

        var layoutsBox = Combo(layouts.Select(n=>string.Format(T("mv13.layoutSize"),n)),Array.IndexOf(layouts,multiCount));
        layoutsBox.MinWidth=94;
        AutomationProperties.SetName(layoutsBox,T("mv13.layout"));
        var caption=Text("",13,false,"Muted");
        var feedback=Text("",12,false,"Warn");
        var matrix=new UniformGrid{Margin=new Thickness(-4,0,-4,0)};
        var stage=new Grid();
        stage.RowDefinitions.Add(new(){Height=GridLength.Auto});
        stage.RowDefinitions.Add(new(){Height=GridLength.Auto});
        stage.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        var prev=new Button{Content="‹"};var next=new Button{Content="›"};
        foreach(var (b,key) in new[]{(prev,"mv13.prev"),(next,"mv13.next")})
        {b.MinWidth=34;b.Padding=new Thickness(8,3,8,3);AutomationProperties.SetName(b,T(key));b.ToolTip=T(key);}
        var toggle=new Button{Foreground=Brushes.White,Background=BrushOf("Fill"),BorderBrush=BrushOf("Fill"),FontWeight=FontWeights.SemiBold};
        var heading=Row((Text(T("mv13.title"),28,true),1),(toggle,0));
        var layoutLabel=Text(T("mv13.layout"),13,true,"Muted");
        var header=Row((layoutLabel,0),(layoutsBox,0),(feedback,1),(prev,0),(caption,0),(next,0));
        var toolbar=Card(header,10);toolbar.Margin=new Thickness(0,12,0,8);
        stage.Children.Add(heading);Grid.SetRow(toolbar,1);stage.Children.Add(toolbar);
        var scroll=Scroll(matrix);scroll.Padding=new Thickness(0);
        Grid.SetRow(scroll,2);stage.Children.Add(scroll);
        prev.Click+=(_,_)=>Move(-1);next.Click+=(_,_)=>Move(1);toggle.Click+=(_,_)=>ToggleFeeds();

        CameraConfig? Config(string key)=>Hub.Cameras.FirstOrDefault(c=>c.Key==key);
        bool Connected(string key)=>Config(key) is {} c && devices.Any(d=>d.Id==c.Id);
        string[] Visible()=>multiOrder.Skip(multiPage*multiCount).Take(multiCount).ToArray();
        void ReleaseFeeds()
        {
            foreach(string key in requested.Keys)
                if(engine.Jobs.TryGetValue(key,out var worker))worker.Live=false;
            requested.Clear();
        }
        void UpdateToggle()
        {
            bool playing=requested.Keys.Any(k=>engine.Jobs.TryGetValue(k,out var w)&&w.Live);
            toggle.Content=T(playing?"mv13.stop":"mv13.start");
            toggle.IsEnabled=playing || Visible().Any(k=>!multiHidden.Contains(k)&&Connected(k)&&engine.Jobs.ContainsKey(k));
        }
        void ToggleFeeds()
        {
            if(requested.Any(p=>engine.Jobs.TryGetValue(p.Key,out var w)&&w.Live)) ReleaseFeeds();
            else
            {
                requested.Clear();
                foreach(string key in Visible())
                    if(!multiHidden.Contains(key)&&Connected(key)&&engine.Jobs.TryGetValue(key,out var w)&&!w.Cancel.IsCancellationRequested)
                    {requested[key]=DateTime.Now;w.Live=true;}
            }
            TickTiles();
        }
        void Move(int delta)
        {
            ReleaseFeeds();multiPage=Math.Clamp(multiPage+delta,0,Math.Max(0,(multiOrder.Count-1)/multiCount));BuildMatrix();
        }
        void Resize()
        {
            matrix.Columns=multiCount switch{1=>1,2=>scroll.ActualWidth is >0 and <550?1:2,4=>2,_=>3};
            matrix.Rows=(multiCount+matrix.Columns-1)/matrix.Columns;
            matrix.Height=Math.Max(matrix.Rows*(multiCount==9?142:170),scroll.ViewportHeight);
        }
        void MakeTile(int slot,string key)
        {
            int version=arrangement;
            bool empty=key==""||multiHidden.Contains(key);
            var choices=multiOrder.ToList();
            var names=choices.Select(k=>{
                var cfg=Config(k);return (cfg?.Name??k)+(Connected(k)?"":" · "+T("offline"));
            }).ToList();
            names.Insert(0,T("mv13.choose"));
            var selector=Combo(names,empty?0:choices.IndexOf(key)+1);
            selector.MinWidth=0;
            AutomationProperties.SetName(selector,string.Format(T("mv13.tile"),slot+1));
            selector.SelectionChanged+=(_,_)=>{
                int n=selector.SelectedIndex-1;
                if(n<0)
                {
                    if(!empty){ReleaseFeeds();multiHidden.Add(key);BuildMatrix();}
                    return;
                }
                string choice=choices[n];
                if(choice==key&&!empty)return;
                ReleaseFeeds();
                multiHidden.Remove(choice);
                int pos=multiPage*multiCount+slot;
                int other=multiOrder.IndexOf(choice);
                if(pos<multiOrder.Count)(multiOrder[pos],multiOrder[other])=(multiOrder[other],multiOrder[pos]);
                else {multiOrder.RemoveAt(other);multiOrder.Add(choice);}
                BuildMatrix();
            };
            var canvas=new Grid{Background=BrushOf("Preview"),ClipToBounds=true};
            var image=new Image{Stretch=Stretch.Uniform};
            var hint=Text(T(empty?"mv13.empty":"mv13.noPhoto"),12);
            hint.Foreground=Brushes.White;hint.Opacity=.82;hint.HorizontalAlignment=HorizontalAlignment.Center;
            hint.Margin=new Thickness(8,2,8,2);hint.TextAlignment=TextAlignment.Center;
            canvas.Children.Add(image);canvas.Children.Add(hint);
            var source=Text("",11,true,"Accent");var stamp=Text("",11,false,"Muted");
            stamp.TextWrapping=TextWrapping.NoWrap;stamp.TextTrimming=TextTrimming.CharacterEllipsis;
            var footer=Row((source,0),(stamp,1));footer.Margin=new Thickness(1,4,1,0);
            var content=new Grid();
            content.RowDefinitions.Add(new(){Height=GridLength.Auto});
            content.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
            content.RowDefinitions.Add(new(){Height=GridLength.Auto});
            selector.Margin=new Thickness(0,0,0,5);content.Children.Add(selector);
            Grid.SetRow(canvas,1);content.Children.Add(canvas);
            Grid.SetRow(footer,2);content.Children.Add(footer);
            var tile=Card(content,7);tile.Margin=new Thickness(4);matrix.Children.Add(tile);
            if(empty){selector.IsEnabled=key!="";return;}
            bool loading=false;string wanted="",failed="";DateTime retry=default;
            async Task Load(Shot shot)
            {
                loading=true;
                try
                {
                    string path=shot.Path;
                    var bitmap=await ReadMultiPhoto(path,lifetime.Token);
                    if(lifetime.IsCancellationRequested||version!=arrangement||wanted!=path)return;
                    if(bitmap!=null){cached[key]=(shot,bitmap);failed="";}
                    else {failed=path;retry=DateTime.Now.AddSeconds(60);}
                }
                catch(OperationCanceledException){}
                finally{loading=false;}
            }
            void Draw()
            {
                engine.Jobs.TryGetValue(key,out var w);
                bool live=w?.Live==true&&requested.TryGetValue(key,out _);
                bool fresh=live&&w!.Streaming&&w.Last!=null&&w.ObservedAt>=requested[key]&&
                    DateTime.Now-w.ObservedAt<TimeSpan.FromSeconds(5);
                string status=live && w!.State=="busy" ? "busy" : live && w!.State=="fault" ? "fault" :
                    fresh ? "mv13.live" : live ? "opening" : "mv13.photo";
                source.Text=T(status);source.ToolTip=w?.Error;
                source.Foreground=BrushOf(status is "busy" or "fault"?"Warn":"Accent");
                if(fresh)
                {
                    wanted="";image.Source=w!.Last;hint.Visibility=Visibility.Collapsed;
                    stamp.Text=w.ObservedAt.ToString("T");stamp.ToolTip=w.ObservedAt.ToString("F");return;
                }
                latest.TryGetValue(key,out var shot);
                if(w is {LastPath.Length:>0} && w.LastAt>=(shot?.Time??DateTime.MinValue))
                {
                    // Index lookups and workers can overlap a change of archive root.
                    string rel=Path.GetRelativePath(archive,w.LastPath);
                    if(!Path.IsPathRooted(rel)&&rel!=".."&&!rel.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                        shot=new Shot(w.LastAt,w.LastPath,key);
                }
                wanted=shot?.Path??"";
                BitmapSource? bitmap=null;
                if(shot!=null)
                {
                    if(!cached.TryGetValue(key,out var hit)||hit.Shot.Path!=wanted)
                        if(!loading && (failed!=wanted||DateTime.Now>=retry))_=Load(shot);
                    if(hit.Image!=null && (hit.Shot.Path==wanted||loading)){bitmap=hit.Image;shot=hit.Shot;}
                }
                image.Source=bitmap;
                hint.Text=T(wanted==""?"mv13.noPhoto":failed==wanted?"mv13.readError":"mv13.loading");
                hint.Visibility=bitmap==null?Visibility.Visible:Visibility.Collapsed;
                stamp.Text=shot==null?"":shot.Time.ToString("d")+" "+shot.Time.ToString("T");
                stamp.ToolTip=shot?.Time.ToString("F");
                if(live && shot!=null)stamp.Text=T("mv13.photo")+" · "+stamp.Text;
            }
            renderers.Add(Draw);Draw();
        }
        void BuildMatrix()
        {
            arrangement++;
            multiPage=Math.Clamp(multiPage,0,Math.Max(0,(multiOrder.Count-1)/multiCount));
            var keys=Visible();
            foreach(var key in cached.Keys.Except(keys.Where(k=>!multiHidden.Contains(k))).ToArray())cached.Remove(key);
            matrix.Children.Clear();renderers.Clear();
            for(int i=0;i<multiCount;i++)MakeTile(i,i<keys.Length?keys[i]:"");
            int pages=Math.Max(1,(multiOrder.Count+multiCount-1)/multiCount);
            caption.Text=string.Format(T("mv13.page"),multiPage+1,pages);
            prev.IsEnabled=multiPage>0;next.IsEnabled=multiPage+1<pages;Resize();UpdateToggle();
        }
        void UpdateRoster()
        {
            var keys=Hub.Cameras.OrderByDescending(c=>Connected(c.Key)).Select(c=>c.Key).Concat(latest.Keys.Order()).Distinct().ToList();
            string signature=string.Join("\n",keys.Select(k=>k+"\t"+Config(k)?.Name+"\t"+Connected(k)));
            if(signature==roster && matrix.Children.Count>0)return;
            roster=signature;
            var old=Visible();
            multiOrder.RemoveAll(k=>!keys.Contains(k));multiOrder.AddRange(keys.Except(multiOrder).ToArray());
            multiHidden.IntersectWith(keys);
            if(!old.SequenceEqual(Visible()) || requested.Keys.Any(k=>!Connected(k)))ReleaseFeeds();
            BuildMatrix();
        }
        async Task ReadIndex()
        {
            if(reading || lifetime.IsCancellationRequested)return;
            reading=true;
            string root=archive;long seen=ArchiveIndex.Revision;
            try
            {
                var data=await ArchiveIndex.LatestAsync(root,lifetime.Token);
                if(lifetime.IsCancellationRequested||page!=8||root!=Hub.Root)return;
                if(data.Count==0 && ArchiveIndex.LastError.Length>0)
                {
                    feedback.Text=T("mv13.archiveError");feedback.ToolTip=ArchiveIndex.LastError;
                    revision=-1;return;
                }
                latest=data;revision=seen;feedback.Text="";
                UpdateRoster();TickTiles();
            }
            catch(OperationCanceledException){}
            catch(Exception e){if(!lifetime.IsCancellationRequested){feedback.Text=T("mv13.archiveError");feedback.ToolTip=e.Message;}}
            finally{reading=false;nextQuery=DateTime.Now.AddSeconds(10);}
        }
        void TickTiles()
        {
            foreach(var draw in renderers)draw();
            UpdateToggle();
        }
        DateTime nextRoster=default;
        layoutsBox.SelectionChanged+=(_,_)=>{
            if(layoutsBox.SelectedIndex<0)return;
            ReleaseFeeds();multiCount=layouts[layoutsBox.SelectedIndex];multiPage=0;BuildMatrix();
        };
        scroll.SizeChanged+=(_,_)=>Resize();
        scroll.ScrollChanged+=(_,e)=>{if(e.ViewportHeightChange!=0||e.ViewportWidthChange!=0)Resize();};
        stage.Unloaded+=(_,_)=>{lifetime.Cancel();};
        UpdateRoster();_=ReadIndex();
        refresh=()=>{
            if(lifetime.IsCancellationRequested)return;
            if(archive!=Hub.Root)
            {
                archive=Hub.Root;latest.Clear();cached.Clear();revision=-1;nextQuery=default;
                UpdateRoster();BuildMatrix();
            }
            if(DateTime.Now>=nextRoster){UpdateRoster();nextRoster=DateTime.Now.AddSeconds(2);}
            if(DateTime.Now>=nextQuery && revision!=ArchiveIndex.Revision)_=ReadIndex();
            TickTiles();
        };
        return stage;
    }
}
