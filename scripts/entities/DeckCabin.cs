using Godot;

namespace SpaceCorporation;

/// <summary>
/// D1/F2.4: габарит жилой палубы корабля в ЛОКАльных осях корпуса.
///
/// Два источника, один порядок для всех:
///  • код-каюта типов каталожных габаритов (F2.3) — генератор кладёт её
///    размеры в meta `GenCabinCenter`/`GenCabinHalf` узла `Decks`, он и есть
///    ответ;
///  • палуба, принесённая сценой (курьер) — габарит ВЫВОДИТСЯ из тел
///    палубного слоя, а не пишется числом: метрика правится одним местом
///    (`scenes/ships/Ship.tscn`), и код с тестами за ней успевает. Считается
///    объединённый AABB всех палубных коробок слоя `Deck` под `Decks`:
///    плита пола, листы стен, плита потолка, палубные тела шлюзов, включая
///    палубную оболочку `DeckHull` (по ней ходят ботинками внутри корпуса,
///    её границы — тоже каюта). Шлюзы входят намеренно: шлюз — часть кабины
///    (H1 в стенде F2.4), поэтому габарит по корме длиннее кабины ровно на
///    бокс шлюза.
///
/// Кэш — meta `DeckAABBMin`/`DeckAABBMax`; сменяется вместе с палубой
/// (генератор сбрасывает кэш при перестройке, см. `Invalidate`).
/// </summary>
public static class DeckCabin
{
    /// <summary>Габарит жилой палубы (центр и полуразмеры в осях корпуса) или
    /// false, если палубы/габарита нет.</summary>
    public static bool TryGetCabin(Ship ship, out Vector3 center, out Vector3 half)
    {
        center = Vector3.Zero;
        half = Vector3.Zero;
        var decks = ship.GetNodeOrNull<Node3D>("ShipHull");
        if (decks == null)
            return false;

        if (decks.HasMeta("GenCabinCenter"))
        {
            center = (Vector3)decks.GetMeta("GenCabinCenter");
            half = (Vector3)decks.GetMeta("GenCabinHalf");
            return true;
        }

        if (!decks.HasMeta("DeckAABBMin"))
            ComputeDeckAabb(ship, decks);
        if (!decks.HasMeta("DeckAABBMin"))
            return false;

        Vector3 mn = (Vector3)decks.GetMeta("DeckAABBMin");
        Vector3 mx = (Vector3)decks.GetMeta("DeckAABBMax");
        center = (mn + mx) * 0.5f;
        half = (mx - mn) * 0.5f;
        return true;
    }

    /// <summary>Точка (локальные оси корпуса) внутри габарита жилой палубы?</summary>
    public static bool IsInside(Ship ship, Vector3 local)
    {
        if (!TryGetCabin(ship, out Vector3 c, out Vector3 h))
            return false;
        return Mathf.Abs(local.X - c.X) <= h.X
            && Mathf.Abs(local.Y - c.Y) <= h.Y
            && Mathf.Abs(local.Z - c.Z) <= h.Z;
    }

    /// <summary>Сброс кэса (вызывается после перестройки палубы).</summary>
    public static void Invalidate(Ship ship)
    {
        var decks = ship.GetNodeOrNull<Node3D>("ShipHull");
        if (decks == null)
            return;
        decks.RemoveMeta("DeckAABBMin");
        decks.RemoveMeta("DeckAABBMax");
    }

    /// <summary>Объединённый AABB палубных коробок (слой `Deck`) в локальных
    /// осях корпуса. Все палубные тела — осевые коробки без поворотов,
    /// поэтому достаточно центра и полуразмеров (поворотной опоры у палубы
    /// нет: корпус вращается целиком, локальная ось остаётся осевой).</summary>
    private static void ComputeDeckAabb(Ship ship, Node3D decks)
    {
        Vector3 bmin = new(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 bmax = new(float.MinValue, float.MinValue, float.MinValue);
        bool any = false;
        foreach (Node n in decks.FindChildren("*", "CollisionShape3D"))
        {
            var cs = (CollisionShape3D)n;
            if (cs.Shape is not BoxShape3D box)
                continue;
            var body = cs.GetParent() as StaticBody3D;
            if (body == null || (body.CollisionLayer & CollisionLayers.Deck) == 0u)
                continue;
            Transform3D xf = body.GlobalTransform * cs.Transform;
            Vector3 c = ship.ToLocal(xf.Origin);
            Vector3 e = box.Size * 0.5f;
            bmin = new Vector3(Mathf.Min(bmin.X, c.X - e.X),
                               Mathf.Min(bmin.Y, c.Y - e.Y),
                               Mathf.Min(bmin.Z, c.Z - e.Z));
            bmax = new Vector3(Mathf.Max(bmax.X, c.X + e.X),
                               Mathf.Max(bmax.Y, c.Y + e.Y),
                               Mathf.Max(bmax.Z, c.Z + e.Z));
            any = true;
        }
        if (any)
        {
            decks.SetMeta("DeckAABBMin", bmin);
            decks.SetMeta("DeckAABBMax", bmax);
        }
    }
}
