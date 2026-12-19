using System;
using System.Collections.Generic;
using System.IO;

using Godot;

namespace SpaceCorporation;

/// <summary>Снимок одной пары для сети/панели (compact: индексы вместо строк).</summary>
public sealed class FactionPairSnapshot
{
    public FactionId A;
    public FactionId B;
    public bool AtWar;
    public bool InAlliance;
    public bool Nap;
    public float Trust;
    public float QuestDelta;
    public readonly List<FactionModifierEntry> Modifiers = new();
}

/// <summary>Один модификатор в снимке (Def — по индексу каталога).</summary>
public sealed class FactionModifierEntry
{
    public int ModifierIndex;   // FactionModifierCatalog.IndexOf
    public int Stack;
    public double ExpiresAtSec; // 0 = не истекает
}

/// <summary>Полный снимок отношений: пары + род игрока. Транспорт — RPC
/// (двусторонний: сервер→клиент push и клиент→сервер запрос/ответ).</summary>
public sealed class FactionRelationsSnapshot
{
    public FactionId PlayerFactionId;
    public readonly List<FactionPairSnapshot> Pairs = new();

    /// <summary>Сериализация в компактный байтовый буфер (RPC payload).</summary>
    public byte[] Encode()
    {
        using var ms = new System.IO.MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)PlayerFactionId);
        w.Write((ushort)Pairs.Count);
        foreach (var p in Pairs)
        {
            w.Write((byte)p.A);
            w.Write((byte)p.B);
            w.Write(p.AtWar);
            w.Write(p.InAlliance);
            w.Write(p.Nap);
            w.Write(p.Trust);
            w.Write(p.QuestDelta);
            w.Write((ushort)p.Modifiers.Count);
            foreach (var m in p.Modifiers)
            {
                w.Write((ushort)m.ModifierIndex);
                w.Write((ushort)m.Stack);
                w.Write(m.ExpiresAtSec);
            }
        }
        w.Flush();
        return ms.ToArray();
    }

    public static FactionRelationsSnapshot? Decode(byte[] data)
    {
        if (data == null || data.Length < 3)
            return null;
        try
        {
            using var ms = new System.IO.MemoryStream(data);
            using var r = new BinaryReader(ms);
            var snap = new FactionRelationsSnapshot { PlayerFactionId = (FactionId)r.ReadByte() };
            int pairCount = r.ReadUInt16();
            for (int i = 0; i < pairCount; i++)
            {
                var p = new FactionPairSnapshot
                {
                    A = (FactionId)r.ReadByte(),
                    B = (FactionId)r.ReadByte(),
                    AtWar = r.ReadBoolean(),
                    InAlliance = r.ReadBoolean(),
                    Nap = r.ReadBoolean(),
                    Trust = r.ReadSingle(),
                    QuestDelta = r.ReadSingle(),
                };
                int modCount = r.ReadUInt16();
                for (int m = 0; m < modCount; m++)
                {
                    p.Modifiers.Add(new FactionModifierEntry
                    {
                        ModifierIndex = r.ReadUInt16(),
                        Stack = r.ReadUInt16(),
                        ExpiresAtSec = r.ReadDouble(),
                    });
                }
                snap.Pairs.Add(p);
            }
            return snap;
        }
        catch (Exception e)
        {
            GD.PushError($"FactionRelationsSnapshot: повреждённые данные — {e.Message}");
            return null;
        }
    }
}