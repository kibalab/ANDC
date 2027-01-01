# モデルの仕組みとファイル形式

`.andc` には両側で共有するパラメーターを格納します。学習には多数の例を使いますが、推論に必要なのは今回の入力だけです。Player に過去の入力や Python は不要です。[学習とインポート](training.md)

## 予測の流れ {#prediction}

```mermaid
flowchart TD
    Encode["エンコーダー [1, x]"] --> Quantize["量子化"]
    Quantize -->|潜在ベクトルのバイト列| Unpack["潜在ベクトル z を復元"]
    Unpack --> Decode["デコーダー [1, z, z*z]"]
    Decode --> Prediction["予測値"]
```

1. 数値は学習時の順序で入力します。回転は関節ごとの基準に対する相対回転 `(v,w)` のうち `w >= 0` の表現を選び、`4v / (1+w)` に変換します。1 関節につき特徴量は 3 個です。基準から 180° 付近では不連続になることがあります。
2. アフィン変換で K 個の潜在値を得ます。AND2 と ANDV は 4 個ごとにビット幅（2～12）、最大 16 個ごとにスケールを共有します。幅はモデルに、指数は各更新に格納します。AND1 は tanh の出力をバイトに量子化します。
3. デコーダーは `z` とその要素ごとの二乗を組み合わせます。線形モデルは二乗項の列がゼロなので計算を省けます。エンコーダーは**量子化後**の復元値を評価します。補正、代替表現、拒否は[パケットの方針](architecture.md#formats)で決まります。学習損失だけでは誤差上限を保証できません。

## バイナリ配置 {#files}

リトルエンディアンでマジックは ASCII 4 バイトです。J は Hips を除く対応関節数、N は特徴数、K は潜在次元です。回転は xyzw 順の Float32 4 個です。

### ANDP {#andp}

```mermaid
flowchart TD
    Magic["ANDP"] --> Count["J : u32"]
    Count --> Bones["boneId : u8[J]"]
    Bones --> Frames["localRotation : quat[J]"]
    Frames -->|次のフレーム| Frames
```

### ANDV {#andv}

```mermaid
flowchart TD
    Magic["ANDV"] --> Shape["N, K, rotations : u32"]
    Shape --> Bits["width : u8[K/4]"]
    Bits -->|rotations = 1| Reference["reference : quat[N/3]"]
    Bits -->|rotations = 0| Matrices["行列"]
    Reference --> Matrices
```

### AND1 / AND2 {#and1-and2}

```mermaid
flowchart TD
    Magic["AND1 / AND2"] --> Shape["J : u32, K : u32"]
    Shape --> Bones["boneId : u8[J]"]
    Bones -->|AND2| Count["maxCorrections:u8 width:u8[K/4]"]
    Count --> Reference["reference : quat[J]"]
    Bones -->|AND1| Reference
    Reference --> Matrices["行列"]
```

`ANDP` はモデルではなく学習データです。`ANDV` の基準回転は `rotations = 1` の場合だけあります。ポーズモデルでは `N = 3J` です。行列は行優先の Float32 で各行の先頭がバイアスです。エンコーダー `K × (N+1)`、デコーダー `N × (2K+1)` の順です。行列は[フレーム](packets.md)に含めません。

## Unity API {#unity}

- `ANDCVectorModel`: `Features`、`Rotations`、`InputBytes`、`LatentSize`、`LatentBytes`、`IsLinear`、`Fingerprint`。`LatentSize` は値の個数で、`LatentBytes` に補正やヘッダーは含みません。
- `ANDCModel`: `JointCount` 未満の番号で `Joint(i)` と `Reference(i)` を参照します。`PacketSize` は専用バッファー長、`BasePacketSize` は補正枠を除いた長さです。Compact では AND2 の `VectorModel` とスキーマのサイズを使います。
- `ANDCHumanoid`: リグ変更後は `Bind()` を呼びます。`MaxPacketSize` を確保し、`TryEncode(buffer, out length)` の長さを `TryApply(buffer, length)` に渡します。`LastEncodedBytes` と `RejectedFrames` を確認します。[リグの例](poses.md)
