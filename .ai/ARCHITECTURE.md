# Architecture

## 実行時の大枠

メインSceneの `Systems` が編集サービスを持ち、`UIRoot.prefab` が操作UIを提供します。参照切れや旧Prefabに耐えるため `CatalogUI` が必要なサービス/UIを探索・再有効化・補完する経路もあります。

```text
PrefabRegistry / imported model
        ↓
CatalogUI → PlacementController → workspace plane + snap
        ↓                    ↓
   type selection      CommandStack → PlacedObject
                                      ↓
                          SelectionService / MoveTool
                                      ↓
                    ObjectDetailPanel / ViewportStatusStrip

PlacedObject IDs → CurriculumGraphService ← ScenarioGraphUI
        ↓                 ↓ validate/export
EditorProjectService   Exports/<教材名>-<日時>/*.json + ZIP（既定。書き出し時に保存先を選択可）
        ↓
persistentDataPath/Projects/*.skillsync.json
```

## コンポーネントと責務

### Scene・起動境界

- `Assets/EditorMain.unity`: Build Settingsで有効なComposition Root。編集系MonoBehaviour、Main Camera、EventSystem、Floor、UIRoot instanceを配置。
- `Assets/Scenes/SampleScene.unity`: ユーザーが日常的にPlayMode確認へ使う作業Scene。Main CameraとUIRootを持ち、不足する編集serviceとworkspace gridは`CatalogUI`のruntime補完で構成する。Build Settingsで無効でもscene pathを理由に起動を制限しない。
- `Assets/UI/Prefabs/UIRoot.prefab`: `Panel_Catalog`、`Panel_ScenarioGraph`、`Panel_Detail`、設定モーダル、ノードTemplate等の正本。
- `CatalogUI.Start()`: 実行時の二次的なComposition Root。古いserialized参照や欠落サービスを補完する。

### 配置・編集

