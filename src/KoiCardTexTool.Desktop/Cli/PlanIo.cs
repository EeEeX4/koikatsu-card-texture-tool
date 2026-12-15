using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KoiCardTexTool
{
    static class PlanIo
    {
        /// <summary>plan.json &lt;-&gt; Dictionary&lt;class, Rule&gt;（BCL 的 System.Text.Json，无外部依赖）</summary>
        public static Dictionary<string, Rule> Load(string path)
        {
            var plan = new Dictionary<string, Rule>();
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8)))
            {
                foreach (var p in doc.RootElement.EnumerateObject())
                    plan[p.Name] = TexTool.ReadRule(p.Value);
            }
            return plan;
        }

        public static void Save(Dictionary<string, Rule> plan, string path)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            int i = 0;
            foreach (var kv in plan)
            {
                sb.AppendFormat("  \"{0}\": {{ \"format\": \"{1}\", \"size\": {2}{3} }}{4}\n",
                    kv.Key, kv.Value.Format, kv.Value.Size, TexTool.RuleExtraJson(kv.Value),
                    ++i < plan.Count ? "," : "");
            }
            sb.Append("}\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
