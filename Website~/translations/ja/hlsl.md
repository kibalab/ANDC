# HLSL API

## ANDCData.cginc {#data}

標準・Compact パケットにはシェーダーモデル 4.0 以上を使います。`ANDCShaderLayout.Create(schema)` でレイアウトを一度作り、戻り値のテクスチャは呼び出し側で破棄します。[マテリアル設定](shaders.md#bind-the-layout-and-packet)

```hlsl
#include "Packages/com.kibalab.andc/Shaders/ANDCData.cginc"
```

```text
bool ANDCTryOpen(uint2 origin, uint bytes, out ANDCView v);
bool ANDCCheckCrc(ANDCView v);
bool ANDCTryField(ANDCView v, uint field, out ANDCFieldView f);
bool ANDCTryReadBits(ANDCFieldView f, uint element, out uint4 result);
bool ANDCTryRead(ANDCFieldView f, uint element, out float4 value);
```

上の宣言は参照用です。ファイルだけをインクルードし、関数を再宣言しないでください。戻り値が true のときだけ出力を使います。

| 関数 | 入力と結果 |
| --- | --- |
| `ANDCTryOpen` | 先頭ピクセルとパディングを除く実バイト長を渡します。ヘッダーとレイアウトを確認します。CRC は別です。`v.count` はスキーマのフィールド数です。 |
| `ANDCCheckCrc` | 値を使用する前に開いたパケットの CRC を確認します。同じバイト列に限り検証結果を再利用できます。 |
| `ANDCTryField` | ハッシュではなく 0 始まりのスキーマ内のフィールド番号です。欠落と値 0 は異なります。参照前に `f.count` を確認します。 |
| `ANDCTryReadBits` | バイト位置ではなく要素番号から復元済みのビットを読みます。符号付き Int32 は `asint(result.x)` で正確に取得します。 |
| `ANDCTryRead` | 単一値の要素番号は 0 です。実数は x、ベクトルは各成分、回転は xyzw を使います。大きな整数 ID は float 変換で丸められる場合があります。 |

格納先を変えるにはインクルード前に `ANDC_WORD(origin, word)` を定義し、4 バイトごとにリトルエンディアンの `uint` を返します。パス中は入力とレイアウトを変更しません。

[複数の予測器](models.md#model-selection)を使う場合は、`Candidate(0)` ではなく全候補を含む GPU スキーマを `Create` に渡します。候補が変わるたびにレイアウトテクスチャを作り直してください。`ANDCTryOpen` はパケットの識別値でレイアウトを選びます。未知の識別値では失敗するため、先頭モデルで読み直さないでください。[制御値 28](packets.md#numeric-corrections) の送信前に include を更新し、シェーダーを再ビルドしてください。

最初の行の先頭に 93 B を置くなら RGBA 24 ピクセルを確保し、`uint2(0, 0), 93u` を渡します。`ANDCTryOpen` に 0 を渡してもサンプルマテリアルのように長さを推定しません。既定のローダーは x 方向だけに進みます。

## ANDC.cginc {#pose}

```hlsl
#include "Packages/com.kibalab.andc/Shaders/ANDC.cginc"
```

```text
bool ANDCMatches(uint bytes);
bool ANDCReadRoot(out float3 position, out float4 rotation);
bool ANDCReadJoint(uint index, out uint boneId, out float4 rotation);
```

専用の AND1/AND2 パケットは最初に `ANDCMatches` で形式、モデル識別子、サイズ、構造を確認します。ペイロードの CRC 検証ではありません。Hips を読み、`ANDCReadJoint` に**モデル内の関節番号**を渡します。戻る `boneId` はその番号ではなく対応する Humanoid ID です。`ANDC_LOAD4(i)` を定義する場合は整数 1 個ではなく 4 個のバイト値（0～255）を返します。[ポーズテクスチャの例](shaders.md#dedicated-pose-format)

読み取りが失敗した値は使いません。単位回転 `(0,0,0,1)` は有効ですが `(0,0,0,0)` は無効です。
