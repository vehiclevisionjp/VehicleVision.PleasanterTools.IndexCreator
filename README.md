# VehicleVision.PleasanterTools.IndexCreator

Pleasanter のサイト構成から必要なインデックスを計画・作成・更新する .NET 10 コンソールアプリです。SQL Server・PostgreSQL・MySQL に対応し、CodeDefiner と同じように本体の設定を読んで実行します。コンソール出力は英語固定です。

## マニュアル

導入・設定・使い方・バージョンごとの対応は、
[IndexCreator の公開マニュアル](https://pleasanter.docs.vehiclevision.jp/tools/index-creator-overview)をご覧ください。

## 配置する

配布版は [v0.8.0](https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.IndexCreator/releases/tag/v0.8.0) です。Release の Assets から ZIP と SHA256 を取得してください。ZIP は OS・アーキテクチャ共通です。

.NET Runtime 10 を用意し、配布 ZIP の `IndexCreator` フォルダを `Implem.Pleasanter`・`Implem.CodeDefiner` と同じ階層へ置きます。

```text
pleasanter/
├── Implem.Pleasanter/
├── Implem.CodeDefiner/
└── IndexCreator/
    └── VehicleVision.PleasanterTools.IndexCreator.dll
```

接続設定は本体の `App_Data/Parameters/Rds.json` を使います。追加索引を適用する前に **`DisableIndexChangeDetection` を `true`** にしてください。配置・接続・Runtime の詳細は [導入手順](_documents/導入手順.md) を参照してください。

## dotnet tool として導入する（準備中）

nuget.org から dotnet tool として入れる配布も準備しています。**公開前のため、現時点では取得できません。** 公開後は、.NET SDK 10 があれば次で導入できます（ZIP 配布と同じ機能です）。

```powershell
dotnet tool install -g VehicleVision.PleasanterTools.IndexCreator
index-creator plan
```

パッケージはフレームワーク依存で、実行には .NET Runtime 10 が必要です。SQL Server 向けの Windows ネイティブライブラリ（Microsoft.Data.SqlClient.SNI.runtime）が含まれ、その条件は [ライセンスについて](https://github.com/vehiclevisionjp/VehicleVision.PleasanterTools.IndexCreator/blob/master/LICENSING.md) の例外の節に従います。

## 使う

`IndexCreator` フォルダで計画を確認し、適用します。

```powershell
dotnet VehicleVision.PleasanterTools.IndexCreator.dll plan
dotnet VehicleVision.PleasanterTools.IndexCreator.dll _rds
```

`_rds` は `apply` の別名で、計画表示後に `yes` の入力を求めます。CodeDefiner と同じ `/p` で本体フォルダを指定し、`/y` で入力を省略できます。

```powershell
dotnet VehicleVision.PleasanterTools.IndexCreator.dll _rds /p "C:\web\pleasanter\Implem.Pleasanter" /y
```

### 引数の書式とシェル補完

オプションはこれまでの `/名前 値` のほか `--名前`・`-名前` でも指定でき、値は `名前 値`・`名前=値`・`名前:値` のいずれでも渡せます。版は `--version` で確認できます。
大文字小文字は区別しません（値は区別する場合があります）。`--help`・`-h`・`-?`・`/?` と `help <操作>` でヘルプを表示します。
`--json` を付けると、結果を JSON で stdout に出します。警告・エラー・確認の質問は stderr に出ます。

環境変数の名前は `INDEX_CREATOR_DBMS`・`INDEX_CREATOR_CONNECTION_STRING`・`INDEX_CREATOR_SCHEMA` です。
**以前の版の `INDEXCREATOR_*` は読みません。** 終了コードと出力先も変わっているため、更新する場合は [運用手順の移行の節](_documents/運用手順.md#cli-の破壊的変更移行) を確認してください。

シェル補完のスクリプトは `completion` で出力します。

```sh
# bash（zsh は zsh、PowerShell は powershell を指定）
source <(index-creator completion bash)
```

```powershell
index-creator completion powershell | Out-String | Invoke-Expression
```

## サイト構成を変えたら

再実行で不足分を補います。不要な管理索引も整理する場合は、計画を確認してから `/prune` を付けます。

```powershell
dotnet VehicleVision.PleasanterTools.IndexCreator.dll plan /prune
dotnet VehicleVision.PleasanterTools.IndexCreator.dll _rds /prune /y
```

管理名は `IX_vvplic_{ReferenceType}_{SiteId}_{用途}_{定義ハッシュ16桁}`。同じ物理索引を複数サイトが使う場合は共有します。標準索引・他ツールの索引・列・テーブルは削除しません。新規作成と確認が成功してから古い管理索引を整理します。CodeDefiner がテーブルを作り直した後も `_rds /y` を再実行してください。

## サイト一覧の SQL View

表示列の順序と項目名を反映した View も作成できます。名前は `View_vvplic_{ReferenceType}_{SiteId}_{SiteName}` です。

```powershell
dotnet VehicleVision.PleasanterTools.IndexCreator.dll views
dotnet VehicleVision.PleasanterTools.IndexCreator.dll _views /y
```

対応範囲と変更時の扱いは [サイト View ガイド](_documents/サイトViewガイド.md) を参照してください。

固定選択肢のマスタ View も `choice-lists` / `_choice-lists` で生成できます。選択肢の編集は再実行しなくても View に反映されます。[選択肢 View ガイド](_documents/選択肢Viewガイド.md) を参照してください。

特定のフォルダ配下やサイトは `/exclude-tree` / `/exclude-site` で View の対象から外せます。

## 稼働中の環境で実行する

索引はオンラインで作成し、ロック待ちは `/lock-timeout`（既定5秒）で打ち切って再試行します。業務を止めずに実行できるよう設計しています。オンライン作成に対応しない SQL Server のエディションでは停止するので、保守時間帯に `/offline` を付けて実行してください。詳しくは [利用ガイド](_documents/利用ガイド.md#稼働中の環境で実行する) を参照してください。

## 実行計画を調べる

SQL Server 2022 以降と Azure SQL では、`query-store` で行目標を含む負荷の高い照会を確認できます。確認方法は [Query Store 診断ガイド](_documents/QueryStore診断ガイド.md) を参照してください。

## 現在の対応範囲

Results・Issues・Wikis の保存ビューの通常のフィルタ・関数を伴わない並べ替え、リンク項目、サマリを解析します。式索引などの未対応条件とキーサイズの制約は [利用ガイド](_documents/利用ガイド.md) を参照してください。

レコード ID だけで探す参照・結合には、表単位の ID 索引候補も生成します。この候補はサイトの件数閾値によらず、既存の先頭 ID 索引があれば `Keep` になります。主キーや一意制約の復旧は行いません。

## 資料

- [導入手順](_documents/導入手順.md): Runtime・配置・接続設定
- [利用ガイド](_documents/利用ガイド.md): コマンド・オプション・対応範囲
- [生成ルール](_documents/生成ルール.md): 名前・ハッシュ・列の生成方法
- [運用手順](_documents/運用手順.md): サイト変更・CodeDefiner 後・失敗時の対応
- [App Service 配置](_documents/AppService導入手順.md): 既存 App Service での実行
- [開発者向けガイド](_documents/開発ガイド.md): ソースの変更・検証
- [資料の案内](_documents/README.md): 利用者と開発者それぞれの入口

## ライセンス

著作権者: 株式会社ピー・エム・シー ITソリューション事業部。

**デュアルライセンス**で提供します。詳細は [ライセンスについて](LICENSING.md) を参照してください。

| | ライセンス | 想定する利用 |
| --- | --- | --- |
| A | [GNU AGPL v3 以降](LICENSE) | オープンソースとして利用・改変・再配布する場合 |
| B | [株式会社ピー・エム・シー ITソリューション事業部の商用ライセンス](LICENSE-COMMERCIAL.md) | AGPL の義務を負わずに利用したい場合（個別契約） |

依存の条件は [NOTICE](NOTICE) と [第三者ライセンス](ThirdPartyNotices.txt) を参照してください。

貢献を取り込む前に [CLA](CLA.md) への署名が必要です。
手続きは [貢献のしかた](CONTRIBUTING.md)、現在の提供条件は [ライセンスについて](LICENSING.md) を参照してください。
