# 最初のパケットを作る

## パッケージのインストール {#install-the-package}

Unity 2022.3 で **Window > Package Manager** を開き、**+ > Add package from git URL** に次の URL を入力します。

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.2.1
```

または、[パッケージの ZIP](https://github.com/kibalab/ANDC/releases/download/v0.2.1/com.kibalab.andc-0.2.1.zip) を `Assets` の外にある常用のフォルダーに展開し、**Add package from disk** から `package.json` を選択します。同じプロジェクトではどちらか一方の手順だけを使ってください。

実行には Unity の Animation モジュールとリトルエンディアンの環境が必要です。独自のアセンブリ定義を使う場合は `K13A.ANDC` への参照を追加します。名前空間も同じです。Python が必要なのはモデルを学習するときだけです。

## 圧縮して復元する {#run-a-round-trip}

`ChannelLoopback.cs` を作成し、アクティブな GameObject にアタッチして再生モードに入ります。連番は正確に保持し、0 から 1 の範囲の各チャンネルには最大 0.002 の誤差を許容します。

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

Console に `Sequence 42: 93 B` と、0.002 未満の最大誤差が表示されます。`B` はバイトです。元データ 260 B の内訳は連番が 4 B、チャンネル値が 256 B です。ヘッダーを含めて 93 B になる計算は[パケットの内訳](packets.md)を参照してください。

## 入力を変えてみる {#change-the-input}

チャンネル値を初期化するループを削除すると、64 個のゼロが一つの定数ブロックになります。次にループを戻し、その直後に `levels[0] = 1.5f;` を追加します。同じスキーマでも、範囲外の値を含むブロックは元の値を正確に表せる方法で記録する必要があります。[モードの選択基準](compression.md)で違いを確認できます。

連続して動かすには、パッケージの **Samples** タブから **Data Loopback** をインポートします。GameObject に `ANDCDataLoopback` を追加し、親の座標系が一致する別々の Transform を指定します。再生中に送信元を動かすと、受信先がそのローカル位置と回転に追従します。**Measure Next 300 Frames** は追加の処理を行うため、[分析](measurement.md)にだけ使い、実行時の負荷を測る際は無効にしてください。