- `PrefabRegistry`: 既定 `typeId → prefab` のデータ境界。
- `CatalogUI`: カード、検索、モード、設定、モデル追加を担当。配置は `PlacementController` へ委譲する。
- `EditWorkspace`: Camera解決、`y=0` 平面へのScreen座標変換、grid snap、入力欄/UIブロック判定を共有する。`EditSnapSettings`がgrid/rotation幅、全体ON/OFF、Alt一時解除を保持する。
- `PlacementController`: registry map、配置モード、配置座標、生成、配置イベントを担当。配置成功時に配置待ちを解除し、生成対象を選択してTransformモードへ移る。
- `PlacedObject`: 配置instanceの識別情報と表示メタデータ。
- `ImportedModelParts`: 追加モデルの配置時に静的Meshノードとその祖先を既存Transform上の`PlacedObject`として登録する。部品の`modelRoot`は構成上の配置ルート、`partNodePath`は名前検証付きの元ノード位置、条件参照は永続化した個別ID。保存・出力はルートだけを生成対象とし、`parts`にlocal Transform・個別ID・表示/固定・削除状態を保存して子を再利用する。部品の単体複製は`sourceNodePath`で元Prefabの部分木を特定する。モデル構造の変更は署名とノード照合で読込前に拒否する。
- `SelectionService`: Raycast、空白からの矩形選択、Ctrl/Cmd+A、一覧での複数選択、整列、削除、複製、Outline同期。集合更新は`SelectMany`へ集約し、親子の重複選択を除外する。矩形は表示中Rendererの投影boundsが枠と重なる対象を選び、親子が同時に候補となる場合は子を優先する。途中キャンセルでは元の選択を維持する。枠は一時的なuGUI表示で保存しない。`SelectionTransformSession`が集合のTransformを一つのUndoへ記録し、`SelectionHighlightSet`が基準以外の対象を表示する。Colliderがない配置物は配置・復元・読込の生成境界で `PlacedObjectPickability` がBoxColliderを補完し、選択中の全配置走査は行わない。カテゴリ表示フィルター中の配置物は描画・Colliderを抑止し、選択候補からも除外する。フィルターはEditorセッション内だけで、教材データへ保存しない。
- `ViewportOutliner` / `PlacedObjectEditState`: `Panel_Catalog` の `配置` / `一覧` タブを切り替え、配置instanceの検索・選択、Rendererを使った表示切替、Colliderを使った編集固定を管理する。
- `MoveTool` / `SelectionOutline` / `RotateTool`: Transform/Scaleの入力と視覚的handle。
- `ObjectTransformPanel` / `TransformToolSettings`: 詳細パネルの数値Transform入力とworld/local座標系、pivot/center基準を共有し、ギズモ操作にも反映する。既定はlocalで、移動軸・回転リングが選択対象の回転に追従する。
- `EditCameraController`: 初期・resetは透視投影。透視zoomは距離に比例する指数倍率で、旧serialized感度をAwakeで移行する（予備検証で初見者が行き過ぎたため既定を下げた）。wheelは段階的に即時反映し、半段未満の入力は蓄積せず破棄し、1フレーム2段を上限にする。中/右ドラッグorbit、Shift+中/右ドラッグpan、wheel zoom、選択focus、定型view、投影切替、resetを担当する。設定button下のcamera iconから開閉する`ViewportCameraToolbar`とshortcutから操作し、入力は`EditInput`経由で読む。`ViewportCameraToolbar`は3D viewport上部buttonの共通hover guideも提供する。
- `CommandService` / `CommandStack` / command classes: 編集操作のDo/Undo/Redo。
- `SelectionGroups`はTransform階層を変更しない平坦な選択グループ。`editorGroupId`を配置ルートと部品状態に保存し、複製・貼付けではグループIDも再発行する。Ctrl/Cmd+Gでグループ化、Shift併用で解除する。
- ビューポートの通常クリックは`SelectionService.SelectPicked`で、初回は階層モデルのルートまたは平坦グループ全体を選択し、以後はクリックごとにクリック位置の部品へ向かって1階層ずつ内側を選ぶ（車→左前輪の取付位置→ナット、子が直接なら2回で到達。`PlacedObjectOptionProvider.ScreenCandidate`、ユーザー指定）。別グループ・選択解除・一覧からの明示選択で部品選択状態を解除する。移動・回転・拡縮は既存の`SelectionTransformSession`を通し、親子の二重変形を避ける。一覧では指定した階層行の選択を維持する。
- 移動・回転・拡縮（ギズモ・本体ドラッグ・キー・右パネルの数値・整列）は、親のない配置か、全員を選んだ平坦グループにだけ効く。モデルやグループの一部だけを選んでいるとき、および手順画面（`SelectionService.TransformLocked`、動作確認の試行コピーは対象外）では、ギズモ・拡縮ハンドルを出さず、操作時に理由を通知する（`SelectionService.TransformBlockReason`、ユーザー指定。評価で先生が2回クリックした部品だけを動かし、タイヤが分解したため）。グループを含む選択は整列しない。
- `SelectionClipboard`はPlay中の配置物コピーをデータのsnapshotとして保持し、隠し配置instanceを作らない。`PasteSelectionCommand`は元Prefabと部品pathを検証して全件を非表示のstaging下で復元し、成功後に公開する。貼り付けごとに新IDを割り当て、Undo/Redoは同じinstanceとIDを保持する。子部品の単体コピーは元モデル内のpathを引き継ぎ、Scenario条件参照は複製しない。

### 編集ビューポートの表示

- `WorkspaceFloorGrid`は線と軸だけを生成し、既存Sceneのルート`Floor`のRendererを表示中だけ無効化する。配置は従来どおり数学的y=0面を使う。
- `ViewportLightingController`は編集カメラの向きに主光・補助光を追従させ、既存の環境光・Directional Lightを一時的に置き換える。skybox・custom reflectionがないsceneでは`ViewportReflectionEnvironment`の64px HDR cubemap（GGXで事前filterしたmip）を一度生成し、反射光を補う。Trilight ambientだけではMetallic=1を照らせない。無効化時に照明とreflection設定を復元し、材質・教材データは変更しない。
- `ApplyViewportImprovements`は使用中の各URP assetへ`SkillSyncViewportRenderer`を冪等に追加する。既存Renderer index／既定Rendererは維持し、runtimeは名前で専用Rendererを見つけて編集カメラだけに指定する。新しい品質設定を追加した場合も再適用する。
- ギズモの描画幅はカメラ深度と画面高さから算出し、選択用の幅は独立して確保する。床・照明・ギズモは保存・出力対象にしない。

### 固定UIの共通部品（2026-10 初見UX改善）

