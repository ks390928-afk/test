using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DxfScene.Core
{
    /// <summary>
    /// 최소 JSON 파서 (Unity/일반 .NET 공용, 외부 의존성 없음).
    /// 객체 → Dictionary&lt;string, object&gt;, 배열 → List&lt;object&gt;, 숫자 → double
    /// </summary>
    public static class MiniJson
    {
        public static object Parse(string json)
        {
            int i = 0;
            var v = ParseValue(json, ref i);
            return v;
        }

        static void SkipWs(string s, ref int i)
        {
            while (i < s.Length)
            {
                if (char.IsWhiteSpace(s[i])) { i++; continue; }
                // 주석 허용 (// ...)
                if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                break;
            }
        }

        static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON 끝에 도달");
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (s.Substring(i).StartsWith("true")) { i += 4; return true; }
            if (s.Substring(i).StartsWith("false")) { i += 5; return false; }
            if (s.Substring(i).StartsWith("null")) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(st, i - st), CultureInfo.InvariantCulture);
        }

        static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++; SkipWs(s, ref i);
            if (s[i] == '}') { i++; return d; }
            while (true)
            {
                SkipWs(s, ref i);
                string k = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (s[i] != ':') throw new FormatException("':' 필요 @" + i);
                i++;
                d[k] = ParseValue(s, ref i);
                SkipWs(s, ref i);
                if (s[i] == ',') { i++; SkipWs(s, ref i); if (s[i] == '}') { i++; return d; } continue; }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("',' 또는 '}' 필요 @" + i);
            }
        }

        static List<object> ParseArray(string s, ref int i)
        {
            var l = new List<object>();
            i++; SkipWs(s, ref i);
            if (s[i] == ']') { i++; return l; }
            while (true)
            {
                l.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (s[i] == ',') { i++; SkipWs(s, ref i); if (s[i] == ']') { i++; return l; } continue; }
                if (s[i] == ']') { i++; return l; }
                throw new FormatException("',' 또는 ']' 필요 @" + i);
            }
        }

        static string ParseString(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("'\"' 필요 @" + i);
            i++;
            var sb = new StringBuilder();
            while (s[i] != '"')
            {
                char c = s[i++];
                if (c == '\\')
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u': sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            i++;
            return sb.ToString();
        }

        // ---- 편의 접근자 ----
        public static double GetNum(this Dictionary<string, object> d, string k, double def)
            => d != null && d.TryGetValue(k, out var v) && v is double x ? x : def;
        public static string GetStr(this Dictionary<string, object> d, string k, string def)
            => d != null && d.TryGetValue(k, out var v) && v is string x ? x : def;
        public static bool GetBool(this Dictionary<string, object> d, string k, bool def)
            => d != null && d.TryGetValue(k, out var v) && v is bool x ? x : def;
        public static List<string> GetStrList(this Dictionary<string, object> d, string k)
        {
            var r = new List<string>();
            if (d != null && d.TryGetValue(k, out var v) && v is List<object> l)
                foreach (var o in l) if (o is string s) r.Add(s);
            return r;
        }
        public static List<double> GetNumList(this Dictionary<string, object> d, string k)
        {
            var r = new List<double>();
            if (d != null && d.TryGetValue(k, out var v) && v is List<object> l)
                foreach (var o in l) if (o is double s) r.Add(s);
            return r;
        }
    }
}
