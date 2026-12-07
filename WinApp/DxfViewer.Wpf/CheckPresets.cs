using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 저장한 체크 상태: 표시 (층·요소·묶음·하나씩 숨긴 물체) + 출력 제외.
    /// 묶음은 트리 경로로 저장하므로 비슷한 도면에도 그대로 쓸 수 있다 (하나씩 숨긴 물체는 같은 도면에만)
    /// </summary>
    public sealed class CheckPreset
    {
        public string Name { get; set; }
        public string Drawing { get; set; }                                        // 저장한 도면 파일 이름
        public List<int> HiddenFloors { get; set; } = new List<int>();
        public Dictionary<string, bool> Cats { get; set; } = new Dictionary<string, bool>();   // 카테고리 Id → 보임
        public List<string> HiddenPaths { get; set; } = new List<string>();        // 통째로 숨긴 묶음 경로
        public List<PresetObj> Objs { get; set; } = new List<PresetObj>();         // 하나씩 숨긴 물체 (가장 깊은 줄 경로 + 그 줄 안의 순번)
        public Dictionary<string, bool> Output { get; set; } = new Dictionary<string, bool>(); // 카테고리 Id → 출력 (false = 제외)
        public List<string> ExcludedPaths { get; set; } = new List<string>();      // 출력에서 제외한 묶음 경로
    }

    public sealed class PresetObj
    {
        public string Path { get; set; }
        public int Index { get; set; }
    }

    /// <summary>체크 상태 저장 위치: %AppData%\LayoutConverter\CheckPresets.json</summary>
    public static class CheckPresetStore
    {
        static string FilePath => Path.Combine(AppPaths.DataDir, "CheckPresets.json");
        static readonly JsonSerializerOptions Opt = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글을 그대로
        };

        public static List<CheckPreset> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return (JsonSerializer.Deserialize<List<CheckPreset>>(File.ReadAllText(FilePath), Opt) ?? new List<CheckPreset>())
                        .Where(p => !string.IsNullOrWhiteSpace(p?.Name)).ToList();
            }
            catch { /* 깨진 파일은 무시 */ }
            return new List<CheckPreset>();
        }

        public static void Save(List<CheckPreset> list)
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(list, Opt), new UTF8Encoding(false));
        }
    }
}
