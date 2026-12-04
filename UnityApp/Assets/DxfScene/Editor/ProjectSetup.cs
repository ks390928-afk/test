using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace DxfScene.EditorTools
{
    /// <summary>
    /// 프로젝트를 처음 열 때 필요한 설정을 자동 적용한다.
    /// - API 호환 수준 = .NET Framework (ACadSharp 의 코드페이지 인코딩용)
    /// - 제품 이름, 창 모드
    /// 다른 어셈블리를 참조하지 않으므로 ACadSharp 컴파일 오류가 있어도 먼저 실행된다.
    /// </summary>
    [InitializeOnLoad]
    static class ProjectSetup
    {
        static ProjectSetup()
        {
            var target = NamedBuildTarget.Standalone;
            if (PlayerSettings.GetApiCompatibilityLevel(target) != ApiCompatibilityLevel.NET_Unity_4_8)
            {
                PlayerSettings.SetApiCompatibilityLevel(target, ApiCompatibilityLevel.NET_Unity_4_8);
                Debug.Log("[DxfScene] API 호환 수준을 .NET Framework 로 설정했습니다");
            }
            if (PlayerSettings.productName != "DxfViewer")
            {
                PlayerSettings.productName = "DxfViewer";
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                PlayerSettings.defaultScreenWidth = 1600;
                PlayerSettings.defaultScreenHeight = 900;
                PlayerSettings.resizableWindow = true;
                PlayerSettings.runInBackground = true;
            }
        }
    }
}
