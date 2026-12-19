using Godot;

namespace SpaceCorporation;

/// <summary>
/// Esc-меню паузы (этап «настройки»). Дерево UI — scenes/ui/MainMenu.tscn,
/// внутри инстанс scenes/ui/SettingsMenu.tscn; код только переключает видимость
/// и ставит/снимает паузу.
///
/// Esc (ui_cancel, обрабатывается в _unhandled_input ПОСЛЕ дочерних UI —
/// сначала SettingsMenu закрывает сама себя, потом очередь доходит сюда):
///   закрыто → открылось; открыто (с настройками или без) → закрылось.
/// Кнопки: «Debug» — закрыть меню и открыть дебаг-панель (через DebugInfoBus,
/// тот же путь, что F3 + клик по «Debug Mode»), «Настройки» — вложенное меню
/// громкостей, «Продолжить» — закрыть.
///
/// Пауза ставится сама и снимается сама (чужую паузу — дебаг-слой и т.п. —
/// не трогаем). На паузе меню живёт за счёт process_mode = Always в сцене.
/// </summary>
public partial class MainMenu : CanvasLayer
{
    /// <summary>Имя служебной кнопки через которую меню открывает дебаг-панель.</summary>
    private const string DebugOpenButton = "__MenuDebugOpen";

    private Control _root = null!;
    private SettingsMenu _settings = null!;
    private DiplomacyPanel _diplomacy = null!;

    /// <summary>Меню открыто (видим Root, не вложенную SettingsMenu).</summary>
    public bool IsOpen { get; private set; }

    private bool _wePausedTheTree;

    // Курсор: при открытом меню (например, в FPS-ботинках с Captured-мышью)
    // нужен видимый; при закрытии возвращаем прежний режим.
    private Input.MouseModeEnum _mouseModeBeforeOpen = Input.MouseModeEnum.Visible;

    public override void _Ready()
    {
        _root = GetNode<Control>("Root");
        _settings = GetNode<SettingsMenu>("SettingsMenu");
        _diplomacy = new DiplomacyPanel { Name = "DiplomacyPanel" };
        AddChild(_diplomacy);

        // Сохранённые громкости — в AudioServer до первого кадра; эмбиентную
        // player-громкость ApplySavedVolumes кладёт в AudioManager сам.
        SettingsMenu.ApplySavedVolumes();

        _root.Visible = false;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed("ui_cancel"))
        {
            // Сначала вложенные панели: если открыта — Esc закрывает только её.
            if (_settings.Visible)
            {
                _settings.CloseMenu();
                GetViewport().SetInputAsHandled();
                return;
            }
            if (_diplomacy.Visible)
            {
                _diplomacy.Close();
                GetViewport().SetInputAsHandled();
                return;
            }
            if (IsOpen)
                Close();
            else
                OpenMenu();
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>Открыть Esc-меню (публичный API: можно дёргать из кода/тестов).</summary>
    public void OpenMenu()
    {
        IsOpen = true;
        _root.Visible = true;
        _settings.CloseMenu();
        if (_diplomacy != null)
            _diplomacy.Visible = false;
        ApplyPause();
        // Курсор: в FPS-ботинках мышь Captured — меню без курсора неокликабельно.
        // Прежний режим запоминаем, при Close возвращаем (EnterTree покрывает
        // и сцену, которая стартует сразу с открытым меню).
        if (!NetworkManager.IsHeadlessCli()
            && Input.MouseMode != Input.MouseModeEnum.Visible)
        {
            _mouseModeBeforeOpen = Input.MouseMode;
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
    }

    public override void _EnterTree()
    {
        if (IsOpen) OpenMenu(); // сцена могла стартовать с открытым меню
    }

    /// <summary>Закрыть Esc-меню (и вложенные настройки/дипломатию).</summary>
    public void Close()
    {
        IsOpen = false;
        _root.Visible = false;
        _settings.CloseMenu();
        if (_diplomacy != null)
            _diplomacy.Visible = false;
        ReleasePause();
    }

    /// <summary>Кнопка «Выход»: закрыть приложение.</summary>
    private void OnQuit() => GetTree().Quit();

    /// <summary>Кнопка «Debug»: закрыть меню и открыть дебаг-панель.</summary>
    private void OnDebug()
    {
        Close();
        OpenDebugPanel();
    }

    /// <summary>Кнопка «Настройки»: скрыть главное меню, показать вложенное.</summary>
    private void OnSettings()
    {
        _root.Visible = false;
        _settings.Open();
    }

    /// <summary>Кнопка «Дипломатия»: скрыть главное меню, показать панель
    /// отношений (FACTIONS-этап D). Пауза/IsOpen не меняются.</summary>
    private void OnDiplomacy()
    {
        _root.Visible = false;
        _diplomacy.Open();
    }

    /// <summary>Вернуться из настроек в панель главного меню (пауза и IsOpen
    /// не меняются — Esc-меню остаётся открытым).</summary>
    public void OpenMainMenu()
    {
        _root.Visible = true;
    }

    /// <summary>Открыть дебаг-панель DebugLayer: найти слой в дереве и
    /// показать его (кнопка «Debug Mode» + панель) — тот же эффект, что
    /// F3 + клик.</summary>
    private void OpenDebugPanel()
    {
        var layer = GetTree().GetFirstNodeInGroup("debug_layer") as DebugLayer;
        layer?.OpenFromMenu();
    }

    // ── Пауза: ставим сами, снимаем сами (чужую не трогаем) ────────────────

    private void ApplyPause()
    {
        if (!GetTree().Paused)
        {
            GetTree().Paused = true;
            _wePausedTheTree = true;
        }
    }

    private void ReleasePause()
    {
        if (_wePausedTheTree)
        {
            GetTree().Paused = false;
            _wePausedTheTree = false;
        }
        // Курсор — обратно к режиму, который был до открытия (ботинки/пилот сами
        // переставят его дальше своим ApplyBootsMouseCapture/Ship.PilotCam).
        if (!NetworkManager.IsHeadlessCli()
            && Input.MouseMode == Input.MouseModeEnum.Visible)
            Input.MouseMode = _mouseModeBeforeOpen;
    }
}
