# ストリーミング API

以下の例では[フィールドが二つあるスキーマ](quickstart.md)を使います。スキーマ、ストリーム、フレーム、パケットバッファの初期化は**最初の一度だけ**行います。ストリームは内部の作業領域を再利用するため、並行処理ではワーカーごとにストリームとフレームを用意します。

## リアルタイム配信の転送量を見積もる {#stream-budget}

毎秒 60 回、毎回 93 B を送ると、転送層のオーバーヘッドを除いて 5,580 B/s（44.64 kbit/s）が必要です。これは計算例であり、固定レートではありません。実際の配信では送信したパケット長の合計を経過時間で割り、[エンコードに失敗した回数](measurement.md)も別に集計します。一時的に大きなパケットが発生すると困る場合は、パケットごとにバイト数を制限します。

ANDC は更新をキューに蓄積しません。遅れて届いたパケットをアプリケーションが読み飛ばしても、次のパケットは単独で復元できます。ただし、読み飛ばしたパケットにしか含まれていない単発のイベントまでは復元できません。

## オフセットを指定して書き込む {#write-at-an-offset}

```csharp
using K13A.ANDC;

public sealed class ChannelWriter
{
    readonly ANDCFrame frame;
    readonly ANDCStream encoder;

    public ChannelWriter(ANDCSchema schema)
    {
        frame = new ANDCFrame(schema);
        encoder = new ANDCStream(schema);
    }

    public bool Write(int sequence, float[] levels, byte[] buffer,
                      int offset, int budget, out int length)
    {
        length = 0;
        frame.Clear();
        return frame.TrySet(0, sequence)
            && (levels == null || frame.TrySetArray(1, levels))
            && encoder.TryEncode(frame, buffer, offset, budget, out length);
    }
}
```

この例では `null` をフィールドの省略、空の配列を要素数 0 の値として区別します。先に `Clear()` を呼ぶと、今回省略した値が前回の更新から残るのを防げます。値の設定に失敗しても以前の値は消えないため、必ず戻り値を確認してください。

`budget` は **`offset` の位置から**使えるバイト数です。先頭に 8 B のアプリケーションヘッダーがある場合、オフセットは 8、上限は `buffer.Length - 8` です。戻り値の長さにはヘッダーが含まれません。最大のパケットまで受け入れるには `schema.MaxPacketSize` にヘッダーのサイズを加えて確保します。`MinPacketSize` は長さの下限で、推奨バッファサイズではありません。

| 結果 | 処理 |
| --- | --- |
| `true` | `offset` から `length` バイトだけ送信します。非同期送信の完了まではバッファを上書きしません。 |
| `false` | 長さは 0 で、パケットバッファは変更されていません。古い内容を送信キューに入れず、スキーマのインスタンス、容量、バイト数の上限を確認します。 |

## 復元に成功したときだけ反映する {#receive-atomically}

`decoder = new ANDCStream(schema)` と `received = new ANDCFrame(schema)` には、ローカルで**同一のスキーマインスタンス**を渡します。別プロセスでは同じ定義から独自のインスタンスを作ります。下の `Apply` は `int` と `ReadOnlySpan<float>` を受け取るアプリケーション側のコールバックです。

```csharp
if (!decoder.TryDecode(buffer, offset, length, received))
    return;

if (received.TryGet(0, out int id) &&
    received.TryGetArray<float>(1, out var levels))
{
    Apply(id, levels);
}
```

デコーダーは作業領域でパケットを検査し、成功した場合だけ `received` と内部の保存領域を入れ替えます。失敗時には最後に受理したフレームが残ります。成功時はフィールドの有無を含めて**全体を置き換えます**。省略されたフィールドの直前の値を保持したい場合は、アプリケーションで管理してください。

連番やタイムスタンプは自動では付きません。順序が重要なら、復元した連番を最後に適用した番号と比較してからアプリケーションの状態を更新します。バイトストリームではパケットの境界を明示してください。Compact には長さのフィールドがありません。

## コピーせずに値を読み取る {#access-values-without-copying-them-out}

| 値 | 書き込み | 読み取り |
| --- | --- | --- |
| 固定長の値 | `TrySet(i, value)` | `TryGet(i, out T value)` |
| 型付き配列 | `TrySetArray(i, values)` | `TryGetArray<T>(i, out var view)` |
| バイト列 | `TrySetBytes(i, bytes)` | `Bytes(i)` |
| 文字列 | `TrySetString`、`TrySetStrings` | `GetString`、`GetStrings` |
| フィールドの有無 | `Remove(i)` または `Clear()` | `Has(i)` |

`schema.IndexOf(key)` は一度だけ呼び出し、結果が −1 ならインデックスでアクセスしないでください。配列の書き込みではフレーム内に値をコピーします。読み取り時の Span はその保存領域を参照します。次のデコードやフレーム変更の前に使い切り、遅延コールバックに渡す場合はコピーしてください。文字列の生成を避けるには `Bytes` で UTF-8 を直接読み取ります。文字列配列の null 要素は空文字列になります。

`Color` は要素数 4 の `Float32Array` に `TrySetColor` と `TryGetColor` で読み書きします。RGBA 順で色空間の変換はありません。`Matrix4x4` は容量 16 の配列に `TrySetMatrix` と `TryGetMatrix` で列優先に格納します。可逆フィールドで `tryTrs: true` を指定すると、送信側で再構成した行列がビット単位で一致するときだけ 10 個の値で格納します。読み手が常に 16 成分を必要とする場合は無効のままにしてください。
