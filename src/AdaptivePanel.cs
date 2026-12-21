using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static Viktor.UI;

namespace Viktor;

internal sealed class AdaptivePanel : StackPanel
{
    readonly CheckBox enabled, continuous, health;
    readonly ComboBox profile, presets;
    readonly TextBox minimum=new(), maximum=new(), level=new(), dark=new(), frozen=new(), name=new(){MaxLength=48};
    readonly TextBlock feedback=Text("",13,false,"Muted");
    readonly List<CameraScene> custom;
    readonly Func<CameraScene?> snapshot;
    readonly Action<CameraScene,bool> load;
    static readonly (int min,int max)[] ranges={ (5,600), (2,300), (2,120) };
    bool loading;
    internal List<CameraScene> Scenes => custom.ToList();
    internal AdaptivePanel(CameraConfig camera, Func<CameraScene?> snapshot, Action<CameraScene,bool> load, Action retry)
    {
        this.snapshot=snapshot;
        this.load=load;
        custom=(camera.Scenes??new()).Where(s=>s!=null && !string.IsNullOrWhiteSpace(s.Name)).ToList();
        enabled=Check("ad.enabled",false);continuous=Check("ad.continuous",false);health=Check("ad.healthOn",true);
        profile=Combo(new[]{"ad.space","ad.balanced","ad.detail"}.Select(T),1);
        profile.SelectionChanged+=(_,_)=>{
            if(!loading && profile.SelectedIndex>=0){
                var r=ranges[profile.SelectedIndex];minimum.Text=r.min.ToString();maximum.Text=r.max.ToString();
            }
        };
        var capture=Card(Stack(10,Row((Text(T("ad.title"),18,true),1),(enabled,0)),
            Row((Field("ad.profile",profile),1.5),(Field("ad.min",minimum),1),(Field("ad.max",maximum),1)),
            continuous,Text(T("ad.hint"),12,false,"Muted")));
        var monitoring=Card(Stack(10,Row((Text(T("ad.health"),18,true),1),(health,0)),
            Row((Field("ad.level",level),1),(Field("ad.darkSec",dark),1),(Field("ad.frozenSec",frozen),1)),
            Row((Text(T("ad.healthHint"),12,false,"Muted"),1),(Btn(T("ad.retry"),retry),0))));
        presets=Combo(Array.Empty<string>());
        RefreshPresets(0);
        var scenes=Card(Stack(10,Text(T("ad.scenes"),18,true),
            Row((presets,1),(Btn(T("ad.load"),LoadScene),0),(Btn(T("ad.remove"),RemoveScene),0)),
            Row((Field("ad.name",name),1),(Btn(T("ad.save"),SaveScene),0)),feedback));
        SetOptions(camera.Adaptive??new(),camera.HealthOptions??new());
        foreach(var card in new[]{capture,monitoring,scenes}){card.Margin=new Thickness(0,15,0,0);Children.Add(card);}
    }
    internal void SetOptions(AdaptiveOptions a,CameraHealthOptions h)
    {
        loading=true;
        enabled.IsChecked=a.Enabled;continuous.IsChecked=a.Continuous;profile.SelectedIndex=Math.Clamp(a.Profile,0,2);
        minimum.Text=a.MinSeconds.ToString();maximum.Text=a.MaxSeconds.ToString();
        health.IsChecked=h.Enabled;level.Text=h.DarkLevel.ToString();dark.Text=h.DarkSeconds.ToString();frozen.Text=h.FrozenSeconds.ToString();
        loading=false;
    }
    internal bool TryRead(out AdaptiveOptions a,out CameraHealthOptions h)
    {
        a=new();h=new();
        static bool Read(TextBox box,int lo,int hi,out int n)=>int.TryParse(box.Text,out n)&&n>=lo&&n<=hi;
        if(!Read(minimum,2,86400,out var min)||!Read(maximum,min,86400,out var max) ||
           !Read(level,1,64,out var bright)||!Read(dark,5,86400,out var d)||!Read(frozen,10,86400,out var f)){
            MessageBox.Show(Window.GetWindow(this),T("ad.invalid"),T("ad.title"));return false;
        }
        a=new(){Enabled=enabled.IsChecked==true,Continuous=continuous.IsChecked==true,Profile=profile.SelectedIndex,MinSeconds=min,MaxSeconds=max};
        h=new(){Enabled=health.IsChecked==true,DarkLevel=bright,DarkSeconds=d,FrozenSeconds=f};
        return true;
    }
    void RefreshPresets(int idx)
    {
        var labels=CameraScene.Names.Select(T).Concat(custom.Select(s=>s.Name)).ToList();
        presets.ItemsSource=labels;presets.SelectedIndex=Math.Clamp(idx,0,labels.Count-1);
    }
    void LoadScene()
    {
        int i=presets.SelectedIndex;
        if(i<0)return;
        bool builtin=i<CameraScene.Names.Length;
        var s=builtin?CameraScene.BuiltIn(i):custom[i-CameraScene.Names.Length];
        load(s,builtin); feedback.Text=T("ad.applyHint");
        if(!builtin)name.Text=s.Name;
    }
    void SaveScene()
    {
        string n=name.Text.Trim();
        if(n.Length==0 || custom.Any(s=>s.Name.Equals(n,StringComparison.CurrentCultureIgnoreCase)) ||
            CameraScene.Names.Select(T).Any(label=>label.Equals(n,StringComparison.CurrentCultureIgnoreCase))){
            feedback.Text=T("ad.unique");return;
        }
        var scene=snapshot();if(scene==null)return;
        scene.Name=n;custom.Add(scene);RefreshPresets(CameraScene.Names.Length+custom.Count-1);feedback.Text=T("ad.applyHint");
    }
    void RemoveScene()
    {
        int i=presets.SelectedIndex-CameraScene.Names.Length;
        if(i<0 || i>=custom.Count){feedback.Text=T("ad.mine");return;}
        custom.RemoveAt(i);RefreshPresets(0);feedback.Text=T("ad.applyHint");
    }
}
