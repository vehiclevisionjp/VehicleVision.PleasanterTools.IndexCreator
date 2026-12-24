# Query Store の実行計画診断

SQL Server 2022 以降と Azure SQL では、`query-store` で行目標を含む負荷の高い SELECT の計画を探せます。行目標は、少数の行を早く得ることを優先して検索計画を選ぶ最適化です。代表条件で実行計画を比較するための診断として使います。

```powershell
index-creator query-store /p "C:\web\pleasanter\Implem.Pleasanter"
index-creator query-store /p "C:\web\pleasanter\Implem.Pleasanter" /output review.sql
```

通常の接続設定を使用します。接続先で Query Store と統計カタログを参照できる権限が必要です。Query Store が読み取り専用でも保持済みの統計を診断できます。採取停止の期間は比較に含まれません。

直近24時間に開始した集計区間から、正常終了が3回以上で、1回当たり平均1,000ページ以上読んだ計画を集計します。実行回数で平均値を重み付けし、総論理読み取りの上位128計画を調べます。その中で行目標の推定値を持つ SELECT を、最大20件、クエリ ID ごとに提示します。既存の Query Store ヒントや強制プランがある照会は候補から除外します。出力するのはクエリ ID、クエリハッシュ、計画 ID と集計値です。

`/output` の SQL には、候補に対する試験用ヒントと切り戻しの例をコメントで出力します。Query Store の ID は接続先ごとの値です。診断した DB とクエリ・計画を照合し、代表的なパラメーターで返却行、順序、CPU 時間、論理読み取りを比較してから、必要な1件を手動で扱います。Query Store が書き込み可能なことと、現在のヒント・強制プランの状態も確認します。行目標を外すと遅くなる条件もあります。[Microsoft の Query Store ヒント](https://learn.microsoft.com/sql/relational-databases/performance/query-store-hints)

`query-store` の実行は診断だけを行います。索引の `plan`、`_rds`、`/prune` とは独立しています。

参照日 2026-12-23。対象統計の単位と集計区間を [Query Store の実行統計](https://learn.microsoft.com/sql/relational-databases/system-catalog-views/sys-query-store-runtime-stats-transact-sql) で確認しました。

## 総CPU時間で探す

`query-store /cpu` は、正常終了が3回以上のクエリを総CPU時間順に調べます。直近24時間に開始した区間を対象に、計画ごとの実行回数、論理読み取り、CPU時間をクエリ単位で合算します。CPU上位128件の代表計画を確認し、SELECTを最大20件表示します。既存ヒントまたは強制プランのあるクエリは候補から外します。

表示されるプランIDは、そのクエリで最もCPU時間を使った計画です。行目標と最適化探索の打ち切りは、その代表計画に記録された特徴です。出力にSQL本文、パラメーター、ヒント適用文は含まれません。`/output` を指定すると集計をコメントとして出力します。通常の `query-store` の行目標診断は従来どおりです。
