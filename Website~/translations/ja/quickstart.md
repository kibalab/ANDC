# 最初のパケットを作る

## パッケージのインストール {#install-the-package}

Unity 2022.3 で **Window > Package Manager** を開き、**+ > Add package from git URL** に次の URL を入力します。

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.3.0
```

または、[パッケージの ZIP](https://github.com/kibalab/ANDC/releases/download/v0.3.0/com.kibalab.andc-0.3.0.zip) を `Assets` の外にある常用のフォルダーに展開し、**Add package from disk** から `package.json` を選択します。同じプロジェクトではどちらか一方の手順だけを使ってください。

実行には Unity の Animation モジュールとリトルエンディアンの環境が必要です。独自のアセンブリ定義を使う場合は `K13A.ANDC` への参照を追加します。名前空間も同じです。Python が必要なのはモデルを学習するときだけです。

## 圧縮して復元する {#run-a-round-trip}

`Assets/ChannelLoopback.cs` に以下のコード全体を保存します。コンパイル後、アクティブな GameObject に `ChannelLoopback` を追加して再生します。連番は正確に保持し、0 から 1 の範囲の各チャンネルには最大 0.002 の誤差を許容します。

```csharp
using K13A.ANDC;
using UnityEngine;

public sealed class ChannelLoopback : MonoBehaviour
{
    void Start()
    {
        var schema = new ANDCSchema(DecoderTarget.Portable,
            new ANDCField("sequence", FieldType.Int32),
            new ANDCField("levels", FieldType.Float32Array, 64)
            {
                policy = CompressionPolicy.ErrorBounded,
                tolerance = 0.002f
            });

        var stream = new ANDCStream(schema);
        var source = new ANDCFrame(schema);
        var result = new ANDCFrame(schema);
        var packet = new byte[schema.MaxPacketSize];
        var levels = new float[64];
        for (int i = 0; i < levels.Length; i++)
            levels[i] = i / 63f;

        if (!source.TrySet(0, 42) || !source.TrySetArray(1, levels) ||
            !stream.TryEncode(source, packet, out int size) ||
            !stream.TryDecode(packet, size, result) ||
            !result.TryGet(0, out int sequence) ||
            !result.TryGetArray<float>(1, out var decoded) ||
            decoded.Length != levels.Length)
        {
            Debug.LogError("ANDC round trip failed");
            return;
        }

        float peak = 0;
        for (int i = 0; i < levels.Length; i++)
            peak = Mathf.Max(peak, Mathf.Abs(levels[i] - decoded[i]));
        Debug.Log($"Sequence {sequence}: {size} B, peak error {peak:F6}");
    }
}
```

Console で次の出力を確認します。

```text
Sequence 42: 93 B, peak error 0.001867
```

圧縮前の連番は 4 バイト、チャンネル値は 256 バイトです。[93 B のパケット](packets.md#trace-the-93-b-example)にはヘッダーと CRC も含まれます。

## 入力を変えてみる {#change-the-input}

いったん再生を止めてから変更し、再生し直します。`levels` を埋めるループを削除すると 64 個の値がすべてゼロになり、パケットは **33 B** です。ループを戻し、直後に `levels[0] = 1.5f;` を加えると **285 B** になります。既定の範囲を超えたため、この例では[配列全体を元の浮動小数点数で記録](compression.md)します。

## モデルなしで Data Loopback を試す {#data-loopback}

連続動作を試すには **Package Manager > ANDC > Samples** から **Data Loopback** をインポートします。GameObject に `ANDCDataLoopback` を追加し、親の座標系が一致する別々の Transform を **Source** と **Destination** に指定します。再生中に送信元を移動・回転させると、受信先のローカル位置と回転が追従します。スケールは変わりません。再生中にコンポーネントのメニューから **Measure Next 300 Frames** を実行すると、[計測](measurement.md)のため更新ごとに圧縮と復元をもう一度行います。
