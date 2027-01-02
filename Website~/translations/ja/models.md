# モデルの選び方とファイル形式

## パッケージの内容 {#choose-model}

Unity の Project ウィンドウで **Packages** 内の ANDC パッケージを開き、**Models**（`Packages/com.kibalab.andc/Models`）を選びます。ANDC 0.4.0 に同梱された 7 つのモデルはここから直接ドラッグできます。Python のインストールやサンプルのインポートは不要です。

| モデル | 形式 | 選び方 |
| --- | --- | --- |
| **Extended128** | AND2 | ダンスにはまずこのモデルを試します。Linear128 より多くのクリップで学習しています。 |
| **Linear128** | AND2 | 手元の動きで Extended128 と比較するための基準モデルです。 |
| **Calibrated128** | AND2 | 手足の位置が重要な場合に、位置誤差と最大パケットサイズを Extended128 と比較します。 |
| **Dance64** | AND1 | 潜在値 64 バイトを含む固定長 96 バイトのパケットです。**Compact Layout** をオフにします。 |
| **Lights** | ANDV | 複数のチャンネルが滑らかな波形に沿って一緒に変化する 128 個の照明レベルに使います。 |
| **RepeatedLights** | ANDV | 8 個の制御値を同じ順序で 16 回繰り返す入力用です。[128 要素の例](#connect-vector-model)で使います。 |
| **Shapes** | ANDV | 相関のある 64 個の制御値の変化を学習しています。ARKit の 51 チャンネルには対応しません。 |

[Local Loopback](poses.md#bind-two-rigs) では両方のリグの **Model** に同じポーズのメインアセットを割り当てます。4 つのポーズモデルはどれも、Hips のほかに Upper Chest、両足のつま先、すべての手指の関節を含む 51 本のボーンの割り当てが必要です。目と顎は不要です。足りない場合は Avatar の設定を直すか、[リグに合わせて学習](training.md#learn-a-humanoid-pose)してください。キャラクターとアニメーションクリップは付属しません。

名前の `128` は AND2 専用バッファーのバイト数で、Compact パケットの上限ではありません。関節の角度誤差を制限するには送受信側で **Compact Layout** と **Bounded Error** を有効にします。バイト数を制限する前に [Profile Analyzer](training.md#compare-pose-models) で同じクリップを使って 3 モデルを比較してください。 [ダンスの検証結果](https://github.com/kibalab/ANDC/blob/v0.4.0/Validation~/Hybrid.md)

数値モデル 3 種は 0～1 の合成データで学習しています。チャンネル数が合っても値の変化が異なると圧縮に役立たない場合があります。[Data Loopback](quickstart.md#data-loopback) はモデルなしで動作します。

## どのファイルを使うか {#model-formats}

`AND1`、`AND2`、`ANDV` は `.andc` ファイルの先頭 4 バイトに記録された形式名です。プリセット名やパケットのバージョンではありません。[0.4.0 のインポーター](https://github.com/kibalab/ANDC/blob/v0.4.0/Packages/com.kibalab.andc/Editor/ModelImporter.cs) は `AND3` に対応していません。`ANDP` はモデルではなく、学習に使う収録データです。

| 入力 | ファイル形式 | Unity での割り当て先 |
| --- | --- | --- |
| ボーンを割り当てたヒューマノイド | 適応型 `AND2` | `ANDCHumanoid` の **Model** にメインアセットの `ANDCModel` を指定します。専用形式と両方の Compact レイアウトを使えます。 |
| 既存の固定長ポーズストリーム | `AND1` | 同じ **Model** 欄に指定し、**Compact Layout** をオフにします。ベクトルのサブアセットはありません。 |
| Float、Vector2、Vector3 の配列 | 数値用 `ANDV` | 配列フィールドの **Vector Model** に `ANDCVectorModel` を指定します。学習時と同じ列を同じ順序で入力します。 |
| 関節の回転配列 | [回転用 `ANDV`](training.md#learn-a-vector-block)（`--rotations`）または `AND2` のベクトルサブアセット | `QuaternionArray` の **Vector Model** に指定し、学習順に回転を渡します。`ANDV` にボーン ID はありません。 |

自分で作成した `.andc` は `Assets` に入れます。送受信のプロジェクトが異なる場合は同じファイルをそれぞれに配布します。一つのプロジェクトで **Local Loopback** を使う場合は両方のコンポーネントに**同一のアセット**を指定します。

[ポーズの例](training.md#learn-a-humanoid-pose)で作成した `Performer.andc` を Project ウィンドウで展開します。`ANDCHumanoid` には **Performer** を指定して **Format**、**Model ID**、**Joints** を確認します。関節配列だけを送る場合は **Performer Vector** を選びます。単独の `ANDV` は `ANDCVectorModel.Rotations` が `true` なら回転用、`false` なら数値用です。

## 数値モデルを割り当てる {#connect-vector-model}

**Assets > Create > ANDC > Data Profile** でプロファイルを作成します。この例では同梱の `RepeatedLights.andc` を使います。

1. **Decoder Target** を `Gpu` または `Cpu` に変更し、**Compact Layout** はオフにします。既定の `Portable` では **Vector Model** は表示されず、以前割り当てたモデルも使われません。
2. **Fields** の先頭の項目を開き、**Type** を **Float 32 Array**、**Max Elements** を 128、**Compression** を **Error Bounded** に設定します。
3. **Minimum** を 0、**Maximum** を 1、**Max Error / Component** を 0.002 にします。**RepeatedLights** を **Vector Model** にドラッグし、**Schema ID** が変わることを確認します。このテストに必要なプロファイルは一つだけです。受信側を接続するときは両方の ID を照合します。

C# でフィールドを手動で組み立てる代わりに [`profile.CreateSchema()`](schema.md#define-the-shared-contract) を呼びます。モデルとフィールドに加えて **Decoder Target** も合わせてください。`Cpu` と `Gpu` ではスキーマ ID が異なります。

### エンコーダーはモデルを使ったか {#check-prediction}

以下を `CheckLevels.cs` として GameObject に取り付け、**Profile** に先ほどのプロファイルを指定します。再生するとフィールド 0 に 128 個の値を渡して 1 ブロックを測定します。

```csharp
using K13A.ANDC;
using UnityEngine;

public sealed class CheckLevels : MonoBehaviour
{
    public ANDCProfile profile;

    void Start()
    {
        var schema = profile.CreateSchema();
        var frame = new ANDCFrame(schema);
        var stats = new ANDCAnalyzer(schema);
        var levels = new float[128];
        for (int i = 0; i < levels.Length; i++)
            levels[i] = (i % 8) / 7f;

        if (!frame.TrySetArray(0, levels) || !stats.Measure(frame))
        {
            Debug.LogError("Check the first field and its capacity.");
            return;
        }

        Debug.Log($"Neural blocks: {stats[0].Blocks(BlockMode.Neural)}");
    }
}
```

`RepeatedLights.andc` では `Neural blocks: 1` と表示されます。再生を止めて **Vector Model** を空にしてから再実行すると `Neural blocks: 0` になります。0 はパケットの失敗を意味しません。128 要素未満では予測を行わず、128 要素がそろっていても[より小さい表現](compression.md)が選ばれることがあります。

## 予測の流れ {#prediction}

`.andc` には送受信側で共有するパラメーターを格納します。学習には多数の例を使いますが、予測に必要なのは今回の入力だけです。Player に過去の入力や Python は不要です。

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
