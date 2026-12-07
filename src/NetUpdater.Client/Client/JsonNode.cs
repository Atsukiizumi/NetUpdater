using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NetUpdater
{
    /// <summary>
    /// 读任意结构的 JSON（比如更新服务器的答复）。做法是把 JSON 转成 XML 再用 XElement 查询：
    /// 对象的成员变成同名子元素，数组的元素变成 item，type 属性标明类型。
    /// </summary>
    public sealed class JsonNode
    {
        private readonly XElement _element;

        private JsonNode(XElement element)
        {
            _element = element;
        }

        public static JsonNode Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new JsonNode(new XElement("root"));
            byte[] bytes = Encoding.UTF8.GetBytes(json.TrimStart('\uFEFF', ' ', '\t', '\r', '\n'));
            using (XmlReader reader = JsonReaderWriterFactory.CreateJsonReader(bytes, XmlDictionaryReaderQuotas.Max))
            {
                return new JsonNode(XElement.Load(reader));
            }
        }

        private XElement Member(string name)
        {
            if (_element == null) return null;
            foreach (XElement child in _element.Elements())
            {
                if (string.Equals(child.Name.LocalName, name, StringComparison.OrdinalIgnoreCase)) return child;
            }
            return null;
        }

        private static string TypeOf(XElement element)
        {
            XAttribute type = element == null ? null : element.Attribute("type");
            return type == null ? null : type.Value;
        }

        public string SelfType
        {
            get { return TypeOf(_element); }
        }

        /// <summary>字符串 / 数字 / 布尔值的文字形式。</summary>
        public string SelfValue
        {
            get { return _element == null ? null : _element.Value.Trim(); }
        }

        public bool Has(string name)
        {
            XElement member = Member(name);
            return member != null && TypeOf(member) != "null";
        }

        /// <summary>成员的类型：string / number / boolean / object / array / null；没有这个成员返回 null。</summary>
        public string TypeOfMember(string name)
        {
            return TypeOf(Member(name));
        }

        /// <summary>字符串 / 数字 / 布尔成员的值；成员不存在或是 null、对象、数组时返回 null。</summary>
        public string Get(string name)
        {
            XElement member = Member(name);
            if (member == null) return null;
            string type = TypeOf(member);
            if (type == "null" || type == "object" || type == "array") return null;
            return member.Value.Trim();
        }

        public string GetString(string name)
        {
            return Get(name) ?? string.Empty;
        }

        public bool GetBoolean(string name)
        {
            string value = Get(name);
            return value == "true" || value == "1";
        }

        public long GetLong(string name)
        {
            long value;
            return long.TryParse(Get(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        public int GetInt(string name)
        {
            int value;
            return int.TryParse(Get(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        public JsonNode GetObject(string name)
        {
            XElement member = Member(name);
            return member != null && TypeOf(member) == "object" ? new JsonNode(member) : null;
        }

        public List<JsonNode> GetArray(string name)
        {
            var items = new List<JsonNode>();
            XElement member = Member(name);
            if (member != null && TypeOf(member) == "array")
            {
                foreach (XElement item in member.Elements("item")) items.Add(new JsonNode(item));
            }
            return items;
        }

        /// <summary>对象或数组成员的文字形式：一行一个「名称: 值」。</summary>
        public string Describe(string name)
        {
            XElement member = Member(name);
            if (member == null) return string.Empty;
            var lines = new List<string>();
            foreach (XElement child in member.Elements())
            {
                if (string.Equals(child.Name.LocalName, "item", StringComparison.Ordinal)) lines.Add(child.Value.Trim());
                else lines.Add(child.Name.LocalName + ": " + child.Value.Trim());
            }
            return string.Join("\n", lines.ToArray());
        }
    }
}
