using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace NetUpdater
{
    /// <summary>更新包的读取和生成：解压（防路径穿越）、校验、算哈希、打包。</summary>
    public static class UpdatePackage
    {
        /// <summary>
        /// 把 zip 里的条目名规范成相对路径（/ 分隔）。非法的条目名（绝对路径、..、设备名、Windows 不支持的字符）抛 InvalidDataException。
        /// 目录条目以 / 结尾。
        /// </summary>
        public static string NormalizeEntryName(string name)
        {
            string normalized = (name ?? string.Empty).Replace('\\', '/').Trim();
            if (normalized.StartsWith("/")) throw new InvalidDataException("压缩包里有绝对路径的条目：" + name);
            bool isDirectory = normalized.EndsWith("/");
            string trimmed = isDirectory ? normalized.TrimEnd('/') : normalized;
            if (trimmed.Length == 0) throw new InvalidDataException("压缩包里有空名字的条目");
            string[] segments = trimmed.Split('/');
            foreach (string raw in segments)
            {
                string segment = raw;
                if (segment.Length == 0 || segment == "." || segment == "..") throw new InvalidDataException("压缩包里有非法路径：" + name);
                if (segment != segment.Trim() || segment.EndsWith(".")) throw new InvalidDataException("压缩包里有 Windows 不支持的路径：" + name);
                if (segment.IndexOfAny(InvalidNameChars) >= 0) throw new InvalidDataException("压缩包里有非法字符的路径：" + name);
                foreach (char c in segment)
                {
                    if (c < 0x20) throw new InvalidDataException("压缩包里有控制字符的路径：" + name);
                }
                string upper = segment.ToUpperInvariant();
                string stem = upper.Split('.')[0];
                if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL"
                    || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3])))
                {
                    throw new InvalidDataException("压缩包里保留了设备名：" + name);
                }
            }
            return isDirectory ? trimmed + "/" : trimmed;
        }

        private static readonly char[] InvalidNameChars = { '<', '>', ':', '"', '|', '?', '*' };

        /// <summary>把 zip 解压到 destDir。目录必须不存在或为空。返回解压出来的文件数。</summary>
        public static int Extract(string zipPath, string destDir)
        {
            int count = 0;
            string root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    string rel = NormalizeEntryName(entry.FullName);
                    string target = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("压缩包里的条目越界：" + entry.FullName);
                    }
                    if (rel.EndsWith("/"))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    // 条目名超过 260 字符时用长路径前缀
                    string longTarget = target.Length >= 260 && !target.StartsWith(@"\\?\", StringComparison.Ordinal) ? @"\\?\" + target : target;
                    using (FileStream output = new FileStream(longTarget, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (Stream input = entry.Open())
                    {
                        input.CopyTo(output);
                    }
                    count++;
                }
            }
            return count;
        }

        /// <summary>按相对路径（/ 分隔）生成 zip：sourceFile 和 bytes 二选一。时间戳固定，同样的内容打出来的包逐字节相同。</summary>
        public static void Create(string zipPath, IEnumerable<PackageEntry> entries)
        {
            string full = Path.GetFullPath(zipPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            using (var stream = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, false, Encoding.UTF8))
            {
                foreach (PackageEntry item in entries)
                {
                    ZipArchiveEntry entry = zip.CreateEntry(UpdatePackage.NormalizeEntryName(item.Path), CompressionLevel.Optimal);
                    entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using (Stream target = entry.Open())
                    {
                        if (item.Bytes != null)
                        {
                            target.Write(item.Bytes, 0, item.Bytes.Length);
                        }
                        else
                        {
                            using (Stream source = File.OpenRead(item.SourceFile)) source.CopyTo(target);
                        }
                    }
                }
            }
        }

        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return ToHex(sha.ComputeHash(stream));
            }
        }

        public static string HashBytes(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(bytes));
            }
        }

        public static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    /// <summary>生成 zip 时的一个条目：相对路径 + 来源文件或字节数组。</summary>
    public sealed class PackageEntry
    {
        public string Path { get; set; }
        public string SourceFile { get; set; }
        public byte[] Bytes { get; set; }

        public static PackageEntry FromFile(string path, string sourceFile)
        {
            return new PackageEntry { Path = path, SourceFile = sourceFile };
        }

        public static PackageEntry FromBytes(string path, byte[] bytes)
        {
            return new PackageEntry { Path = path, Bytes = bytes };
        }
    }
}