- 起動時は`SkillSyncStartScreen`（新規／テンプレート／見本／最近の教材／復旧dataの案内）を出し、前回教材を自動で開かない。見本は`Assets/StreamingAssets/Samples/<フォルダー>/sample.json`ごとに1件（`order`順）で、教材＋GLBを未保存のコピーとして開き、見本fileへは書かない。現在は完成例「タイヤ交換（見本）」と、評価用の「課題1用教材」（部品のみ・手順なし）・「課題2用教材」（課題1の正解5手順。ナットの手順は もつ・近づける・回す の3条件）。課題用はGLBを`../TireChange/models/`から共用する。見本の`models`は、そのtypeIdがまだ無いときだけ素材ライブラリへ登録される（既にあればライブラリ側を使う）ので、課題1でも左の欄に出したい部品（教材用ジャッキ・教材用ソケットレンチ）は`models`に入れる。ソケットレンチは口（ソケット先端）を原点にし、柄を下・口を-x（車側）に向けた教材用モデル`teacher-socket-wrench.glb`（`Imported/TeacherSocketWrench`）を使う。学習用ジャッキ設置位置は、ジャッキを近づけても車体・タイヤにめり込まない(1.22, 0, -0.94)に置く。見本は起動画面と「教材を開く」のテンプレートタブの両方で先頭に並ぶ（`SkillSyncSamples.All`）。課題の内容は`Docs/実験資料/課題シート.html`と一致させる。
- 元に戻せる削除（部品・手順・完了条件・ゴミ箱へ移す）は確認せず即時に実行し、影響を書いた「元に戻す」付き通知（8秒、ポインタを乗せている間は消えない）を出す。部品削除は`SelectionService.DeleteGuard`の`DeleteObjectsWithUndo`が実削除まで行う。取り返しのつかない操作（上書き、復旧dataの破棄、未保存の破棄、終了）だけ`SkillSyncConfirmDialog`（runtime生成の中央モーダル、Esc=取消、Enter=主ボタン、`Show`は即時return）で確認する。通し確認の完了画面も同じダイアログを使う。
- 上部通知（`TopCenterNotification`）は、ボタンなしの情報通知どうしなら新しいものが即座に置き換える。エラーと「元に戻す」付き通知は置き換えない。結果が画面で見える頻繁な操作（大きさ・高さ・角度・手順移動・吸着・視点）は通知しない。
- 手順・条件の未入力（完了条件なし`E-06`、対象未設定`E-08`）は、書き出しを試すまで「未完成：」の中立表示にし、⚠（要修正）は付けない。部品削除による参照切れなど実際の不整合は常に⚠。
- 手順画面の3D表示は、選択中の手順より前（表示順）に「引く」の「引き抜く」オプション（`ConditionTypeCatalog.PullsOff`）で外した部品を非表示・クリック不可にする（その手順の条件で再び使う部品は除く）。`PlacedObjectEditState.SetStepHidden`のsession限定状態で、保存の`hidden`とは別。動作確認の開始前に解除し、試行コピー側は`SkillSyncTrialSession.Hide`で同じ部品を隠す。
- 手順画面の3D表示は、選択中の完了条件より前（前の手順＋同じ手順の上の条件）の理想の動きを終えた位置・向きで部品を見せる（`SkillSyncStepPose`）。実物の配置を一時的に動かすだけで、保存・復旧data・dirty判定・書き出しは`SkillSyncStepPose.WithLayout`で元の配置に戻して採取する（`EditorProjectSnapshotBuilder.Capture`と書き出しの呼び出しを包んである）。配置画面・動作確認では解除し、途中の手順からの動作確認は試行コピーに同じ動きを当てて始める（`SkillSyncTrialSession.ApplyEarlier`）。ポーズ中に他の操作（Undo等）で動いた部品は、その位置を配置として残す。
- 完了条件の対象は、3D画面のクリックでそのまま登録される（確定ボタンなし）。もう一度クリックすると1階層内側の部品に登録し直し、3D画面の外（UI）のクリック・Enter・Escで選択モードを終える。この選択モードには対象リストの「画面から直接選ぶ」ボタンから入る（リストは閉じる）。リストを開いたままの3D画面クリックでは選ばない（ユーザー指定、2026-12）。
- 完了条件の対象リスト（`SkillSyncObjectPicker`）は、入力欄の左に開く浮動ウィンドウ（2026-12、先生が課題1のナット選択で戸惑ったため）。題名バーで移動、四辺・四隅で大きさを変え、位置と大きさはPlayerPrefs`SkillSync.TargetWindow`に残す。全画面の背景ボタン（`Dismiss`）は実行時に無効化し、窓の外の左クリックで閉じる。窓の中の説明文は置かない（ユーザー指定：移動・大きさ変更は直感でわかる）。クリックの3D編集への遮断は従来どおり開いている間ずっと（`BlocksPointer`）、カメラ操作の遮断は窓の上だけ（`CoversPoint`）。行のホバー・↑↓は`ObjectCandidatePreview.ShowEmphasized`で、点滅する塗り・太い輪郭・画面上の枠と名札（画面外なら端に矢印）を出す。行の「見る」は`EditorCameraController.FocusObject`で視点だけ動かし、対象にはしない。先生が「▶ 自動車全体」を開けると気づかなかったため、開閉は文字で説明せず見た目で示す：グループ行は左端に枠付きの押せる見た目のボタン（閉＝薄青に右向きシェブロン、開＝青地に下向き、`SkillSyncChevron`が回転）、単体部品は同じ位置に灰色の点、入れ子はガイド線、右に中身の数。対象が未設定なら、中身の合計が40以下の最上位グループを開いた状態で表示し、開いた例を最初から見せる。
- 手順画面の右パネルは、手順画面専用（state 1/5だけのmask）の部品を`SkillSyncInspectorScroll`の内容rectへ移し、パネル全体を1枚としてホイールでスクロールする。内容rectはInspectorSlideと同じ大きさ・座標なので既存の配置計算はそのまま使える。切り取りはパネル範囲だけのrectにした`RectMask2D`で行う（`padding`はCanvasの単位で効くため使わない）。手順画面ではこの入れ物をInspectorSlideの最前面へ移す（状態切替時の`SetAsLastSibling`が中の部品にしか効かず、ほかの部品の下に隠れて真っ白になったため）。条件一覧は全件を表示し、一覧単独ではスクロールしない。`Place`の座標基準は内容rect（手順画面の部品）かInspectorSlide（動作確認の部品）。
- 動作確認画面の右パネルは`SkillSyncConditionEditorView.LayoutTrial`が、表示中の要素だけを上から詰めて並べる。デザイン原本の座標からの差分で動かす。原本座標を直接いじったり、要素ごとに固定座標を足したりしない。
- 教材ごとの「続き」（配置／手順、選んでいた手順と条件、左タブ、視点）は`SkillSyncViewMemory`がPlayerPrefsに教材pathのhashで保存する。教材fileには入れない。controllerは0.25秒ごとの更新で、開いている教材のpathが変わったことを検知し、保存してから復元する。初回保存やリネームでは何も復元しない。
- ボタンやキーによる視点変更は、`EditorCameraController.Transition`で0.3秒補間する。navigation入力があればその場で止まる。新しい視点操作も`Transition`か`BeginTransition`を通す。
- 固定UIの数値欄は`SkillSyncConditionEditing.TryParseNumber`で解釈する（全角・単位・桁区切りを許容）。IMEの全角入力を黙って捨てるため、`TMP_InputField`の数値`contentType`は使わない。
- runtime生成の中央モーダル・メニューは`EditWorkspace.GetOpenModalRoot`へ登録しないと3D編集とshortcutを遮断できない。
- ヘッダー右側のボタン列（書き出し／教材を開く／ヘルプ／保存／新規。通知履歴と要修正チップはcontrolとして残し非表示）は`SkillSyncDesignView.EnsureProjectFileControls`が右から幅を測って並べる。ヘッダーへ要素を足すときはここに組み込む。
- 配置した部品の一覧は3D画面の下ではなく、配置画面の左パネルのタブ（`SkillSyncLeftTabs`：「部品を追加」／「配置した部品 n」）にある。行は`SkillSyncDesignRow.compact`の狭い行。下部の帯は`SkillSyncVerticalSplit.Collapse`で3D画面に渡し（下端はステータスバー）、動作確認（state 2/4）だけ学習者パネルのため元の高さに戻る。手順画面には部品一覧を出さない。左パネルのタブは表示マスクで配置専用の要素だけを切り替えるので、手順画面の要素は触らない。
- 操作不能のボタン・入力欄は`SkillSyncDisabledLook`で薄く表示し、`SkillSyncHoverTip`で理由を出す。用語の統一は`SkillSyncTerms`、記号ボタンの説明は`SkillSyncButtonTips`。
- Undo/Redoは`CommandStack.UndoDescription`/`RedoDescription`と`HistoryApplied`で日本語の説明を通知する。新しいcommandは`IDescribedEditorCommand`か`ICommandSubject`で説明を持たせる（無ければ「編集」）。

