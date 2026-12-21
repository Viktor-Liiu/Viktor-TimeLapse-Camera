using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static Viktor.UI;

namespace Viktor;

internal sealed class EffectsPanel : StackPanel
{
    readonly EffectOptions options;
    readonly Action changed;
    readonly ComboBox aspect;
    readonly List<Action> resetTone=new();
    bool resetting;

    public EffectsPanel(EffectOptions options,Action changed)
    {
        this.options=options;
        this.changed=changed;
        aspect=Combo(new[]{T("ef.original"),"16:9","9:16","1:1","4:3","21:9",T("custom")},Math.Clamp(options.Aspect,0,6));
        var dimensions=Row((Field("ef.width",Dimension(options.CustomWidth,v=>options.CustomWidth=v)),1),
            (Field("ef.height",Dimension(options.CustomHeight,v=>options.CustomHeight=v)),1));
        dimensions.Visibility=aspect.SelectedIndex==6 ? Visibility.Visible : Visibility.Collapsed;
        aspect.SelectionChanged+=(_,_)=>{
            options.Aspect=aspect.SelectedIndex;
            dimensions.Visibility=aspect.SelectedIndex==6 ? Visibility.Visible : Visibility.Collapsed;
            Notify();
        };
        var focus=Stack(7,SliderRow("ef.focusX",0,100,options.FocusX*100,v=>options.FocusX=v/100),
            SliderRow("ef.focusY",0,100,options.FocusY*100,v=>options.FocusY=v/100));
        Section("ef.frame",Stack(9,Field("ef.aspect",aspect),dimensions,focus),true);

        var modes=Combo(new[]{"ef.off","ef.auto","ef.light","ef.standard","ef.strong","custom"}.Select(T),Math.Clamp(options.Deflicker,0,5));
        var custom=Stack(8,SliderRow("ef.strength",0,100,options.FlickerStrength,v=>options.FlickerStrength=v),
            SliderRow("ef.radius",1,60,options.FlickerRadius,v=>options.FlickerRadius=(int)v));
        custom.Visibility=modes.SelectedIndex==5 ? Visibility.Visible : Visibility.Collapsed;
        modes.SelectionChanged+=(_,_)=>{options.Deflicker=modes.SelectedIndex;custom.Visibility=modes.SelectedIndex==5?Visibility.Visible:Visibility.Collapsed;Notify();};
        Section("ef.flicker",Stack(9,modes,custom),false);

        var stable=Check("ef.onStable",options.Stabilize);
        var crop=Check("ef.autoCrop",options.AutoCrop);
        var cropLimit=SliderRow("ef.cropMax",0,35,options.MaxCrop,v=>options.MaxCrop=v);
        cropLimit.IsEnabled=options.AutoCrop;
        crop.Click+=(_,_)=>{options.AutoCrop=crop.IsChecked==true;cropLimit.IsEnabled=options.AutoCrop;Notify();};
        var sliders=Stack(8,SliderRow("ef.strength",0,100,options.Stability,v=>options.Stability=v),crop,cropLimit);
        sliders.IsEnabled=options.Stabilize;
        stable.Click+=(_,_)=>{options.Stabilize=stable.IsChecked==true;sliders.IsEnabled=options.Stabilize;Notify();};
        Section("ef.stable",Stack(8,stable,sliders),false);

        var white=Check("ef.white",options.AutoWhiteBalance);
        white.Click+=(_,_)=>{options.AutoWhiteBalance=white.IsChecked==true;Notify();};
        var reset=Btn(T("ef.reset"),()=>{
            resetting=true;
            try{foreach(var restore in resetTone)restore();white.IsChecked=options.AutoWhiteBalance=false;}
            finally{resetting=false;}
            Notify();
        });
        var tone=Stack(8,white,
            Tone("ef.bright",options.Brightness,v=>options.Brightness=v),
            Tone("ef.contrast",options.Contrast,v=>options.Contrast=v),
            Tone("ef.saturation",options.Saturation,v=>options.Saturation=v),
            Tone("ef.temp",options.Temperature,v=>options.Temperature=v),
            Tone("ef.tint",options.Tint,v=>options.Tint=v),
            Tone("ef.highlights",options.Highlights,v=>options.Highlights=v),
            Tone("ef.shadows",options.Shadows,v=>options.Shadows=v),
            Tone("ef.sharp",options.Sharpen,v=>options.Sharpen=v,0),
            Tone("ef.noise",options.Denoise,v=>options.Denoise=v,0),reset);
        Section("ef.color",tone,false);
    }

    internal void SetAspect(int value) => aspect.SelectedIndex=Math.Clamp(value,0,6);
    void Notify(){if(!resetting)changed();}

    TextBox Dimension(int initial,Action<int> save)
    {
        var input=new TextBox{Text=Math.Clamp(initial,2,8192).ToString(),MaxLength=4};
        input.TextChanged+=(_,_)=>{if(int.TryParse(input.Text,out int value)&&value is >=2 and <=8192){save(value);Notify();}};
        input.LostKeyboardFocus+=(_,_)=>{
            int value=int.TryParse(input.Text,out int v)?Math.Clamp(v,2,8192):Math.Clamp(initial,2,8192);
            input.Text=(((value+1)/2)*2).ToString();
        };
        return input;
    }

    FrameworkElement Tone(string key,double value,Action<double> save,int min=-100) =>
        SliderRow(key,min,100,value,save,true);

    FrameworkElement SliderRow(string key,int min,int max,double initial,Action<double> save,bool tone=false)
    {
        double value=double.IsFinite(initial)?Math.Clamp(initial,min,max):min;
        var slider=new Slider{Minimum=min,Maximum=max,Value=value,TickFrequency=1,IsSnapToTickEnabled=true,
            SmallChange=1,LargeChange=5,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(slider,T(key));
        var label=Text(value.ToString("0"),12,false,"Muted");
        label.HorizontalAlignment=HorizontalAlignment.Right;
        slider.ValueChanged+=(_,_)=>{label.Text=slider.Value.ToString("0");save(slider.Value);Notify();};
        if(tone)resetTone.Add(()=>{slider.Value=0;save(0);});
        return Stack(1,Row((Text(T(key),12,false,"Muted"),1),(label,0)),slider);
    }

    void Section(string key,FrameworkElement body,bool open)
    {
        var heading=Btn("",()=>{open=!open;body.Visibility=open?Visibility.Visible:Visibility.Collapsed;});
        heading.HorizontalContentAlignment=HorizontalAlignment.Left;
        heading.Background=heading.BorderBrush=System.Windows.Media.Brushes.Transparent;
        heading.Padding=new Thickness(0,2,0,2);
        heading.Content=Text((open?"⌄  ":"›  ")+T(key),15,true,"Accent");
        heading.Click+=(_,_)=>heading.Content=Text((open?"⌄  ":"›  ")+T(key),15,true,"Accent");
        body.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        var card=Card(Stack(4,heading,body),12);card.Margin=new Thickness(0,0,0,8);
        Children.Add(card);
    }
}
