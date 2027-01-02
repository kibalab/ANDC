<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/assets/ANDC-Badge-dark.svg">
  <img alt="ANDC" src=".github/assets/ANDC-Badge-light.svg" width="100%">
</picture>

[English](README.md) · [한국어](README.ko.md) · [日本語](README.ja.md)

**Adaptive Neural Data Compression** は Unity でリアルタイムデータを圧縮するライブラリです。ID を正確に保ちながら制御値や回転の誤差を制限できます。パケットは独立しているため、1 個失っても次のパケットを復元できます。

[開発者マニュアル](https://kibalab.github.io/ANDC/ja/) · [仕組み](https://kibalab.github.io/ANDC/ja/architecture/) · [リリース](https://github.com/kibalab/ANDC/releases) · [不具合報告](https://github.com/kibalab/ANDC/issues)

## パッケージのインストール

Unity 2022.3 で **Window > Package Manager** を開き、**+ > Add package from git URL** に次の URL を入力します。

```text
https://github.com/kibalab/ANDC.git?path=/Packages/com.kibalab.andc#v0.4.0
```

または、[パッケージの ZIP](https://github.com/kibalab/ANDC/releases/download/v0.4.0/com.kibalab.andc-0.4.0.zip) を `Assets` の外にある常用のフォルダーに展開し、**Add package from disk** から `package.json` を選択します。同じプロジェクトではどちらか一方の手順だけを使ってください。

実行には Unity の Animation モジュールとリトルエンディアンの環境が必要です。独自のアセンブリ定義を使う場合は `K13A.ANDC` への参照を追加します。名前空間も同じです。Python が必要なのはモデルを学習するときだけです。

まず **Samples > Data Loopback** を試してください。モデルや学習データなしで実行できます。

[学習済みモデル](https://kibalab.github.io/ANDC/ja/models/#choose-model)はパッケージの **Models** フォルダーにあります。2 体のヒューマノイドには **Extended128**、8 個の制御値を 16 回繰り返す配列には **RepeatedLights** をお試しください。インストールだけで既存のストリームが変わることはありません。

## 圧縮と復元

`K13A.ANDC` と `UnityEngine` をインポートし、`Start()` 内で実行します。シーケンス番号は可逆、64 個の制御値はそれぞれ許容誤差 0.002 に設定します。

```csharp
var schema = new ANDCSchema(DecoderTarget.Portable,
    new ANDCField("sequence", FieldType.Int32),
    new ANDCField("levels", FieldType.Float32Array, 64)
    {
        policy = CompressionPolicy.ErrorBounded,
        tolerance = 0.002f
    });

var stream = new ANDCStream(schema);
var input = new ANDCFrame(schema);
var output = new ANDCFrame(schema);
var packet = new byte[schema.MaxPacketSize];
var levels = new float[64];
for (int i = 0; i < levels.Length; i++)
    levels[i] = i / 63f;

if (input.TrySet(0, 42) && input.TrySetArray(1, levels) &&
    stream.TryEncode(input, packet, out int size) &&
    stream.TryDecode(packet, size, output) &&
    output.TryGet(0, out int sequence) &&
    output.TryGetArray<float>(1, out var values))
{
    Debug.Log($"{sequence}: {values.Length} levels in {size} bytes");
}
```

この例は 260 B からヘッダーと CRC を含む 93 B に縮みます。すべて 0 なら 33 B、先頭が 1.5 なら 285 B です。連続実行ではバッファーを再利用し、成功した場合だけ先頭の `size` バイトを送ります。両側に同じスキーマと使用するモデルを用意します。転送、順序、再生タイミングはアプリケーション側で管理します。

## 計測結果

Unity 2022.3 Windows Mono Player で相関のある照明 128 チャンネルを 1,200 回測定し、**512 B から平均 41.64 B**（37～153 B）になりました。最大絶対誤差は 0.001986 で上限 0.002 以内でした。一方、真偽値 1 個では 1 B から 21 B に増えました。パケットの付加情報を含み、共有する重みと通信の負荷は含みません。 [ベンチマーク](https://kibalab.github.io/ANDC/ja/benchmarks/)

| やりたいこと | 参照先 |
| --- | --- |
| 識別子を正確に保ち、計測値だけに誤差を許容する | [フィールドと許容誤差](https://kibalab.github.io/ANDC/ja/schema/) |
| バッファを再利用し、省略された値や破損したパケットを扱う | [ストリーミング API](https://kibalab.github.io/ANDC/ja/streaming/) |
| 入力によってパケットサイズが変わる理由を知る | [ブロックの選択と量子化](https://kibalab.github.io/ANDC/ja/compression/) |
| 相関のあるチャンネルから予測器を学習する | [データの準備とモデルの学習](https://kibalab.github.io/ANDC/ja/training/) |
| 関節の角度誤差を制限してリグを復元する | [ヒューマノイドのポーズ](https://kibalab.github.io/ANDC/ja/poses/) |
| マテリアルからフィールドを直接読む | [シェーダーでのデコード](https://kibalab.github.io/ANDC/ja/shaders/) |
| パケット解析ツールを作る | [バイナリレイアウト](https://kibalab.github.io/ANDC/ja/packets/) |
| モデルの有無で圧縮効率を比較する | [計測とトラブルシューティング](https://kibalab.github.io/ANDC/ja/measurement/) |

[C# API](https://kibalab.github.io/ANDC/ja/csharp/) · [HLSL API](https://kibalab.github.io/ANDC/ja/hlsl/) · [モデル構造](https://kibalab.github.io/ANDC/ja/models/) · [トラブルシューティング](https://kibalab.github.io/ANDC/ja/troubleshooting/)

## 開発とコントリビューション

[Unity パッケージ](Packages/com.kibalab.andc) を参照する[検証プロジェクト](Validation~)を Unity 2022.3.22f1 で開いてください。検証用の収録データは含みません。報告には環境、フィールド定義、予算、最小再現入力を添えてください。圧縮変更時は同じ入力でサイズ、誤差、拒否数を比較し、往復テストを含めてください。 [Tora](Website~/README.md)

[MIT](LICENSE.md) © 2026 KIBA_Labs.