### シナリオ

- `SkillSyncTrialSession`: PlacedObjectや保存対象のscriptを持たない表示専用コピーで条件を試行する。`MoveTool`のpreview対象としてギズモ操作し、編集選択・Undo履歴を変えず通常のカメラ操作を許可する。再試行ではコピーの位置・回転・scaleを戻し、終了時に原本の描画と編集toolの有効状態を復元する。
- `Core/CurriculumModel.cs`: 編集モデル。Start/End/Step/ConditionとStepFlow/ConditionBind、Step詳細、拡張可能なCondition parameterを明示するschema version 5。Condition種別定義と既定parameterは`ConditionTypeCatalog`へ集約する。
- `SkillSyncConditionMotion`: 完了条件ごとの理想の動き（移動・回転・保持・非表示）を、その時点の部品の位置から計画する。動作確認の`SkillSyncTrialAutoplay`は時間をかけて試行コピーへ再生し、手順画面の`SkillSyncStepPose`は一度に当てる（同じ計画なので結果が一致する）。向きはカメラに依存させない：「引く」はモデル（車）の外側へ（丸い部品は軸方向）、「押す」は内側へ押してそのまま残す、「回す」は外側（学習者側）から見た向き。「回す」は同じ手順の「近づける」相手（レンチ→ナット）があればその部品の軸と中心で回す。軸は部品自身の向きで2辺がほぼ等しい残りの辺。同じ手順で「回す」工具を部品へ「近づける」ときは、工具の形（頂点から：最長辺＝柄、断面が太い端＝頭、頭から横に出た側＝ソケットと回す軸）を推定し、ソケットを部品の軸に合わせて中心にはめ、柄を上へ向ける。頂点を読めないmeshは推定しない。開始時に底が地面以上だった部品は地面より下に行かせない。
- 動作確認と手順画面の距離（`SkillSyncConditionMotion.JudgeDistance`）と「近づける」の動きは、部品の原点（`Anchor`：レンチの口、ジャッキの足元、設置位置の床の中心）どうしで測り、近づけるときは原点どうしをぴったり重ねる（近くにあっても必ず合わせる）。原点が形から離れた部品（車モデルのナットは車の原点を持つ）だけは形の中心を使う。工具を部品へ近づける条件は工具の先端（原点が口ならその原点）で、床に置いた部品どうしは高さを無視した水平距離で測る。試行は`IScenarioDistanceSource`で評価器へ渡す。
- `SkillSyncTrialAutoplay`: 動作確認中に、各条件の計画（`SkillSyncConditionMotion`）を表示専用コピーへ順に再生する。「引く」は「引き抜く」オプションありなら大きく引いてから非表示にし（「やり直す」で戻り、次の手順以降は非表示のまま）、なしなら少し引いてその位置に残す。教材data・選択・Undoには触れない。選択中のコピーが再生以外で動いたら、その手順は手動に切り替わる。controllerの`Update`から`Tick`し、`true`が返ったら`AdvanceTrial`を呼ぶ。
- `CurriculumGraphService`: node/edge操作、接続制約、欠損参照を保持した検証、分岐・合流を含むStep経路の検証と表示順生成、export model変換。UI非依存の中心サービス。
- `ScenarioGraphUI`: nodeの配置・接続操作、status表示、保存処理を統括する。4種のnode生成と再構築時の破棄は`ScenarioNodeViewFactory`、旧Prefabの不足template補完は`ScenarioNodeTemplateFactory`へ委譲し、位置・展開状態と編集操作のcallbackはUI側で保持する。検証結果を各nodeの文字badgeと枠へ常時反映し、`ScenarioValidationPanel`の前後navigationから問題nodeへfocusする。検証済みgraphは`ScenarioPreviewPanel`で成功を模擬し、接続に沿って進路を選んで確認できる。
- `ScenarioGraphSelection`はgraph UIの複数選択・集合移動・端揃えを扱い、`CurriculumGraphClipboard`はservice経由で選択ノードと内部接続をsnapshot複製する。Stepの埋込条件も含め、新node IDを発行する。
- `ScenarioGraphViewport`: GraphContentと操作buttonの補完、minimapの生成・更新を担当する。node参照はUI側の`ScenarioNodeViewBinding`を共有し、nodeの配置位置やUndoは所有しない。マウス入力とpan/zoomの制限は`NodeAreaPanZoomController`が担当する。
- `StepNodeUI` / `ConditionNodeUI` / `ConditionRowUI` / `TerminalNodeUI`: node単位の表示と編集。Step/Conditionの再同期はgraph/command/placement eventで行い、定期pollingしない。
- `ObjectDetailPanel`: 選択中 `PlacedObject` の名前/説明と、詳細パネルの開閉を担当する。参照しているCondition nodeの探索はGraphChangedでdirty化して表示時に再描画する。差分判定、互換UI生成、編集後のgraph再同期は`ObjectConditionReferencePresenter`へ委譲する。
- `Core/ScenarioExportModel.cs`: JSON出力用のversion 6モデル。編集用graphをそのまま保存せず、Step詳細、Condition parameter、接続先IDを含む `requiredActions` へ変換する。実行順は配列順ではなく接続先IDが正本。配置ルート内の`parts`で部品IDと編集状態を渡す。
- `Core/EditorProjectModel.cs` / `EditorProjectService`: 配置Transform・表示情報・lock/hidden状態と`Curriculum`を一体で保存する。読込時は配置IDの欠損・重複を一意IDへ修復し、typeId解決を検証してから現在内容を完全置換する。編集eventと選択中objectの差分からdirtyを判定する。定期autosaveは保存済み・未保存を問わず`Projects/Recovery`の復旧dataだけへ書き、教材fileは明示保存（保存ボタン/Cmd+S・書き出し前の保存）でのみ変わる。一度も保存していない教材の初回保存と、別教材との同名は`EditorProjectSaveFlow`が名前入力と置き換え確認を必須にする。名前欄の変更は同じfileのリネーム。
- `EditorProjectStore`: `persistentDataPath/Projects` の `.skillsync.json` をtemp file + backupで保存し、schema migration、保存済み一覧、`Projects/Recovery`の復旧dataを提供する。
- 教材ライブラリは`Projects/Templates`へ保存済み教材を複製してテンプレート化し、使用時は`Projects`へ別コピーを作る。削除は`Projects/Trash/Projects`または`Trash/Templates`への移動で、復元時は元の分類へ戻す。同名は番号で回避する。現在開いている教材は削除せず、同じ教材名での手動保存はファイル名を再生成せず現在の保存先を使う。教材間の素材ライブラリは共用する。

