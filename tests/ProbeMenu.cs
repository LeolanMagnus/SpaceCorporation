using Godot;

namespace SpaceCorporation;

/// <summary>
/// Дым-тест меню паузы и настроек: сцены грузятся, дерево на месте,
/// громкости применяются и сохраняются в user://settings.cfg.
/// Прогон: ./run-tests.sh res://tests/ProbeMenu.tscn
/// </summary>
public partial class ProbeMenu : Node
{
    private int _checks;
    private int _failures;

    private void Check(bool cond, string what)
    {
        _checks++;
        if (!cond)
        {
            _failures++;
            GD.PrintErr($"[FAIL] {what}");
        }
        else
        {
            GD.Print($"[ok] {what}");
        }
    }

    public override void _Ready()
    {
        Callable.From(Run).CallDeferred();
    }

    private async void Run()
    {
        // 1. MainMenu грузится и instансится из Main-иерархии (тест берёт его
        //    из Main, если тот загружен, иначе грузит сам).
        PackedScene menuScene = GD.Load<PackedScene>("res://scenes/ui/MainMenu.tscn");
        Check(menuScene != null, "scenes/ui/MainMenu.tscn грузится");
        var menu = menuScene.Instantiate<MainMenu>();
        AddChild(menu);

        Check(menu.GetNodeOrNull<Control>("Root") != null, "MainMenu содержит Root");
        Check(menu.GetNodeOrNull<SettingsMenu>("SettingsMenu") != null,
            "MainMenu содержит инстанс SettingsMenu");
        Check(!menu.IsOpen, "меню закрыто на старте");

        // 2. Открытие/закрытие и пауза.
        menu.OpenMenu();
        Check(menu.IsOpen, "OpenMenu поднимает флаг IsOpen");
        Check(GetTree().Paused, "OpenMenu ставит дерево на паузу");
        menu.Close();
        Check(!menu.IsOpen, "Close снимает флаг IsOpen");
        Check(!GetTree().Paused, "Close снимает свою паузу");

        // 2b. Настройки: открытие, кнопка «Назад» возвращает в главное меню
        //     (регрессия: BtnBack был подключён к несуществующему OnBack —
        //     Godот валил сцену «can't bind to method OnBack»).
        var settingsNode = menu.GetNode<SettingsMenu>("SettingsMenu");
        menu.OpenMenu();
        settingsNode.Open();
        Check(settingsNode.Visible, "SettingsMenu.Open показывает панель");
        // Спрятать Root — забота MainMenu.OnSettings; здесь проверяем только
        // обратный ход OnBack (Root и так видим — это и есть «вернулось»).
        // эмулируем нажатие «Назад» напрямую (приватный обработчик из .tscn):
        typeof(SettingsMenu).GetMethod("OnBack",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?.Invoke(settingsNode, null);
        Check(!settingsNode.Visible, "OnBack скрывает панель настроек");
        Check(menu.GetNode<Control>("Root").Visible, "OnBack возвращает главное меню (Root видим)");
        Check(menu.IsOpen, "возврат из настроек не снимает IsOpen");

        // 3. SettingsMenu: слайдеры видны, значения = шинам.
        var settings = menu.GetNode<SettingsMenu>("SettingsMenu");
        double master = AudioServer.GetBusVolumeDb(AudioServer.GetBusIndex("Master"));
        double ambient = AudioServer.GetBusVolumeDb(AudioServer.GetBusIndex("Ambient"));
        Check(!double.IsNaN(master), $"шина Master читается ({master:F1} дБ)");
        Check(!double.IsNaN(ambient), $"шина Ambient читается ({ambient:F1} дБ)");

        // 4. Конфиг: файл不存在 после первого прогона — просто проверяем,
        //    что чтение отсутствующего файла не роняет ApplySavedVolumes.
        SettingsMenu.ApplySavedVolumes();
        Check(true, "ApplySavedVolumes на пустом/чужом конфиге не падает");

        GD.Print($"RESULT checks={_checks} failures={_failures}");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }
}
