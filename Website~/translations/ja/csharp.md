# C# API

`using K13A.ANDC;` を追加してメソッド内で実行します。フィールド番号は 0 始まりです。ストリームと渡すフレームは同じスキーマインスタンスを使います。[送受信の例](streaming.md)

## ANDCField / ANDCProfile {#definition}

```csharp
var field = new ANDCField("dimmers", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    minimum = 0f, maximum = 1f, tolerance = 0.002f
};
var schema = new ANDCSchema(DecoderTarget.Portable, field);
```

- `ANDCField(string key, FieldType type, int capacity = 1)` は値型です。既定値は `Lossless`、`Component`、範囲 0～1、許容誤差 0.001、`absoluteFloor` 0、`bits` 12、`model` なしです。容量は型付き配列では要素数、テキストと生バイト列ではバイト数です。[方針と単位](schema.md)
- `ANDCProfile.CreateSchema()` はアセットから新しいスキーマを作ります。結果を再利用してください。未対応の組み合わせを調整したり不適合なモデルを外したりするため、生成後のフィールドを確認します。

## ANDCSchema {#schema}

`new ANDCSchema(params ANDCField[] fields)` の既定は `Cpu` です。変更する場合は先頭に対象を渡します。不正な定義は構築時に `ArgumentException` になることがあります。後で元のフィールドを変更してもスキーマは変わりません。

| メンバー | 意味 |
| --- | --- |
| `Count`, `this[i]`, `IndexOf(key)` | キーを事前に検索し、−1 なら添字に使いません。 |
| `Target`, `Fingerprint` | プロセス間では 64 ビットの識別値を比較し、同じストリーム内では同一オブジェクトを使います。 |
| `FieldOffset(i)`, `FieldCapacity(i)`, `RawCapacity` | パケットではなくフレーム内の位置と容量です。単位はバイトです。 |
| `MinPacketSize`, `MaxPacketSize` | バイト単位の下限と確保すべき容量です。実際の長さだけを送ります。 |

`Compact(target, maxCorrections, fields)` と `BoundedCompact(target, fields)` は固定構成用です。対応付けた回転には `ANDCVectorModel` を渡して `CompactPose(model, maxCorrections, thresholdDegrees, target)` または `BoundedPose(model, maxDegrees, target)` を使います。`IsCompact`、`IsBoundedCompact`、`MaxCorrections` で確認できます。[形式の違い](architecture.md#formats)

`FieldBits(i)` は上限に合わせて調整する前の精度であり、送信バイト数ではありません。回転をパックするには省略した成分の番号にさらに 2 ビット必要です。

## ANDCFrame {#frame}

| 呼び出し | 動作 |
| --- | --- |
| `Clear()`, `Remove(i)`, `Has(i)` | 全項目または 1 項目の存在フラグを消去、または確認します。空配列は存在します。 |
| `TrySet<T>(i, value)`, `TryGet<T>(i, out value)` | 定義に一致する unmanaged 単一値が必要です。数値変換はしません。 |
| `TrySetArray<T>`, `TryGetArray<T>` | `T[]` または `ReadOnlySpan<T>` からコピーします。読み取り結果を保持するなら変更や次のデコード前にコピーします。 |
| `TrySetBytes(i, bytes)`, `Bytes(i)` | シリアライズ済みの値を検証します。欠落と空は `Has` で区別します。 |
| `TrySetString` / `GetString`, `TrySetStrings` / `GetStrings` | UTF-8 です。null 文字列は空、null 配列は失敗です。読み取り時に割り当てが発生することがあります。 |

## ANDCStream {#stream}

以下はシグネチャです。短いエンコードのオーバーロードはバッファー全体を上限とします。

```text
bool TryEncode(ANDCFrame source, byte[] packet, out int written)
bool TryEncode(ANDCFrame source, byte[] packet, int offset, int budget, out int written)
bool TryDecode(byte[] packet, int length, ANDCFrame destination)
bool TryDecode(byte[] packet, int offset, int length, ANDCFrame destination)
```

位置と長さはバイト単位です。エンコード失敗時は false と長さ 0 を返すため、古いバッファーを送らないでください。デコード失敗時は直前のフレームを保持します。成功時は存在する項目だけでなくフレーム全体を置き換えます。誤差制限付きポーズの `Search` の既定値は `PoseSearch.Adaptive` です。

**Compact/2 の予測器（0.3.0）。** `BoundedCompact` または `BoundedPose` で作ったスキーマで `WithAlternatives(params ANDCVectorModel[] models)` を一度呼びます。新しいスキーマでは先頭のモデルが 0 番で、異なる候補が 1～3 個続きます。戻り値から両フレームとストリームを作成します。`0 <= i < schema.CandidateCount` の範囲で、送受信間の照合には番号ではなく `schema.Candidate(i).Fingerprint` を使います。[例と一致条件](models.md#model-selection)

- `SelectionInterval` の既定値は 1 で、毎回探索します。30 なら選んだモデルを次の最大 29 回のエンコード成功まで再利用します。バイト上限に収まらなければすぐに再探索します。
- `LastCandidate` は Compact のエンコードまたはデコード成功直後にだけ参照してください。初期値は −1 です。失敗しても新しい候補は示しません。
- `QuantizeCorrections` は先頭モデルの設定で初期化され、送信ストリームで変更すると全候補に適用されます。[数値の補正値を 8 ビットで格納](packets.md#numeric-corrections)する設定で、回転の精度は変わりません。先に受信側を更新してください。

## ANDCAnalyzer {#analyzer}

`Measure(frame, budget = 65535)` は往復処理を実行します。`Savings`（比率）、`MaxPacketBytes`、`EncodeMicroseconds`、`DecodeMicroseconds` を見る前に `Frames` と `Rejected` を確認してください。各フィールドは `analyzer[i].PeakError`、`Violations`、`Blocks(mode)` で調べます。[計測専用の実行](measurement.md)で使います。
