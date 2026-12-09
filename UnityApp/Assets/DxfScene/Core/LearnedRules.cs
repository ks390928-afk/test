using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DxfScene.Core
{
    /// <summary>
    /// 질문에 답해 기억한 규칙 (도면 하나). 블록·레이어 이름 → 요소 Id, ignore (3D 로 만들지 않음), skip (다시 묻지 않음)
    /// 규칙 파일 (DxfRules.json) 보다 먼저 적용. 이름은 대소문자 구분 없이 정확히 같은 것만.
    /// 도면마다 따로 기억 (LearnedBook)
    /// </summary>
    public sealed class LearnedRules
    {
        public const string Ignore = "ignore"; // 3D 로 만들지 않음 (Draft·개요 그림에는 남김)
        public const string Skip = "skip";     // 여러 가지가 섞임 등: 그대로 두고 다시 묻지 않음

        public readonly Dictionary<string, string> Blocks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Layers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public int Count => Blocks.Count + Layers.Count;

        /// <summary>답한 것의 질문 키 (Insight.Key 형식, "block:이름" / "layer:이름")</summary>
        public IEnumerable<string> Keys() => Blocks.Keys.Select(k => "block:" + k).Concat(Layers.Keys.Select(k => "layer:" + k));

        Dictionary<string, string> Of(string kind) => kind == "layer" ? Layers : Blocks;

        /// <summary>kind = "block" / "layer". 없으면 null</summary>
        public string Get(string kind, string name) => name != null && Of(kind).TryGetValue(name, out var v) ? v : null;

        /// <summary>value = null 이면 지움</summary>
        public void Set(string kind, string name, string value)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (string.IsNullOrEmpty(value)) Of(kind).Remove(name);
            else Of(kind)[name] = value;
        }

        public LearnedRules Clone()
        {
            var c = new LearnedRules();
            foreach (var kv in Blocks) c.Blocks[kv.Key] = kv.Value;
            foreach (var kv in Layers) c.Layers[kv.Key] = kv.Value;
            return c;
        }

        /// <summary>JSON 객체 { "blocks": {…}, "layers": {…} } 에서 읽기</summary>
        public static LearnedRules FromDict(Dictionary<string, object> root)
        {
            var r = new LearnedRules();
            if (root == null) return r;
            foreach (var (key, dict) in new[] { ("blocks", r.Blocks), ("layers", r.Layers) })
                if (root.TryGetValue(key, out var o) && o is Dictionary<string, object> d)
                    foreach (var kv in d)
                        if (kv.Value is string s && s.Length > 0) dict[kv.Key] = s;
            return r;
        }

        /// <summary>내용 비교용 문자열</summary>
        public string ToJsonBody() { var sb = new StringBuilder(); WriteBody(sb, ""); return sb.ToString(); }

        /// <summary>"blocks": {…}, "layers": {…} (앞에 indent 칸 들여쓰기)</summary>
        internal void WriteBody(StringBuilder sb, string indent)
        {
            Write(sb, indent, "blocks", Blocks); sb.Append(",\n");
            Write(sb, indent, "layers", Layers);
        }

        static void Write(StringBuilder sb, string indent, string key, Dictionary<string, string> d)
        {
            sb.Append(indent).Append('"').Append(key).Append("\": {");
            bool first = true;
            foreach (var kv in d.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                sb.Append(first ? "\n" : ",\n").Append(indent).Append("  ").Append(Export.LayoutJson.Quote(kv.Key)).Append(": ").Append(Export.LayoutJson.Quote(kv.Value));
                first = false;
            }
            sb.Append(first ? "}" : "\n" + indent + "}");
        }
    }

    /// <summary>
    /// 도면별로 기억한 답 모음 (파일 하나). 도면은 파일 내용 (SHA-256) 으로 찾고, 없으면 같은 파일 이름으로 찾음
    /// (도면을 고쳐 내용이 바뀌어도 이름이 같으면 이어받음).
    /// 저장 위치: WPF = %AppData%\LayoutConverter\LearnedRules.json, Web = 서버 (모든 사용자 공유)
    /// </summary>
    public sealed class LearnedBook
    {
        public sealed class Entry
        {
            public string File;      // 파일 이름 (경로 없이)
            public string Hash;      // 파일 내용 SHA-256 (16진수)
            public string Updated;   // 마지막으로 답한 때 (yyyy-MM-dd HH:mm)
            public LearnedRules Rules = new LearnedRules();
        }

        public readonly List<Entry> Drawings = new List<Entry>();

        /// <summary>이 도면의 기억한 답 (없으면 null). 내용이 같은 것 → 이름이 같은 것 (최근 것)</summary>
        public Entry Find(string hash, string fileName)
        {
            var e = hash != null ? Drawings.FirstOrDefault(d => d.Hash == hash) : null;
            if (e != null) return e;
            return Drawings.Where(d => string.Equals(d.File, fileName, StringComparison.OrdinalIgnoreCase))
                           .OrderByDescending(d => d.Updated, StringComparer.Ordinal).FirstOrDefault();
        }

        /// <summary>이 도면의 기억한 답 (복사본, 없으면 빈 것)</summary>
        public LearnedRules For(string hash, string fileName) => Find(hash, fileName)?.Rules.Clone() ?? new LearnedRules();

        /// <summary>답 하나 기억 (value = null 이면 지움). 이름으로 찾은 도면이면 내용 (hash) 을 지금 것으로 바꿈</summary>
        public void Set(string hash, string fileName, string kind, string name, string value)
        {
            var e = Find(hash, fileName);
            if (e == null) { e = new Entry { File = fileName, Hash = hash }; Drawings.Add(e); }
            if (hash != null) e.Hash = hash;
            e.File = fileName;
            e.Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            e.Rules.Set(kind, name, value);
            if (e.Rules.Count == 0) Drawings.Remove(e);
        }

        public int CountFor(string hash, string fileName) => Find(hash, fileName)?.Rules.Count ?? 0;

        /// <summary>파일 내용의 SHA-256 (16진수 소문자)</summary>
        public static string FileHash(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var f = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>파일 읽기. 없거나 깨졌으면 빈 것</summary>
        public static LearnedBook Load(string path)
        {
            try { return File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8)) : new LearnedBook(); }
            catch { return new LearnedBook(); }
        }

        public static LearnedBook Parse(string json)
        {
            var b = new LearnedBook();
            if (!(MiniJson.Parse(json) is Dictionary<string, object> root)) return b;
            if (root.TryGetValue("drawings", out var dl) && dl is List<object> list)
                foreach (var o in list)
                {
                    if (!(o is Dictionary<string, object> d)) continue;
                    var e = new Entry { File = d.GetStr("file", ""), Hash = d.GetStr("hash", null), Updated = d.GetStr("updated", ""), Rules = LearnedRules.FromDict(d) };
                    if (e.Rules.Count > 0) b.Drawings.Add(e);
                }
            return b;
        }

        /// <summary>파일 저장 (임시 파일에 쓴 뒤 바꿔 넣음 — 쓰다가 끊겨도 원래 파일이 남게)</summary>
        public void Save(string path)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, ToJson(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        public string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\n  \"version\": 2,\n  \"drawings\": [");
            for (int i = 0; i < Drawings.Count; i++)
            {
                var e = Drawings[i];
                sb.Append(i == 0 ? "\n" : ",\n").Append("    {\n");
                sb.Append("      \"file\": ").Append(Export.LayoutJson.Quote(e.File)).Append(",\n");
                sb.Append("      \"hash\": ").Append(Export.LayoutJson.Quote(e.Hash ?? "")).Append(",\n");
                sb.Append("      \"updated\": ").Append(Export.LayoutJson.Quote(e.Updated ?? "")).Append(",\n");
                e.Rules.WriteBody(sb, "      ");
                sb.Append("\n    }");
            }
            sb.Append(Drawings.Count > 0 ? "\n  ]\n}\n" : "]\n}\n");
            return sb.ToString();
        }
    }
}
