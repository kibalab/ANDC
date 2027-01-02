# データの準備とモデルの学習

`.andc` ファイルがすでにあれば、再学習せずに[形式を確認して Unity に割り当てます](models.md#model-formats)。以下の `Levels.andc` と `Performer.andc` は付属アセットではなく、学習コマンドの出力です。

## 学習フォルダーの準備 {#setup}

**ANDC 0.4.0：** `Levels.andc` と `Performer.andc` の作成には、Unity にインストール済みのパッケージをそのまま使えます。書き込み可能な作業フォルダーを新しく作り、[0.4.0 のパッケージ ZIP](https://github.com/kibalab/ANDC/releases/download/v0.4.0/com.kibalab.andc-0.4.0.zip) をその中の `Packages/com.kibalab.andc/` に展開します。`Packages/com.kibalab.andc/Tools~/` に `train.py` と `train_vectors.py` があることを確認し、`Packages/` が**見える作業フォルダー**でコマンドを実行します。Unity のパッケージキャッシュは使わないでください。例では同名のファイルを上書きします。

Unity で **ANDC > Profile Analyzer** を使うには [ANDC 0.4.0](quickstart.md) をインストールします。同じバージョンの `Tools~/channels.py` が `--method channels` の学習を担当します。

Python 3.10 の仮想環境を有効にし、CPU で検証したバージョンの NumPy と PyTorch をインストールします。

```sh
python -m pip install numpy==1.26.4 torch==2.11.0
python -c "import numpy, torch; print(numpy.__version__, torch.__version__)"
```

出力の先頭が `1.26.4 2.11.0` であることを確認してください。PyTorch のビルドによっては `+cpu` や `+cu128` などの接尾辞が付きます。

## ベクトルブロックの学習 {#learn-a-vector-block}

先に[学習フォルダーと Python 環境](#setup)を準備します。

ヘッダーなしの CSV または 2 次元の数値 `.npy` を使います。1 行は 1 回の更新で、有限な値が 4～1,024 個必要です。二つの記録で列順と単位をそろえます。ニューラルモデルの学習には時間とともに変化する値が必要です。

動作確認用に学習フォルダーに `make_levels.py` を作ります。相関を明確にするため、1 行内で 8 個の制御値を 16 回繰り返します。性能評価には、この合成入力ではなく独立した二つの記録を使ってください。

```python
import numpy as np

for split, seed in (("train", 13), ("holdout", 29)):
    rng = np.random.default_rng(seed)
    rows = rng.random((256, 8))
    levels = np.tile(rows, (1, 16))
    np.savetxt(split + ".csv", levels, delimiter=",", fmt="%.7f")
```

```sh
python make_levels.py
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv Levels.andc --test holdout.csv --bytes 32 --tolerance 0.002
```

`Levels.andc` が生成され、`ANDV inputs=128` と `frames=256` が表示されます。推定値は別の表現に切り替える前のブロック本体で、パケット全体ではありません。

`--bytes` はパケット全体ではなく潜在表現のバイト数の上限を指定します。4〜200 の 4 の倍数を指定してください。`--rank` は 4〜128 の 4 の倍数です。xyzw 順の単位クォータニオンの組や、構成の一致する `.andcposes` ファイルには `--rotations` を使います。この場合、許容誤差の単位は度です。

回転の学習には **1 行につき最低 2 個の回転**が必要です。4 列ずつ組にした 8～1,024 列のデータか、対応する関節が 2 個以上ある `.andcposes` ファイルを使います。回転 1 個では特徴量が 3 個しかなく、潜在ベクトルの最小幅 4 に届きません。1 関節なら学習せずに `Quaternion` フィールドを使ってください。

フィールド設定には[インスペクターの Data Profile](models.md#connect-vector-model) と以下の C# コードの**どちらか一方**を使います。

`Levels.andc` を `Assets` にコピーします。ヘッダーが `ANDV` なら `ANDCVectorModel` としてインポートされます。`using K13A.ANDC;` と `using UnityEngine;` を追加し、`MonoBehaviour` に `public ANDCVectorModel levelsModel;` を宣言します。GameObject に取り付け、インスペクターの **Levels Model** にアセットを割り当てます。次のコードは `Start()` 内に置きます。

```csharp
var field = new ANDCField("levels", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    tolerance = 0.002f,
    model = levelsModel
};
var schema = new ANDCSchema(DecoderTarget.Gpu, field);
```

入力の成分数はフィールドに合わせてください。128 列のモデルは、成分の並びが同じなら 128 個の実数にも 64 個の 2 次元ベクトルにも使えます。標準パケットで配列が短い場合は予測を行いません。実行時の判定に使うのは、学習時の `--tolerance` ではなくフィールドの `tolerance` です。

## 反復チャンネルの学習 {#channel-selection}

上の `train.csv` と `holdout.csv` を使います。この線形予測器は各出力を選択した 1 チャンネルまたは頻出値で表します。照明キューの繰り返しで試し、連続フェードでは同じ評価データでニューラルモデルと比較します。

```sh
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv CueChannels.andc --method channels --test holdout.csv --bytes 36 --tolerance 0.002
```

0～1 の 4～256 列、学習用に 2 行以上、CPU、`1/510 ≤ tolerance < 1/254` が条件です。学習には最大 4,096 行を抽出します。4 B 刻みの 8～132 B の上限は潜在値だけに適用されます。この例は 8 チャンネルを選択し、潜在値 12 B と Compact/2 の共通部分 13 B を合わせた推定値は **25 B** です。固定フィールドなしで 128 個すべてをパックすると 141 B です。

同じ手順で `CueChannels.andc` を読み込み、`public ANDCVectorModel cueModel;` に割り当てます。標準スキーマの代わりに Compact/2 を使う場合は `Start()` の中を次のコードに置き換えます。Q8 は数値の補正値だけに適用されます。全受信側に[制御値 28](packets.md#numeric-corrections)の対応が必要です。

```csharp
var controls = new ANDCField("controls", FieldType.Float32Array, 128)
{
    policy = CompressionPolicy.ErrorBounded,
    tolerance = 0.002f,
    model = cueModel
};
var compact = ANDCSchema.BoundedCompact(DecoderTarget.Gpu, controls);
var sender = new ANDCStream(compact) { QuantizeCorrections = true };
```

## Unity でプロファイルを比較する {#profile-analyzer}

二つの数値モデルをインポートします。再生を止めて **ANDC > Profile Analyzer** から **Control Csv** を選び、`holdout.csv` を開きます。**Models** に `Levels`、`CueChannels` の順で指定します。**Selection interval** を 30、**Max Error** を 0.002、**Packet limit (B)** を 0 にし、**Quantize Corrections** を有効にして **Analyze** を押します。

生成した 256 行はすべて許容誤差内で復元できました。平均サイズは CueChannels が 25 B、Levels が 29 B、グループが 25 B、Packed が 106 B でした。**Packed** はパレットも選べるモデルなしの標準エンコーダーです。二つの学習済みモデルは Compact/2 を使うため、重みだけの差を測った結果ではありません。

最大 4 モデルを個別にテストし、2 個以上ならグループでも比較します。上限 0 は各スキーマの最大サイズで、外部フレーミングは上限に含みません。誤差違反がない設定を優先し、拒否数、P99、最大、平均サイズの順で比較します。サイズ統計は成功分だけです。**Export CSV** でパケット、フレーミング、比較元のバイト数を確認できます。

Humanoid クリップや `.andcposes` ではリグと関節順が同じモデルを比較します。Hips の位置は (0,1,0)、回転は単位回転で固定され、実際のルート移動とレンダリング負荷は測りません。

### 同梱のポーズモデルを比較する {#compare-pose-models}

1. 再生を止めて **ANDC > Profile Analyzer** を開き、**Source** を **Humanoid Clips** にします。**Rig** に Humanoid Animator があるルート GameObject を割り当て、**Clips** に長さが 0 より大きい Humanoid クリップを一つ以上追加します。
2. **Models (up to 4)** の要素数を 3 にし、[パッケージ](models.md#choose-model)の **Linear128**、**Extended128**、**Calibrated128** のメインアセットを割り当てます。**Max Degrees** を 0.25、**Packet limit (B)** を 0 にして **Analyze** を押します。
3. 各モデルとグループの結果を開きます。**Rejected / violations** が `0 / 0` であることを確認し、**P95 / P99 / peak (B)** を比較します。Hips を固定してローカル回転を測るため、手足の位置誤差は表示されません。

再生とは異なり、分析では Hips 以外の割り当て済みボーンを**すべて**書き出します。目と顎を除く 51 関節と完全に一致させてください。関節が多い場合は構成の合うテスト用リグを使うか、その構成で学習してください。**Dance64** にはベクトルのサブアセットがないため、この比較には使えません。

## ヒューマノイドポーズの学習 {#learn-a-humanoid-pose}

次の二つの収録ファイルは Python を実行する[学習フォルダー](#setup)にそろえてください。

**ANDC > Export Training Poses** で Humanoid の Animator と代表的なクリップを指定します。`train.andcposes` を保存し、同じリグの別のクリップを `holdout.andcposes` に書き出します。`ANDP` の各行には Hips 以外の関節のローカル回転が決められた順序で入ります。Hips とルートモーションは学習対象ではありません。

```sh
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Performer.andc --test holdout.andcposes --packet-bytes 128 --corrections 1 --linear
```

これは適応型の `AND2` ポーズモデルを学習する例です。128 B はヘッダーと補正スロット一つを含む専用ポーズ形式の上限で、Compact パケットの上限ではありません。`Performer.andc` をインポートすると `ANDCModel` とそのサブアセット `VectorModel` が生成されます。続いて[リグの設定](poses.md)を行います。

- `--linear` はデコーダーの二次項を使わずに回転の基底を求めます。オプションを外すと、同じバイト数で非線形モデルと比較できます。
- `--linear --calibrate` は CPU で基底とゲインを調整します。別ファイルに保存し、同じ評価データを使って比較してください。追加学習で必ずパケットが小さくなるとは限りません。
- 旧形式の `AND1` を使う場合は、適応型のオプションの代わりに `--latent 64` を指定します。AND1 は Compact に対応しません。

受信側には**同じ出力ファイル**を配布してください。同じ名前で再学習しても重みは変わる可能性があります。モデルを変更したら、ストリームとシェーダー用レイアウトを作り直します。運用中のモデルを切り替える前に、未使用のモーションでパケットサイズ、エンコード失敗数、誤差を比較してください。
