# 計測とトラブルシューティング

## エンコードの成功と失敗を集計する {#measure-accepted-and-rejected-updates}

[最初の例](quickstart.md)のスキーマを使います。ここでの `capture` は、同じスキーマで作成し、入力値を設定した `ANDCFrame` を順に列挙できるコレクションです。ライブストリームを計測する場合は、収録前にアナライザーを一つ作成し、更新のたびに入力フレームを再利用する前に `Measure` を呼び出します。

```csharp
var stats = new ANDCAnalyzer(schema);
foreach (var frame in capture)
    stats.Measure(frame, budget: 160);

Debug.Log($"Accepted {stats.Frames}, rejected {stats.Rejected}");
if (stats.Frames > 0)
{
    Debug.Log($"{stats.MeanPacketBytes:F2} B mean, {stats.MaxPacketBytes} B peak");
    Debug.Log($"Savings {stats.Savings:P2}, encode {stats.EncodeMicroseconds:F2} us");
    Debug.Log($"Field 1: peak {stats[1].PeakError}, violations {stats[1].Violations}");
}
```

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

例えば元の 260 B が 93 B になると、削減率は 64.23%（圧縮比 2.80:1）です。一方、33 B の定数パケットしか上限に収まらなければ、平均サイズは小さく見えても、肝心の変化している信号が届いていません。

## 想定と異なる結果が出たとき {#diagnose-unexpected-results}

[症状別の対処](troubleshooting.md) · [計測結果との比較](benchmarks.md)