### Import / Export

- `SelectedMaterialDiagnostics`は選択部分木の欠損slot・shader・素材参照をmain threadで採取し、`MaterialFileSearch`が指定フォルダー配下をworkerで検索する。`FbxTextureReferences`はbinary FBXのMaterial/Texture/Video/Connectionsと材質Properties70・既定templateを読み、元画像参照と材質定数を復元する。Blender Creatorの場合だけReflectionFactorをMetallic、sqrt(Shininess)/10をSmoothnessへ変換する。`FbxMaterialRepair`はEditorで画像をAssetsへ複製し、URP材質とModelImporterの外部material remapを保存する。選択部品のmodelRoot全体と同一typeIdの配置済みモデルにも反映する。再import前後はmeshのlocal file IDで参照を再解決し、readableなmeshでColliderを再構築する（編集固定状態は維持）。元の画像参照が無い材質は推測で割り当てない。同名候補が複数なら未復元として報告する。`MaterialSearchPanel`は復元ボタンのみを表示し、毎回フォルダー選択を必須にする。完了・失敗はroot Canvasの`TopCenterNotification`で一時表示する。モデル参照は選択meshのassetを優先し、`ModelAssetPath`で絶対パスをAssets相対・forward slashへ変換してからImporterを取得する。追加モデルの`originalSourcePath`はローカル検索の手がかりとしてlibrary manifestにだけ保存し、教材exportへ含めない。
- `RuntimeModelLoader`: glTFastによる `.glb/.gltf` 読込。取込は取消tokenと段階表示を持ち、参照素材込み256 MB・JSON 16 MB上限を読込前に検証する。失敗時は途中生成物とglTF資源を解放し、成功時はカタログ原型が資源を所有する。Playerのfile dialogはWindowsではWin32 API、macOSではStandard Additionsの`choose file`を使う。
- `CatalogUI` のEditor限定経路: `.fbx` を `Assets/ImportedFbx/` へコピー/Importし、Prefabとして登録。
- `RuntimeExportPathUtility`: 配布先はEditorではproject直下の`Exports`、PlayerではDocumentsの`SkillSync/Exports`（Documentsが取得できない場合はpersistentDataPath配下）。編集projectと素材ライブラリは引き続きpersistentDataPathへ保存する。
- `PlacementExportService`: Scene上の `PlacedObject` を共通の配布先へplacement JSONとして出力。
- `TeachingMaterialExportService`: 新旧UIの教材書き出しを共通化し、毎回`<教材名>-yyyyMMdd-HHmm`（教材名なしの旧経路は`XR教材データ-yyyyMMddHHmmss`）の新規フォルダー内へ同名のJSON・ZIPと素材を出力する。同秒の衝突は`-2`以降で回避し、既存のまとまりを上書きしない。ZIPにはJSON・GLB/glTF素材・EditorのPrefabパッケージを含む。Editorでは使用typeIdだけのPrefab/FBXとAssets内の依存素材を`.unitypackage`へまとめ、JSONの`prefabPackage`と各modelの`prefabAssetPath`でXR側へ登録対応を渡す。Packages内の依存はXR project側で用意する。

