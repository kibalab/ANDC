# シェーダーでのデコード

標準と Compact のパケットは `Gpu` と `ANDCData.cginc` で読み取れます。標準では `Portable` も使えます。`Cpu` はシェーダーで読めないモードを選ぶ場合があります。専用の AND1/AND2 ポーズには[別のファイル](#dedicated-pose-format)を使います。

## レイアウトとパケットをバインドする {#bind-the-layout-and-packet}

[`ChannelLoopback.Start`](quickstart.md#run-a-round-trip) の入力を元の等差列に戻します。CPU の結果を表示した直後に以下を追加し、浮動小数点のレンダーテクスチャに対応した Unity エディターで再生します。同じ `packet` を先頭から一度だけ読みます。

```csharp
var material = new Material(Shader.Find("ANDC/Read Field"));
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

System.Buffer.BlockCopy(packet, 0, upload, 0, size);
texture.LoadRawTextureData(upload);
texture.Apply(false, false);
material.SetInteger("_PacketBytes", size);
material.SetInteger("_Field", 1);
var target = RenderTexture.GetTemporary(64, 1, 0, RenderTextureFormat.ARGBFloat,
    RenderTextureReadWrite.Linear);
var pixels = new Texture2D(64, 1, TextureFormat.RGBAFloat, false, true);
var previous = RenderTexture.active;
try
{
    Graphics.Blit(null, target, material);
    RenderTexture.active = target;
    pixels.ReadPixels(new Rect(0, 0, 64, 1), 0, 0);
    float gpuPeak = 0f;
    for (int i = 0; i < 64; i++)
        gpuPeak = Mathf.Max(gpuPeak, Mathf.Abs(pixels.GetPixel(i, 0).r - levels[i]));
    Debug.Log($"GPU peak error {gpuPeak:F6}");
}
finally
{
    RenderTexture.active = previous;
    RenderTexture.ReleaseTemporary(target);
    Destroy(pixels);
    Destroy(texture);
    Destroy(layout);
    Destroy(material);
}
```

D3D11 の結果は `GPU peak error 0.001867` でした。ピクセル 0 は 0、63 は 1 です。すべて 0 ならフィールド 1 の有無と、容量ではなく `size` を渡したかを確認します。外部から受信した場合は先に `_Field` を −1 にして 1 × 1 に Blit します。赤が 1 ならヘッダーと CRC の検査に合格しています。`_Field` を 1 に戻し、64 × 1 にもう一度 Blit します。

連続処理ではマテリアル、レイアウト、テクスチャを再利用します。ミップマップなしのリニア RGBA 順で転送し、パディングを除く長さを指定します。`_PacketBytes = 0` で長さを推定するのはサンプルシェーダーの標準パケットだけです。別のシェーダーで使う場合、毎回の `ReadPixels` は不要です。Player ではシリアライズされるマテリアル参照を使い、シェーダーをビルドに含めてください。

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

`material` は **ANDC/Decode Pose** のマテリアルです。`hipsPosition` と `hipsRotation` は Hips のローカル値、`rotations` は[リグの例](poses.md#use-the-stream-directly)の `Quaternion[]` です。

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

受信時はパディング前に完全性と長さを確認します。有効フラグがない、非有限の成分がある、四元数の全成分がゼロの場合は正常なポーズを上書きしません。終了時に `output` を Release してから破棄し、`input` も破棄します。重みはモデルが所有します。[HLSL 関数](hlsl.md#pose)
