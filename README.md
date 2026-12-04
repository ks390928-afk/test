# DXF2Unity — DXF / DWG レイアウト図から 3D シーンを生成

工場・建物のレイアウト図（DXF / DWG）を読み込み、床・壁・ドア・窓・柱・階段・道路・境界線・設備・机・椅子・コンベア・消火器などを自動認識して 3D 表示するアプリです。

- **WPF 版（メイン）**: `WinApp/` — C# / .NET 8 / WPF + [HelixToolkit](https://github.com/helix-toolkit/helix-toolkit)（MIT）。Unity 不要。
- Unity 版: `UnityApp/` — Unity 2022 LTS（参考実装）
- 認識処理（Core）は両方で同じソース（`UnityApp/Assets/DxfScene/Core/`）を共有しています。

- DXF / DWG の読込: [ACadSharp](https://github.com/DomCR/ACadSharp)（MIT ライセンス）
- 認識ルール: `UnityApp/Assets/StreamingAssets/DxfRules.json`（ビルド後も exe 横の `DxfViewer_Data/StreamingAssets` で編集可能）

## フォルダ構成

| パス | 内容 |
|---|---|
| `WinApp/DxfViewer.sln` | WPF 版ソリューション（Visual Studio 2022 で開く） |
| `UnityApp/` | Unity 2022.3 プロジェクト |
| `UnityApp/Assets/DxfScene/Core/` | 読込・領域（階/案）検出・要素認識（Unity 非依存の C#） |
| `UnityApp/Assets/DxfScene/Runtime/` | メッシュ生成、画面（IMGUI）、カメラ操作、ファイル選択 |
| `UnityApp/Assets/DxfScene/Editor/` | 初回起動時のプロジェクト設定（API 互換レベル等） |
| `UnityApp/Assets/Plugins/ACadSharp/` | ACadSharp 3.8.30（netstandard2.1） |
| `UnityApp/Assets/StreamingAssets/DxfRules.json` | 認識ルール |
| `Tools/DxfSceneCli/` | Unity なしで Core を検証するコンソールツール（.NET 8） |

## 使い方（WPF 版）

1. Visual Studio 2022（「.NET デスクトップ開発」ワークロード）で `WinApp/DxfViewer.sln` を開き、F5 で実行。
   コマンドなら `dotnet run --project WinApp/DxfViewer.Wpf`（Windows、.NET 8 SDK）。
2. 「ファイルを開く…」または画面へのドラッグ＆ドロップで DXF / DWG を開く。
3. 階・案の確認（下記の Unity 版 4. と同じ）→「3D 生成」。
4. 3D 表示: 右ドラッグ回転、中ドラッグ移動、ホイールズーム。左パネルで階・要素の表示切替。
5. 認識ルールは exe と同じフォルダの `DxfRules.json`。編集後「ルール再読込して再解析」で反映。

## 使い方（Unity 版）

1. Unity Hub で `UnityApp` フォルダを開く（Unity 2022.3 LTS）。初回は自動で API 互換レベルが `.NET Framework` に設定されます。
2. `Assets/Scenes/Main.unity` を開いて Play、または `File > Build Settings > Windows` でビルド。
3. 「ファイルを開く…」で DXF / DWG を選択（exe の引数にパスを渡しても開けます）。
4. **階・案の確認画面**
   - 図面内の離れた図（図枠単位）を「領域」として検出し、右側の概要図に番号付きで表示します。
   - `1F`, `2층`, `지상 1 층`, `B1` などの文字から階を自動認識します。認識できなかった領域は階が空欄（赤）になるので入力してください（`1`, `2`, `B1` など）。
   - 同じ階に複数の領域がある場合（例: `대안` / `ALT` の付いた複数案、同じ階の別図面）は、その階で使う案を選択します。
   - 不要な領域はチェックを外します。階の重ね合わせは各階の壁範囲の左下を原点に合わせ、「ずれ補正 X/Y (m)」で調整できます。
5. **3D 表示**: 左パネルで階・要素ごとの表示切替。右ドラッグ: 回転 / 中ドラッグ・Shift+右ドラッグ: 移動 / ホイール: ズーム / WASD・QE: 移動 / F: 全体表示

## 認識の仕組み

1. **レイヤー名・ブロック名・文字** を `DxfRules.json` の正規表現で照合（上のカテゴリが優先）
   - ブロック名一致 → そのブロックを 1 つの物体（向き付き箱）として配置
   - レイヤー名一致 → 閉じた図形は押し出し、開いた線は壁・帯・フェンスとして生成
   - 文字一致（`소화기`, `책상`, `컨베이어` など）→ 既定サイズの物体を文字位置に配置
2. **壁の自動推定**: どのルールにも当たらない直線から、平行な 2 本線（間隔 80〜600mm、重なり 500mm 以上）を壁とみなします（「壁（自動推定）」として別表示）。
3. 設備内の `H : 14m` / `450H` などの文字は高さに、どの物体にも入っていない `9m x 3m` などのサイズ文字は「エリア」として床に表示します。
4. 室名・設備名の文字はラベルとして浮かせて表示します。

主な既定値（`DxfRules.json` で変更可）: 壁 4.0m、ドア 2.1m、設備 1.5m、階高 4.5m、天井なし。

## 認識ルールの調整

図面ごとにレイヤー名が異なるため、うまく認識されない要素はルールに追記してください。

```jsonc
{ "id": "Conveyor", "name": "コンベア", "mode": "Box",
  "blocks": [ "CONV", "컨베이어" ],   // ブロック名（正規表現）
  "layers": [ "CONV" ],               // レイヤー名
  "texts":  [ "컨베이어$" ],          // 文字
  "height": 0.8, "color": "#FFB300" }
```

`mode`: `Wall` / `Box` / `Door` / `Window` / `Flat` / `Fence` / `Stair` / `Marker`

## サンプル図面での検証結果（Core のみ、CLI で確認）

| 図面 | 領域検出 | 主な認識 |
|---|---|---|
| 1103_Layout_R7 | 図枠 3 つ → 1F の案 3 つ（選択式） | ラック、道路、壁、柱、クレーン、車両 |
| 동우일렉트릭 평면도 | 1F / 2F を自動認識 | 壁（ほぼ自動推定）、ドア、衛生器具、机 |
| M.dxf | 2 領域（階の文字なし → 入力） | 壁、柱、設備、樹木、駐車場、ドア、窓、階段 |
| 설비배치도 26년 | 2 領域とも 1F → 案として選択 | 境界線、道路、壁（自動推定） |
| 초고압 TAPING | 1 領域 | 線のみの図面のため認識は少ない |

## 既知の制限

- 階の位置合わせは左下合わせ。2 階が建物の一部だけの場合は「ずれ補正」で合わせてください。
- 開きドアのブロックは扉の向きが分からないため、ブロック下辺に薄い板として配置します。
- 消火器・椅子は専用ブロックや文字がない図面では認識できません（ルール追加で対応）。
- 壁の自動推定は、設備の細かい線から誤検出することがあります（「壁（自動推定）」を非表示にできます）。
- ACadSharp は文字コード変換に `System.Text.Encoding.CodePages` を使います。もし Unity で関連エラーが出る場合は、NuGet の `System.Text.Encoding.CodePages`（netstandard2.0）を `Assets/Plugins` に追加してください。

## CLI での検証

```bash
cd Tools/DxfSceneCli
dotnet run -c Release -- ../../UnityApp/Assets/StreamingAssets/DxfRules.json <図面.dxf> [出力.json] [領域番号,…]
```
