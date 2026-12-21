using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static Viktor.UI;

namespace Viktor;

internal sealed class WatermarkTemplate
{
    public string Name {get;set;}="";
    public WatermarkOptions Design {get;set;}=new();
}
internal sealed class WatermarkLibrary
{
    public List<WatermarkTemplate> Templates {get;set;}=new();
}

internal sealed class WatermarkPanel:StackPanel
{
    readonly WatermarkOptions options;
    readonly Action changed;
    int selected;
    string template="";
    WatermarkLibrary? templateCache;
    bool styleOpen,positionOpen=true,libraryOpen;
    static readonly string[] fonts=Fonts.SystemFontFamilies.Select(f=>f.Source).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    static readonly ControlTemplate foldTemplate=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Expander">
          <StackPanel>
            <ToggleButton Content="{TemplateBinding Header}" Foreground="{DynamicResource Ink}"
                IsChecked="{Binding IsExpanded,RelativeSource={RelativeSource TemplatedParent},Mode=TwoWay}">
              <ToggleButton.Template>
                <ControlTemplate TargetType="ToggleButton">
                  <Border x:Name="Surface" Background="{DynamicResource Bg}" CornerRadius="5" Padding="9,6">
                    <DockPanel>
                      <TextBlock x:Name="Arrow" DockPanel.Dock="Right" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets"
                          FontSize="12" Foreground="{DynamicResource Accent}" VerticalAlignment="Center" Text="&#xE70D;"/>
                      <ContentPresenter VerticalAlignment="Center"/>
                    </DockPanel>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Surface" Property="Background" Value="{DynamicResource Hover}"/></Trigger>
                    <Trigger Property="IsChecked" Value="True"><Setter TargetName="Arrow" Property="Text" Value="&#xE70E;"/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter x:Name="Body" Visibility="Collapsed" ContentSource="Content" HorizontalAlignment="Stretch"/>
          </StackPanel>
          <ControlTemplate.Triggers>
            <Trigger Property="IsExpanded" Value="True"><Setter TargetName="Body" Property="Visibility" Value="Visible"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    static string K(WatermarkKind kind)=>T("wm."+kind.ToString().ToLowerInvariant());
    static string F(double value)=>value.ToString("0.#",CultureInfo.CurrentCulture);
    static Button Tool(string glyph,string key,Action click)
    {
        var b=Btn(glyph,click);b.MinWidth=27;b.Padding=new Thickness(5,2,5,2);b.ToolTip=T(key);
        AutomationProperties.SetName(b,T(key));return b;
    }

