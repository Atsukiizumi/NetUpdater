using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace NetUpdater
{
    /// <summary>
    /// 相对路径（/ 分隔）对通配符的匹配：* 匹配一级目录内的任意字符，** 跨目录，? 匹配单个字符；不区分大小写。
    /// </summary>
    internal static class PathMatcher
    {
        private static readonly ConcurrentDictionary<string, Regex> Cache = new ConcurrentDictionary<string, Regex>(StringComparer.OrdinalIgnoreCase);

        public static bool IsMatch(string pattern, string relativePath)
        {
            if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(relativePath)) return false;
            string key = pattern.Trim();
            Regex regex;
            if (!Cache.TryGetValue(key, out regex))
            {
                regex = new Regex(ToRegex(key), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                Cache[key] = regex;
            }
            return regex.IsMatch(relativePath);
        }

        public static bool IsMatchAny(string[] patterns, string relativePath)
        {
            if (patterns == null) return false;
            foreach (string pattern in patterns)
            {
                if (!string.IsNullOrEmpty(pattern) && IsMatch(pattern, relativePath)) return true;
            }
            return false;
        }

        private static string ToRegex(string pattern)
        {
            string normalized = pattern.Replace('\\', '/').TrimStart('/');
            var sb = new System.Text.StringBuilder("^");
            for (int i = 0; i < normalized.Length; i++)
            {
                char c = normalized[i];
                if (c == '*')
                {
                    if (i + 1 < normalized.Length && normalized[i + 1] == '*')
                    {
                        sb.Append(".*");
                        i++;
                    }
                    else
                    {
                        sb.Append("[^/]*");
                    }
                }
                else if (c == '?')
                {
                    sb.Append("[^/]");
                }
                else
                {
                    sb.Append(Regex.Escape(c.ToString()));
                }
            }
            return sb.Append('$').ToString();
        }
    }
}