### UI生成・適用

- `DesignTokens`: 色、文字、間隔、解像度、Panel制約の実装値。`UiScaleController`が基準解像度へ表示倍率を適用し、本文の実効縮小は1倍で下限を設ける。`UiWorkspacePanels`が一覧/詳細/手順の折畳みとF9/F8/F10を提供し、1366px未満では未操作の一覧を畳む。
- `DesignTokenApplier` / `UiRoundedTheme`: 既存Hierarchyへの見た目補正。
- `BuildUiPrefabs.Build()`: codeから `UIRoot.prefab` 全体を生成して保存。
- `ApplyUiPrefab.Apply()`: enabled build scenesと `EditorMain.unity` を開き、UIRoot追加、Catalog参照、Panel端を更新して保存。
- `AutomationEntry`: `ApplyUiEdits`、`MigrateScenarioData`、`ValidateProject` の `-executeMethod` 向け入口。CodexはGUIを使わずUnity CLIから実行する。

## データフロー

### オブジェクト配置

1. `CatalogUI` がregistryまたはruntime imported entryからカードを生成。
2. Card clickが `PlacementController.EnterPlacement(typeId)` を呼ぶ。
3. `EditInput` のクリック座標を `EditWorkspace.TryScreenToGround()` が `y=0` 平面へ変換。
4. `PlacementController` がgrid snapしたXZ座標を`PlaceObjectCommand`へ渡し、生成後に`PlacedObjectGrounding`がrenderer bounds下端を`y=0`へ合わせる。
5. `PlacedObject` のID/Colliderを保証し、Selectionと `ObjectPlaced` eventを更新。

