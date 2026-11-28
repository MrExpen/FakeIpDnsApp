using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using FakeIpDnsApp.Services;

namespace FakeIpDnsApp.DomainSources;

/// <summary>
/// Сборка снапшота из статических доменов конфига и загруженных списков.
///
/// Множество доменов одного элемента <c>configs[]</c>:
/// <list type="bullet">
///   <item>статические <c>domains</c> - авторитетны, их не удаляет ни <c>excludeDomains</c>, ни <c>excludeSources</c>;</item>
///   <item>плюс объединение всех <c>domainSources</c>;</item>
///   <item>плюс <c>includeDomains</c>;</item>
///   <item>минус <c>excludeDomains</c> и минус списки <c>excludeSources</c>.</item>
/// </list>
///
/// Один домен может быть описан в нескольких диапазонах: как и раньше, выигрывает первый диапазон
/// (<see cref="Dictionary{TKey,TValue}.TryAdd(System.Collections.Generic.Dictionary{TKey,TValue}, TKey, TValue)"/>).
/// Потолок <c>maxDomains</c> ограничивает то, что пришло из источников; домены, написанные в конфиге руками,
/// не обрезаются - их размер ограничит сам конфиг.
/// </summary>
public static class DomainSnapshotBuilder
{
    /// <summary>Сколько совпадений exclude со статическими доменами показать в предупреждении.</summary>
    private const int ConflictSampleSize = 3;

    /// <summary>
    /// Собирает снимок.
    /// </summary>
    /// <param name="configs">Диапазоны в порядке configs[].</param>
    /// <param name="sourceConfigs">Ключи источников тех же элементов configs[] (те же индексы).</param>
    /// <param name="sourceDomains">Домены каждого диапазона из его <c>domainSources</c>; null - списков нет.</param>
    /// <param name="excludeSourceDomains">Домены каждого диапазона из его <c>excludeSources</c>; null - списков нет.</param>
    /// <param name="ignoreCase">Регистронезависимый поиск (ключ <c>ignoreCase</c>).</param>
    /// <param name="maxDomains">Потолок доменов из источников на объединённый результат.</param>
    /// <param name="logger">Куда писать про вычеты и обрезки.</param>
    public static DomainSnapshot Build(
        IReadOnlyList<RangeConfig> configs,
        IReadOnlyList<DomainSourceConfig> sourceConfigs,
        IReadOnlyList<IReadOnlyList<string>>? sourceDomains,
        IReadOnlyList<IReadOnlyList<string>>? excludeSourceDomains,
        bool ignoreCase,
        int maxDomains,
        ILogger logger)
    {
        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var dictionary = new Dictionary<string, int>(comparer);
        var droppedByLimit = 0;

        for (var index = 0; index < configs.Count; index++)
        {
            var rules = index < sourceConfigs.Count ? sourceConfigs[index] : DomainSourceConfig.Empty;

            var staticDomains = rules.StaticDomains;
            var staticSet = new HashSet<string>(staticDomains, comparer);

            // объединение: статические, затем все источники диапазона, затем includeDomains
            var domains = new HashSet<string>(staticDomains, comparer);

            foreach (var domain in GetList(sourceDomains, index))
            {
                domains.Add(domain);
            }

            foreach (var domain in rules.IncludeDomains)
            {
                domains.Add(domain);
            }

            var excluded = 0;
            var conflicts = new List<string>();

            // вычет идёт по загруженным спискам; excludeDomains перекрывает и источники, и includeDomains
            excluded += RemoveExcluded(domains, staticSet, rules.ExcludeDomains, conflicts);
            excluded += RemoveExcluded(domains, staticSet, GetList(excludeSourceDomains, index), conflicts);

            if (conflicts.Count > 0)
            {
                logger.WriteLog(
                    $"FakeIpDnsApp: configs[] №{index + 1}: excludeDomains/excludeSources совпали со статическим domains - " +
                    $"эти домены остались в списке: {string.Join(", ", conflicts)}" +
                    (conflicts.Count > ConflictSampleSize ? " ..." : ""));
            }

            // статические домены диапазона принимаются всегда, поверх них - всё остальное в пределах потолка
            foreach (var domain in staticDomains)
            {
                dictionary.TryAdd(domain, index);
            }

            foreach (var domain in domains)
            {
                if (dictionary.ContainsKey(domain))
                {
                    continue;
                }

                if (dictionary.Count >= maxDomains)
                {
                    droppedByLimit++;
                    continue;
                }

                dictionary.TryAdd(domain, index);
            }

            if (excluded > 0)
            {
                logger.WriteLog($"FakeIpDnsApp: configs[] №{index + 1}: excludeDomains/excludeSources убрали {excluded} доменов загруженных списков");
            }
        }

        if (droppedByLimit > 0)
        {
            logger.WriteLog(
                $"FakeIpDnsApp: объединённый список доменов обрезан потолком maxDomains={maxDomains}: не приняты {droppedByLimit} доменов из источников");
        }

        return new DomainSnapshot(configs, dictionary.ToFrozenDictionary(comparer));
    }

    /// <summary>
    /// Убирает из множества домены исключённых списков. Статический домен исключению не поддаётся, но
    /// совпадение фиксируется: иначе «почему домен всё ещё подменяется» осталось бы загадкой.
    /// </summary>
    private static int RemoveExcluded(
        HashSet<string> domains,
        HashSet<string> staticSet,
        IReadOnlyList<string> excluded,
        List<string> conflicts)
    {
        var removed = 0;

        foreach (var domain in excluded)
        {
            if (staticSet.Contains(domain))
            {
                if (conflicts.Count < ConflictSampleSize)
                {
                    conflicts.Add(domain);
                }

                continue;
            }

            if (domains.Remove(domain))
            {
                removed++;
            }
        }

        return removed;
    }

    private static IReadOnlyList<string> GetList(IReadOnlyList<IReadOnlyList<string>>? lists, int index)
    {
        return lists is not null && index < lists.Count
            ? lists[index]
            : [];
    }
}
