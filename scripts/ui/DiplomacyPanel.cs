using System.Linq;
using Godot;

namespace SpaceCorporation;

/// <summary>
/// Панель «Дипломатия» (клавиша P / кнопка меню): список фракций слева,
/// матрица отношений таблицей (PanelContainer-ячейки с рамками) справа и
/// подробная карточка выбранной фракции.
///
/// Только чтение: решения (война/ NAP / союз) шлются через RPC FactionRelations
/// (инвариант «UI не пишет game state»). Палитра единая для всех фракций:
/// выбранная — синяя; ячейки матрицы красятся по статусу отношения к игроку
/// (союз — зелёный, враг — красный, прочее — нейтральный).
///
/// Отступы от края экрана: корень растягивается на вьюпорт, панель живёт
/// внутри MarginContainer (40 px со всех сторон) и центрируется.
/// </summary>
public partial class DiplomacyPanel : Control
{
    // ── Геометрия ──
    private const int Margin = 40;      // отступ от края экрана, px
    private const int PanelW = 860;     // фикс. ширина панели
    private const int PanelH = 560;     // фикс. высота панели
    private const int CellW = 96;       // ширина ячейки матрицы
    private const int CellH = 34;       // высота ячейки матрицы

    private static readonly Color PanelBg = new(0.13f, 0.14f, 0.16f);
    private static readonly Color CellBg = new(0.10f, 0.11f, 0.13f);
    private static readonly Color CellBorder = new(0.25f, 0.27f, 0.30f);
    private static readonly Color DimColor = new(0f, 0f, 0f, 0.55f);

    // Единая палитра состояний (не зависит от фракции).
    private static readonly Color SelectBlue = new(0.30f, 0.55f, 0.95f);
    private static readonly Color AllyGreen = new(0.30f, 0.80f, 0.42f);
    private static readonly Color EnemyRed = new(0.90f, 0.35f, 0.30f);

    private readonly FactionId[] _factions = FactionIdColor.All;

    private Button[] _factionButtons = System.Array.Empty<Button>();
    private PanelContainer?[,] _matrixCells;   // [r,c] — ячейка таблицы
    private Label? _relationCaption;
    private RichTextLabel? _info;
    private FactionId _selected;

    public override void _Ready()
    {
        Name = "DiplomacyPanel";
        MouseFilter = MouseFilterEnum.Stop;    // клики не пробрасываются в мир
        Visible = false;
        ProcessMode = ProcessModeEnum.Always;  // живёт на паузе меню

        _selected = FactionRelations.Instance?.PlayerFactionId ?? FactionId.Crystal;
        BuildUi();
    }

    // ── публичное API ──────────────────────────────────────────────────────

    public void Open()
    {
        if (FactionRelations.Instance == null)
            return;
        _selected = FactionRelations.Instance.PlayerFactionId;
        RefreshViewport();
        UpdateFactionButtons();
        UpdateMatrix();
        UpdateInfo();
        Visible = true;
    }

    public void Close() => Visible = false;

    /// <summary>Корень растягивается на вьюпорт (отступы даёт MarginContainer).</summary>
    private void RefreshViewport()
    {
        var vp = GetViewport().GetVisibleRect().Size;
        SetSize(vp);
    }

    // ── построение UI ──────────────────────────────────────────────────────

    private void BuildUi()
    {
        // Затемнение фона.
        var dim = new ColorRect { Name = "Dim", Color = DimColor, MouseFilter = MouseFilterEnum.Stop };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(dim);

        // Панель: MarginContainer (отступы от края) → центрирующий контейнер.
        var margin = new MarginContainer { Name = "Margin" };
        margin.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        margin.AddThemeConstantOverride("margin_left", Margin);
        margin.AddThemeConstantOverride("margin_right", Margin);
        margin.AddThemeConstantOverride("margin_top", Margin);
        margin.AddThemeConstantOverride("margin_bottom", Margin);
        AddChild(margin);

        var center = new CenterContainer();
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        margin.AddChild(center);

        var panel = new PanelContainer { Name = "Panel", CustomMinimumSize = new Vector2(PanelW, PanelH) };
        var panelStyle = new StyleBoxFlat
        {
            BgColor = PanelBg,
            BorderColor = CellBorder,
        };
        panelStyle.SetBorderWidthAll(1);
        panelStyle.SetCornerRadiusAll(8);
        panel.AddThemeStyleboxOverride("panel", panelStyle);
        center.AddChild(panel);

        var outer = new VBoxContainer { Name = "Outer" };
        outer.AddThemeConstantOverride("separation", 10);
        panel.AddChild(outer);

        // Заголовок.
        var title = new Label { Text = "Дипломатия", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 22);
        outer.AddChild(title);

        // Тело: список фракций | матрица + карточка.
        var body = new HBoxContainer { Name = "Body" };
        body.AddThemeConstantOverride("separation", 16);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        outer.AddChild(body);

        body.AddChild(BuildFactionList());
        body.AddChild(BuildRightColumn());

        // Кнопка «Назад».
        var back = new Button { Text = "Назад  (Esc)", CustomMinimumSize = new Vector2(0, 34) };
        back.Pressed += Close;
        outer.AddChild(back);
    }

