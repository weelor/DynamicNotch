using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Net.Http;
using ShapePath = System.Windows.Shapes.Path;

namespace DynamicNotch;

internal sealed partial class ToolPanel : UserControl
{
    readonly App app;
    readonly Overlay host;
    Preferences P => app.P;
    internal ToolKind Kind { get; private set; }
    internal bool MenuOpen { get; private set; }
    readonly CancellationTokenSource life = new();
    CancellationTokenSource? job;
    readonly Voice voice = new();
    readonly Timer elapsed;
    TextBox input = null!, output = null!;
    Button? fromButton, toButton, primary, readSource, readTarget, copy;
    string from = "", to, detected = "";
    bool history, busy;
    int version;
    ContextMenu? popup;
    static readonly Brush white = Brushes.White;
    static Brush Paint(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static Brush grey => Paint("#B7B8C2");
    static Brush blue => Paint("#86BFFF");
    static TextBlock Label(string text, double size=13, Brush? ink=null, bool bold=false) => new()
    {
        Text=text, Foreground=ink ?? white, FontSize=size, TextTrimming=TextTrimming.CharacterEllipsis,
        VerticalAlignment=VerticalAlignment.Center, FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal
    };
    internal ToolPanel(App owner,Overlay overlay,ToolKind kind)
    {
        app=owner; host=overlay; Kind=kind; to=P.TargetLanguage;
        InitializeComponent(); Focusable=true;
        elapsed=Pulse(1000,Duration);
        PreviewKeyDown += (_,e)=>
        {
            if (e.Key==Key.Escape) { if (history) Translator(input.Text,false,output.Text); else host.CloseBoard(); e.Handled=true; }
            if (e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Control && Kind==ToolKind.Translator && !history)
            { e.Handled=true; Translate(); }
        };
        DataObject.AddCopyingHandler(this,(_,e)=>{ if(!e.IsDragDrop)e.DataObject.SetData("ExcludeClipboardContentFromMonitorProcessing",new MemoryStream([1])); });
    }
    internal void Start(string text,bool run,byte[]? image)
    {
        switch (Kind)
        {
            case ToolKind.Translator: Translator(text,run); break;
            case ToolKind.Ocr: Ocr(text,image,run); break;
            case ToolKind.Vpn:
                app.Vpn.Configure(discover:true);
                app.Vpn.Changed+=VpnView; VpnView(); _=app.Vpn.Refresh(); break;
        }
    }
    internal void FocusInput()
    {
        if (input!=null && !input.IsReadOnly && !history) input.Focus(); else Focus();
    }
    internal void Detach()
    {
        life.Cancel(); Cancel(); voice.Dispose(); elapsed.Stop();
        app.Vpn.Changed-=VpnView;
        if (popup!=null) popup.IsOpen=false;
    }
    void Reset()
    {
        Cancel(); voice.Dispose(); history=false;
        Header.Children.Clear(); Body.Children.Clear(); Actions.Children.Clear();
        primary=readSource=readTarget=copy=fromButton=toButton=null;
        Status.Text=""; Status.ToolTip=null;
        if (P.Motion) Body.BeginAnimation(OpacityProperty,new DoubleAnimation(.1,1,TimeSpan.FromMilliseconds(225)) { DecelerationRatio=.8 });
    }
    void Message(string value,bool error=false)
    {
        Status.Text=value; Status.ToolTip=value;
        Status.Foreground=error ? Paint("#FF9797") : grey;
    }
    void Cancel()
    {
        version++; job?.Cancel(); job?.Dispose(); job=null; Busy(false);
    }
    void Busy(bool on)
    {
        busy=on;
        Loading.Visibility=on ? Visibility.Visible : Visibility.Hidden;
        Progress.BeginAnimation(TranslateTransform.XProperty,on && P.Motion ?
            new DoubleAnimation(-96,Width,TimeSpan.FromMilliseconds(900)){RepeatBehavior=RepeatBehavior.Forever} : null);
        UpdateButtons();
    }
    void UpdateButtons()
    {
        if (primary!=null) primary.IsEnabled=!busy && !string.IsNullOrWhiteSpace(input.Text);
        if (readSource!=null) readSource.IsEnabled=!string.IsNullOrWhiteSpace(input.Text);
        if (readTarget!=null) readTarget.IsEnabled=output.Text.Length>0;
        if (copy!=null) copy.IsEnabled=(Kind==ToolKind.Ocr?input:output).Text.Length>0;
    }
    Button Control(string icon,string name,Action action,bool text=false,bool accent=false)
    {
        var line=new StackPanel { Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center };
        if (icon!="") line.Children.Add(Settings.Glyph(icon,accent ? white : grey,17));
        if (text)
        {
            var title=Label(name,13,white,true);
            title.Margin=new(icon==""?0:7,0,0,0); line.Children.Add(title);
        }
        var b = new Button { Content=line, Height=32, ToolTip=name, Padding=new(text?11:8,0,text?11:8,0),
            HorizontalContentAlignment=HorizontalAlignment.Center, Margin=new(1,0,1,0), Foreground=white,
            Background=accent ? Paint("#2178EE") : text ? Paint("#242429") : Brushes.Transparent };
        AutomationProperties.SetName(b,name);
        b.Click+=(_,_)=>action();
        if (P.Motion)
        {
            var scale = new ScaleTransform();
            b.RenderTransformOrigin=new(.5,.5); b.RenderTransform=scale;
            void Animate(double value)
            {
                var a=new DoubleAnimation(value,TimeSpan.FromMilliseconds(140)){DecelerationRatio=.85};
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,a); scale.BeginAnimation(ScaleTransform.ScaleYProperty,a);
            }
            b.MouseEnter+=(_,_)=>Animate(1.055); b.MouseLeave+=(_,_)=>Animate(1);
        }
        return b;
    }
    static void Add(DockPanel panel,FrameworkElement child,bool right=false)
    {
        DockPanel.SetDock(child,right?Dock.Right:Dock.Left); panel.Children.Add(child);
    }
    void Heading(string label,string icon,int page)
    {
        Add(Header,Control("x",T("Закрыть","Close"),()=>host.CloseBoard()),true);
        Add(Header,Control("settings",T("Настройки","Settings"),()=>Options(page)),true);
        if (label=="") return;
        var glyph=Settings.Glyph(icon,white,19); glyph.Margin=new(6,0,10,0); Add(Header,glyph);
        Add(Header,Label(label,17,white,true));
    }
    void Options(int page)
    {
        host.CloseBoard(false); app.Settings(); app.Options!.Page(page);
    }
    void Menu(Button b,string[] labels,int current,Action<int> select)
    {
        var menu=popup=new ContextMenu { PlacementTarget=b,Placement=PlacementMode.Bottom,Style=(Style)FindResource("Menu") };
        for(int i=0;i<labels.Length;i++)
        {
            int k=i;
            var entry=new MenuItem{Header=labels[i],IsChecked=i==current};
            entry.Click+=(_,_)=>select(k); menu.Items.Add(entry);
        }
        MenuOpen=true; menu.Closed+=(_,_)=>MenuOpen=false;menu.IsOpen=true;
    }
    static Border Surface(UIElement content,string color="#19191D") => new()
        { Background=Paint(color),CornerRadius=new(14),Padding=new(14,11,12,10),Child=content };
    static TextBox Field(string text,bool readOnly,string name)
    {
        var box=new TextBox { Text=text, IsReadOnly=readOnly, VerticalAlignment=VerticalAlignment.Stretch,UndoLimit=16 };
        AutomationProperties.SetName(box,name);return box;
    }
    static Grid WithHint(TextBox field,string hint)
    {
        var layer=new Grid();
        var prompt=Label(hint,15,Paint("#868690")); prompt.VerticalAlignment=VerticalAlignment.Top;
        void Sync()=>prompt.Visibility=field.Text==""?Visibility.Visible:Visibility.Collapsed;
        field.TextChanged+=(_,_)=>Sync();Sync(); layer.Children.Add(prompt);layer.Children.Add(field);return layer;
    }
    void Translator(string text,bool run,string result="")
    {
        Reset(); Kind=ToolKind.Translator;
        Heading("","",9);
        Add(Header,Control("clock",T("История переводов","History"),History),true);
        fromButton=Control("",T("Исходный язык","Source language"),()=>LanguageMenu(true));
        toButton=Control("",T("Язык перевода","Target language"),()=>LanguageMenu(false));
        Add(Header,fromButton); Add(Header,Control("swap",T("Поменять языки","Swap languages"),Swap));
        Add(Header,toButton);
        var pair=new Grid(); pair.RowDefinitions.Add(new());pair.RowDefinitions.Add(new());
        input=Field(text,false,T("Оригинал","Original"));
        output=Field(result,true,T("Перевод","Translation"));
        output.Foreground=Paint("#AED1FF");
        var top=Surface(WithHint(input,T("Введите текст","Enter text")));
        var bottom=Surface(WithHint(output,T("Перевод","Translation")),"#151C27");
        top.Margin=new(0,0,0,3);bottom.Margin=new(0,3,0,0);Grid.SetRow(bottom,1);
        pair.Children.Add(top);pair.Children.Add(bottom);Body.Children.Add(pair);
        primary=Control("",T("Перевести","Translate"),Translate,true,true);
        readSource=Control("volume",T("Озвучить оригинал","Speak original"),()=>Speak(input.Text,from==""?detected:from));
        readTarget=Control("volume",T("Озвучить перевод","Speak translation"),()=>Speak(output.Text,to));
        copy=Control("copy",T("Копировать","Copy"),()=>Copy(output.Text),true);
        Add(Actions,readSource); Add(Actions,primary); Add(Actions,copy,true); Add(Actions,readTarget,true);
        input.TextChanged+=(_,_)=>InvalidateResult();
        LanguageLabels(); Sizes(); UpdateButtons(); ProviderHint();
        if (run) Translate();
    }
    void ProviderHint() => Message(Translations.Providers[P.Provider].Name + "    ·    Ctrl + Enter");
    void InvalidateResult()
    {
        Cancel(); output.Clear(); detected=""; LanguageLabels(); Sizes(); UpdateButtons(); ProviderHint();
    }
    void Sizes()
    {
        int n=Math.Max(input.Text.Length,output.Text.Length);
        host.ResizeTool(n>250 ? 510 : 472,n>600 ? 480 : n>145 ? 410 : 348);
    }
    void LanguageLabels()
    {
        if(fromButton==null || toButton==null) return;
        void Set(Button b,string name,Brush ink)
        {
            var line=new StackPanel { Orientation=Orientation.Horizontal };
            var label=Label(name,13,ink,true);label.MaxWidth=119;
            var mark=Settings.Glyph("chevron",ink,11);mark.Margin=new(6,0,0,0);
            line.Children.Add(label);line.Children.Add(mark);
            b.Content=line;b.Background=Paint("#202025"); b.Padding=new(10,0,10,0);
            b.HorizontalAlignment=HorizontalAlignment.Left;
        }
        Set(fromButton,Languages.Name(from=="" && detected!="" ? detected : from),white);
        Set(toButton,Languages.Name(to),blue);
    }
    void LanguageMenu(bool source)
    {
        string[] codes=source ? ["",..Languages.Codes] : Languages.Codes;
        Menu(source?fromButton!:toButton!,codes.Select(Languages.Name).ToArray(),Array.IndexOf(codes,source?from:to), i=>
        {
            if(source) from=codes[i];
            else { to=codes[i]; P.TargetLanguage=to; app.Changed(); }
            InvalidateResult();
        });
    }
    void Swap()
    {
        var old = from!=""?from:detected!=""?detected:to=="ru"?"en":"ru";
        if (!Languages.Codes.Contains(old) || old==to) old=to=="ru"?"en":"ru";
        (from,to)=(to,old);
        var previous=input.Text; var translated=output.Text;
        InvalidateResult();
        if(translated!="") { input.Text=translated; output.Text=previous; }
        LanguageLabels();Sizes();UpdateButtons();
    }
    async void Translate()
    {
        if (busy || !P.Translator || life.IsCancellationRequested || string.IsNullOrWhiteSpace(input.Text)) return;
        Cancel(); var current=version;
        job=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        var token=job.Token;
        var provider=Translations.Providers[P.Provider]; var save=P.RememberTranslations;
        output.Clear(); Busy(true); Message(T("Переводим","Translating")+"   ·   "+provider.Name);
        try
        {
            var translated=await Translations.Run(input.Text,from,to,provider,token);
            if(current!=version || token.IsCancellationRequested) return;
            detected=translated.From; output.Text=translated.Result;
            LanguageLabels(); Sizes(); Busy(false); Message(provider.Name);
            if (save && P.RememberTranslations)
            {
                try { await app.Translated.Add(translated); }
                catch { if(current==version) Message(T("Не удалось сохранить историю","Could not save history"),true); }
            }
        }
        catch (Exception e)
        {
            if(current!=version) return;
            Message(e switch
            {
                TranslationException => e.Message,
                OperationCanceledException => T("Время ожидания истекло","Request timed out"),
                HttpRequestException when provider is LocalLibre => T("Проверьте локальный LibreTranslate и языки","Check local LibreTranslate and languages"),
                HttpRequestException => T("Проверьте интернет или повторите позже","Check your connection or retry later"),
                _ => T("Перевод недоступен","Translation unavailable")
            },true);
        }
        finally { if(current==version) Busy(false); }
    }
    async void Copy(string value)
    {
        int current=version;
        try
        {
            await app.Clips.Write(ClipData.FromText(value),true,life.Token);
            if(current==version && !life.IsCancellationRequested) Message(T("Скопировано","Copied"));
        }
        catch { if(!life.IsCancellationRequested) Message(T("Буфер недоступен","Clipboard unavailable"),true); }
    }
    async void Speak(string text,string language)
    {
        try { await voice.Speak(text,language,life.Token); }
        catch (Exception e) { if(!life.IsCancellationRequested) Message(e is TranslationException ? e.Message : T("Озвучивание недоступно","Speech unavailable"),true); }
    }
    async void History()
    {
        Reset(); history=true; var current=version;
        host.ResizeTool(472,378);
        Add(Header,Control("left",T("Назад","Back"),()=>Translator(input.Text,false,output.Text)));
        Heading(T("История переводов","History"),"clock",9);
        var items=new StackPanel();
        Body.Children.Add(new ScrollViewer { Content=items,VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        try
        {
            var data=await app.Translated.Read();
            if(current!=version) return;
            Message($"{data.Length} / 30");
            if (data.Length==0) items.Children.Add(Label(T("Пока нет переводов","No translations yet"),15,grey));
            foreach(var item in data)
            {
                var pair=new StackPanel();
                string Line(string s)=>s[..Math.Min(120,s.Length)].ReplaceLineEndings(" ");
                pair.Children.Add(Label(Line(item.Original),12,grey));
                pair.Children.Add(Label(Line(item.Result),14,white,true));
                var button=Control("",Languages.Name(item.From)+" → "+Languages.Name(item.To),()=>
                {
                    from=item.From; to=item.To; Translator(item.Original,false,item.Result);
                });
                button.Content=pair; button.Height=56; button.Background=Paint("#1B1B1F");button.Margin=new(1,2,3,2);
                button.HorizontalContentAlignment=HorizontalAlignment.Stretch; button.Padding=new(13,0,13,0);
                items.Children.Add(button);
            }
            if(data.Length>0) Add(Actions,Control("",T("Очистить…","Clear…"),async ()=>
            {
                host.DialogOpen=true;
                try
                {
                    if(MessageBox.Show(host,T("Удалить все переводы?","Delete all translations?"),"Dynamic Notch",MessageBoxButton.YesNo,
                        MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes) { await app.Translated.Clear(); History(); }
                }
                catch { Message(T("Не удалось очистить","Clear failed"),true); }
                finally { host.DialogOpen=false; }
            },true),true);
        }
        catch { Message(T("История недоступна","History unavailable"),true); }
    }
    async void Ocr(string text,byte[]? image,bool translate)
    {
        Reset(); Heading(T("Текст с экрана","Screen OCR"),"scan",10);
        input=Field(text,true,T("Распознанный текст","Recognized text"));
        Body.Children.Add(Surface(WithHint(input,T("Выделите область с текстом","Select an area with text"))));
        copy=Control("copy",T("Копировать","Copy"),()=>Copy(input.Text),true);
        var edit=Control("edit",T("Редактировать","Edit"),()=>
        {
            input.IsReadOnly=false;input.Focus();input.CaretIndex=input.Text.Length;
            Message(T("Можно редактировать текст","You can edit the text"));
        });
        Add(Actions,Control("reset",T("Повторить выделение","Select again"),()=>app.Region(translate)));
        Add(Actions,edit);
        if(P.Translator)
        {
            primary=Control("languages",T("Перевести","Translate"),()=>Translator(input.Text,true),true,true);
            Add(Actions,primary,true);
        }
        Add(Actions,copy,true);
        input.TextChanged+=(_,_)=>UpdateButtons(); UpdateButtons();
        if (image==null)
        {
            Message(text==""?T("Не удалось получить снимок. Повторите выделение.","Capture failed. Try another selection."):T("Распознано локально","Recognized locally"),text=="");
            return;
        }
        int current=version;
        Busy(true);edit.IsEnabled=false;Message(T("Распознавание на устройстве…","Recognizing on device…"));
        try
        {
            var value=await Task.Run(()=>ScreenReader.Recognize(image,P.OcrLanguage,life.Token),life.Token);
            if (version!=current) return;
            input.Text=value; Busy(false);edit.IsEnabled=true;
            if(value.Length==0) { Message(T("Текст не найден. Увеличьте фото и выделите только строки текста.","No text found. Zoom in and select just the lines of text."));return; }
            host.ResizeTool(472,value.Length>350?402:268);
            Message(T("Распознано локально","Recognized locally"));
            if(P.OcrCopy) Copy(value);
            if(translate && P.Translator) Translator(value,true);
        }
        catch(Exception e)
        {
            if(version!=current) return;
            Busy(false); edit.IsEnabled=true;
            Message(e is TranslationException ? e.Message : T("OCR недоступен. Проверьте языки Windows.","OCR unavailable. Check Windows language packs."),true);
        }
    }
    TextBlock? duration;
    void Duration()
    {
        if (duration!=null) duration.Text=app.Vpn.Duration;
    }
    void ClientButtons(string client, bool allowDisconnect)
    {
        var vpn=app.Vpn;
        var buttons=new List<Button>();
        void AddAction(bool connect)
        {
            var button=Control("",connect ? T("Подключить","Connect") : T("Отключить","Disconnect"),async ()=>
            {
                if (buttons.Any(b=>!b.IsEnabled) || vpn.Client!=client) return;
                foreach (var b in buttons) b.IsEnabled=false;
                int view=version;
                bool sent=client=="INCY" ? await vpn.RequestIncy(connect) : await vpn.RequestHappConnection();
                if (life.IsCancellationRequested || version!=view) return;
                Message(sent ? T($"Запрос передан. Проверьте подключение в {client}.",$"Request sent. Check the connection in {client}.")
                    : T($"Не удалось передать запрос в {client}.",$"Could not send request to {client}."),!sent);
                if (sent) await Task.Delay(1800);
                if (!life.IsCancellationRequested && version==view)
                    foreach (var b in buttons) b.IsEnabled=true;
            },true,connect);
            buttons.Add(button);
            Add(Actions,button,true);
        }
        AddAction(true);
        if (allowDisconnect) AddAction(false);
    }
    void VpnView()
    {
        var vpn=app.Vpn;
        elapsed.Stop();Reset();
        Heading("VPN","shield",11);
        Header.LastChildFill=false;
        Button clients=null!;
        clients=Control("chevron",T("Клиент","Client"),()=>
        {
            var list=vpn.Clients;
            Menu(clients,list,Array.IndexOf(list,vpn.Client),i=>
            {
                if (P.VpnClient==list[i]) return;
                P.VpnClient=list[i];
                int current=version;
                vpn.Configure(discover:true);
                app.Changed();
                if (current==version) VpnView();
            });
        },true);
        clients.Margin=new(12,0,0,0);
        Add(Header,clients);
        bool happ=vpn.Client=="Happ";
        bool incy=vpn.Client=="INCY";
        var clientVersion=happ ? HappClient.ReadVersion() : incy ? vpn.Incy.Version : null;
        bool connectHapp=happ && HappClient.SupportsConnect(clientVersion);
        var line=new DockPanel();
        var tile=new Grid { Width=56,Height=56,Margin=new(0,0,13,0) };
        var ink=vpn.State switch
        {
            VpnState.Connected=>Paint("#66E797"), VpnState.Error=>Paint("#FF7D87"),
            VpnState.Connecting or VpnState.Disconnecting=>blue, _=>grey
        };
        tile.Children.Add(new Border { Background=ink,Opacity=.1,CornerRadius=new(18) });
        tile.Children.Add(Settings.Glyph("shield",ink,31));
        if(!happ && !incy && vpn.Busy && P.Motion)
        {
            var path=new ShapePath { Data=Symbols.Shape("shield"), Stroke=white, StrokeThickness=1.6,
                Width=24,Height=24,StrokeDashArray=new DoubleCollection([10,32]), StrokeDashCap=PenLineCap.Round };
            path.BeginAnimation(ShapePath.StrokeDashOffsetProperty,new DoubleAnimation(0,vpn.State==VpnState.Disconnecting?42:-42,
                TimeSpan.FromSeconds(1.05)){ RepeatBehavior=RepeatBehavior.Forever });
            tile.Children.Add(new Viewbox { Child=path,Width=31,Height=31 });
        }
        Add(line,tile);
        duration=Label("",13,ink,true); Duration();
        if (clientVersion!=null) duration.Text=clientVersion.ToString();
        Add(line,duration,true);
        if (vpn.State==VpnState.Connected && vpn.Started.HasValue) elapsed.Start();
        var details=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
        details.Children.Add(Label(happ || incy ? vpn.Client : vpn.Profile!=""?vpn.Profile:"Windows VPN",16,white,true));
        details.Children.Add(Label(vpn.Status,13,ink)); Add(line,details);
        Body.Children.Add(Surface(line));
        if (incy)
        {
            if (!vpn.Incy.Available)
            {
                Message(T("Нужен клиент INCY с поддержкой ссылок incy://","INCY with incy:// link support is required."));
                Add(Actions,Control("",T("Проверить снова","Check again"),()=>
                {
                    vpn.Configure(discover:true); VpnView();
                    if (!vpn.Incy.Available) Message(T("Windows не нашла обработчик ссылок INCY.","No INCY link handler found in Windows."),true);
                },true,true),true);
                return;
            }
            Message(T("Используется выбранный в INCY профиль.","Uses the profile selected in INCY."));
            ClientButtons("INCY",true);
        }
        else if (happ)
        {
            if (!HappClient.Installed)
            {
                Message(T("Выберите другой клиент в настройках.","Choose another client in Settings."),true);
                return;
            }
            Message(connectHapp ? T("Выбор профиля и отключение доступны в Happ.","Choose a profile or disconnect in Happ.")
                : T("Для подключения из острова нужен Happ 4.6.1 или новее.","Connecting here requires Happ 4.6.1 or later."));
            if (connectHapp) ClientButtons("Happ",false);
        }
        else Message(vpn.State==VpnState.Error ? T("Проверьте профиль и вход в Windows.","Check your profile and Windows sign-in.")
            : T("Системный VPN Windows","Windows VPN"),vpn.State==VpnState.Error);
        if (!happ && !incy && vpn.Profiles.Length>1 && vpn.Active=="" && !vpn.Busy)
        {
            Button? choose=null;
            choose=Control("chevron",T("Профиль","Profile"),()=>
            {
                var entries=vpn.Profiles;
                Menu(choose!,entries,Array.IndexOf(entries,vpn.Profile),i=>{P.VpnProfile=entries[i];app.Changed();VpnView();});
            },true);
            Add(Actions,choose);
        }
        if(vpn.CanSwitch)
            Add(Actions,Control("",vpn.Active!=""?T("Отключить","Disconnect"):T("Подключить","Connect"),async ()=>await vpn.Toggle(),true,true),true);
        var label=happ || incy ? vpn.Client : "Windows VPN";
        var open=Control("right",T($"Открыть {label}",$"Open {label}"),()=>
        {
            if(!vpn.Open()) Message(T("Не удалось открыть приложение","Could not open application"),true);
        },incy ? Width>=380 : happ || !vpn.CanSwitch,happ && !connectHapp);
        Add(Actions,open,!connectHapp && !incy);
    }
}
