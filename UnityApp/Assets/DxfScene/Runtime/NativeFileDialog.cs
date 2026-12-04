using System;
using System.Runtime.InteropServices;

namespace DxfScene.Runtime
{
    /// <summary>
    /// Windows 표준 "파일 열기" 대화상자 (comdlg32). Windows 이외에서는 null 반환.
    /// </summary>
    public static class NativeFileDialog
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public string lpstrFilter;
            public string lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public string lpstrFileTitle;
            public int nMaxFileTitle;
            public string lpstrInitialDir;
            public string lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public string lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int flagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool GetOpenFileNameW(ref OpenFileName ofn);

        [DllImport("user32.dll")]
        static extern IntPtr GetActiveWindow();

        const int OFN_FILEMUSTEXIST = 0x00001000, OFN_PATHMUSTEXIST = 0x00000800, OFN_NOCHANGEDIR = 0x00000008, OFN_EXPLORER = 0x00080000;

        public static string OpenCadFile(string title = "DXF / DWG ファイルを開く")
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            const int max = 4096;
            IntPtr buf = Marshal.AllocHGlobal(max * 2);
            try
            {
                Marshal.Copy(new byte[max * 2], 0, buf, max * 2); // 0 으로 초기화
                var ofn = new OpenFileName
                {
                    lStructSize = Marshal.SizeOf(typeof(OpenFileName)),
                    hwndOwner = GetActiveWindow(),
                    lpstrFilter = "CAD 図面 (*.dxf;*.dwg)\0*.dxf;*.dwg\0DXF (*.dxf)\0*.dxf\0DWG (*.dwg)\0*.dwg\0すべて (*.*)\0*.*\0\0",
                    nFilterIndex = 1,
                    lpstrFile = buf,
                    nMaxFile = max,
                    lpstrTitle = title,
                    Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER,
                };
                if (!GetOpenFileNameW(ref ofn)) return null;
                return Marshal.PtrToStringUni(buf);
            }
            catch { return null; }
            finally { Marshal.FreeHGlobal(buf); }
#else
            return null;
#endif
        }
    }
}
