# 計測とトラブルシューティング

## エンコードの成功と失敗を集計する {#measure-accepted-and-rejected-updates}

[`ChannelLoopback.Start`](quickstart.md#run-a-round-trip) で `levels` を最初の等差列に戻し、メソッドの末尾に追加します。3 種類の入力で同じ `schema` と 160 B の上限を使います。

```csharp
var outlier = (float[])levels.Clone();
outlier[0] = 1.5f;
var stats = new ANDCAnalyzer(schema);
foreach (var sample in new[] { new float[64], levels, outlier })
{
    if (!source.TrySet(0, 42) || !source.TrySetArray(1, sample))
        throw new System.InvalidOperationException("Bad sample");
    stats.Measure(source, budget: 160);
}

Debug.Log($"Accepted {stats.Frames}, rejected {stats.Rejected}");
if (stats.Frames > 0)
{
    Debug.Log($"{stats.MeanPacketBytes:F2} B mean, {stats.MaxPacketBytes} B peak");
    Debug.Log($"Savings {stats.Savings:P2}, encode {stats.EncodeMicroseconds:F2} us");
    Debug.Log($"Field 1: peak {stats[1].PeakError}, violations {stats[1].Violations}");
}
```

出力は `Accepted 2, rejected 1` です。33 B と 93 B の平均は 63 B です。285 B は上限を超えるため平均に含まれません。

`Measure` は計測用にエンコードとデコードをもう一度行います。エンコードに失敗すると false を返し、`Rejected` を増やします。転送時間、次のフレームの待ち時間、シェーダーの実行時間は計測しません。ログは計測後に出力します。組み込みのアナライザーは既定の設定で新しいストリームを作ります。`PoseSearch` を比較する場合は、それぞれの設定でストリームを実行し、戻り値の長さと失敗回数を集計してください。

| 指標 | 読み方 |
| --- | --- |
| `Frames`、`Rejected` | エンコードの成功数と失敗数。失敗率 = 失敗数 /（成功数 + 失敗数）。 |
| `Savings` | 成功したフレームについて、1 − パケットの総バイト数 / 存在する元の値の総バイト数。負なら圧縮後のほうが大きくなっています。 |
| `MinSavings`、`MaxSavings` | 元データが空のフレームを除いた、フレームごとの削減率の最小値と最大値。平均値ではありません。 |
| `MinPacketBytes`、`MeanPacketBytes`、`MaxPacketBytes` | ヘッダーなどの付加情報と CRC を含み、共有モデル、スキーマ、転送層は含みません。 |
| `stats[i].Blocks(BlockMode.Neural)` | モデルを使った回数です。ほかの設定より効率がよかったことを示す値ではありません。 |
| `PeakError`、`MeanError`、`Violations` | フィールドの指標に基づく誤差です。違反数は値の不一致や上限を超えたサンプル数で、通信中の損失ではありません。 |

## 条件をそろえて比較する {#compare-two-encoders-fairly}

学習に使っていない同じ入力を、同じ許容誤差とバイト数の上限で再生します。デコーダーのターゲットを固定し、まずモデルなし、次にモデルありで計測します。設定ごとに新しいスキーマとフレームを使います。大きなフレームが除外されただけでも平均値は下がるため、サイズと一緒に失敗回数も報告してください。

上の例で `Savings` は `1 − (33 + 93) / (2 × 260) = 75.77%` です。新しいアナライザーで上限を 300 B にして再実行すると全件が通ります。`1 − 411 / 780 = 47.31%` に下がりますが、今度は三つとも復元できます。

## 想定と異なる結果が出たとき {#diagnose-unexpected-results}

`Violations` が 0 でも `Rejected` が増えるなら `schema.MaxPacketSize` で再実行します。拒否された入力は誤差ゼロではなく計測対象外です。

[症状別の対処](troubleshooting.md) · [計測結果との比較](benchmarks.md)
