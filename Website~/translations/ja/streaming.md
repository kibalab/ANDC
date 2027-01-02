# ストリーミング API

以下の例では[フィールドが二つあるスキーマ](quickstart.md)を使います。スキーマ、ストリーム、フレーム、パケットバッファの初期化は**最初の一度だけ**行います。ストリームは内部の作業領域を再利用するため、並行処理ではワーカーごとにストリームとフレームを用意します。

## リアルタイム配信の転送量を見積もる {#stream-budget}

毎秒 60 回、毎回 93 B を送ると、転送層のオーバーヘッドを除いて 5,580 B/s（44.64 kbit/s）が必要です。これは計算例であり、固定レートではありません。実際の配信では送信したパケット長の合計を経過時間で割り、値の設定失敗と[エンコードの拒否](measurement.md)を別々に集計します。一時的に大きなパケットが発生すると困る場合は、パケットごとにバイト数を制限します。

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

ストリームとフレームにはローカルで**同じスキーマインスタンス**を渡します。別のプロセスでは同じ定義から作成します。次の例はパケットが順序どおりに届くことを前提に、最後に受け取ったレベルをコピーして保持します。

```csharp
using System;
using K13A.ANDC;

public sealed class ChannelReader
{
    readonly ANDCStream decoder;
    readonly ANDCFrame received;
    readonly float[] levels;
    int count;

    public int Sequence { get; private set; }
    public bool HasLevels { get; private set; }
    public ReadOnlySpan<float> Levels => levels.AsSpan(0, count);

    public ChannelReader(ANDCSchema schema)
    {
        decoder = new ANDCStream(schema);
        received = new ANDCFrame(schema);
        levels = new float[schema.FieldCapacity(1) / sizeof(float)];
    }

    public bool Read(byte[] buffer, int offset, int length)
    {
        if (!decoder.TryDecode(buffer, offset, length, received) ||
            !received.TryGet(0, out int id))
            return false;

        Sequence = id;
        HasLevels = received.TryGetArray<float>(1, out var current);
        if (HasLevels)
        {
            current.CopyTo(levels);
            count = current.Length;
        }
        return true;
    }
}
```

二つのクラスを `ChannelWriter.cs` と `ChannelReader.cs` に分け、`schema` を作成した [`ChannelLoopback.Start`](quickstart.md#run-a-round-trip) の末尾に次のテストを追加します。

```csharp
var writer = new ChannelWriter(schema);
var reader = new ChannelReader(schema);
var buffer = new byte[8 + schema.MaxPacketSize];
var updates = new float[][] { new[] { 0.5f }, null, System.Array.Empty<float>() };
for (int i = 0; i < updates.Length; i++)
{
    if (!writer.Write(i + 1, updates[i], buffer, 8, 100, out int length) ||
        !reader.Read(buffer, 8, length))
    {
        Debug.LogError($"Update {i + 1} failed");
        return;
    }
    Debug.Log($"{reader.Sequence}: {reader.HasLevels}, {reader.Levels.Length}");
}
```

出力は `1: True, 1` → `2: False, 1` → `3: True, 0` です。省略時はリーダーにコピーした値が残り、空の配列を受け取ると消えます。読み取り失敗時は公開状態が変わりません。null を省略と解釈するのは `ChannelWriter` であり、`TrySetArray` 自体は null を拒否します。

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
