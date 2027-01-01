# データの準備とモデルの学習

複数のチャンネルが連動して変化し、モデルなしの[基準値](measurement.md)からさらに圧縮したい場合に学習を検討します。ほぼ一定のフィールドはすでに小さく保存できます。学習データにまったく変化がないと、ベクトル学習ツールは入力を受け付けません。

以下のコマンドはリポジトリのルートで実行します。パッケージを展開して使う場合はパスを読み替えてください。独立した Python 環境に NumPy と PyTorch をインストールします。検証時の学習環境は CPU、Python 3.10、NumPy 1.26.4、PyTorch 2.11.0 です。ランタイムには Python も学習済みの重みも含まれません。

## ベクトルブロックの学習 {#learn-a-vector-block}

1. 更新 1 回分を 1 行に記録します。学習、評価、実運用で列の順番、スケール、単位をそろえます。例えば正規化済みの制御値が 128 個なら、128 列で記録します。
2. ヘッダーなしの CSV または 2 次元の `.npy` 配列として保存します。1 行に必要な成分数は 4〜1,024 で、すべて有限値でなければなりません。滑らかに変化する一連のデータを 1 行おきに分割せず、評価用に別の収録データを残しておきます。
3. 学習を実行し、評価用データに対する推定結果を確認します。

```sh
python Packages/com.kibalab.andc/Tools~/train_vectors.py train.csv Levels.andc --test holdout.csv --bytes 32 --tolerance 0.002
```

`--bytes` はパケット全体ではなく潜在表現のバイト数を指定します。4〜200 の 4 の倍数を指定してください。`--rank` は 4〜128 の 4 の倍数です。xyzw 順の単位クォータニオンの組や、構成の一致する `.andcposes` ファイルには `--rotations` を使います。この場合、許容誤差の単位は度です。

回転の学習には **1 行につき最低 2 個の回転**が必要です。4 列ずつ組にした 8～1,024 列のデータか、対応する関節が 2 個以上ある `.andcposes` ファイルを使います。回転 1 個では特徴量が 3 個しかなく、潜在ベクトルの最小幅 4 に届きません。1 関節なら学習せずに `Quaternion` フィールドを使ってください。

`Levels.andc` を `Assets` にコピーします。ヘッダーが `ANDV` なら `ANDCVectorModel` としてインポートされます。次の例では、このアセットを `levelsModel` に指定します。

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

## ヒューマノイドポーズの学習 {#learn-a-humanoid-pose}

**ANDC > Export Training Poses** で Humanoid の Animator と代表的なクリップを指定します。`train.andcposes` を保存し、同じリグの別のクリップを `holdout.andcposes` に書き出します。`ANDP` の各行には Hips 以外の関節のローカル回転が決められた順序で入ります。Hips とルートモーションは学習対象ではありません。

```sh
python Packages/com.kibalab.andc/Tools~/train.py train.andcposes Performer.andc --test holdout.andcposes --packet-bytes 128 --corrections 1 --linear
```

これは適応型の `AND2` ポーズモデルを学習する例です。128 B はヘッダーと補正スロット一つを含む専用ポーズ形式の上限で、Compact パケットの上限ではありません。`Performer.andc` をインポートすると `ANDCModel` とそのサブアセット `VectorModel` が生成されます。続いて[リグの設定](poses.md)を行います。

- `--linear` はデコーダーの二次項を使わずに回転の基底を求めます。オプションを外すと、同じバイト数で非線形モデルと比較できます。
- `--linear --calibrate` は CPU で基底とゲインを調整します。別ファイルに保存し、同じ評価データを使って比較してください。追加学習で必ずパケットが小さくなるとは限りません。
- 旧形式の `AND1` を使う場合は、適応型のオプションの代わりに `--latent 64` を指定します。AND1 は Compact に対応しません。

受信側には**同じ出力ファイル**を配布してください。同じ名前で再学習しても重みは変わる可能性があります。モデルを変更したら、ストリームとシェーダー用レイアウトを作り直します。運用中のモデルを切り替える前に、未使用のモーションでパケットサイズ、エンコード失敗数、誤差を比較してください。
