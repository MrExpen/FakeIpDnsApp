using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using FakeIpDnsApp.Extensions;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Неизменяемый снимок списка доменов: диапазоны и словарь «домен → индекс диапазона».
///
/// Снимок публикуется одной подменой ссылки (<see cref="System.Threading.Volatile.Write{T}(ref T?, T)"/>),
/// поэтому post-процессор читает его без локов и всегда видит согласованную пару «словарь плюс диапазоны»:
/// половину обновлённого списка запрос никогда не увидит. Старый снимок после подмены становится мусором
/// и освобождается GC - рост памяти идёт только через замену снапшота.
/// </summary>
public sealed class DomainSnapshot
{
    /// <summary>Пустой снимок: ничего не подменяем. Начальное значение поля в <see cref="App"/>.</summary>
    public static readonly DomainSnapshot Empty = new([], FrozenDictionary<string, int>.Empty);

    /// <summary>Диапазоны в порядке элементов configs[]. Индекс словаря указывает на них.</summary>
    public IReadOnlyList<RangeConfig> Configs { get; }

    /// <summary>Домен → индекс диапазона.</summary>
    public FrozenDictionary<string, int> DomainToRange { get; }

    /// <summary>Поиск по <see cref="ReadOnlySpan{T}"/> без аллокации под ключ - тем же словарём.</summary>
    private readonly FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> Lookup;

    /// <summary>Сколько доменов в снимке.</summary>
    public int DomainCount => DomainToRange.Count;

    public DomainSnapshot(IReadOnlyList<RangeConfig> configs, FrozenDictionary<string, int> domainToRange)
    {
        Configs = configs;
        DomainToRange = domainToRange;
        Lookup = domainToRange.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>
    /// Нашёл диапазон домена: сначала точное имя, потом уровни имени (example.com.ua → com.ua → ua),
    /// поэтому ключ уровня зоны накрывает и зону, и всё, что в ней.
    /// </summary>
    public bool TryGetRangeConfig(string domain, [MaybeNullWhen(false)] out RangeConfig rangeConfig)
    {
        var configs = Configs;

        foreach (var domainLevel in domain.EnumerateDomainLevels())
        {
            if (Lookup.TryGetValue(domainLevel, out var rangeIndex))
            {
                if (rangeIndex < 0 || rangeIndex >= configs.Count)
                {
                    rangeConfig = null;
                    return false;
                }

                rangeConfig = configs[rangeIndex];
                return true;
            }
        }

        rangeConfig = null;
        return false;
    }
}
