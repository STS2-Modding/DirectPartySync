# Direct Party Sync

Slay the Spire 2 のマルチプレイで、参加者の MOD 構成をホストに合わせる MOD です。ホストが共有する MOD を選ぶと、参加者はロビーに入る前に差分を確認して取得・導入し、ゲームを再起動して参加します。設定の同期、ゲーム性を変える MOD の必須化、版が合わない相手への案内も行います。

> **Direct Party Sync is a Slay the Spire 2 mod that syncs the host's mod set to everyone joining a Steam lobby.** The in-game text is available in Japanese and English. Unofficial; not affiliated with Mega Crit.

## 動作環境

- Windows 版 Slay the Spire 2(動作を確認したゲームの版は Release の説明に記載します。ほかの版では保証しません)
- Steam のロビーを使うマルチプレイ(2〜4 人)
- 全員が Direct Party Sync を入れている必要があります。入れていない相手は、同期の案内を受けられません。

## 導入

1. [Releases](https://github.com/STS2-Modding/DirectPartySync/releases) から ZIP を取得します。
2. ZIP の中の `DirectPartySync` フォルダーを、ゲームの `mods` フォルダーへ置きます。
3. ゲームを起動します。同期の途中で落ちるなどして MOD の構成が戻らなくなったときは、ZIP 内の `tools\dps-restore` で元の構成へ戻せます。ゲームが起動しなくなったときは、`tools\safe-mode\SafeMode.cmd` で MOD の読み込み全体を止められます(MOD・設定・購読は消えません。`SafeMode.cmd -Restore` で戻します)。

プラグイン(ModConfig・RitsuLib・BaseLib などの設定の同期、SkinChanger・Voice の共有、RelicRewardChoice など)は別リポジトリの [DirectPartySync-Plugins](https://github.com/STS2-Modding/DirectPartySync-Plugins) で配布しています。ホストが共有に含めると、参加者側へも同期の際に配られます。

## 使い方

1. ホストは **同期付きホストの準備** を開き、共有する MOD を選びます。ゲーム性を変える MOD とその依存先は「必須」で、外せません(「必須も外せる」を選ぶと、ホストだけが使う設定にできます)。スキン・カード画像・ボイス・効果音は初期状態で共有され、UI 改善や個人用ツールは共有されません。選択は保存されます。初回は再配布の注意事項が出ます。
2. ホストは通常どおり Steam ロビーを開き、ゲーム標準の招待または **Steam フレンドを招待** を使います。
3. 参加者は、ホスト・差分・取得と展開の容量を確認して取得します。信頼登録のないホストには、初回に警告が出ます。
4. 転送後に自動で再起動します。起動後に、共有情報と実際の読み込み順・ファイル・アセンブリ・対応する設定を照合してから参加します。

ファイル転送は、ゲーム本体の通信とは別の、同期専用の Steam P2P 接続で行います。送信者とロビーの一致、サイズ、ハッシュ、パスの安全性を検査します。

## 版が違う相手と、更新の通知

- ロビーには、識別・通信方式の版・製品の版を別々に載せています。通信方式の版が違う相手に参加しようとすると、ゲーム標準の参加に落とさず、どちらが更新するかを案内して止まります。
- メインメニューで、GitHub の最新リリースを確認し、新しい版があれば知らせます。**自動で更新はしません**。リリースページを開くだけです。確認に失敗しても何も出さず、プレイを妨げません。
- 確認先は、ゲーム本体のフォルダーの `DirectPartySyncData\update-source.json` で変えられます。
  ```json
  { "enabled": true, "repository": "owner/name" }
  ```
  `enabled` を `false` にすると通知しません。ホストは github.com 固定です。

## 対応 MOD

次の MOD とは、[プラグイン](https://github.com/STS2-Modding/DirectPartySync-Plugins)を入れると連携します。いずれも各 MOD の作者とは無関係で、その MOD のコードは含みません。

| MOD | 連携の内容 |
|---|---|
| SkinChanger | スキンと見た目の共有、外観画面への追加 |
| VoiceModFramework | ボイスパックの共有 |
| CrossVersionCompat (CVC) | 補正対象をホストに合わせる |
| ModConfig / RitsuLib / BaseLib | それらが持つ他 MOD の設定の同期。RitsuLib は診断と信頼済みホストを設定画面にも出す |
| RelicRewardChoice | ホストが決める設定の指定(同期の修正パッチは [RelicChoiceSyncFix](https://github.com/STS2-Modding/RelicChoiceSyncFix)) |
| Better Mod Menu | プラグインは不要です。個人用ツールとして扱い、共有しません。同期の適用中に切り替えると、次回の起動で元の構成へ戻すかを案内します |

## MOD 情報レジストリ

MOD の分類(ゲーム性を変える MOD、ライブラリ、個人用ツールなど)と、組み合わせごとのおすすめパッチ・プラグインは、[STS2-ModRegistry](https://github.com/STS2-Modding/STS2-ModRegistry) の `registry.json` から読みます。載っていない MOD は、これまでどおりファイルの内容から自動で分類します。

- データは DLL に同梱した写し、前回取得した写し(`DirectPartySyncData\registry-cache.json`)、メインメニューでの取得(GitHub Pages、8 秒・1 MiB まで)の順に、新しいものを使います。オフラインや取得の失敗、壊れたデータは黙って無視し、最後に使えたデータのままにします。プレイヤーの情報は送りません。
- **パッチ・プラグインのお知らせ**: 導入済みの互換パッチやプラグインについて、次のように知らせます。ゲームの版、対象 MOD の導入版、プラグイン API に合わない版は、最新でも勧めません。

  | 状態 | 表示 |
  |---|---|
  | 勧められているものが未導入 | 導入のおすすめ |
  | 環境に合う新しい版がある | 更新のお知らせ |
  | 導入中の版が合わない | 互換性の警告 |
  | 対象 MOD 側で修正され、パッチが不要 | 無効または削除できる、という案内 |
  | 環境に合う最新の版を使っている | 何も出さない |

  メインメニューに、変化があったときだけ一度まとめて出ます(名前、導入中の版、推奨の版、理由、配布ページを開くボタン)。ホストの共有画面にも同じ内容が出ます。「確認した」で閉じた同じお知らせは、対象・推奨の版・種類が変わるまで出しません。「無視する」は、共有画面を含めて隠します(`registry-ignore.json`)。自動の更新や削除はせず、配布ページを開くだけです。お知らせを理由に、参加を断ることもありません。
- **MOD の照合**: MOD は、マニフェストの `id` か、購読元の Steam ワークショップのアイテム(`workshop/content/<ゲーム>/<アイテム ID>` のフォルダー名)で、レジストリの項目と結び付きます。1 つのアイテムに複数の MOD が入っているときは、項目に書かれた各 MOD の `id` で見分けます。分類の確かさ(確認済み / 推定 / 未確認)と、Manifest ID の確かさは別々に持ち、確認済みの項目だけが、分類・共有の既定・読み込み順に効きます。推定の分類は、ほかに手がかりのない MOD を一覧で仮に分けるだけで、既定でオフのままです。同期の必須にはなりません。登録どうしが食い違うとき(同じ MOD について、最も確かな項目の分類が一致しない、アイテムの項目が別の MOD を挙げている、など)は、登録の順番では決めず、その MOD にはレジストリの答えを使いません。診断に「レジストリで要確認の MOD」として出ます。
- ゲーム性を変える MOD の必須扱いや依存、参加の可否は、レジストリでは変わりません。レジストリが参加を断ることはありません。
- 取得先は `DirectPartySyncData\registry-source.json` で変えられます。`https` の `github.io` か `raw.githubusercontent.com` だけが使え、それ以外は既定に戻ります。`enabled` を `false` にすると取得しません。
  ```json
  { "enabled": true, "url": "https://sts2-modding.github.io/STS2-ModRegistry/registry.json" }
  ```

## 対応言語

画面の文言は日本語(`ja`)と英語(`en`)に対応しています。ゲームの言語に合わせて切り替わり、対応していない言語では日本語を表示します。文言は `lang/<言語>.json` にあり、DLL に埋め込まれています。

## 診断

MOD の診断(RitsuLib の設定画面、なければ MOD 画面のボタン)で、依存の不足と循環、ID の重複、依存順の提案、競合の候補、実際の読み込み順を確認できます。競合の候補は PCK の一覧と DLL の参照から調べたもので、確定した競合ではありません。ほかの MOD 管理ツールが読み込み中のときは何も書き換えません。

## 既知の制約

- 動作確認は同一 PC の 2 アカウントおよび隔離環境の 2〜4 人構成です。Steam 実機での多人数の確認は限られています。
- 共有の対象は MOD のファイルと、対応するプラグインのある設定です。プラグインのない MOD の設定は同期されません。
- Better Mod Menu は同梱しません。使う場合は上流の MOD を別に入れてください。
- 同期の適用後は、ゲームを自動で再起動します。
- 同期を適用している間は、起動のたびに MOD の有効/無効を同期した構成へ揃えます。MOD 管理ツールやプロファイルの切り替えで構成が変わっていた場合は、実際の構成(有効/無効、読み込み順)を書き戻したときだけ、一度通知します。無効な重複エントリの整理など、読み込まれる内容が変わらない書き戻しは通知しません。変更がなければ通知せず、同期を解除した後は書き戻しません。同期前の環境へ戻すには、同期ウィンドウの「同期前に復元」を使ってください。
- ゲーム実行中に MOD を取得するため、[Mega Crit の MOD 規則](https://megacrit.com/sts2-mod-rules/) のとおり Steam Workshop では配布していません。

## ビルドとテスト

前提: .NET 9 SDK と、ゲームの導入先。ゲームのフォルダーは環境変数 `STS2_PATH`(または `-p:Sts2Path=...`)で指します。

**ビルドと構成の検査**

```powershell
powershell -File tools\package.ps1     # ビルド、層の依存方向の検査、dist の作成
```

**単体テスト**(このリポジトリだけで実行できます。実ゲームは起動しません)

```powershell
dotnet run -c Release --project tests/UnitTests
dotnet run -c Release --project tests/Wire        # 転送プロトコル(ループバック)
dotnet run -c Release --project tests/Smoke
dotnet run -c Release --project tests/Formats -- src/DirectPartySync.Mod/bin/Release/net9.0/DirectPartySync.dll
dotnet run -c Release --project tests/Recovery -- dist/dps-restore/dps-restore.dll
dotnet run -c Release --project tests/Catalog -- <mods> <workshop\\2868840> <出力.json>   # 導入済み MOD の分類
```

**結合テスト**(実ゲーム 2〜4 人、実 Steam)

このリポジトリには含みません。隔離実行の検査、ゲームに入れるテスト用 MOD、実 Steam の通信検査が対象で、Windows Sandbox と、ゲームを複数起動できる専用のテスト環境が必要です。

配布する DLL は `src/DirectPartySync.Mod` が全層のソースをまとめた 1 本です。

## プラグインを作る

Direct Party Sync のプラグインは、`DirectPartySync` に依存する通常の MOD です。公開 API は `DirectPartySync.Contracts` だけで、API の版(現在 0.2)は製品の版とは別に管理します。

### 作り方

1. MOD のマニフェストで `"dependencies": [{ "id": "DirectPartySync" }]` を宣言します。
2. `IPartyPlugin` を実装します。`Descriptor` に ID、版、対応する API の範囲(`ApiRange`)、対象 MOD(`ModRequirement`)を書きます。対象 MOD が読み込まれていないときは、プラグインの機能は動きません。
3. MOD の初期化から `PartySync.Register(plugin)` を呼びます。
4. `Configure(IPluginBuilder)` で、提供する機能(下の表)を `builder.Add(...)` で登録します。

### 提供できる機能

| 型 | 内容 |
| --- | --- |
| `ISettingsProvider` | 対象 MOD の設定を列挙・適用・復元する(設定の同期) |
| `SettingsDefinitions` | ホストが決める設定(必須かどうか)の定義 |
| `SettingsFiles` / `PreservedFiles` | 同期の取り消し時に元へ戻すファイル |
| `IModClassifier` | MOD を共有対象に分類する |
| `IPackageContributor` / `ISnapshotContributor` / `IDependencyContributor` | 共有する内容、スナップショット、依存関係への追加 |
| `IDiagnosticsContributor` | 診断への項目の追加 |
| `ISessionParticipant` | ロビーへの参加時に呼ばれる処理 |
| `IFeature` | 機能ごとの有効条件(ホストの状況から評価する) |
| `IAppearanceProvider`(`DirectPartySync.Contracts.Ui`) | 外観画面への項目の追加 |
| `ProvidesTools` | 診断などの画面を他の MOD が提供していることを示す |


具体例は [DirectPartySync-Plugins](https://github.com/STS2-Modding/DirectPartySync-Plugins) の各プラグインを参照してください。

### 設定の定義

同期する設定は、JSON の定義で宣言します(`SettingsDefinitions`)。定義はデータだけで、`ISettingsProvider` が列挙したキー以外は指せません。

```json
{
  "schema": 1,
  "modId": "ExampleMod",
  "versions": ">=1.4 <2.0",
  "settings": [
    { "key": "extraDraw", "type": "int", "policy": "HostEnforced", "apply": "BeforeRunStart",
      "min": 0, "max": 3, "required": true, "impact": "報酬の枚数が変わります" }
  ]
}
```

| 項目 | 内容 |
| --- | --- |
| `type` | `bool` / `int` / `number` / `text` |
| `policy` | `HostEnforced`(ホストの値に合わせる)、`HostRecommended`(推奨として表示)、`Personal`(各自の値)、`Excluded`(対象外、既定) |
| `apply` | `LobbyImmediate` / `BeforeRunStart`(既定) / `AfterRestart` / `AtRunStartByOwner` / `Advisory`。最初の 3 つだけを本体が適用します |
| `min` / `max` | 数値の `HostEnforced` では必須 |
| `choices` | 文字列の `HostEnforced` では必須(各 64 文字まで、64 件まで) |
| `required` | 既定は `true`。必須の設定を参加者が適用できないと、参加を止めます。`false` にすると止めません |
| `impact` | 画面に出す説明(200 文字まで) |

## ライセンス

MIT License(`LICENSE`)。Copyright (c) 2026 LoserCorgi。PCK 目録リーダーは [Sts2SkinManager](https://github.com/ing-gom/Sts2SkinManager)(MIT、Copyright (c) 2026 inggom)のコードを移植したもので、許諾文は `ThirdParty/Sts2SkinManager-LICENSE.txt`(配布 ZIP にも同梱)にあります。
