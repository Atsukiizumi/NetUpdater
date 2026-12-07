using System;
using System.Collections.Generic;

namespace NetUpdater
{
    /// <summary>
    /// 命令行参数：--名称 值 或 --名称=值 是选项，后面没有值的 --名称 是开关，其余是位置参数。
    /// 名称不区分大小写。同一个选项可以出现多次（比如多个 --from-version）。
    /// </summary>
    public sealed class CommandLine
    {
        private readonly Dictionary<string, List<string>> _options = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _arguments = new List<string>();

        public static CommandLine Parse(string[] args)
        {
            var commandLine = new CommandLine();
            if (args == null) return commandLine;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i] ?? string.Empty;
                if (arg.StartsWith("--", StringComparison.Ordinal))
                {
                    int equals = arg.IndexOf('=');
                    string name = (equals > 2 ? arg.Substring(2, equals - 2) : arg.Substring(2)).Trim();
                    if (name.Length == 0) continue;
                    if (equals > 2)
                    {
                        commandLine.Add(name, arg.Substring(equals + 1));
                    }
                    else if (i + 1 < args.Length && !string.IsNullOrEmpty(args[i + 1]) && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        commandLine.Add(name, args[++i]);
                    }
                    else
                    {
                        commandLine._flags.Add(name);
                    }
                }
                else
                {
                    commandLine._arguments.Add(arg);
                }
            }
            return commandLine;
        }

        private void Add(string name, string value)
        {
            List<string> values;
            if (!_options.TryGetValue(name, out values))
            {
                values = new List<string>();
                _options[name] = values;
            }
            values.Add(value);
        }

        /// <summary>选项的值；没有这个选项时返回 null。</summary>
        public string Option(string name)
        {
            List<string> values;
            if (!_options.TryGetValue(name, out values) || values.Count == 0) return null;
            return values[values.Count - 1];
        }

        public string[] Options(string name)
        {
            List<string> values;
            if (!_options.TryGetValue(name, out values)) return new string[0];
            return values.ToArray();
        }

        public bool Has(string name)
        {
            return _options.ContainsKey(name) || _flags.Contains(name);
        }

        public int Count
        {
            get { return _arguments.Count; }
        }

        public string Argument(int index)
        {
            return index >= 0 && index < _arguments.Count ? _arguments[index] : null;
        }
    }
}
