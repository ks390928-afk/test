using System.Collections.Generic;
using System.Windows.Controls;
using DxfScene.Core;

namespace DxfViewer.Wpf
{
    /// <summary>
    /// 요소 트리 한 줄 (카테고리 또는 그 안의 묶음).
    /// 표시 탭: 체크 = 보이기·숨기기. 출력 탭: 같은 줄에 종류·모델 칸이 더 보임
    /// </summary>
    public sealed class ElementNode
    {
        public Category Cat;
        public bool IsCategory;
        public string Path;          // 카테고리Id > 출처 > 크기 (모델 지정·출력 제외의 키)
        public string Label;
        public ElementNode Parent;
        public int Depth;
        public List<SceneObject> Objs;

        // 화면 항목
        public TreeViewItem Item;
        public StackPanel Row;       // 줄 전체 (색 견본·체크·이름·출력 칸)
        public CheckBox Check;
        public TextBlock Text;
        public StackPanel OutCols;   // 출력 탭에서만 보이는 칸 (종류·모델). 처음 출력 탭을 열 때 만듦
        public ComboBox TypeBox;     // 종류 (카테고리 줄 = 요소 전체, 아래 줄 = 그 묶음만. "(위 줄)" = 위 줄을 따름)
        public ComboBox ModelBox;    // 모델 (비우면 위 줄의 지정 → 종류의 기본 모델)

        /// <summary>문자 라벨은 형태가 없어 출력 대상이 아님</summary>
        public bool Exportable => Cat.Id != "Label";
    }
}
