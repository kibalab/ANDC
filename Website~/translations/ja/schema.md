# フィールドと許容誤差

## 送受信で共有する定義 {#define-the-shared-contract}

**Create > ANDC > Data Profile** でアセットを作り `profile.CreateSchema()` を呼び出すか、`new ANDCSchema(target, ...)` に `ANDCField` を順番に渡します。プロファイルアセットの既定値は `Portable` ですが、ターゲットを省略したコンストラクターでは `Cpu` です。両者を切り替えるときはターゲットを明示してください。

| ターゲット | 読み取り環境 | 可変長ブロックで使えるモード |
| --- | --- | --- |
| `Portable` | C#、HLSL | 生データ、定数、ビットパッキング、整数の範囲、パレット |
| `Gpu` | C#、HLSL | Portable にスパース表現とモデルによる予測を追加 |
| `Cpu` | C# | Gpu にランレングス、整数差分、LZ4 を追加 |

ターゲットはエンコーダーが出力できる表現を制限します。`Gpu` を選んでも、エンコード処理そのものは GPU に移りません。

キーは 1〜256 個で、空文字や空白だけのキーは使えません。序数比較（ordinal）で大文字と小文字を区別し、重複は認められません。スキーマのフィンガープリントにはターゲット、順序を含むフィールド定義、レイアウト、参照するモデルのフィンガープリントが反映されます。フィールド名が同じでも、順番を入れ替えると別の定義になります。両側で `schema.Fingerprint` を比較し、変更時はシェーダー用レイアウトも再生成してください。

## 型と容量 {#choose-a-field}

| 型 ID と `FieldType` | 入力 | 容量の単位 |
| --- | --- | --- |
| 1 `Bool`、2 `Int32`、3 `Float32` | `bool`、`int`、`float` | 値 1 個 |
| 4 `Vector2`、5 `Vector3`、6 `Quaternion` | 対応する Unity の型 | 値 1 個 |
| 7 `UTF8String`、8 `RawBytes` | 文字列またはバイト列 | バイト数 |
| 9 `BoolArray`、10 `Int32Array`、11 `Float32Array` | 配列または読み取り専用 Span | 要素数 |
| 12 `Vector2Array`、13 `Vector3Array`、14 `QuaternionArray` | 配列または読み取り専用 Span | 要素数 |
| 15 `UTF8StringArray` | `string[]` | 2 + 各文字列の（2 + UTF-8 バイト数）の合計 |

標準パケットでは容量が上限になります。`FieldCapacity(i)` の戻り値は数値配列でも**バイト数**です。最大パケットサイズが 65,535 B を超えると、スキーマの作成に失敗します。ストリームを作る前にフィールドを複数のスキーマに分けてください。

たとえば `new ANDCField("levels", FieldType.Float32Array, 64)` の上限は 64 要素で、`schema.FieldCapacity(i)` は 256 です。文字列配列 `["A", "한"]` は個数に 2 バイト、長さ二つに 4 バイト、UTF-8 本文に 4 バイト、合計 10 バイト必要です。

## フィールドごとにポリシーを選ぶ {#pick-a-policy-for-each-field}

- **Lossless** は浮動小数点のビットパターンを含め、元のバイト列を保ちます。既定のポリシーです。真偽値、整数、文字列、バイト列にはこのポリシーだけを使えます。
- **ErrorBounded** は復元時の誤差を正の `tolerance` と比較します。回転以外には `minimum` と `maximum` を指定します。既定値は 0 と 1 です。標準パケットでは量子化に失敗したときに元の値をそのまま記録できますが、バイト数の上限を超えるとパケットを作成できません。
- **FixedBudget** は 1 成分あたり `bits` ビットから開始します。既定値は 12、範囲は 2〜24 です。標準パケットが上限を超える場合、このポリシーのフィールドに共通の精度上限を下げられます。パケットサイズも誤差の上限も保証しません。

## 誤差の単位を決める {#specify-the-error-in-the-right-units}

`using K13A.ANDC;` を追加し、メソッド内で次のように定義します。

```csharp
var position = new ANDCField("position", FieldType.Vector3)
{
    policy = CompressionPolicy.ErrorBounded,
    minimum = -16f,
    maximum = 16f,
    metric = ErrorMetric.Euclidean,
    tolerance = 0.001f
};
var schema = new ANDCSchema(DecoderTarget.Gpu, position);
```

座標の単位がメートルなら、上の設定では位置のずれを距離で 1 mm 以内に抑えます。既定の `Component` で各軸に 1 mm ずつ許容すると、距離では最大約 1.73 mm ずれる可能性があります。

| 指標 | 復元値の検査方法 |
| --- | --- |
| `Component` | 各成分の絶対誤差が許容値以下 |
| `Relative` | 絶対誤差が `max(absoluteFloor, tolerance * abs(input))` 以下 |
| `Euclidean` | ベクトルごとの差の長さ。`Float32Array` は配列全体で一つのノルムを計算 |
| Quaternion | q と −q を同じ回転とみなし、最短の回転角を度数で比較 |

`Relative` と `Euclidean` は `Cpu` または `Gpu` スキーマの `ErrorBounded` 数値フィールドで使えます。回転には指定できません。`Relative` でゼロ付近の小さな誤差を許す場合は `absoluteFloor` を正にします。`Float32Array` の `Euclidean` では短い入力でも容量の平方根を使ってビット数を求めます。
