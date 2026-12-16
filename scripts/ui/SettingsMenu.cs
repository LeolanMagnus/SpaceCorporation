using Godot;

namespace SpaceCorporation;

/// <summary>
/// Меню настроек громкости (Esc-меню). Всё дерево UI описано в
/// scenes/ui/SettingsMenu.tscn — код только находит узлы, показывает текущие
/// значения и применяет движения слайдеров.
///
/// Громкости — это шины AudioServer (Master / SFX / Engines / Ambient из
/// default_bus_layout.tres). Сохраняются в user://settings.cfg и применяются
/// при старте через ApplySavedVolumes(). Отдельно хранится громкость фонового
/// эмбиента (player-громкость AudioManager — «вторая ручка» поверх шины Ambient).
///
/// Esc не обрабатывает сам: закрытие по Esc — забота MainMenu (родителя).
/// </summary>
public partial class SettingsMenu : Control
{
    private const string Section = "audio";
    private const string SettingsPath = "user://settings.cfg";

    private HSlider _sldMaster = null!;
    private HSlider _sldSfx = null!;
    private HSlider _sldEngines = null!;
    private HSlider _sldAmbient = null!;

    private Label _lblMasterVal = null!;
    private Label _lblSfxVal = null!;
    private Label _lblEnginesVal = null!;
    private Label _lblAmbientVal = null!;

    /// <summary>Пока заполняем слайдеры из кода — value_changed не сохранять.
    /// (Присваивание Value эмитит сигнал, иначе каждое открытие меню
    /// перезаписывало бы конфиг текущим состоянием сервера.)</summary>
    private bool _suppress;

    public override void _Ready()
    {
        _sldMaster = GetNode<HSlider>("Panel/VBox/Grid/RowMaster/SldMaster");
        _sldSfx = GetNode<HSlider>("Panel/VBox/Grid/RowSfx/SldSfx");
        _sldEngines = GetNode<HSlider>("Panel/VBox/Grid/RowEngines/SldEngines");
        _sldAmbient = GetNode<HSlider>("Panel/VBox/Grid/RowAmbient/SldAmbient");

        _lblMasterVal = GetNode<Label>("Panel/VBox/Grid/RowMaster/LblMasterVal");
        _lblSfxVal = GetNode<Label>("Panel/VBox/Grid/RowSfx/LblSfxVal");
        _lblEnginesVal = GetNode<Label>("Panel/VBox/Grid/RowEngines/LblEnginesVal");
        _lblAmbientVal = GetNode<Label>("Panel/VBox/Grid/RowAmbient/LblAmbientVal");

        RefreshFromServers();
    }

    /// <summary>Открыть: подтянуть громкости из AudioServer (к этому моменту
    /// ApplySavedVolumes уже применил сохранённые) и показать панель.</summary>
    public void Open()
    {
        _suppress = true;
        RefreshFromServers();
        _suppress = false;
        Visible = true;
    }

    /// <summary>Закрыть панель настроек (MainMenu решает, возвращаться ли в себя).</summary>
    public void CloseMenu()
    {
        Visible = false;
    }

    /// <summary>Кнопка «Назад»: закрыть настройки и вернуть главное Esc-меню.</summary>
    private void OnBack()
    {
        CloseMenu();
        if (GetParent() is MainMenu menu)
            menu.OpenMainMenu();
    }

    // ── Слайдеры: показать → применить → сохранить ─────────────────────────

    private void RefreshFromServers()
    {
        _suppress = true;
        SetSlider(_sldMaster, _lblMasterVal, BusDb("Master"), "master");
        SetSlider(_sldSfx, _lblSfxVal, BusDb("SFX"), "sfx");
        SetSlider(_sldEngines, _lblEnginesVal, BusDb("Engines"), "engines");
        SetSlider(_sldAmbient, _lblAmbientVal, BusDb("Ambient"), "ambient-bus");
        _suppress = false;
    }

    private static double BusDb(string bus)
    {
        int idx = AudioServer.GetBusIndex(bus);
        return idx >= 0 ? AudioServer.GetBusVolumeDb(idx) : 0.0;
    }

    private static void SetSlider(HSlider sld, Label lbl, double value, string key)
    // (аргументы: слайдер, подпись, значение дБ, имя ключа)
    {
        sld.Value = value;
        lbl.Text = FormatDb(key, (float)value);
    }

