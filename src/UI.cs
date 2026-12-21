using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Markup;
using Microsoft.Win32;
namespace Viktor;
public static class UI {
    public static readonly string[] Codes={"en-US","zh-CN","zh-TW","ru-RU","ja-JP"};
    public static readonly string[] Names={"English","简体中文","繁體中文","Русский","日本語"};
    static Dictionary<string,string[]> words=new();
    static int lang;
    public static bool Dark;
    public static string T(string key)=>words.TryGetValue(key,out var v)?v[lang+1]:key;
    public static SolidColorBrush BrushOf(string key)=>(SolidColorBrush)Application.Current.Resources[key];
    public static void LoadLanguage(string language){
        lang=Math.Max(0,Array.IndexOf(Codes,language));
        CultureInfo.CurrentCulture=CultureInfo.CurrentUICulture=CultureInfo.GetCultureInfo(Codes[lang]);
        CultureInfo.DefaultThreadCurrentCulture=CultureInfo.DefaultThreadCurrentUICulture=CultureInfo.CurrentCulture;
        if(words.Count==0){
            var a=Assembly.GetExecutingAssembly();
            foreach(var file in a.GetManifestResourceNames().Where(s=>s.EndsWith(".lang"))){
                using var reader=new StreamReader(a.GetManifestResourceStream(file)!);
                while(reader.ReadLine() is string line){
                    var fields=line.Split('|');
                    if(fields.Length==6)words[fields[0]]=fields;
                }
            }
        }
    }
    public static void Apply(){
        LoadLanguage(Hub.S.Language);
        Dark=Hub.S.Theme==2||Hub.S.Theme==0&&(int)(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)??1)==0;
        var r=new ResourceDictionary();
        void Paint(string name,string day,string night){
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+(Dark?night:day)));b.Freeze();r[name]=b;
        }
        // Ocean palette follows the supplied camera mark. Use the lighter lens blue on dark surfaces.
        Paint("Bg","F1F6FC","091629");Paint("Surface","FFFFFF","12243B");Paint("Ink","102C50","EFF7FF");
        Paint("Muted","486382","A8C3DF");Paint("Line","D3E1F0","294460");Paint("Accent","0A4D94","72C8FF");
        Paint("Soft","DCEEFF","143E67");Paint("Fill","0C609E","1067AF");Paint("Hover","EAF4FE","203A56");
        Paint("Rail","F9FCFF","0E1E34");Paint("Preview","0A1E38","050F20");Paint("CheckLine","7E99B7","7699BA");
        Paint("Brand","F9FCFF","DFEFFF");Paint("Navy","092654","E7F4FF");
        Paint("Warn","A74818","F9BE83");
        r[SystemColors.WindowBrushKey]=r["Surface"];r[SystemColors.WindowTextBrushKey]=r["Ink"];
        r[SystemColors.ControlBrushKey]=r["Surface"];r[SystemColors.ControlTextBrushKey]=r["Ink"];
        r[SystemColors.HighlightBrushKey]=r["Fill"];r[SystemColors.HighlightTextBrushKey]=Brushes.White;
        Application.Current.Resources=r;
        var styles=(ResourceDictionary)XamlReader.Parse("""
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
 <Style TargetType="Button">
  <Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="Foreground" Value="{DynamicResource Ink}"/>
  <Setter Property="BorderBrush" Value="{DynamicResource Line}"/><Setter Property="BorderThickness" Value="1"/>
  <Setter Property="Cursor" Value="Hand"/><Setter Property="Padding" Value="14,8"/><Setter Property="MinHeight" Value="36"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
   <Border x:Name="b" Background="{TemplateBinding Background}" BorderThickness="{TemplateBinding BorderThickness}" BorderBrush="{TemplateBinding BorderBrush}" CornerRadius="7" Padding="{TemplateBinding Padding}">
   <ContentPresenter VerticalAlignment="Center" HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"/></Border>
   <ControlTemplate.Triggers>
    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="BorderBrush" Value="{DynamicResource Accent}"/><Setter TargetName="b" Property="Opacity" Value=".84"/></Trigger>
    <Trigger Property="IsPressed" Value="True"><Setter TargetName="b" Property="Opacity" Value=".65"/></Trigger>
    <Trigger Property="IsEnabled" Value="False"><Setter TargetName="b" Property="Opacity" Value=".46"/></Trigger>
   </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType="TextBox"><Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="Foreground" Value="{DynamicResource Ink}"/><Setter Property="BorderBrush" Value="{DynamicResource Line}"/><Setter Property="Padding" Value="9,5"/><Setter Property="MinHeight" Value="35"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox"><Border x:Name="border" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" Background="{TemplateBinding Background}" CornerRadius="6"><ScrollViewer x:Name="PART_ContentHost"/></Border><ControlTemplate.Triggers><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="border" Property="BorderBrush" Value="{DynamicResource Accent}"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType="ComboBox">
  <Setter Property="Foreground" Value="{DynamicResource Ink}"/><Setter Property="Background" Value="{DynamicResource Surface}"/>
  <Setter Property="MinHeight" Value="35"/><Setter Property="MinWidth" Value="60"/><Setter Property="ScrollViewer.CanContentScroll" Value="True"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
  <Grid><ToggleButton Focusable="False" IsChecked="{Binding IsDropDownOpen,Mode=TwoWay,RelativeSource={RelativeSource TemplatedParent}}" ClickMode="Press">
  <ToggleButton.Template><ControlTemplate TargetType="ToggleButton"><Border Background="{DynamicResource Surface}" BorderBrush="{DynamicResource Line}" BorderThickness="1" CornerRadius="6"><Path Data="M 0 0 L 4 4 8 0" Stroke="{DynamicResource Muted}" StrokeThickness="1.5" Margin="0,0,12,0" VerticalAlignment="Center" HorizontalAlignment="Right"/></Border></ControlTemplate></ToggleButton.Template></ToggleButton>
  <ContentPresenter Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}" Margin="10,4,31,4" IsHitTestVisible="False" VerticalAlignment="Center"/>
  <TextBox x:Name="PART_EditableTextBox" Visibility="Hidden" Margin="0,0,27,0"/>
  <Popup Name="PART_Popup" IsOpen="{TemplateBinding IsDropDownOpen}" Placement="Bottom" AllowsTransparency="True" Focusable="False">
  <Border Background="{DynamicResource Surface}" MinWidth="{Binding ActualWidth,RelativeSource={RelativeSource TemplatedParent}}" BorderBrush="{DynamicResource Line}" BorderThickness="1" CornerRadius="6" Padding="3"><ScrollViewer MaxHeight="340"><ItemsPresenter/></ScrollViewer></Border></Popup></Grid>
  <ControlTemplate.Triggers><Trigger Property="IsEditable" Value="True"><Setter TargetName="PART_EditableTextBox" Property="Visibility" Value="Visible"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".55"/></Trigger></ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType="ComboBoxItem"><Setter Property="Padding" Value="9,6"/><Setter Property="Foreground" Value="{DynamicResource Ink}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem"><Border x:Name="b" CornerRadius="4" Padding="{TemplateBinding Padding}" Background="Transparent"><ContentPresenter/></Border><ControlTemplate.Triggers><Trigger Property="IsHighlighted" Value="True"><Setter TargetName="b" Property="Background" Value="{DynamicResource Hover}"/></Trigger><Trigger Property="IsSelected" Value="True"><Setter TargetName="b" Property="Background" Value="{DynamicResource Soft}"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType="CheckBox">
  <Setter Property="Foreground" Value="{DynamicResource Ink}"/><Setter Property="VerticalContentAlignment" Value="Center"/><Setter Property="MinHeight" Value="30"/><Setter Property="Cursor" Value="Hand"/>
  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
   <Grid Background="Transparent"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition/></Grid.ColumnDefinitions>
    <Border x:Name="box" Width="17" Height="17" BorderBrush="{DynamicResource CheckLine}" Background="{DynamicResource Surface}" BorderThickness="1" CornerRadius="4" VerticalAlignment="Center">
     <Path x:Name="mark" Data="M 1 5 L 4.5 8.5 L 11 1.5" Stroke="White" StrokeThickness="1.8" StrokeLineJoin="Round" StrokeStartLineCap="Round" StrokeEndLineCap="Round" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="Hidden"/>
    </Border>
    <ContentPresenter Grid.Column="1" Margin="8,0,0,0" VerticalAlignment="Center" RecognizesAccessKey="True"/>
   </Grid>
   <ControlTemplate.Triggers>
    <Trigger Property="IsChecked" Value="True"><Setter TargetName="mark" Property="Visibility" Value="Visible"/><Setter TargetName="box" Property="Background" Value="{DynamicResource Fill}"/><Setter TargetName="box" Property="BorderBrush" Value="{DynamicResource Fill}"/></Trigger>
    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="{DynamicResource Accent}"/></Trigger>
    <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".5"/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType="ProgressBar"><Setter Property="Foreground" Value="{DynamicResource Accent}"/><Setter Property="Background" Value="{DynamicResource Soft}"/><Setter Property="BorderThickness" Value="0"/></Style>
 <Style TargetType="ScrollBar">
  <Style.Triggers><Trigger Property="Orientation" Value="Vertical">
   <Setter Property="Width" Value="13"/><Setter Property="MinWidth" Value="13"/>
   <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
    <Grid Background="Transparent" Margin="2,1">
     <Track x:Name="PART_Track" IsDirectionReversed="True" Orientation="Vertical" Focusable="False">
      <Track.DecreaseRepeatButton><RepeatButton Command="ScrollBar.PageUpCommand" Focusable="False" Opacity="0"/></Track.DecreaseRepeatButton>
      <Track.Thumb><Thumb MinHeight="22"><Thumb.Template><ControlTemplate TargetType="Thumb">
       <Border Background="Transparent"><Border x:Name="grip" Background="{DynamicResource CheckLine}" CornerRadius="4" Margin="2,0" Opacity="0.64"/></Border>
       <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="grip" Property="Background" Value="{DynamicResource Accent}"/><Setter TargetName="grip" Property="Margin" Value="1,0"/><Setter TargetName="grip" Property="Opacity" Value="1"/></Trigger></ControlTemplate.Triggers>
      </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
      <Track.IncreaseRepeatButton><RepeatButton Command="ScrollBar.PageDownCommand" Focusable="False" Opacity="0"/></Track.IncreaseRepeatButton>
     </Track>
    </Grid>
   </ControlTemplate></Setter.Value></Setter>
  </Trigger></Style.Triggers>
 </Style>
 <Style TargetType="DatePicker"><Setter Property="Foreground" Value="{DynamicResource Ink}"/><Setter Property="Background" Value="{DynamicResource Surface}"/><Setter Property="MinHeight" Value="35"/><Setter Property="BorderBrush" Value="{DynamicResource Line}"/></Style>
 <Style TargetType="Calendar"><Setter Property="Foreground" Value="{DynamicResource Ink}"/><Setter Property="Background" Value="{DynamicResource Surface}"/></Style>
 <Style TargetType="Slider"><Setter Property="Foreground" Value="{DynamicResource Accent}"/><Setter Property="VerticalAlignment" Value="Center"/></Style>
</ResourceDictionary>
""");
        r.MergedDictionaries.Add(styles);
    }
    public static TextBlock Text(string text,double size=14,bool bold=false,string color="Ink")=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=BrushOf(color),TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    public static Button Btn(string text,Action click,bool primary=false){
        var b=new Button{Content=text,HorizontalContentAlignment=HorizontalAlignment.Center};
        if(primary){b.Foreground=Brushes.White;b.Background=b.BorderBrush=BrushOf("Fill");b.FontWeight=FontWeights.SemiBold;}
        b.Click+=(_,_)=>click();return b;
    }
    public static Border Card(UIElement child,double pad=18)=>new(){Child=child,Padding=new Thickness(pad),CornerRadius=new CornerRadius(12),Background=BrushOf("Surface"),BorderBrush=BrushOf("Line"),BorderThickness=new Thickness(1)};
    public static StackPanel Stack(double gap,params FrameworkElement[] items){
        var p=new StackPanel();
        foreach(var i in items){if(p.Children.Count>0)i.Margin=new Thickness(0,gap,0,0);p.Children.Add(i);}return p;
    }
    public static Grid Row(params (FrameworkElement item,double weight)[] items){
        var g=new Grid();int i=0;
        foreach(var (item,w) in items){
            if(i>0){g.ColumnDefinitions.Add(new(){Width=new GridLength(12)});i++;}
            g.ColumnDefinitions.Add(new(){Width=w==0?GridLength.Auto:w>0?new GridLength(w,GridUnitType.Star):new GridLength(-w)});
            Grid.SetColumn(item,i++);g.Children.Add(item);
        }
        return g;
    }
    public static ComboBox Combo(IEnumerable<string> values,int index=0)=>new(){ItemsSource=values.ToList(),SelectedIndex=index};
    public static CheckBox Check(string key,bool on)=>new(){Content=Text(T(key)),IsChecked=on,VerticalAlignment=VerticalAlignment.Center};
    public static FrameworkElement Field(string key,FrameworkElement control)=>Stack(6,Text(T(key),13,true,"Muted"),control);
    public static ScrollViewer Scroll(UIElement item)=>new(){Content=item,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=new Thickness(0,0,6,6)};
    public static TextBlock Icon(string glyph,int size=18)=>new(){FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),Text=glyph,FontSize=size,VerticalAlignment=VerticalAlignment.Center};
}