    public WatermarkPanel(WatermarkOptions options,Action changed)
    {
        this.options=options;this.changed=changed;
        options.Layers??=new();options.Layers.RemoveAll(l=>l==null);
        Build();
    }
    void Notify()=>changed();
    void Rebuild(){Build();Notify();}
    void Section(FrameworkElement e)
    {
        if(Children.Count>0)e.Margin=new Thickness(0,9,0,0);
        Children.Add(e);
    }
    static TextBox Edit(string value,Action<string> update,int length=128)
    {
        var box=new TextBox{Text=value??"",MaxLength=length};
        box.TextChanged+=(_,_)=>update(box.Text);return box;
    }
    static Expander Fold(string key,bool open,FrameworkElement child,Action<bool> set)
    {
        var e=new Expander{Header=Text(T(key),13,true),IsExpanded=open,Content=child,Template=foldTemplate,
            Foreground=BrushOf("Ink"),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        child.Margin=new Thickness(1,7,0,2);
        e.Expanded+=(_,_)=>set(true);e.Collapsed+=(_,_)=>set(false);return e;
    }
    CheckBox Toggle(string key,bool value,Action<bool> set)
    {
        var c=Check(key,value);c.Click+=(_,_)=>{set(c.IsChecked==true);Notify();};return c;
    }
    FrameworkElement Number(string key,double value,double min,double max,Action<double> set,string unit="")
    {
        var label=Text(T(key),12,true,"Muted");var readout=Text(F(value)+unit,12);
        var track=new Slider{Minimum=min,Maximum=max,TickFrequency=1,IsSnapToTickEnabled=true,Value=value,
            IsMoveToPointEnabled=true,SmallChange=1,LargeChange=5,Margin=new Thickness(0,1,0,0)};
        AutomationProperties.SetName(track,T(key));
        track.ValueChanged+=(_,_)=>{set(track.Value);readout.Text=F(track.Value)+unit;Notify();};
        return Stack(1,Row((label,1),(readout,0)),track);
    }
    FrameworkElement ColorButton(string key,string initial,Action<string> set)
    {
        string value=initial?.Length==7&&initial[0]=='#'&&int.TryParse(initial.AsSpan(1),NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,out _)?initial:"#FFFFFF";
        var swatch=new Border{Width=16,Height=16,CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(1),BorderBrush=BrushOf("CheckLine")};
        var label=Text("",12);void Paint()
        {
            try{swatch.Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));}
            catch(FormatException){swatch.Background=Brushes.White;}
            label.Text=value;
        }
        Paint();
        var b=Btn("",()=>{
            using var picker=new System.Windows.Forms.ColorDialog{FullOpen=true};
            if(swatch.Background is SolidColorBrush brush)
                picker.Color=System.Drawing.Color.FromArgb(brush.Color.R,brush.Color.G,brush.Color.B);
            if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
            value=$"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";Paint();set(value);Notify();
        });
        b.Content=Row((swatch,0),(label,1));b.ToolTip=T(key);AutomationProperties.SetName(b,T(key));return b;
    }
    void Move(int by)
    {
        int dest=selected+by;if(dest<0||dest>=options.Layers.Count)return;
        (options.Layers[selected],options.Layers[dest])=(options.Layers[dest],options.Layers[selected]);
        selected=dest;Rebuild();
    }
    void Build()
    {
        Children.Clear();
        var master=Toggle("wm.enabled",options.Enabled,v=>options.Enabled=v);
        var add=new Button{Content="＋ "+T("wm.add"),Padding=new Thickness(8,3,8,3)};
        var menu=new ContextMenu{Background=BrushOf("Surface"),Foreground=BrushOf("Ink")};
        foreach(var kind in new[]{WatermarkKind.DateTime,WatermarkKind.Date,WatermarkKind.Time,WatermarkKind.Camera,WatermarkKind.Elapsed,
            WatermarkKind.Day,WatermarkKind.DayClock,WatermarkKind.Number,WatermarkKind.Text,WatermarkKind.Logo})
        {
            var item=new MenuItem{Header=K(kind),Foreground=BrushOf("Ink"),Background=BrushOf("Surface")};
            item.Click+=(_,_)=>{
                var layer=new WatermarkLayer{Kind=kind,Text=kind==WatermarkKind.Text?T("wm.text"):""};
                if(kind==WatermarkKind.Logo && !PickLogo(layer))return;
                int index=options.Layers.Count;
                layer.X=new[]{1d,0,0,1,.5,.5,.5,0,1}[index%9];
                layer.Y=new[]{1d,0,1,0,1,0,.5,.5,.5}[index%9];
                options.Layers.Add(layer);selected=index;Rebuild();
            };
            menu.Items.Add(item);
        }
        add.Click+=(_,_)=>{menu.PlacementTarget=add;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;};
        Section(Row((master,1),(add,0)));
        if(options.Layers.Count==0)Section(Text(T("wm.empty"),12,false,"Muted"));
        else
        {
            selected=Math.Clamp(selected,0,options.Layers.Count-1);
            var list=Combo(options.Layers.Select((l,i)=>(i+1).ToString()+ " · "+K(l.Kind)),selected);
            AutomationProperties.SetName(list,T("wm.layer"));
            list.SelectionChanged+=(_,_)=>{if(list.SelectedIndex>=0&&selected!=list.SelectedIndex){selected=list.SelectedIndex;Build();}};
            var up=Tool("↑","wm.up",()=>Move(-1));up.IsEnabled=selected>0;
            var down=Tool("↓","wm.down",()=>Move(1));down.IsEnabled=selected+1<options.Layers.Count;
            var remove=Tool("×","wm.remove",()=>{options.Layers.RemoveAt(selected);Rebuild();});
            Section(Row((list,1),(up,0),(down,0),(remove,0)));
            var l=options.Layers[selected];
            Section(Toggle("wm.visible",l.Visible,v=>l.Visible=v));
            if(l.Kind==WatermarkKind.Text)
            {
                var box=Edit(l.Text,v=>{l.Text=v;Notify();},1024);box.AcceptsReturn=true;box.TextWrapping=TextWrapping.Wrap;
                AutomationProperties.SetName(box,T("wm.text"));
                box.MaxHeight=95;box.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;Section(Field("wm.text",box));
            }
            else if(l.Kind is WatermarkKind.DateTime or WatermarkKind.Date or WatermarkKind.Time)
            {
                string hint=l.Kind==WatermarkKind.Date?"yyyy-MM-dd":l.Kind==WatermarkKind.Time?"HH:mm:ss":"yyyy-MM-dd HH:mm:ss";
                var sample=Text("",11,false,"Muted");
                void Example(string value)
                {
                    try{sample.Text=DateTime.Now.ToString(string.IsNullOrWhiteSpace(value)?hint:value);sample.Foreground=BrushOf("Muted");}
                    catch(FormatException){sample.Text=T("wm.badFormat");sample.Foreground=BrushOf("Warn");}
                }
                var box=Edit(string.IsNullOrWhiteSpace(l.Format)?hint:l.Format,v=>{l.Format=v;Example(v);Notify();});
                Example(box.Text);AutomationProperties.SetName(box,T("wm.format"));Section(Field("wm.format",Stack(2,box,sample)));
            }
            else if(l.Kind==WatermarkKind.Logo)
            {
                var choose=Btn(T("wm.image"),()=>{if(PickLogo(l))Rebuild();});
                Section(Row((Text(l.LogoName??"",12,false,"Muted"),1),(choose,0)));
            }
            Section(Fold("wm.position",positionOpen,Position(l),v=>positionOpen=v));
            Section(Fold("wm.style",styleOpen,Appearance(l),v=>styleOpen=v));
        }
        var holder=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch};
        if(libraryOpen)holder.Content=Library();
        Section(Fold("wm.library",libraryOpen,holder,v=>{
            libraryOpen=v;
            if(v)holder.Content??=Library();
            else {holder.Content=null;templateCache=null;}
        }));
    }
    FrameworkElement Appearance(WatermarkLayer l)
    {
        var blocks=new List<FrameworkElement>();
        if(l.Kind==WatermarkKind.Logo)
            blocks.Add(Number("wm.logoSize",l.LogoSize,2,95,v=>l.LogoSize=v,"%"));
        else
        {
            var font=new ComboBox{ItemsSource=fonts,IsEditable=true,IsTextSearchEnabled=true,Text=l.Font};
            font.AddHandler(TextBoxBase.TextChangedEvent,new TextChangedEventHandler((_,e)=>{
                if(e.OriginalSource is TextBox b && !string.IsNullOrWhiteSpace(b.Text)&&l.Font!=b.Text){l.Font=b.Text;Notify();}
            }));
            blocks.Add(Field("wm.font",font));
            blocks.Add(Number("wm.size",l.FontSize,8,200,v=>l.FontSize=v," px"));
            blocks.Add(Row((Field("wm.color",ColorButton("wm.color",l.Color,v=>l.Color=v)),1),(Toggle("wm.bold",l.Bold,v=>l.Bold=v),1)));
            blocks.Add(Row((Toggle("wm.outline",l.Outline,v=>l.Outline=v),1),(ColorButton("wm.outlineColor",l.OutlineColor,v=>l.OutlineColor=v),1)));
            blocks.Add(Number("wm.lineSize",l.OutlineWidth,1,14,v=>l.OutlineWidth=v," px"));
            blocks.Add(Toggle("wm.shadow",l.Shadow,v=>l.Shadow=v));
            blocks.Add(Row((Toggle("wm.background",l.Background,v=>l.Background=v),1),(ColorButton("wm.bgColor",l.BackgroundColor,v=>l.BackgroundColor=v),1)));
            blocks.Add(Number("wm.bgOpacity",l.BackgroundOpacity,0,100,v=>l.BackgroundOpacity=v,"%"));
        }
        blocks.Add(Number("wm.opacity",l.Opacity,0,100,v=>l.Opacity=v,"%"));
        return Stack(7,blocks.ToArray());
    }
    FrameworkElement Position(WatermarkLayer layer)
    {
        var field=new Grid{Height=98,ClipToBounds=true,Focusable=true,Cursor=Cursors.Cross,Background=BrushOf("Preview")};
        AutomationProperties.SetName(field,T("wm.drag"));
        var guides=new UniformGrid{Rows=3,Columns=3,IsHitTestVisible=false};
        for(int i=0;i<9;i++)guides.Children.Add(new Border{BorderBrush=BrushOf("CheckLine"),Opacity=.38,BorderThickness=new Thickness(0,0,i%3==2?0:1,i>=6?0:1)});
        var canvas=new Canvas{IsHitTestVisible=false,ClipToBounds=true};
        var marker=new Border{Width=24,Height=16,CornerRadius=new CornerRadius(3),Background=BrushOf("Fill"),
            BorderBrush=Brushes.White,BorderThickness=new Thickness(1.5)};
        canvas.Children.Add(marker);field.Children.Add(guides);field.Children.Add(canvas);
        var readout=Text("",11,false,"Muted");
        var anchors=new List<Button>();
        double W()=>Math.Max(1,field.ActualWidth-marker.Width-8);
        double H()=>Math.Max(1,field.ActualHeight-marker.Height-8);
        void Mark()
        {
            Canvas.SetLeft(marker,4+W()*WatermarkRenderer.Bound(layer.X,0,1,1));
            Canvas.SetTop(marker,4+H()*WatermarkRenderer.Bound(layer.Y,0,1,1));
            readout.Text="X  "+layer.X.ToString("P0")+"     Y  "+layer.Y.ToString("P0");
            for(int i=0;i<anchors.Count;i++)
            {
                var b=anchors[i];
                if(Math.Abs(layer.X-i%3/2d)<.0001 && Math.Abs(layer.Y-i/3/2d)<.0001)
                {b.Background=BrushOf("Soft");b.BorderBrush=BrushOf("Accent");}
                else {b.ClearValue(BackgroundProperty);b.ClearValue(Button.BorderBrushProperty);}
            }
        }
        void Place(double x,double y)
        {
            x=Math.Clamp(x,0,1);y=Math.Clamp(y,0,1);
            if(layer.X==x && layer.Y==y)return;
            layer.X=x;layer.Y=y;Mark();Notify();
        }
        Point offset=new(marker.Width/2,marker.Height/2);
        void Drag(Point p)=>Place((p.X-4-offset.X)/W(),(p.Y-4-offset.Y)/H());
        field.MouseLeftButtonDown+=(_,e)=>{
            var p=e.GetPosition(field);var x=Canvas.GetLeft(marker);var y=Canvas.GetTop(marker);
            offset=new Rect(x,y,marker.Width,marker.Height).Contains(p)?new Point(p.X-x,p.Y-y):new(marker.Width/2,marker.Height/2);
            field.Focus();field.CaptureMouse();Drag(p);e.Handled=true;
        };
        field.MouseMove+=(_,e)=>{if(field.IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)Drag(e.GetPosition(field));};
        field.MouseLeftButtonUp+=(_,e)=>{if(field.IsMouseCaptured){field.ReleaseMouseCapture();e.Handled=true;}};
        field.KeyDown+=(_,e)=>{
            double d=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?.1:.01;
            switch(e.Key){case Key.Left:Place(layer.X-d,layer.Y);break;case Key.Right:Place(layer.X+d,layer.Y);break;
                case Key.Up:Place(layer.X,layer.Y-d);break;case Key.Down:Place(layer.X,layer.Y+d);break;default:return;}e.Handled=true;
        };
        field.SizeChanged+=(_,_)=>Mark();Mark();
        var snaps=new UniformGrid{Rows=3,Columns=3,Width=92,Height=98};
        string[] arrows={"↖","↑","↗","←","•","→","↙","↓","↘"};
        for(int i=0;i<9;i++)
        {
            int p=i;var b=Tool(arrows[i],"wm.anchor"+i,()=>Place(p%3/2d,p/3/2d));
            b.Padding=new Thickness(0);b.MinHeight=0;b.Margin=new Thickness(1);snaps.Children.Add(b);anchors.Add(b);
        }
        Mark();
        return Stack(4,Row((field,1),(snaps,0)),readout,Text(T("wm.drag"),11,false,"Muted"));
    }

    internal static string ImportLogo(string path)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(input.Length>24_000_000)throw new InvalidDataException(T("wm.invalidLogo"));
        var f=BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
        int w=f.PixelWidth,h=f.PixelHeight;
        if(w<=0||h<=0||w>32768||h>32768||(long)w*h>60_000_000)throw new InvalidDataException(T("wm.invalidLogo"));
        input.Position=0;
        var img=new BitmapImage();img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;
        if(Math.Max(w,h)>1024){if(w>=h)img.DecodePixelWidth=1024;else img.DecodePixelHeight=1024;}
        img.StreamSource=input;img.EndInit();img.Freeze();
        using var data=new MemoryStream();var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));png.Save(data);
        return Convert.ToBase64String(data.ToArray());
    }
    bool PickLogo(WatermarkLayer l)
    {
        var dlg=new OpenFileDialog{Title=T("wm.image"),Filter=T("wm.image")+" (*.png, *.jpg, *.bmp)|*.png;*.jpg;*.jpeg;*.bmp",CheckFileExists=true};
        if(dlg.ShowDialog()!=true)return false;
        try{l.LogoData=ImportLogo(dlg.FileName);l.LogoName=Path.GetFileName(dlg.FileName);return true;}
        catch(Exception ex) when(ex is not OperationCanceledException)
        {MessageBox.Show(T("wm.invalidLogo")+"\n"+ex.Message,T("wm.image"),MessageBoxButton.OK,MessageBoxImage.Warning);return false;}
    }
    FrameworkElement Library()
    {
        const string file="watermark-templates";
        WatermarkLibrary Load()
        {
            var book=Hub.Load<WatermarkLibrary>(file);book.Templates??=new();
            book.Templates.RemoveAll(x=>x==null||x.Design==null||string.IsNullOrWhiteSpace(x.Name));return book;
        }
        var book=templateCache??=Load();
        var names=book.Templates.Select(t=>t.Name).ToList();
        if(template!=""&&!names.Contains(template))template="";
        var pick=Combo(names,names.IndexOf(template));var name=new TextBox{MaxLength=80,Text=template};
        AutomationProperties.SetName(name,T("wm.templateName"));
        bool Confirm(string question)=>MessageBox.Show(T(question),T("wm.library"),MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;
        void Write(Action<WatermarkLibrary> change)
        {
            string previous=template;
            try {var current=Load();change(current);Hub.Save(file,current);templateCache=current;Build();}
            catch(Exception ex){template=previous;MessageBox.Show(ex.Message,T("wm.library"),MessageBoxButton.OK,MessageBoxImage.Warning);}
        }
        var apply=Btn(T("wm.apply"),()=>{
            var target=Load().Templates.Find(x=>x.Name==template)?.Design.Copy();
            if(target==null)return;
            options.Enabled=target.Enabled;options.Layers=target.Layers;selected=0;Rebuild();
        });
        var remove=Tool("×","wm.deleteTemplate",()=>{
            if(Confirm("wm.deleteAsk"))Write(current=>{current.Templates.RemoveAll(x=>x.Name==template);template="";});
        });
        var save=Btn(T("wm.save"),()=>{
            string dest=name.Text.Trim();if(dest.Length==0)return;
            if(Load().Templates.Any(x=>string.Equals(x.Name,dest,StringComparison.OrdinalIgnoreCase))&&!Confirm("wm.replaceAsk"))return;
            Write(current=>{
                current.Templates.RemoveAll(t=>string.Equals(t.Name,dest,StringComparison.OrdinalIgnoreCase));
                current.Templates.Add(new(){Name=dest,Design=options.Copy()});template=dest;
            });
        });
        var rename=Btn(T("wm.rename"),()=>{
            string dest=name.Text.Trim();if(dest.Length==0)return;
            Write(current=>{
                if(current.Templates.Any(x=>x.Name!=template&&string.Equals(x.Name,dest,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(T("wm.duplicate"));
                var match=current.Templates.Find(t=>t.Name==template);if(match!=null){match.Name=dest;template=dest;}
            });
        });
        void Sync()
        {
            apply.IsEnabled=remove.IsEnabled=pick.SelectedIndex>=0;
            rename.IsEnabled=pick.SelectedIndex>=0&&name.Text.Trim().Length>0&&name.Text.Trim()!=template;
            save.IsEnabled=name.Text.Trim().Length>0;
        }
        name.TextChanged+=(_,_)=>Sync();
        pick.SelectionChanged+=(_,_)=>{if(pick.SelectedItem is string n){template=n;name.Text=n;Sync();}};
        AutomationProperties.SetName(pick,T("wm.library"));Sync();
        return Stack(6,Row((pick,1),(apply,0),(remove,0)),Field("wm.templateName",name),Row((save,1),(rename,1)));
    }
}