    private Control BuildFactionList()
    {
        var col = new VBoxContainer { Name = "FactionList" };
        col.CustomMinimumSize = new Vector2(190, 0);
        col.AddThemeConstantOverride("separation", 6);

        var caption = new Label { Text = "Фракции" };
        caption.AddThemeColorOverride("font_color", new Color(0.7f, 0.75f, 0.8f));
        col.AddChild(caption);

        _factionButtons = new Button[_factions.Length];
        for (int i = 0; i < _factions.Length; i++)
        {
            var id = _factions[i];
            var btn = new Button
            {
                Name = $"Faction_{id}",
                ToggleMode = true,
                CustomMinimumSize = new Vector2(170, 36),
                Alignment = HorizontalAlignment.Left,
                IconAlignment = HorizontalAlignment.Center,
                Icon = MakeCrest(id, 20),
                Text = $"  {FactionIdColor.NameOf(id)}",
            };
            btn.AddThemeFontSizeOverride("font_size", 15);
            var normal = new StyleBoxFlat { BgColor = new Color(0.18f, 0.19f, 0.22f) };
            normal.SetCornerRadiusAll(4);
            var hover = new StyleBoxFlat { BgColor = new Color(SelectBlue.R, SelectBlue.G, SelectBlue.B, 0.18f) };
            hover.SetCornerRadiusAll(4);
            var pressed = new StyleBoxFlat
            {
                BgColor = new Color(SelectBlue.R, SelectBlue.G, SelectBlue.B, 0.30f),
                BorderColor = SelectBlue,
            };
            pressed.SetCornerRadiusAll(4);
            pressed.SetBorderWidthAll(2);
            btn.AddThemeStyleboxOverride("normal", normal);
            btn.AddThemeStyleboxOverride("hover", hover);
            btn.AddThemeStyleboxOverride("pressed", pressed);
            int captured = i;
            btn.Pressed += () => SelectFaction(captured);
            col.AddChild(btn);
            _factionButtons[i] = btn;
        }
        return col;
    }

