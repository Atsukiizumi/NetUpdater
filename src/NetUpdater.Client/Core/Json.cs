using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace NetUpdater
{
    /// <summary>JSON 读写。用框架自带的 DataContractJsonSerializer，不引入第三方库。</summary>
    public static class Json
    {
        public static T Read<T>(Stream stream)
        {
            return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }

        /// <summary>先在内存里序列化完再交给调用方落盘：序列化失败时不会留下半个文件。</summary>
        public static byte[] ToBytes<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                return stream.ToArray();
            }
        }

        public static string ToJson<T>(T value)
        {
            return Encoding.UTF8.GetString(ToBytes(value));
        }

        public static T FromJson<T>(string json)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(StripBom(json));
            using (var stream = new MemoryStream(bytes))
            {
                return Read<T>(stream);
            }
        }

        public static T ReadFile<T>(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                return Read<T>(stream);
            }
        }

        public static void WriteFile<T>(string path, T value)
        {
            File.WriteAllBytes(path, ToBytes(value));
        }

        /// <summary>把单行 JSON 排成带缩进的多行，方便手工查看和编辑。</summary>
        public static string Prettify(string json)
        {
            var sb = new StringBuilder(json.Length + 64);
            int indent = 0;
            bool inString = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < json.Length) sb.Append(json[++i]);
                    else if (c == '"') inString = false;
                    continue;
                }
                switch (c)
                {
                    case '"':
                        inString = true;
                        sb.Append(c);
                        break;
                    case '{':
                    case '[':
                        indent++;
                        sb.Append(c);
                        if (i + 1 < json.Length && json[i + 1] != '}' && json[i + 1] != ']') sb.AppendLine().Append(' ', indent * 2);
                        break;
                    case '}':
                    case ']':
                        indent = Math.Max(0, indent - 1);
                        if (i > 0 && json[i - 1] != '{' && json[i - 1] != '[') sb.AppendLine().Append(' ', indent * 2);
                        sb.Append(c);
                        break;
                    case ',':
                        sb.Append(c).AppendLine().Append(' ', indent * 2);
                        break;
                    default:
                        sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string StripBom(string text)
        {
            // 记事本保存的文件可能带 BOM
            return text != null && text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        }
    }
}
