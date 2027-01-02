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

1. 数値は学習時の順序で入力します。回転は関節ごとに `Quaternion.Inverse(reference) * localRotation.normalized` を計算します。相対回転 `(v,w)` のうち `w >= 0` の表現を選び、`4v / (1+w)` に変換します。1 関節につき特徴量は 3 個です。基準から 180° 付近では不連続になることがあります。
2. アフィン変換で K 個の潜在値を得ます。AND2 と ANDV は 4 個ごとにビット幅（2～12）、最大 16 個ごとにスケールを共有します。幅はモデルに、指数は各更新に格納します。AND1 は tanh の出力をバイトに量子化します。
3. デコーダーは `z` とその要素ごとの二乗を組み合わせます。線形モデルは二乗項の列がゼロなので計算を省けます。エンコーダーは**量子化後**の復元値を評価します。補正、代替表現、拒否は[パケットの方針](architecture.md#formats)で決まります。学習損失だけでは誤差上限を保証できません。

## バイナリ配置 {#files}

リトルエンディアンでマジックは ASCII 4 バイトです。J は Hips を除く対応関節数、N は特徴数、K は潜在次元です。回転は xyzw 順の Float32 4 個です。

表の行はファイル内の格納順です。`u8` と `u32` はそれぞれ 1 バイトと 4 バイトの符号なし整数で、`quat` は 16 バイトです。

### ANDP {#andp}

モデルではなく学習用の収録データです。ヘッダーとボーン ID は冒頭に一度だけ格納します。以降はフレームごとに同じボーン順で `localRotation` 配列が一つずつ続きます。

| フィールド | 型（サイズ） |
| --- | --- |
| マジック | `ANDP` (4 B) |
| `J` | `u32` (4 B) |
| `boneId` | `u8[J]` (J B) |
| `localRotation` | `quat[J]` (16 × J B) |

### ANDV {#andv}

数値モデル（`rotations = 0`）では `width` の直後に行列を格納します。回転モデル（`rotations = 1`）ではその間に特徴量 3 個につき基準回転を一つ格納します。

| フィールド | 型 |
| --- | --- |
| マジック | `ANDV` |
| `N` | `u32` |
| `K` | `u32` |
| `rotations` | `u32` |
| `width` | `u8[K/4]` |
| `reference` | `quat[N/3]` （回転のみ） |
| [行列](#matrices) | `Float32` |

### AND1 / AND2 {#and1-and2}

列見出しは各ファイルの先頭 4 バイトです。どちらも `N = 3J` です。補正数の上限とビット幅は AND2 のみが持ちます。ハイフンはそのフィールドにバイトを割り当てないことを表します。

| AND1 | AND2 |
| --- | --- |
| `J` (u32) | `J` (u32) |
| `K` (u32) | `K` (u32) |
| `boneId` (u8[J]) | `boneId` (u8[J]) |
| - | `maxCorrections` (u8) |
| - | `width` (u8[K/4]) |
| `reference` (quat[J]) | `reference` (quat[J]) |
| [行列](#matrices) | [行列](#matrices) |

### 行列 {#matrices}

ANDV、AND1、AND2 はエンコーダー行列、デコーダー行列の順に格納します。どちらも行優先の Float32 で各行の先頭がバイアスです。行列は事前に共有するモデルデータで、[パケット](packets.md)には含みません。

| 行列 | 行数 × 列数 |
| --- | --- |
| エンコーダー | K × (N + 1) |
| デコーダー | N × (2K + 1) |

## モデルの自動選択 {#model-selection}

単一の Compact/2 スキーマに `WithAlternatives` で形状と意味の一致する別のモデルを 1〜3 個追加します。チャンネルと関節の順序は自分で確認してください。両端にすべての候補が必要です。GPU レイアウトを再生成し、対応するシェーダーインクルードを使用してください。

`primary`、`second`、`third` は別々の AND2 アセット（`ANDCModel`）です。`using K13A.ANDC;` と `using UnityEngine;` を追加し一度だけ初期化します。CPU だけで読むなら最後の行は不要です。レイアウトテクスチャを作った場合は終了時に破棄します。

先頭モデルの基準ポーズを上限 256 B で送ります。候補の順序が同じなので、ログの両方の番号が一致するはずです。

```csharp
var schema = ANDCSchema.BoundedPose(primary.VectorModel, .25f)
    .WithAlternatives(second.VectorModel, third.VectorModel);
var tx = new ANDCStream(schema) { SelectionInterval = 30 };
var rx = new ANDCStream(schema);
var input = new ANDCFrame(schema);
var output = new ANDCFrame(schema);
var joints = new Quaternion[primary.JointCount];
for (int i = 0; i < joints.Length; i++)
    joints[i] = primary.Reference(i);

var packet = new byte[256];
if (!input.TrySet(0, Vector3.up) ||
    !input.TrySet(1, Quaternion.identity) ||
    !input.TrySetArray(2, joints) ||
    !tx.TryEncode(input, packet, 0, packet.Length, out int size) ||
    !rx.TryDecode(packet, size, output))
    throw new System.InvalidOperationException("Pose round trip failed");

Debug.Log($"Candidate {tx.LastCandidate} -> {rx.LastCandidate}, {size} B");
var layout = ANDCShaderLayout.Create(schema);
```

既定の間隔 1 では、上限内の符号化結果から最小のものを選びます。同じサイズなら先頭を優先します。間隔を延ばすと選択結果を再利用し、収まらなければすぐに再選択します。CPU 負荷を抑えられる一方で、最大サイズは増える場合があります。実際の上限は `TryEncode` に渡してください。全候補の `QuantizeCorrections` の初期値は先頭モデルの設定です。

`LastCandidate` は成功時のローカルな 0 始まりの番号です。`schema.Candidate(i).Fingerprint` は候補の識別値、`schema.Fingerprint` は先頭モデルを使うスキーマの識別値です。受信側は識別値で判別するため順序が異なっても問題なく、追加バイトや前のパケットは不要です。単一モデルの受信側は別のモデルのパケットを読めません。

## Unity API {#unity}

- `ANDCVectorModel`: `Features`、`Rotations`、`InputBytes`、`LatentSize`、`LatentBytes`、`IsLinear`、`Fingerprint`。`LatentSize` は値の個数で、`LatentBytes` に補正やヘッダーは含みません。
- `ANDCModel`: `JointCount` 未満の番号で `Joint(i)` と `Reference(i)` を参照します。`PacketSize` は専用バッファー長、`BasePacketSize` は補正枠を除いた長さです。Compact では AND2 の `VectorModel` とスキーマのサイズを使います。
- `ANDCHumanoid`: リグ変更後は `Bind()` を呼びます。`MaxPacketSize` を確保し、`TryEncode(buffer, out length)` の長さを `TryApply(buffer, length)` に渡します。`LastEncodedBytes` と `RejectedFrames` を確認します。[リグの例](poses.md)
