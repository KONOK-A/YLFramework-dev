using System;
using System.Collections.Generic;
using System.Linq;

namespace YLFramework.Editor.Help
{
    /// <summary>指南、类型和成员共用稳定排序。同分条目沿用原始次序。</summary>
    internal static class HelpResultFilter
    {
        /// <summary>按权重过滤页面或类型，同分保持输入顺序。每个条目独立评分，复用字段缓冲。</summary>
        internal static T[] Rank<T>(IEnumerable<T> entries, string[] terms, Action<T, List<HelpSearchField>> appendFields)
        {
            var fields = new List<HelpSearchField>();
            return entries.Select(entry =>
                {
                    fields.Clear();
                    appendFields(entry, fields);
                    return (entry, score: HelpSearch.Score(fields, terms));
                })
                .Where(item => item.score >= 0)
                .OrderByDescending(item => item.score)
                .Select(item => item.entry).ToArray();
        }

        internal static HelpApiMember[] Members(HelpApiType type, string category, string search)
        {
            IEnumerable<HelpApiMember> candidates = type.Entries;
            if (!string.IsNullOrEmpty(category))
            {
                candidates = candidates.Where(entry => entry.Group == category);
            }
            return RankMembers(type, candidates, HelpSearch.Tokenize(search));
        }

        private static HelpApiMember[] RankMembers(HelpApiType type,
            IEnumerable<HelpApiMember> candidates, string[] terms) =>
            terms.Length == 0 ? candidates.ToArray() :
                Rank(candidates, terms, (entry, fields) => entry.AppendSearchFields(fields, type.Name));

        /// <summary>收集每个可见类型中命中剩余查询词的成员，供导航列出成员级结果。</summary>
        internal static void MatchMembers(HelpApiType[] types, string[] terms,
            Dictionary<string, HelpApiMember[]> results)
        {
            results.Clear();
            var context = new List<HelpSearchField>();
            var single = new string[1];
            foreach (var type in types)
            {
                // 类型名、限定名与声明能覆盖的词不再作为成员结果，避免纯类型查询刷出全部成员。
                context.Clear();
                type.AppendSearchFields(context, includeMembers: false, includeDocumentation: false);
                var memberTerms = new List<string>();
                foreach (var term in terms)
                {
                    single[0] = term;
                    if (HelpSearch.Score(context, single) < 0)
                    {
                        memberTerms.Add(term);
                    }
                }
                if (memberTerms.Count == 0)
                {
                    continue;
                }

                var matches = RankMembers(type, type.Entries, memberTerms.ToArray());
                if (matches.Length > 0)
                {
                    results[type.Id] = matches;
                }
            }
        }
    }
}