### 編集プロジェクト保存・読込

1. `EditorProjectService` が配置objectと`Curriculum`を編集用modelへ取り込む。
2. `EditorProjectStore` がschema version 6として`persistentDataPath/Projects`へ保存する。旧形式の部品情報がない配置はルートのみとして読み込む。
3. 読込時はmigration、配置ID修復、登録済みtypeId検証を先に行い、成功後に既存の配置とgraphを完全置換してUndo履歴をclearする。
4. 未保存変更はUIへ表示し（未保存／未保存の変更あり／保存済み）、一定間隔で`Projects/Recovery`へ復旧dataを保存する。次回起動時は起動画面と「教材を開く」の注意帯から復旧して開く／破棄を選べる。

### 配布用シナリオ出力

1. `ScenarioGraphUI` が `CurriculumGraphService` を通じてnode/edgeを変更。
2. ServiceがStart/End数、分岐・合流を含むStepFlow、Condition数/参照等を検証する。欠損参照は自動変更せず、エラーとしてUIへ返す。
3. `BuildScenarioExport()` がStep順の `requiredActions` と配置objectsを生成。
4. UIから`TeachingMaterialExportService`へ渡し、日時名の新規フォルダーへJSON・XR配布用ZIP・素材をまとめて保存。`RuntimeExportPathUtility`は空の一時フォルダーをmoveして保存名を確保し、同時処理でも過去の出力を再利用しない。

