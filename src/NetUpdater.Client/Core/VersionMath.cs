using System;
using System.Globalization;

namespace NetUpdater
{
    /// <summary>版本号比较：按 . 分段逐段比较，不认 v 前缀。静态清单这种没有服务端逻辑的更新源用它判断有没有新版本。</summary>
    public static class VersionMath
    {
        /// <summary>
        /// 比较 a 和 b：小于返回负数，相等返回 0，大于返回正数。
        /// 每段先比开头的数字（按数值，缺的段按 0 算），数字相同再比后面的部分；没有后缀的算更新（1.0 大于 1.0-beta）。
        /// </summary>
        public static int Compare(string a, string b)
        {
            string left = (a ?? string.Empty).Trim();
            string right = (b ?? string.Empty).Trim();
            if (left.Length == 0 && right.Length == 0) return 0;
            if (left.Length == 0) return -1;
            if (right.Length == 0) return 1;
            string[] pa = left.Split('.');
            string[] pb = right.Split('.');
            int count = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < count; i++)
            {
                int c = CompareSegment(i < pa.Length ? pa[i] : string.Empty, i < pb.Length ? pb[i] : string.Empty);
                if (c != 0) return c;
            }
            return 0;
        }

        public static bool IsNewer(string candidate, string current)
        {
            return Compare(candidate, current) > 0;
        }

        private static int CompareSegment(string a, string b)
        {
            int digitsA = CountLeadingDigits(a), digitsB = CountLeadingDigits(b);
            int c = CompareNumeric(a.Substring(0, digitsA), b.Substring(0, digitsB));
            if (c != 0) return c;
            string suffixA = a.Substring(digitsA), suffixB = b.Substring(digitsB);
            if (suffixA.Length == 0 && suffixB.Length == 0) return 0;
            if (suffixA.Length == 0) return 1;
            if (suffixB.Length == 0) return -1;
            return string.Compare(suffixA, suffixB, StringComparison.OrdinalIgnoreCase);
        }

        private static int CountLeadingDigits(string text)
        {
            int i = 0;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
            return i;
        }

        /// <summary>两个非负整数的字符串比大小：先去掉前导 0，再按位数、再逐位比较。</summary>
        private static int CompareNumeric(string a, string b)
        {
            a = a.TrimStart('0');
            b = b.TrimStart('0');
            if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
            return string.CompareOrdinal(a, b);
        }
    }
}
