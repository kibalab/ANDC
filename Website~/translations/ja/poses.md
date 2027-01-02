# ヒューマノイドのポーズ

[同梱の Extended128](models.md#choose-model) などの AND2 モデルで Hips のローカル位置と回転、および Hips 以外のマッピング済み関節のローカル回転を圧縮します。シーン上のキャラクターのルート、スケール、モーフターゲット、コンストレイントはこのポーズに含まれません。必要な値は別のスキーマで送ってください。

## 二つのリグを接続する {#bind-two-rigs}

キャラクターとアニメーションクリップは自分で用意します。**Extended128** には Hips と、目と顎を除く残り 51 本のボーンが必要です。Upper Chest、両足のつま先、すべての手指の関節も割り当てます。

1. **Package Manager > ANDC > Samples** から **Local Loopback** をインポートします。同じ Humanoid リグを二つ並べて配置します。ローカル軸、階層、体の比率をそろえ、**Optimize Game Objects** で必要なボーンが隠れている場合は公開します。
2. このサンプルでは各リグの Animator があるルートに `ANDCHumanoid` を付け、両方の **Model** に[同じポーズのメインアセット](models.md#model-formats)を割り当てます。Vector サブアセットや、別の場所にコピーしたファイルは使わないでください。アニメーションを再生するのは送信側だけです。受信側の Animator が同じボーンに書き込むと、復元したポーズが上書きされることがあります。
3. アクティブな GameObject に `ANDCLoopback` を追加し、**Sender** と **Receiver** に二つのコンポーネントを指定します。下表の設定をそろえて再生します。受信側のルートは配置したままボーンが追従します。送信側の **Last Packet** が 0 のままなら `Bind()` で Avatar とボーンの割り当てを確認します。

| レイアウト | 適した用途 | 送受信でそろえる項目 |
| --- | --- | --- |
| 専用 AND1 / AND2 | `ANDCCodec` を使う既存アプリケーション | 同じモデル、Compact Layout はオフ |
| Compact/1 | 固定レイアウトで小さく保存し、時折大きな誤差が出てもよい場合 | Compact Layout はオン、Bounded Error はオフ、補正設定を一致させる |
| Compact/2 | 受理したすべての関節でローカル回転の誤差を制限する場合 | さらに Bounded Error を有効にし、Max Error (degrees) を一致させる |

Compact/1 では補正スロットを最大 8 個使えます。しきい値は空きスロットがあるときに補正を開始する基準で、**誤差の上限ではありません**。Compact/2 では候補を復元して誤差を検査します。残差の補正、関節ごとの置き換え、配列全体のパッキング、元の値の保存を使い分けます。関節ごとのローカル回転の誤差を制限しても、手足の接触位置までは保証できません。

## ストリームを直接使う {#use-the-stream-directly}

`K13A.ANDC` と `UnityEngine` をインポートし、AND2 として読み込んだ `ANDCModel model` と有効な Humanoid の `Animator animator` で初期化します。Avatar 変更時はボーンを取得し直します。

```csharp
var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
var bones = new Transform[model.JointCount];
var rotations = new Quaternion[bones.Length];
for (int i = 0; i < bones.Length; i++)
{
    bones[i] = animator.GetBoneTransform(model.Joint(i));
    if (bones[i] == null)
        throw new System.InvalidOperationException(model.Joint(i).ToString());
}

var schema = ANDCSchema.BoundedPose(model.VectorModel, 0.25f);
var encoder = new ANDCStream(schema) { Search = PoseSearch.Adaptive };
var pose = new ANDCFrame(schema);
var buffer = new byte[schema.MaxPacketSize];
```

アニメーション評価後、モデル順に `model.JointCount` 個の回転を格納します。`Send(byte[], int)` はアプリケーション側のコールバックです。非同期の場合はバッファーを再利用する前に有効なバイトをコピーします。

```csharp
for (int i = 0; i < bones.Length; i++)
    rotations[i] = bones[i].localRotation;

if (pose.TrySet(0, hips.localPosition) &&
    pose.TrySet(1, hips.localRotation) &&
    pose.TrySetArray(2, rotations) &&
    encoder.TryEncode(pose, buffer, out int size))
{
    Send(buffer, size);
}
```

受信側では [TryDecode](streaming.md) を呼んでから、フィールド 0 と 1 をそれぞれ `Vector3` と `Quaternion` として、フィールド 2 を `TryGetArray<Quaternion>` で読み取ります。コンポーネント経由では `sender.TryEncode(buffer, out int size)` と `receiver.TryApply(buffer, size)` を使います。引数が一つのオーバーロードは Compact に対応しません。

## バイト数の上限を設定する {#set-a-byte-limit}

まず `sender.MaxPacketSize` のバッファを確保し、**Packet Limit (B)** は 0 にしておきます。関節数 51 の誤差制限付きポーズでは最大 857 B が必要になる場合があります。内訳は先頭の 9 B、無圧縮の Hips 28 B、関節 816 B、CRC 4 B です。学習時に指定したバイト数はこのケースの上限にはなりません。

厳密な上限がある場合は、誤差制限を有効にしたコンポーネントの `byteBudget` を設定するか、`TryEncode` に上限を渡します。`LastEncodedBytes` と併せて `RejectedFrames` を確認してください。エンコードに失敗したときはバッファに残った前回の内容を送らないでください。

| `PoseSearch` | 誤差制限付き回転の探索方法 |
| --- | --- |
| `Adaptive` | 現在の係数、モデル、空き容量を基にビット配分を一つ選びます。 |
| `FitBudget` | 制限内に収まるまで複数の配分を試します。線形モデルでは標準の候補を追加調整できます。 |
| `Smallest` | 追加調整を行わず四つの配分で長さを比較します。候補を一つだけ試す場合より計算量が増えます。 |
| `Standard`、`Compact`、`Lean`、`Fine` | 順に、モデルの既定幅、末尾 8 グループの幅を縮小、全グループの幅を縮小、全グループの幅を拡大します。 |

探索方法の変更は送信側だけで済みます。モデルや許容角度の変更には、両側で新しいレイアウトが必要です。関節ごとの置き換えを使う前に受信側を更新し、[シェーダー](shaders.md)を再コンパイルしてください。0.2.0 より前の Compact/2 リーダーは、制御バイトのビット 7 が立ったパケットを拒否する場合があります。

[シェーダーで専用ポーズを読み取る](shaders.md#dedicated-pose-format)