## 境界と依存方向

- Core modelはUnity serialization用のplain classだが、UI classへ依存しない。
- Graphの規則は `CurriculumGraphService` に集約し、node UIはservice経由で変更する。
- 条件の新規選択肢と旧形式の互換判定は `ConditionTypeCatalog.Definitions` / `Find` で区別する。操作条件の実行側入力契約は `IScenarioInteractionStateSource`、詳細は `.ai/SCENARIO_SPEC.md`。
- 条件候補の検索・ホバーは `ObjectDropdownBrowser` → `ObjectCandidatePreview`。深度なしのMeshマスクから輪郭だけをUIへ重ね、編集選択・元素材・保存データには触れない。Resourcesの専用Shaderへカメラ描画開始時のview/projectionと各Rendererの現在のlocalToWorldを合成して渡し、SRPの暗黙の描画行列に依存しない。`ObjectScreenPicker`は対象欄の既存変更リスナーへIDを渡し、完了フレームも通常の配置・変形入力を抑止する。
- 追加モデルの条件候補はルート・中間親も既存の`PlacedObject.id`で参照し、`ImportedModelParts.Label`が「グループ全体」を明示する。固定UIの候補も共通ラベルと輪郭表示を使う。画面からの条件指定も配置選択と同じく、初回にルート、以後はクリックごとに1階層ずつ内側を返す（同じモデル内の別の部品は、共通の親の1つ下から）。平坦な編集用グループIDをシナリオの対象IDに変換することはしない。
- 通常選択は `SelectionHighlightSet` から同じ形状描画を青色で利用する。対象ごとにマスクを作り輪郭を合成するため、選択対象同士の包含でも内側を見失わない。全選択で2枚のRenderTextureを共有する。`SelectionOutline`は拡縮の角位置計算・操作ハンドルを担当し、矩形の選択枠は描かない。
- Catalog metadataは `PrefabRegistry` とruntime card stateに分かれる。追加モデルは`ImportedModelStore`のライブラリへ保存し、再起動時に同じtypeIdで登録する。GLB/glTFの配布素材は`ScenarioModelBundle`が同梱し、モデルfolder名は取込時に設定した`displayName`を使う。保存先で禁止される文字は置換し、大文字小文字を無視した同名は`-2`以降で区別する。JSONの`models.uri`とZIP内のfolderも同じ名前にする。
- Editor-only AssetDatabase処理は `Assets/Editor/Automation/` または `#if UNITY_EDITOR` 内に閉じる。
- Prefab/Sceneのserialized参照と実行時の `Ensure*` 補完が併存する。

## 変更時の主要な影響範囲

| 変更 | 一緒に確認する箇所 |
|---|---|
| Catalog/UI hierarchy名 | `CatalogUI`、`BuildUiPrefabs`、`DesignTokenApplier`、`UIRoot.prefab` |
| 配置/入力/Camera | `EditInput`、`EditWorkspace`、`PlacementController`、`SelectionService`、`MoveTool`、`ViewportStatusStrip` |
| `PlacedObject` ID/metadata | Selection、Detail、Condition dropdown、graph validation、両export |
| Scenario node/edge | Core model、`CurriculumGraphService`、各NodeUI、`ScenarioGraphUI`、export model |
| デザイントークン | `DesignTokens`、applier、builder、runtime補完 |
| TMP/font | `TmpFontInitializer`、TMP Settings、Fallback asset、全UI text/input/dropdown |
| UI Prefab更新 | builderとruntime補完の両経路、scene apply、ユーザーのUnity検証 |

`CatalogUI.cs`、`BuildUiPrefabs.cs`、`ScenarioGraphUI.cs`、`MoveTool.cs` は特に大きなhotspotです。局所変更でも、正本Prefab経路とruntime互換経路の両方を確認します。
