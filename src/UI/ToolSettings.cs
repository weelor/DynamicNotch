namespace DynamicNotch;

internal sealed partial class Settings
{
    void Feature(string name, bool enabled, Action<bool> set)
    {
        Switch(name, enabled, value => { set(value); app.Changed(keys:true); });
    }
    void KeyLink(string name,string gesture) => Row(name, Click(gesture=="" ? T("Настроить","Set shortcut") : gesture,()=>Page(6)));
    void TranslatePage()
    {
        Group();
        Feature(T("Переводчик","Translator"),P.Translator,v=>P.Translator=v);
        Choice(T("Язык перевода","Translate to"), Languages.Codes.Select(Languages.Name).ToArray(),
            Array.IndexOf(Languages.Codes,P.TargetLanguage), i=>P.TargetLanguage=Languages.Codes[i]);
        Choice(T("Провайдер","Provider"),Translations.Providers.Select(x=>x.Name).ToArray(),P.Provider,
            i=>{ P.Provider=i; Dispatcher.InvokeAsync(()=>Page(9)); });
        KeyLink(T("Перевести выделенное","Translate selection"),P.TranslateKey);
        Note(P.Provider == 0 ? T("MyMemory получает текст по команде перевода. Действуют лимиты бесплатного API. Не переводите конфиденциальные данные.",
            "MyMemory receives text when translation is requested. Free API quotas apply. Avoid sensitive data.")
            : T("Нужен собственный LibreTranslate на 127.0.0.1:5000. Автоматического переключения на облако нет.",
                "Requires your own LibreTranslate on 127.0.0.1:5000. No automatic cloud fallback."));
        Note(T("Если приложение не отдаёт выделение через Windows, горячая клавиша вызовет Ctrl + C. Это заменит содержимое системного буфера.",
            "If Windows cannot retrieve the selection, the shortcut sends Ctrl + C. This replaces the system clipboard."));
        Group(T("На этом компьютере","On this computer"));
        Switch(T("История переводов","Translation history"),P.RememberTranslations,v=>P.RememberTranslations=v,
            T("До 30 записей под защитой Windows","Up to 30 entries protected by Windows"));
        var clear = Click(T("Очистить…","Clear…"),()=>{});
        clear.Click += async (_,_) =>
        {
            if (MessageBox.Show(this,T("Удалить все сохранённые переводы?","Delete all saved translations?"),"Dynamic Notch",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            try { await app.Translated.Clear(); clear.Content=T("Очищено","Cleared"); }
            catch { clear.Content=T("Ошибка","Error"); }
        };
        Row(T("Сохранённые переводы","Saved translations"),clear);
        Row(T("Голоса Windows","Windows voices"),Click(T("Открыть","Open"),()=>Launch.Open("ms-settings:speech")));
    }
    void OcrPage()
    {
        Group();
        Feature(T("Распознавание экрана","Screen recognition"),P.ScreenOcr,v=>P.ScreenOcr=v);
        Choice(T("Языки","Languages"),[T("Русский и английский","Russian and English"),T("Русский","Russian"),T("Английский","English")],P.OcrLanguage,i=>P.OcrLanguage=i);
        var installed=Row(T("Компоненты Windows","Windows language packs"),Click(T("Открыть","Open"),()=>Launch.Open("ms-settings:regionlanguage")),"…")!;
        async void Check()
        {
            try
            {
                var tags=await Task.Run(ScreenReader.Installed);
                installed.Text=tags.Length==0?T("Нет языков OCR","No OCR languages"):string.Join(", ",tags);
            }
            catch { installed.Text=T("OCR недоступен","OCR unavailable"); }
        }
        Check();
        Group();
        Switch(T("Копировать результат","Copy recognized text"),P.OcrCopy,v=>P.OcrCopy=v);
        Switch(T("Сразу переводить","Translate automatically"),P.OcrTranslate,v=>P.OcrTranslate=v,
            T("После каждого выделения текст получит выбранный провайдер","Sends text to the selected provider after each selection")).IsEnabled=P.Translator;
        KeyLink(T("Выделить область","Select region"),P.OcrKey);
        KeyLink(T("Распознать и перевести","Recognize and translate"),P.RegionTranslateKey);
        Note(T("Снимок выбранной области обрабатывается в памяти. На перевод передаётся только текст. Esc отменяет выделение.",
            "The selected area is processed in memory. Translation receives text only. Esc cancels selection."));
    }
    void VpnPage()
    {
        var vpn=app.Vpn;
        Group();
        Feature(T("Управление VPN","VPN controls"),P.Vpn,v=>{P.Vpn=v;Dispatcher.InvokeAsync(()=>Page(11));});
        var clients=vpn.Clients;
        Choice(T("Клиент","Client"),clients,Math.Max(0,Array.IndexOf(clients,vpn.Client)),i=>
        {
            P.VpnClient=clients[i]; vpn.Configure(discover:true); Dispatcher.InvokeAsync(()=>Page(11));
        });
        if (vpn.Client=="Windows")
        {
            var profiles=vpn.Profiles;
            if (profiles.Length>0) Choice(T("Профиль","Profile"),profiles,Math.Max(0,Array.IndexOf(profiles,P.VpnProfile)),i=>P.VpnProfile=profiles[i]);
            else Row(T("Профили Windows","Windows profiles"),Click(T("Обновить","Refresh"),async ()=>{await vpn.Refresh();if(page==11) Page(11);}));
        }
        if (vpn.Client=="INCY" && !vpn.Incy.Available)
            Row(T("INCY не найден","INCY not detected"),Click(T("Проверить снова","Check again"),()=>
            {
                vpn.Configure(discover:true); Page(11);
            }));
        else Row(vpn.Client=="Windows" ? "Windows VPN" : vpn.Client,Click(T("Открыть","Open"),()=>
        {
            if (!vpn.Open()) MessageBox.Show(this,T("Не удалось открыть клиент","Could not open client"));
        }));
        Note(vpn.Client=="INCY" ? T("Для подключения и отключения нужен зарегистрированный в Windows обработчик ссылок incy://. Профиль и состояние подключения доступны в INCY.",
            "Connect and disconnect require a registered incy:// handler on Windows. Choose your profile and check status in INCY.")
            : vpn.Client=="Happ" ? T("С Happ 4.6.1 и новее кнопка «Подключить» отправляет запрос для текущего профиля. Проверить статус, выбрать профиль и отключиться можно в Happ.",
            "With Happ 4.6.1 or later, Connect requests a connection using the current profile. Check status, choose a profile or disconnect in Happ.")
            : T("Используются существующие VPN-профили Windows с сохранённой авторизацией. Подключение подтверждает Windows.",
                "Uses existing Windows VPN profiles with saved authentication. Connection state comes from Windows."));
        Group();
        if (vpn.Client=="Windows")
        {
            Switch(T("Индикатор подключения","Connection indicator"),P.VpnIndicator,v=>P.VpnIndicator=v);
            Switch(T("Уведомления о состоянии","Connection notifications"),P.VpnAlerts,v=>P.VpnAlerts=v);
        }
        KeyLink(T("Горячая клавиша","Shortcut"),P.VpnKey);
        Note(vpn.Client=="Windows"
            ? T("Сочетание переключает доступное подключение Windows. Если профиля нет, откроется виджет.",
                "The shortcut toggles an available Windows connection or opens the widget when there is no profile.")
            : T("Сочетание открывает виджет. В меню «Клиент» можно сменить приложение.",
                "The shortcut opens the widget. Use Client to switch apps."));
    }
}
