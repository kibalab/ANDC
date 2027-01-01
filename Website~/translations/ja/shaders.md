# シェーダーでのデコード

標準パケットと Compact には `DecoderTarget.Gpu` と `ANDCData.cginc` を使えます。標準パケットでは `Portable` も選択できます。`Cpu` スキーマにはシェーダーから読み取れない逐次処理の圧縮モードが含まれる場合があります。

## レイアウトとパケットをバインドする {#bind-the-layout-and-packet}

[最初の例](quickstart.md)のスキーマと **ANDC/Read Field** シェーダーを使用するマテリアルを用意します。テクスチャは最初に一度だけ作成します。計算した幅が `SystemInfo.maxTextureSize` 以下であることを確認してください。

```csharp
var layout = ANDCShaderLayout.Create(schema);
int width = (schema.MaxPacketSize + 3) / 4;
var texture = new Texture2D(width, 1, TextureFormat.RGBA32, false, true)
{
    filterMode = FilterMode.Point,
    wrapMode = TextureWrapMode.Clamp
};
var upload = new byte[width * 4];
material.SetTexture("_ANDCSchema", layout);
material.SetTexture("_ANDCPacket", texture);
```

エンコードに成功したら、パケットとその**実際の長さ**を渡します。先頭の 4 バイトが最初のピクセルに RGBA 順で入ります。リニアカラーを使い、ミップマップとテクスチャ圧縮は無効にします。パディングはテクスチャを埋めるためのもので、パケットの長さには含めません。

```csharp
System.Buffer.BlockCopy(packet, 0, upload, 0, size);
texture.LoadRawTextureData(upload);
texture.Apply(false, false);
material.SetInteger("_PacketBytes", size);
material.SetInteger("_Field", 1);
```

このマテリアルで 64 × 1 の浮動小数点レンダーターゲットに Blit します。ピクセル x はフィールド 1 の要素 x を読むため、赤チャンネルは `x / 63` に近い値になります。`_PacketBytes = 0` を使えるのは、ヘッダーに長さが入っている標準レイアウトだけです。実行時に生成したテクスチャは終了時に破棄します。スキーマやモデルを変更したときはレイアウトを作り直してください。

## HLSL で一つの要素を読み取る {#read-one-element-in-hlsl}

次のコードを HLSL プログラム内に記述します。検証済みのパケットの長さと要素のインデックスを `ReadLevel` に渡してください。戻り値で、読み取りに失敗した場合と正しくゼロを読み取った場合を区別できます。

```hlsl
#pragma target 4.0
#include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"

bool ReadLevel(uint byteCount, uint index, out float level)
{
    level = 0.0;
    ANDCView packet;
    ANDCFieldView field;
    float4 decoded;
    if (!ANDCTryOpen(uint2(0, 0), byteCount, packet)) return false;
    if (!ANDCTryField(packet, 1u, field)) return false;
    if (!ANDCTryRead(field, index, decoded)) return false;
    level = decoded.x;
    return true;
}
```

| 関数 | 動作 |
| --- | --- |
| `ANDCTryOpen` | レイアウトの識別子、サイズ、ヘッダーの構造上の制約を検査します。起点はピクセル座標です。CRC は検査しません。 |
| `ANDCCheckCrc` | パケット全体を走査します。頂点ごとに繰り返さず、再利用の前に一度だけ検証します。サンプルシェーダーでは `_Field = -1` で選択できます。 |
| `ANDCTryField` | 0 始まりのスキーマインデックスで、パケット内に存在するフィールドを探します。読み取る前に戻り値を確認してください。 |
| `ANDCTryRead` | 一つの要素を `float4` として復元します。大きな整数は精度を失う場合があります。 |
| `ANDCTryReadBits` | `uint4` を返します。整数や浮動小数点のビット列、UTF-8 のバイト列を正確に読むときに使います。文字単位ではありません。 |

独自のパケットバッファを使う場合は、インクルードの前に `ANDC_WORD(origin, word)` を定義して、リトルエンディアンの 32 ビットワードを一つ返します。レイアウトテクスチャは引き続きバインドしてください。複数の頂点から同じ予測結果を使う場合は、頂点ごとにモデルを評価せず、一度だけ復元してテクスチャを再利用します。

## 専用ポーズ形式 {#dedicated-pose-format}

`ANDC/Decode Pose` と `ANDC.cginc` は専用の AND1/AND2 パケット用で、Compact 用ではありません。`model.DecoderTexture` を `_ANDCWeights` にバインドし、幅 `model.JointCount + 2`、高さ 1 のリニアな `ARGBFloat` ターゲットに Blit します。ピクセル 0 は Hips の位置と w の有効フラグ、ピクセル 1 は Hips の回転、ピクセル 2 + i は関節 i のローカル回転です。得られるのはローカル変換であり、変形済みの頂点ではありません。

`CompactPose` ではなく**専用**の `ANDCCodec` と組み合わせます。インポートした `ANDCModel model` に対し次のバッファーを一度だけ用意します。

```csharp
var codec = new ANDCCodec(model);
var bytes = new byte[model.PacketSize];
var input = new Texture2D(bytes.Length / 4, 1, TextureFormat.RGBA32, false, true)
{
    filterMode = FilterMode.Point
};
var output = new RenderTexture(model.JointCount + 2, 1, 0,
    RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
output.filterMode = FilterMode.Point;
material.SetTexture("_ANDCWeights", model.DecoderTexture);
```

各更新で `model.Joint(i)` の順に関節ごとのローカル回転を渡します。シェーダーは行幅からバイト数を求めるので幅を固定し、余った補正スロットをゼロで埋めます。

```csharp
if (codec.TryEncode(hipsPosition, hipsRotation, rotations, bytes, out int used))
{
    System.Array.Clear(bytes, used, bytes.Length - used);
    input.LoadRawTextureData(bytes);
    input.Apply(false, false);
    Graphics.Blit(input, output, material);
}
```

受信時はパディング前に完全性と長さを確認します。有効フラグがない、非有限の成分がある、回転がゼロの場合は正常なポーズを上書きしません。終了時に `output` を Release してから破棄し、`input` も破棄します。重みはモデルが所有します。[HLSL 関数](hlsl.md#pose)