    /// <summary>Подпись: громкость шины в дБ; для слайдера Ambient — сумма
    /// с громкостью плеера AudioManager (итоговый уровень, который слышен).</summary>
    private static string FormatDb(string key, float db)
    {
        if (db <= -49.5f)
            return "MUTE";
        if (key == "ambient-bus")
        {
            float player = AudioManager.Instance?.AmbientPlayerVolumeDb ?? 0f;
            return $"{db + player:F1} дБ";
        }
        return $"{db:F1} дБ";
    }

    private void OnMasterChanged(double v) => ApplyAndSave("Master", "master", v);
    private void OnSfxChanged(double v) => ApplyAndSave("SFX", "sfx", v);
    private void OnEnginesChanged(double v) => ApplyAndSave("Engines", "engines", v);
    private void OnAmbientChanged(double v) => ApplyAndSave("Ambient", "ambient-bus", v);

    private void ApplyAndSave(string bus, string key, double v)
    {
        if (key == "ambient-bus")
            _lblAmbientVal.Text = FormatDb(key, (float)v);
        else if (key == "master") _lblMasterVal.Text = FormatDb(key, (float)v);
        else if (key == "sfx") _lblSfxVal.Text = FormatDb(key, (float)v);
        else _lblEnginesVal.Text = FormatDb(key, (float)v);

        int idx = AudioServer.GetBusIndex(bus);
        if (idx >= 0)
            AudioServer.SetBusVolumeDb(idx, (float)v);

        if (!_suppress)
            Save(key, (float)v);
    }

    // ── Сброс к значениям по умолчанию ─────────────────────────────────────

    /// <summary>Кнопка «Сбросить по умолчанию»: значения default_bus_layout.tres
    /// (Master 0, SFX 0, Engines −2, Ambient −4) и player-громкость эмбиента −2.
    /// Числа продублированы здесь, чтобы сброс работал без перезапуска.</summary>
    private void OnReset()
    {
        ApplyAndSave("Master", "master", 0f);
        ApplyAndSave("SFX", "sfx", 0f);
        ApplyAndSave("Engines", "engines", -2f);
        ApplyAndSave("Ambient", "ambient-bus", -4f);

        if (AudioManager.Instance != null)
        {
            AudioManager.Instance.AmbientPlayerVolumeDb = -2f;
            AudioManager.Instance.SaveAmbientSettings();
        }

        _suppress = true;
        RefreshFromServers();
        _suppress = false;
    }

    // ── Хранилище ──────────────────────────────────────────────────────────

    private static void Save(string key, float db)
    {
        var cfg = LoadConfig();
        cfg.SetValue(Section, key, db);
        cfg.Save(SettingsPath);
    }

    private static ConfigFile LoadConfig()
    {
        var cfg = new ConfigFile();
        if (FileAccess.FileExists(SettingsPath))
            cfg.Load(SettingsPath);
        return cfg;
    }

    /// <summary>Прочитать сохранённые громкости и применить к AudioServer.
    /// Вызывается MainMenu в _Ready; отдельно возвращает сохранённую
    /// player-громкость эмбиента (AudioManager сам применит её в _Ready).</summary>
    public static void ApplySavedVolumes()
    {
        if (!FileAccess.FileExists(SettingsPath))
            return;
        var cfg = LoadConfig();

        ApplyBus(cfg, "Master", "master");
        ApplyBus(cfg, "SFX", "sfx");
        ApplyBus(cfg, "Engines", "engines");
        ApplyBus(cfg, "Ambient", "ambient-bus");

        if (cfg.HasSectionKey(Section, "ambient-player") && AudioManager.Instance != null)
            AudioManager.Instance.AmbientPlayerVolumeDb =
                cfg.GetValue(Section, "ambient-player", 0.0f).AsSingle();
    }

    private static void ApplyBus(ConfigFile cfg, string bus, string key)
    {
        if (!cfg.HasSectionKey(Section, key))
            return;
        Variant value = cfg.GetValue(Section, key, 0.0f);
        int idx = AudioServer.GetBusIndex(bus);
        if (idx >= 0)
            AudioServer.SetBusVolumeDb(idx, value.AsSingle());
    }
}