    /// <summary>Процедурный герб фракции (щит + символ в цвете рода): ромб —
    /// Кристалл, капля — Жидкость, облако — Газ. Один и тот же Shape2D
    /// растеризуется в ImageTexture (24×24, RGBA), чтобы не плодить ассеты.</summary>
    private static Texture2D MakeCrest(FactionId id, int size = 24)
    {
        var color = FactionIdColor.ColorOf(id);
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        var c = size / 2f;
        float r = size * 0.46f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f - c, y + 0.5f - c);
            // Щит: скруглённый низ — сужаем ширину ниже экватора.
            float lower = p.Y > 0 ? 1f - 0.75f * (p.Y / r) * (p.Y / r) : 1f;
            if (Mathf.Abs(p.X) > r * Mathf.Clamp(lower, 0f, 1f) || p.Y < -r * 0.8f || p.Y > r)
                continue;
            // Контур щита — светлее, internals — цветом рода.
            bool rim = Mathf.Abs(p.X) > r * Mathf.Clamp(lower, 0f, 1f) - 1.6f
                    || p.Y < -r * 0.8f + 1.6f || p.Y > r - 1.6f;
            var col = rim ? color.Lightened(0.25f) : color;
            // Символ внутри — тёмный силуэт.
            bool symbol = SymbolPixel(id, p, r);
            if (symbol)
                col = new Color(col.R * 0.35f, col.G * 0.35f, col.B * 0.35f);
            img.SetPixel(x, y, col);
        }
        var tex = ImageTexture.CreateFromImage(img);
        return tex;
    }

    private static bool SymbolPixel(FactionId id, Vector2 p, float r)
    {
        switch (id)
        {
            case FactionId.Crystal:
            {
                // Ромб: |x|/a + |y|/b ≤ 1.
                float d = Mathf.Abs(p.X) / (r * 0.55f) + Mathf.Abs(p.Y) / (r * 0.65f);
                return d <= 1f && d >= 0.45f;   // контур ромба
            }
            case FactionId.Liquid:
            {
                // Капля: круг снизу + треугольный верх.
                var drop = new Vector2(p.X, p.Y - r * 0.15f);
                bool circle = drop.Length() <= r * 0.45f;
                bool tip = p.Y < -r * 0.1f && Mathf.Abs(p.X) <= (p.Y + r * 0.75f) * -0.8f;
                return circle || tip;
            }
            case FactionId.Gas:
            {
                // Облако: три пересекающихся круга.
                bool l = (p - new Vector2(-r * 0.28f, r * 0.10f)).Length() <= r * 0.34f;
                bool m = (p - new Vector2(0f, -r * 0.05f)).Length() <= r * 0.40f;
                bool rr = (p - new Vector2(r * 0.30f, r * 0.12f)).Length() <= r * 0.32f;
                return (l || m || rr) && p.Y < r * 0.45f;
            }
        }
        return false;
    }

    private Control BuildRightColumn()
    {
        var right = new VBoxContainer { Name = "Right" };
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        right.AddThemeConstantOverride("separation", 8);

        right.AddChild(MakeCaption("Матрица отношений"));

        // Матрица: GridContainer (N+1) × (N+1); ячейки — PanelContainer с Label.
        var grid = new GridContainer { Name = "Matrix" };
        grid.Columns = _factions.Length + 1;
        grid.AddThemeConstantOverride("h_separation", 4);
        grid.AddThemeConstantOverride("v_separation", 4);
        _matrixCells = new PanelContainer?[_factions.Length, _factions.Length];

        // Угловая пустая ячейка.
        grid.AddChild(new Control { CustomMinimumSize = new Vector2(110, 0) });
        // Заголовки-столбцы.
        for (int c = 0; c < _factions.Length; c++)
            grid.AddChild(MakeHeaderCell(_factions[c]));
        // Строки: заголовок + ячейки.
        for (int r = 0; r < _factions.Length; r++)
        {
            grid.AddChild(MakeHeaderCell(_factions[r]));
            for (int c = 0; c < _factions.Length; c++)
            {
                var cell = MakeValueCell();
                cell.Name = $"Cell_{r}_{c}";
                _matrixCells[r, c] = cell;
                grid.AddChild(cell);
            }
        }
        right.AddChild(grid);

        _relationCaption = MakeCaption($"Отношение к Вам: {FactionIdColor.NameOf(_selected)}");
        right.AddChild(_relationCaption);
        _info = new RichTextLabel
        {
            Name = "Info",
            BbcodeEnabled = true,
            ScrollActive = false,
            SelectionEnabled = false,
            CustomMinimumSize = new Vector2(0, 140),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            FitContent = true,
        };
        _info.AddThemeFontSizeOverride("normal_font_size", 15);
        right.AddChild(_info);
        return right;
    }

    private static Label MakeCaption(string text)
    {
        var l = new Label { Text = text };
        l.AddThemeColorOverride("font_color", new Color(0.7f, 0.75f, 0.8f));
        l.AddThemeFontSizeOverride("font_size", 15);
        return l;
    }

    private PanelContainer MakeHeaderCell(FactionId id)
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(CellW, CellH) };
        var style = new StyleBoxFlat
        {
            BgColor = CellBg,
            BorderColor = CellBorder,
        };
        style.SetCornerRadiusAll(3);
        style.SetBorderWidthAll(1);
        style.SetContentMarginAll(4);
        panel.AddThemeStyleboxOverride("panel", style);
        var label = new Label
        {
            Text = $"{FactionIdColor.NameOf(id)}",
        };
        // Герб — отдельным TextureRect слева от текста (Label иконку не несёт).
        var row = new HBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
        };
        row.AddThemeConstantOverride("separation", 4);
        var crest = new TextureRect
        {
            Texture = MakeCrest(id, 18),
            CustomMinimumSize = new Vector2(18, 18),
            ExpandMode = TextureRect.ExpandModeEnum.FitWidth,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        };
        row.AddChild(crest);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.AddThemeColorOverride("font_color", FactionIdColor.ColorOf(id).Lightened(0.15f));
        label.AddThemeFontSizeOverride("font_size", 14);
        row.AddChild(label);
        panel.AddChild(row);
        return panel;
    }

    private PanelContainer MakeValueCell()
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(CellW, CellH) };
        var style = new StyleBoxFlat
        {
            BgColor = CellBg,
            BorderColor = CellBorder,
        };
        style.SetCornerRadiusAll(3);
        style.SetBorderWidthAll(1);
        style.SetContentMarginAll(4);
        panel.AddThemeStyleboxOverride("panel", style);
        var label = new Label();
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.AddThemeFontSizeOverride("font_size", 15);
        panel.AddChild(label);
        return panel;
    }

    // ── обновление ─────────────────────────────────────────────────────────

    private void SelectFaction(int index)
    {
        _selected = _factions[index];
        UpdateFactionButtons();
        UpdateMatrix();
        UpdateInfo();
        if (_relationCaption != null)
            _relationCaption.Text = $"Отношение к Вам: {FactionIdColor.NameOf(_selected)}";
    }

    private void UpdateFactionButtons()
    {
        // ToggleMode сам красит нажатую кнопку stylebox'ом "pressed" (синяя рамка).
        for (int i = 0; i < _factionButtons.Length; i++)
            _factionButtons[i].ButtonPressed = _factions[i] == _selected;
    }

    private void UpdateMatrix()
    {
        var rel = FactionRelations.Instance;
        if (rel == null || _matrixCells == null)
            return;
        int selRow = System.Array.IndexOf(_factions, _selected);
        for (int r = 0; r < _factions.Length; r++)
        {
            for (int c = 0; c < _factions.Length; c++)
            {
                var cell = _matrixCells[r, c];
                if (cell == null)
                    continue;
                var label = (Label)cell.GetChildren()[0];
                bool diagonal = _factions[r] == _factions[c];
                bool highlighted = r == selRow || c == selRow;

                // Цвет ячейки = статус пары «строка ↔ столбец» (союз — зелёный,
                // враг — красный, прочее — нейтральный фон). Строка/столбец
                // выбранной фракции — рамка SelectBlue.
                var status = diagonal ? RelationStatus.None
                                      : rel.StatusOf(_factions[r], _factions[c]);
                var relation = RelationStatusColor(status);

                var style = (StyleBoxFlat)cell.GetThemeStylebox("panel") ?? new StyleBoxFlat();
                cell.AddThemeStyleboxOverride("panel", style);
                style.BgColor = relation.HasValue
                    ? new Color(relation.Value.R, relation.Value.G, relation.Value.B, 0.22f)
                    : CellBg;
                style.BorderWidthLeft = highlighted ? 2 : 1;
                style.BorderWidthRight = highlighted ? 2 : 1;
                style.BorderWidthTop = highlighted ? 2 : 1;
                style.BorderWidthBottom = highlighted ? 2 : 1;
                style.BorderColor = highlighted ? SelectBlue : CellBorder;

                if (diagonal)
                {
                    label.Text = "—";
                    label.AddThemeColorOverride("font_color", new Color(0.45f, 0.47f, 0.5f));
                }
                else
                {
                    float opinion = rel.GetOpinion(_factions[r], _selected);
                    label.Text = opinion > 0 ? $"+{opinion:0}" : $"{opinion:0}";
                    label.AddThemeColorOverride("font_color",
                        relation ?? new Color(0.75f, 0.77f, 0.8f));
                }
            }
        }
    }

    /// <summary>Союз — зелёный, вражда — красный; нейтральный/нет — null
    /// (ячейка остаётся нейтрального фона). Порог — FactionRelationsCore.RelationTolerance.</summary>
    private static Color? RelationStatusColor(RelationStatus status) => status switch
    {
        RelationStatus.Friendly => AllyGreen,
        RelationStatus.Hostile => EnemyRed,
        _ => null,
    };

    private void UpdateInfo()
    {
        var rel = FactionRelations.Instance;
        if (rel == null || _info == null)
            return;
        var color = FactionIdColor.ColorOf(_selected);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"[b][color=#{color.ToHtml(false)}]{FactionIdColor.NameOf(_selected)}[/color][/b]");
        sb.AppendLine($"Статус: [b]{StatusText(rel.RelationTo(_selected))}[/b]   Оценка: [b]{rel.GetOpinion(rel.PlayerFactionId, _selected):+0;-0;0}[/b]");

        var pair = rel.FindPair(rel.PlayerFactionId, _selected);
        if (pair != null)
        {
            if (pair.Modifiers.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Модификаторы:");
                foreach (var m in pair.Modifiers)
                {
                    string timer = m.ExpiresAtSec > 0
                        ? $" ({(int)((m.ExpiresAtSec - rel.Timers.Now) / 60.0)} мин)"
                        : "";
                    string stacks = m.Stack > 1 ? $" ×{m.Stack}" : "";
                    sb.AppendLine($"  • {m.Def.DisplayName}: {m.Value:+0;-0;0}{stacks}{timer}");
                    // (Value — float: Def.Value × Stack)
                }
            }
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine("[i]Отношений ещё нет.[/i]");
        }
        _info.Text = sb.ToString();
    }

    private static string StatusText(RelationStatus status) => status switch
    {
        RelationStatus.Hostile => "Враждебные",
        RelationStatus.Friendly => "Дружественные",
        RelationStatus.Neutral => "Нейтральные",
        _ => "Нет контакта",
    };
}